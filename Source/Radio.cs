namespace Nightwave;

internal sealed class Radio
{
    public readonly Mixer Bus;
    public readonly ListenerInbox Inbox = new();
    public volatile Settings Options;
    public volatile string Status = "Ready";
    public volatile string VoiceState = "";
    public volatile string? Fault, MusicSaveError, VoiceSaveError;
    public volatile Tune? Upcoming;
    public volatile bool DesignFallback;
    public volatile bool Running;
    public volatile bool StoppedByUser;
    public volatile bool Stopping;
    public int Listeners => Bus.Audience(Running && !Stopping);
    readonly HashSet<string> used = [];
    readonly Queue<Tune> recent = [];
    long nextText, nextReaction;
    internal static int ReactionDelay() => Random.Shared.Next(15000,30001);
    internal static int TextDelay() => Random.Shared.Next(35000,60001);
    CancellationTokenSource? life;
    Task? broadcast;
    public Radio(Settings settings) { Options = settings; Bus = new(Inbox.Chat); Bus.Apply(settings); }

    readonly object storage = new();
    RecordingLibrary? archive;

    // Explicit opt-in keeps preview players and test mixers away from user files.
    internal void OpenArchive()
    {
        lock (storage)
        {
            if (archive != null) return;
            archive = new RecordingLibrary();
            MusicSaveError = archive.Apply(false,Options.MusicFiles,startup:true);
            VoiceSaveError = archive.Apply(true,Options.NarratorFiles,startup:true);
        }
    }

    public void Update(Settings options)
    {
        var previous = Options;
        Options = options;
        Bus.Apply(options);
        lock (storage)
        {
            if (options.MusicFiles != previous.MusicFiles)
                MusicSaveError = archive?.Apply(false,options.MusicFiles,startup:!previous.KeepMusic);
            if (options.NarratorFiles != previous.NarratorFiles)
                VoiceSaveError = archive?.Apply(true,options.NarratorFiles,startup:!previous.KeepNarrator);
        }
    }

    internal void SaveMusic(Song song, byte[] master)
    {
        lock (storage)
        {
            var options = Options;
            if (!options.KeepMusic) return;
            string? path = null;
            MusicSaveError = Recordings.Export(options,song.Track,music:master,saved:p => path = p) ??
                archive?.Apply(false,options.MusicFiles,saved:path,id:song.Download.Id);
        }
    }
    internal void SaveVoice(Tune track, float[] data, string host)
    {
        lock (storage)
        {
            var options = Options;
            if (!options.KeepNarrator) return;
            string? path = null;
            VoiceSaveError = Recordings.Export(options,track,speech:data,host:host,saved:p => path = p) ??
                archive?.Apply(true,options.NarratorFiles,saved:path);
        }
    }
    internal string? DownloadStatus(TrackFile? file) => file == null ? null :
        !Options.KeepMusic || archive != null && !archive.Available.ContainsKey(file.Id) ? "Off" : file.Status;

