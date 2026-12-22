namespace Nightwave;

internal sealed class Radio
{
    public readonly Mixer Bus = new(recordHistory: true);
    public readonly ListenerInbox Inbox = new();
    public volatile Settings Options;
    public volatile string Status = "Ready";
    public volatile string VoiceState = "";
    public volatile string? Fault;
    public volatile Tune? Upcoming;
    public volatile bool DesignFallback;
    public volatile bool Running;
    public volatile bool Stopping;
    readonly HashSet<string> used = [];
    readonly Queue<Tune> recent = [];
    CancellationTokenSource? life;
    Task? broadcast;
    public Radio(Settings settings) { Options = settings; Bus.Apply(settings); }

    public void Update(Settings options)
    {
        Options = options;
        Bus.Apply(options);
    }
    public void Start(bool phoneOnly = false)
    {
        if (Stopping) return;
        if (Running) { if (!phoneOnly) Bus.Pause(false); return; }
        Bus.Pause(phoneOnly);
        life = new();
        Running = true;
        Fault = null;
        Status = "Loading songs";
        broadcast = Task.Run(() => Produce(life.Token));
    }
    public async Task Stop()
    {
        if (!Running || Stopping) return;
        Stopping = true;
        Bus.Pause(true);
        life!.Cancel();
        try { await broadcast!; }
        catch (OperationCanceledException) { }
        catch (Exception e) { Paths.Log(e.ToString()); }
        life.Dispose();
        life = null;
        Bus.Clear();
        await Bus.FinishWrites();
        Upcoming = null;
        VoiceState = "";
        Status = "Ready";
        Fault = null;
        Running = false;
        Stopping = false;
    }
    void Remember(Tune t)
    {
        recent.Enqueue(t);
        while (recent.Count > 5) recent.Dequeue();
    }
    async Task Produce(CancellationToken ct)
    {
        used.Clear();
        recent.Clear();
        try
        {
            var library = Song.Library().ToArray();
            foreach (var song in library.Take(5).Reverse()) Remember(song.Track);
            for (int index = 0; index < library.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                var song = library[index];
                if (!Options.Genres.Contains(song.Track.Genre)) continue;
                try
                {
                    var warm = Song.Open(song.File, song.Track);
                    if (!Options.Genres.Contains(warm.Track.Genre)) continue;
                    Bus.SeedHistory(VoiceArchive.Earlier(library, index));
                    Bus.Load(warm);
                    used.Add(warm.Track.Genre);
                    break;
                }
                catch (Exception e) { Paths.Log("Library " + e.Message); }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Paths.Log(e.Message); }
        while (!ct.IsCancellationRequested)
        {
            // The incoming track becomes Now on its first frame, opening exactly
            // one slot for the following song while the previous one fades out.
            var current = Bus.Production.Now;
            var selected = Options;
            bool canSpeak = current != null && selected.Narrator;
            string? note = Inbox.Peek(canSpeak);
            ListenerIdea? idea = null;
            if (note != null)
            {
                Status = "Reading request";
                try
                {
                    idea = await Host.Interpret(note, selected.Host, selected.ExplicitBanter, ct);
                    if (!idea.Music && !canSpeak)
                    {
                        Inbox.HoldForHost(note);
                        idea = null;
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // Leave the message in the inbox for the next slot.
                    Paths.Log("Studio message deferred: " + e.GetType().Name);
                }
            }
            var draft = ListenerIdea.Prepare(idea, selected, current?.Track.Genre, used);
            using var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var models = Paths.Models;
            Upcoming = draft;
            Fault = null;
            DesignFallback = false;
            Task<Announcement?>? speech = null;
            CancellationTokenSource? voice = null;
            (string Host, bool Explicit)? attempted = null;
            Tune? plan = null;
            var rendering = Render(draft, p => Volatile.Write(ref plan, p), job.Token);
            bool loaded = false;
            try
            {
                for (; ; )
                {
                    ct.ThrowIfCancellationRequested();
                    var s = Options;
                    if ((idea?.Music != true && !s.Genres.Contains(draft.Genre)) || (models != Paths.Models && !loaded)) break;
                    if (!loaded && rendering.IsCompleted)
                    {
                        var song = await rendering;
                        Remember(song.Track);
                        used.Add(song.Track.Genre);
                        Volatile.Write(ref plan, song.Track);
                        Bus.Load(song);
                        if (note != null && idea?.Music == true) Inbox.Delivered(note);
                        loaded = true;
                        Status = "Ready";
                        if (current == null) break;
                    }
                    if (Bus.Production.Now != current) break;
                    if (attempted != null && (!s.Narrator || attempted != (s.Host, s.ExplicitBanter)))
                    {
                        voice?.Cancel();
                        if (speech != null) await Discard(speech);
                        voice?.Dispose();
                        speech = null;
                        voice = null;
                        attempted = null;
                        VoiceState = "";
                    }
                    if (s.Narrator && current != null && Volatile.Read(ref plan) is { } ready &&
                        attempted == null && !Bus.Production.HasBreak)
                    {
                        attempted = (s.Host, s.ExplicitBanter);
                        voice = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
                        speech = MakeVoice(current.Track, ready, s.Host, s.ExplicitBanter, voice.Token);
                    }
                    if (loaded && speech is { IsCompleted: true })
                    {
                        var audio = await speech;
                        speech = null;
                        if (audio != null)
                        {
                            if (Options.Narrator && audio.Host == Options.Host && audio.ExplicitBanter == Options.ExplicitBanter)
                            {
                                try { VoiceArchive.Save(audio); }
                                catch (Exception e) { Paths.Log("Saving voice " + e.Message); }
                                Bus.Narrate(audio);
                                if (note != null && idea is { Music: false })
                                {
                                    Inbox.Delivered(note);
                                    note = null;
                                }
                            }
                            else Array.Clear(audio.Data);
                        }
                    }
                    // Once the queue is full, wait without polling, even across
                    // an overnight pause. The mixer or a settings edit wakes us.
                    if (loaded && speech == null) await Bus.WaitForChange(ct);
                    else await Task.Delay(145, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                Fault = e.Message.Contains("1 GB") ? "Low disk space" : "ACE unavailable";
                Status = "Retry in 20s";
                Paths.Log("Radio " + e);
                job.Cancel();
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
            }
            finally
            {
                job.Cancel();
                if (!loaded)
                {
                    try { await rendering; } catch { }
                }
                if (speech != null) await Discard(speech);
                voice?.Dispose();
                VoiceState = "";
                Upcoming = null;
            }
        }
    }
    static async Task Discard(Task<Announcement?> work)
    {
        try { if (await work is { } a) Array.Clear(a.Data); }
        catch (OperationCanceledException) { }
    }

    async Task<Song> Render(Tune draft, Action<Tune> planned, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        Status = "Writing a track";
        try { draft = await Host.Design(draft, recent.ToArray(), token); }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            DesignFallback = true;
            Paths.Log("Local prompt fallback " + e.Message);
        }
        token.ThrowIfCancellationRequested();
        Upcoming = draft;
        var song = await Ace.Create(draft, s => Status = s, planned, token);
        Paths.Log($"Complete including design {clock.Elapsed.TotalSeconds:F1}s");
        return song;
    }
    async Task<Announcement?> MakeVoice(Tune now, Tune then, string host, bool banter, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        bool fallback = false;
        try
        {
            VoiceState = "Writing";
            string line;
            try { line = await Host.Write(now, then, host, banter, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Paths.Log("Local script fallback " + e.Message);
                fallback = true;
                line = Host.ShortIntro(now, then, host, banter);
            }
            ct.ThrowIfCancellationRequested();
            VoiceState = "Recording";
            var data = await Host.Speak(line, host, banter, then, ct);
            VoiceState = fallback ? "Short intro" : "Ready";
            Paths.Log($"{host} {data.Length / 48000d:F1}s in {timer.Elapsed.TotalSeconds:F1}s");
            return new(now.Seed, then.Seed, host, data, banter);
        }
        catch (Exception) when (ct.IsCancellationRequested) { return null; }
        catch (Exception e)
        {
            VoiceState = "Unavailable";
            Paths.Log("Voice " + e);
            return null;
        }
    }
}
