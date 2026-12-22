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
        recent.Enqueue(t with { Listener = null });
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
        var missed = new HashSet<(int From, int To, string Speaker, bool Explicit)>();
        while (!ct.IsCancellationRequested)
        {
            // An in-flight job may finish during a pause. Starting a new one
            // always requires an audience and a free slot.
            await Bus.WaitForAudience(ct);
            var queue = Bus.Production;
            var selected = Options;
            missed.RemoveWhere(x => x.To != queue.Next?.Track.Seed && x.To != queue.Second?.Track.Seed ||
                !selected.Narrator || x.Speaker != selected.Host || x.Explicit != selected.ExplicitBanter);
            // Rebuild only the missing transitions after a host or pool change.
            if (selected.Narrator && (await Repair(queue.Now, queue.Next, queue.HasBreak) ||
                                      await Repair(queue.Next, queue.Second, queue.HasSecondBreak))) continue;
            if (queue.Second != null)
            {
                Status = "Ready";
                await Bus.WaitForChange(ct);
                continue;
            }
            var current = queue.Tail;
            async Task<bool> Repair(Song? from, Song? to, bool ready)
            {
                if (ready || from == null || to == null) return false;
                var key = (from.Track.Seed, to.Track.Seed, selected.Host, selected.ExplicitBanter);
                if (missed.Contains(key)) return false;
                var line = await MakeVoice(from.Track, to.Track, selected.Host, selected.ExplicitBanter, ct);
                if (line == null) missed.Add(key);
                else if (Options.Narrator && Options.Host == line.Host && Options.ExplicitBanter == line.ExplicitBanter)
                {
                    SaveVoice(line);
                    Bus.Narrate(line);
                }
                return true;
            }
            bool canSpeak = current != null && selected.Narrator;
            var note = Inbox.Peek(canSpeak);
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
            Song? rendered = null;
            try
            {
                for (; ; )
                {
                    ct.ThrowIfCancellationRequested();
                    var s = Options;
                    if ((idea?.Music != true && !s.Genres.Contains(draft.Genre)) || (models != Paths.Models && rendered == null)) break;
                    if (Bus.Production.Tail != current) break;
                    if (rendered == null && rendering.IsCompleted)
                    {
                        rendered = await rendering;
                        Volatile.Write(ref plan, rendered.Track);
                        Status = "Finishing intro";
                    }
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
                    if (s.Narrator && current != null && Volatile.Read(ref plan) is { } ready && attempted == null)
                    {
                        attempted = (s.Host, s.ExplicitBanter);
                        voice = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
                        speech = MakeVoice(current.Track, ready, s.Host, s.ExplicitBanter, voice.Token);
                    }
                    if (rendered != null && (speech == null || speech.IsCompleted))
                    {
                        var audio = speech == null ? null : await speech;
                        speech = null;
                        if (audio != null) SaveVoice(audio);
                        else if (attempted != null && current != null)
                            missed.Add((current.Track.Seed, rendered.Track.Seed, s.Host, s.ExplicitBanter));
                        if (Bus.Enqueue(current, rendered, audio))
                        {
                            Remember(rendered.Track);
                            used.Add(rendered.Track.Genre);
                            if (note != null && idea != null && (idea.Music || audio != null)) Inbox.Delivered(note);
                            Status = "Ready";
                        }
                        break;
                    }
                    await Task.Delay(145, ct);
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
                if (rendered == null)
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
    static void SaveVoice(Announcement audio)
    {
        try { VoiceArchive.Save(audio); }
        catch (Exception e) { Paths.Log("Saving voice " + e.Message); }
    }
    public string QueueStatus
    {
        get
        {
            var queue = Bus.Production;
            if (queue.Second != null) return "2 ready";
            if (queue.Next == null) return Status;
            if (Upcoming is not { } draft || draft.Seed == queue.Next.Track.Seed) return "1 ready";
            string status = Status;
            return status.StartsWith("Rendering ") ? "2nd " + status[10..] : "1 ready";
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
            catch (Exception e) when (!ct.IsCancellationRequested && then.Listener == null)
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