    internal async Task<TrackFile?> Download(Guid id, CancellationToken stop)
    {
        if (!Options.KeepMusic) return null;
        var live = Bus.FindTrack(id);
        if (archive == null) return live?.Audio != null ? live : null;
        if (!archive.Available.TryGetValue(id,out var entry)) return null;
        if (live?.Audio != null) return live;
        try
        {
            var song = new TrackFile(entry.Row!);
            await using var input = RecordingLibrary.Open(entry);
            await song.Encode(input,stop);
            return song.Audio != null && Options.KeepMusic && archive.Available.ContainsKey(id) ? song : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Paths.Log("Saved song download " + e.GetType().Name);
            return null;
        }
    }
    public void Start(bool phoneOnly = false)
    {
        if (Stopping) return;
        StoppedByUser = false;
        if (Running) { if (!phoneOnly) Bus.Pause(false); return; }
        Bus.Pause(phoneOnly);
        life = new();
        Running = true;
        Fault = null;
        Status = "Starting station";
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
        Inbox.Chat.EndSession();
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
        var missed = new HashSet<(int From, int To, string Speaker, bool Explicit)>();
        long lastTopic = 0, nextCheck = 0;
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
                // Only use spare time after filling both advance slots. JoinChat
                // rechecks the queue while recording and again before going on air.
                if (selected.Narrator && queue.Now is { } playing && Environment.TickCount64 >= nextCheck &&
                    Bus.CommentWindow(playing, 55) is long window &&
                    Inbox.Chat.Recent() is { Ready: true, Json: not null, Last: not null } room && room.Through > lastTopic)
                {
                    lastTopic = room.Through;
                    nextCheck = Environment.TickCount64 + Random.Shared.Next(35000,55001);
                    await JoinChat(playing, window, selected, room, ct);
                    if (Bus.State.Speaking != null) nextText = Math.Max(nextText, Environment.TickCount64 + 18000);
                    continue;
                }
                bool allowText = Environment.TickCount64 >= nextText;
                if (selected.Narrator && (allowText || Environment.TickCount64 >= nextReaction) && queue.Now is { } song &&
                    Bus.CanType(song) && Inbox.Chat.Recent(forTyping: allowText, forReactions: !allowText)
                        is { Ready: true, Json: not null, Last: not null } text)
                {
                    bool TimeToSpeak() => Environment.TickCount64 >= nextCheck &&
                        Bus.CommentWindow(song, 55) != null && Inbox.Chat.Recent() is { Ready: true } fresh && fresh.Through > lastTopic;
                    await TypeInChat(song, selected, text, TimeToSpeak, ct, onlyEmoji: !allowText);
                    continue;
                }
                // With the queue full the normal producer sleeps until a handoff.
                // Recheck chat only while a host and a listener are present.
                await Bus.WaitForChange(ct, selected.Narrator ? 3000 : Timeout.Infinite);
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
                    if (Bus.Narrate(line)) Inbox.Chat.Covered(line.ChatThrough);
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
                    idea = await Host.Interpret(note, selected.Host, selected.ExplicitBanter, ct, selected.Mixed);
                    if (!idea.Music && !canSpeak)
                    {
                        Inbox.HoldForHost(note);
                        idea = null;
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // Preserve a direct genre request even if the host model is down.
                    // Never send the raw message to ACE.
                    if (Genre.DirectRequest(note.Text) is { } requested)
                    {
                        string address = note.Name == "" ? "You got it" : $"You got it, {note.Name}";
                        idea = new(requested.Name, "", $"{address}! Let's hear some {requested.Name}.", note.Name)
                        { Context = new(note.Text, selected.Host, selected.ExplicitBanter, "request", "", "") };
                    }
                    Paths.Log("Studio interpretation " + e.GetType().Name);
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
            // The text worker and ACE take turns on a CUDA card. Once the intro
            // is written, CPU speech synthesis can overlap music generation.
            bool sharesGpu = Host.CudaInstalled;
            var scriptReady = current != null && selected.Narrator && sharesGpu
                ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            var rendering = Render(draft, p => Volatile.Write(ref plan, p), scriptReady?.Task, job.Token, ct);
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
                    if (!s.Narrator) scriptReady?.TrySetResult();
                    // A narrator switched on or changed mid-render needs a new script.
                    // On CUDA, wait until ACE has finished before loading Gemma again.
                    bool canWrite = !sharesGpu || rendered != null || scriptReady?.Task.IsCompleted == false;
                    if (canWrite && s.Narrator && current != null && Volatile.Read(ref plan) is { } ready && attempted == null)
                    {
                        attempted = (s.Host, s.ExplicitBanter);
                        voice = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
                        speech = MakeVoice(current.Track, ready, s.Host, s.ExplicitBanter, voice.Token, scriptReady);
                    }
                    if (rendered != null && (speech == null || speech.IsCompleted))
                    {
                        var audio = speech == null ? null : await speech;
                        speech = null;
                        if (audio == null && attempted != null && current != null)
                            missed.Add((current.Track.Seed, rendered.Track.Seed, s.Host, s.ExplicitBanter));
                        bool delivered = note != null && idea != null && (idea.Music || audio != null);
                        if (delivered) rendered.ChatPost = Inbox.Chat.Find(note!);
                        if (Bus.Enqueue(current, rendered, audio))
                        {
                            if (audio != null) Inbox.Chat.Covered(audio.ChatThrough);
                            Remember(rendered.Track);
                            used.Add(rendered.Track.Genre);
                            if (delivered) Inbox.Delivered(note!);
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
                Fault = e is InvalidDataException && e.Message.StartsWith("ACE ended too early", StringComparison.Ordinal)
                    ? "Short take, retrying" : e.Message.Contains("1 GB") ? "Low disk space" : "ACE unavailable";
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
    internal async Task TypeInChat(Song song, Settings host, StudioChat.Discussion room, Func<bool> timeToSpeak, CancellationToken stop, bool onlyEmoji = false)
    {
        // Reuse the production worker. Never run a second GPU model alongside it.
        using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
        job.CancelAfter(TimeSpan.FromSeconds(22));
        bool Current() => !job.IsCancellationRequested && Options.Host == host.Host && Options.Narrator &&
            Options.ExplicitBanter == host.ExplicitBanter && Bus.CanType(song) && !timeToSpeak() && room.Last!.InChat;
        if (!Current()) return;
        nextReaction = Environment.TickCount64 + 15000;
        if (!onlyEmoji) nextText = nextReaction;
        try
        {
            var reply = Host.TypeReply(room, host.Host, host.ExplicitBanter, job.Token, onlyEmoji);
            while (!reply.IsCompleted && Current()) await Task.WhenAny(reply, Task.Delay(250, job.Token));
            if (!reply.IsCompleted) job.Cancel();
            var plan = await reply;
            if (!Current()) return;
            job.CancelAfter(Timeout.Infinite);
            // Gemma has exited. Stagger the taps, then allow for typing time.
            // Yield promptly if a new song or voice break needs the worker.
            async Task<bool> Pause(int milliseconds)
            {
                long due = Environment.TickCount64 + milliseconds;
                while (Current())
                {
                    long left = due - Environment.TickCount64;
                    if (left <= 0) return true;
                    await Task.Delay((int)Math.Min(200,left), job.Token);
                }
                return false;
            }
            foreach (var reaction in plan.Reactions)
            {
                if (!await Pause(Random.Shared.Next(450,1901))) return;
                Inbox.Chat.React(reaction, host.Host);
            }
            Inbox.Chat.FinishReactions(room);
            nextReaction = Environment.TickCount64 + ReactionDelay();
            if (onlyEmoji) return;
            if (plan.Reply != null && !await Pause(Random.Shared.Next(1500,5501) + 12 * plan.Reply.Length)) return;
            Inbox.Chat.FinishTyping(room, host.Host, plan.Reply);
            nextText = Environment.TickCount64 + TextDelay();
        }
        catch (Exception) when (job.IsCancellationRequested) { }
        catch (Exception e)
        {
            nextReaction = Environment.TickCount64 + ReactionDelay();
            if (!onlyEmoji) nextText = Environment.TickCount64 + TextDelay();
            Paths.Log("Typing in chat " + e.GetType().Name);
        }
    }

    internal async Task JoinChat(Song song, long window, Settings host, StudioChat.Discussion room, CancellationToken stop)
    {
        using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
        job.CancelAfter(TimeSpan.FromSeconds(65));
        bool Current() => !job.IsCancellationRequested && Options.Narrator && Options.Host == host.Host &&
            Options.ExplicitBanter == host.ExplicitBanter && Bus.CommentWindow(song, 0) == window;
        async Task Record()
        {
            VoiceState = "Reading chat";
            string? script = await Host.Comment(room.Json!, host.Host, host.ExplicitBanter, job.Token);
            if (script == null || !Current()) return;
            VoiceState = "Recording";
            var audio = await Host.Speak(script, host.Host, host.ExplicitBanter, song.Track,
                job.Token, Announcement.MaxCommentSeconds);
            var line = new Announcement(song.Track.Seed, song.Track.Seed, host.Host, audio,
                host.ExplicitBanter, script, room.Through);
            var copy = Options.KeepNarrator ? audio.ToArray() : null;
            if (Current() && Bus.Comment(song, window, line, room.Last!))
            {
                Inbox.Chat.Covered(room.Through);
                if (copy != null) SaveVoice(song.Track,copy,host.Host);
            }
            else Array.Clear(audio);
        }
        try
        {
            if (!Current()) return;
            var work = Record();
            while (!work.IsCompleted && Current())
                await Task.WhenAny(work, Task.Delay(500, job.Token));
            if (!work.IsCompleted) job.Cancel();
            await work;
        }
        catch (Exception) when (job.IsCancellationRequested) { }
        catch (Exception e) { Paths.Log("Chat comment " + e.GetType().Name); }
        finally { VoiceState = ""; }
    }

    public StudioMessage[] StudioQueue(TrackFile? audible = null)
    {
        // The phone can still be playing the previous deck after a handoff.
        var decks = Bus.Production;
        var rows = new List<StudioMessage>();
        void Add(Song? song)
        {
            if (song?.Track.Listener?.OnAir is { } note) rows.Add(note);
        }
        if (audible != null && audible != decks.Now?.Download) Add(decks.Now);
        Add(decks.Next);
        Add(decks.Second);
        rows.AddRange(Inbox.Pending().Select(m => m.Name.Length == 0 ? m with { Name = "Listener" } : m));
        return rows.ToArray();
    }

    // Keep one immutable view per playback clock. The phone can trail the
    // speakers, but neither needs to rebuild the archive on every refresh.
    internal sealed record Listing(string Version, PlaylistRow[] Rows);
    sealed record CachedList(PlaylistRow[] Live, object? Archive, bool Enabled, Listing View);
    readonly CachedList?[] lists = new CachedList?[2];

    public PlaylistRow[] Playlist(TrackFile? audible = null) => ListSnapshot(audible).Rows;

    internal Listing ListSnapshot(TrackFile? audible)
    {
        var rows = Bus.Playlist(Upcoming, audible);
        var currentStatus = Status;
        for (int i = 0; i < rows.Length; i++)
            if (rows[i].Id == null)
                rows[i] = rows[i] with { Status = currentStatus.StartsWith("Rendering ") ? currentStatus :
                    currentStatus is "Finishing intro" or "Writing intro" ? currentStatus : "Generating" };
        var available = archive?.Available;
        bool enabled = Options.KeepMusic;
        lock (lists)
        {
            int index = audible == null ? 0 : 1;
            var cached = lists[index];
            if (cached != null && enabled == cached.Enabled && ReferenceEquals(cached.Archive,available) &&
                rows.SequenceEqual(cached.Live)) return cached.View;
            var visible = new List<PlaylistRow>(rows.Length);
            foreach (var row in rows)
            {
                if (row.Id == null || enabled && (available == null || available.ContainsKey(row.Id.Value)))
                    visible.Add(row);
                else if (row.Section != "Recently played") visible.Add(row with {Status="Off"});
            }
            if (enabled && available != null)
            {
                var ids = visible.Select(row=>row.Id).ToHashSet();
                foreach (var entry in available.Values)
                    if (!ids.Contains(entry.Row!.Id)) visible.Add(entry.Row);
            }
            var view = new Listing(Guid.NewGuid().ToString("N"),visible.ToArray());
            lists[index] = new(rows,available,enabled,view);
            return view;
        }
    }

    public string FirstTrackStatus => Status switch
    {
        "Starting station" => "Starting…",
        "Reading request" => "Reading request",
        "Writing a track" => "Writing first song",
        "Starting ACE Music" => "Starting ACE",
        "Waiting for ACE Music" => "Waiting for ACE",
        var s when s.StartsWith("Rendering ") => s,
        "Retry in 20s" => "Retrying",
        _ => "Preparing audio"
    };

    public string QueueStatus
    {
        get
        {
            var queue = Bus.Production;
            if (queue.Second != null) return "2 ready";
            if (queue.Now == null && Running && !Bus.PhoneListening && Bus.Muted && !Bus.State.Paused && !Bus.StationPaused)
                return "Play to unmute";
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

    async Task<Song> Render(Tune draft, Action<Tune> planned, Task? scriptReady, CancellationToken token, CancellationToken stationStop)
    {
        var clock = Stopwatch.StartNew();
        Status = "Writing a track";
        try { draft = await Host.Design(draft, recent.ToArray(), token); }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            DesignFallback = true;
            draft = draft with { Vocals = false, VocalLanguage = null, VocalStyle = null, Lyrics = null };
            Paths.Log("Local prompt fallback " + e.Message);
        }
        token.ThrowIfCancellationRequested();
        Upcoming = draft;
        if (scriptReady != null)
        {
            Status = "Writing intro";
            planned(draft with { Lyrics = null });
            await scriptReady.WaitAsync(token);
        }
        byte[]? master = null;
        var song = await Ace.Create(draft, s => Status = s, planned, token, (_, bytes) => master = bytes);
        // The generation job ends when the song is queued. Encoding can finish
        // afterwards, but stopping the station also stops its encoder.
        if (master != null && !token.IsCancellationRequested && Options.KeepMusic)
        {
            SaveMusic(song,master);
            if (Options.KeepMusic) _ = song.Download.Encode(master, stationStop);
        }
        Paths.Log($"Complete including design {clock.Elapsed.TotalSeconds:F1}s");
        return song;
    }
    async Task<Announcement?> MakeVoice(Tune now, Tune then, string host, bool banter, CancellationToken ct,
        TaskCompletionSource? scriptReady = null)
    {
        var timer = Stopwatch.StartNew();
        bool fallback = false;
        try
        {
            VoiceState = "Writing";
            string line;
            var room = Inbox.Chat.Recent();
            try { line = await Host.Write(now, then, host, banter, ct, room.Json); }
            catch (Exception e) when (!ct.IsCancellationRequested && then.Listener == null)
            {
                Paths.Log("Local script fallback " + e.Message);
                fallback = true;
                line = Host.ShortIntro(now, then, host, banter);
            }
            finally { scriptReady?.TrySetResult(); }
            ct.ThrowIfCancellationRequested();
            VoiceState = "Recording";
            var data = await Host.Speak(line, host, banter, then, ct);
            ct.ThrowIfCancellationRequested();
            SaveVoice(then,data,host);
            VoiceState = fallback ? "Short intro" : "Ready";
            Paths.Log($"{host} {data.Length / 48000d:F1}s in {timer.Elapsed.TotalSeconds:F1}s");
            return new(now.Seed, then.Seed, host, data, banter, line, fallback ? 0 : room.Through);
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
