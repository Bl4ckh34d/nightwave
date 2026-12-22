using System.Text.RegularExpressions;

namespace Nightwave;

internal record StudioMessage(string Text, string Name = "")
{
    // Only an explicit @ tag, request command or clear music request is direct.
    // Listeners can talk about the hosts without reserving a production slot.
    internal bool ToStudio
    {
        get
        {
            const RegexOptions match = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            if (Regex.IsMatch(Text, @"^(?:/(?:request|dj)\b|(?:song request|request|musikwunsch|wunsch)\s*:)", match))
                return true;
            // Explaining how to tag the DJ is ordinary conversation.
            if (Regex.IsMatch(Text, @"\b(?:have to|need to|must|just) (?:write|type|use) @(?:mara|miles|dj|studio)\b|\bmusst @(?:mara|miles|dj|studio) (?:schreiben|tippen)\b", match)
                && !Text.StartsWith('@')) return false;
            if (Regex.IsMatch(Text, @"(?:^|\s)@(?:mara|miles|dj|studio)\b", match))
                return true;
            if (Text.StartsWith('@')) return false;
            if (Regex.IsMatch(Text, PlayCommand, match))
                return true;
            return Regex.IsMatch(Text, @"\b(?:please|next|bitte|spielen|auflegen|hören)[.!?]*$", match)
                && Genre.DirectRequest(Text) != null;
        }
    }
    const string PlayCommand = @"^(?:(?:please|bitte)[,\s]+)?(?:(?:can|could|would|will) you (?:please )?|(?:kannst|könntest|würdest) du (?:bitte )?)?(?:play|spin|put on|drop|spiel|spiele|spielst du|leg mal|generiere|generate|ich wünsche mir|make me a (?:song|track)|can (?:we|i) (?:get|hear) (?:some|a song|a track)|how about some)\s+";
    // A song wish can never be spent on a short aside. The host also checks
    // less obvious requests and mixed messages before writing a spoken answer.
    internal bool MusicCommand
    {
        get
        {
            const RegexOptions match = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            var body = Regex.Replace(Text, @"^(?:(?:hey|hi) )?(?:@(?:mara|miles|dj|studio)\b|/dj\b)[,!: ]*", "", match);
            return Regex.IsMatch(body, @"^(?:/request\b|(?:song request|request|musikwunsch|wunsch)\s*:)", match) ||
                Regex.IsMatch(body, PlayCommand, match) || Genre.DirectRequest(body) != null;
        }
    }
    public const int NameLimit = 32;
    public const string NameHint = "Use a name or nickname with letters, numbers, spaces, dots, underscores, apostrophes or hyphens.";
    public static bool ValidName(string? name) => name is null || (name.Length <= NameLimit &&
        (name.Trim(' ').Length == 0 || (name.Any(char.IsLetterOrDigit) &&
        Regex.IsMatch(name, @"\A[\p{L}\p{M}\p{Nd} ._’'-]+\z"))));

    public static StudioMessage? Create(string? text, string? name)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 240 || !ValidName(name)) return null;
        string message = Regex.Replace(text.Trim(), @"\s+", " ");
        string sender = Regex.Replace(name?.Trim() ?? "", " +", " ").Normalize();
        return message.Any(char.IsControl) ? null : new(message, sender);
    }
}

// Chat history is separate from the production inbox, which can contain
// private requests that were never displayed.
internal sealed record ChatQuote(long Id, string Name, string Text);
internal sealed record ChatLine(long Id, DateTimeOffset Time, string Name, string Text,
    bool Direct, string? Song, string? Host, string? Reply, bool Transition, string? ChatTo = null, ChatQuote? Quote = null,
    ReactionCount[]? Reactions = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromHost => Transition || ChatTo != null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Caption => ChatTo == null ? Song : ChatTo.Length == 0 ? "In chat" : "To " + ChatTo;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Clock => Time.LocalDateTime.ToString("HH:mm");
}

internal sealed partial class StudioChat(Func<long>? clock = null)
{
    internal const int Capacity = 50;
    // The mixer can publish a prepared post without waiting for the UI or a
    // network request. IDs are assigned at publication, never at recording time.
    readonly Post?[] posts = new Post?[Capacity];
    readonly object gate = new();
    long revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    long sequence;
    internal long Revision => Interlocked.Read(ref revision);
    void Changed() => Interlocked.Increment(ref revision);

    internal sealed class Post(StudioChat chat, StudioMessage note, bool direct, bool transition = false, string? chatTo = null, bool midSong = false)
    {
        DateTimeOffset time;
        internal StudioMessage Note => note;
        internal Dictionary<string,HashSet<string>>? Votes;
        internal bool Direct => direct;
        internal bool FromHost => transition || chatTo != null;
        internal long ReadyAt { get; private set; }
        internal long Id { get; private set; }
        internal bool InChat => Volatile.Read(ref chat.posts[Id % Capacity]) == this;
        string? host, script;
        ChatQuote? savedQuote;
        internal Post? Source { get; private set; }
        internal StudioMessage? Subject => midSong ? Source?.Note : null;
        internal void WriteReply(string hostName, string answer) =>
            new Post(chat, new(answer, hostName), direct: false, chatTo: note.Name) { Source = this }.Publish();
        internal volatile string? SpokenReply;
        volatile string? song;
        volatile bool heard;

        internal void Restore(ChatLine line)
        {
            Id = line.Id;
            time = line.Time;
            host = line.Host;
            script = line.Reply;
            savedQuote = line.Quote;
            song = line.Song;
            heard = song != null;
            chat.posts[Id % Capacity] = this;
        }

        internal void Publish()
        {
            time = DateTimeOffset.UtcNow;
            if (!FromHost) ReadyAt = Environment.TickCount64 + Random.Shared.Next(3000,12001);
            Id = Interlocked.Increment(ref chat.sequence);
            Volatile.Write(ref chat.posts[Id % Capacity], this);
            chat.Changed();
        }

        // Called at the actual handoff. No chat lock, file access or object
        // allocation on the playback thread, even when someone is posting.
        internal void Broadcast(string title, Announcement? voice, Post? replyingTo = null)
        {
            if (transition)
            {
                // An answer can be dozens of rows behind the live conversation.
                // Give the transcript its own on-air ID and keep the prompt in place.
                if (replyingTo is { InChat: true, FromHost: false })
                {
                    Source = replyingTo;
                    Source.SpokenReply = note.Text;
                }
                song = title;
                Publish();
                return;
            }
            host = voice?.Script == null ? null : voice.Host;
            script = voice?.Script;
            song = title;
            chat.Changed();
        }
        internal Post StartComment(string title, Announcement voice)
        {
            var transcript = new Post(chat, new(voice.Script!, voice.Host), direct: false, transition: true, midSong: true);
            transcript.Broadcast(title, voice, this);
            return transcript;
        }

        internal void Heard()
        {
            if (heard || song == null) return;
            heard = true;
            chat.Changed();
        }
        internal ChatLine? Read(bool phone)
        {
            string? title = phone && !heard ? null : song;
            if (transition && title == null) return null;
            var quote = Source == null ? savedQuote : new ChatQuote(Source.Id,
                Source.Note.Name.Length == 0 ? "Listener" : Source.Note.Name, Source.Note.Text);
            return new(Id, time, note.Name.Length == 0 ? "Listener" : note.Name, note.Text, direct,
                title, title == null ? null : host, title == null ? null : script, transition, chatTo, quote);
        }
    }
    IEnumerable<Post> Timeline()
    {
        long end = Interlocked.Read(ref sequence);
        for (long id = Math.Max(1, end - Capacity + 1); id <= end; id++)
        {
            var post = Volatile.Read(ref posts[id % Capacity]);
            if (post?.Id == id) yield return post;
        }
    }
    // The host only sees live listener posts. Saved history, host transcripts
    // and queued studio jobs have their own lifetimes.
    const int ContextSize = 5, ContextMs = 3 * 60 * 1000, ContextBytes = 768;
    readonly Queue<(Post Post, long Expires)> window = new(ContextSize);
    long Now => clock?.Invoke() ?? Environment.TickCount64;

    void TrimWindow()
    {
        long now = Now;
        while (window.TryPeek(out var oldest) && (oldest.Expires <= now || !oldest.Post.InChat))
            window.Dequeue();
    }
    internal bool InWindow(long id)
    {
        lock (gate)
        {
            TrimWindow();
            return window.Any(item => item.Post.Id == id);
        }
    }

    internal readonly record struct Discussion(long Through, string? Json, Post? Last, long ReadyAt = 0)
    {
        internal bool Ready => Environment.TickCount64 >= ReadyAt;
    }
    long covered, typed, reacted;
    internal void FinishReactions(Discussion room)
    {
        lock (gate) reacted = Math.Max(reacted,room.Through);
    }
    static readonly JsonSerializerOptions compact = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Give the newest message first claim on the byte budget. Escaped emoji
    // can exceed it by themselves. Keep both ends without splitting a grapheme.
    static string PromptItem(Post post, bool numbered, bool newest)
    {
        string name = post.Note.Name, message = post.Note.Text;
        string Render(string text) => numbered ? JsonSerializer.Serialize(new { id = post.Id, name, text }, compact)
            : JsonSerializer.Serialize(new { name, text }, compact);
        var full = Render(message);
        const int limit = ContextBytes-2;
        if (!newest || Encoding.UTF8.GetByteCount(full) <= limit) return full;
        var starts = StringInfo.ParseCombiningCharacters(message);
        int low = 0, high = starts.Length;
        string best = Render("…");
        while (high-low > 1)
        {
            int keep = (low+high)/2, front = keep/2;
            string candidate = Render(message[..starts[front]] + "…" + message[starts[^(keep-front)]..]);
            if (Encoding.UTF8.GetByteCount(candidate) > limit) high = keep;
            else { low = keep; best = candidate; }
        }
        return best;
    }

    internal Discussion Recent(bool forTyping = false, bool forReactions = false)
    {
        bool numbered = forTyping || forReactions;
        Post[] fresh;
        lock (gate)
        {
            TrimWindow();
            long after = forReactions ? reacted : forTyping ? typed : covered;
            fresh = window.Select(item => item.Post).Where(p => p.Id > after && (numbered || !p.Direct)).ToArray();
        }
        if (fresh.Length == 0) return default;
        var selected = new Stack<string>(fresh.Length);
        int room = ContextBytes-2; // JSON brackets
        long ready = 0;
        for (int i=fresh.Length-1; i>=0; i--)
        {
            string item = PromptItem(fresh[i],numbered,selected.Count == 0);
            int cost = Encoding.UTF8.GetByteCount(item) + (selected.Count == 0 ? 0 : 1);
            if (cost > room) break;
            room -= cost;
            selected.Push(item);
            ready = fresh[i].ReadyAt;
        }
        return new(fresh[^1].Id, "[" + string.Join(',', selected) + "]", fresh[^1], ready);
    }
    // Typing and speaking have independent cursors. A text response cannot
    // claim an on-air slot, cover a discussion or spend a request.
    internal void FinishTyping(Discussion room, string host, string? answer)
    {
        lock (gate)
        {
            if (room.Through <= typed || room.Last is not { InChat: true, FromHost: false } last || !InWindow(last.Id)) return;
            typed = room.Through;
            reacted = Math.Max(reacted,typed);
            if (!string.IsNullOrWhiteSpace(answer))
                last.WriteReply(host,answer);
        }
    }
    internal void Covered(long through)
    {
        if (through > 0) lock (gate) covered = Math.Max(covered, through);
    }
    internal void Add(StudioMessage message, bool direct)
    {
        lock (gate)
        {
            var post = new Post(this,message,direct);
            post.Publish();
            TrimWindow();
            if (window.Count == ContextSize) window.Dequeue();
            window.Enqueue((post, Now + ContextMs));
        }
    }
    internal Post? Find(StudioMessage message)
    {
        // Two listeners can send identical requests. Match the actual queue entry.
        lock (gate) return Timeline().FirstOrDefault(p => p.Direct && ReferenceEquals(p.Note, message));
    }
    internal ChatLine[] Read(bool phone, string? viewer = Desktop)
    {
        lock (gate) return Timeline().Select(p =>
        {
            var row = p.Read(phone);
            return row == null || viewer == null || p.Votes == null ? row : row with { Reactions = Counts(p,viewer) };
        }).OfType<ChatLine>().ToArray();
    }
    internal void Restore(ChatArchive history, List<StudioMessage> pending)
    {
        // Startup only. Treat everything from the previous run as already read.
        foreach (var line in history.Posts.TakeLast(Capacity))
        {
            if (line == null || line.Id <= sequence || line.Id > 9_000_000_000_000_000L ||
                string.IsNullOrWhiteSpace(line.Text) || line.Name == null) continue;
            var note = new StudioMessage(line.Text, line.Name);
            int slot = Array.IndexOf(history.Requests, line.Id);
            if (line.Direct && !line.FromHost && line.Song == null && slot >= 0 && slot < pending.Count &&
                pending[slot].Text == line.Text && (pending[slot].Name == "" ? "Listener" : pending[slot].Name) == line.Name)
                note = pending[slot];
            new Post(this, note, line.Direct, line.Transition, line.ChatTo).Restore(line);
            reacted = typed = covered = sequence = line.Id;
        }
        RestoreReactions(history.Votes);
        Changed();
    }
    internal void QueueChanged() => Changed();
    internal void EndSession()
    {
        lock (gate)
        {
            window.Clear();
            reacted = typed = covered = Interlocked.Read(ref sequence);
        }
    }
    internal void Clear()
    {
        lock (gate) { window.Clear(); Array.Clear(posts); Changed(); }
    }
}

internal sealed record QueueRow(string Text, string Name, bool Shortlisted = false, Guid? ShortlistId = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanShortlist => ShortlistId.HasValue;
}

// A request is text until the next production slot opens. A queue of requests
// never creates more work in advance and never wakes a paused station.
internal sealed class ListenerInbox
{
    public const int Capacity = 8;
    public readonly StudioChat Chat = new();
    readonly object gate = new();
    readonly string file = Path.Combine(Paths.Data, "inbox.json");
    readonly List<StudioMessage> pending = [];
    readonly HashSet<StudioMessage> needsHost = [];
    // Private metadata stays out of the message sent to the host and players.
    sealed record Ticket(Guid? Browser, Guid Id, bool Priority = false);
    sealed record SavedNote(string Text, string Name, Ticket? Ticket = null);
    readonly Dictionary<StudioMessage,Ticket> tickets = new(ReferenceEqualityComparer.Instance);
    StudioMessage? generating;

    public ListenerInbox()
    {
        try
        {
            if (!File.Exists(file)) return;
            using var saved = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var item in saved.RootElement.EnumerateArray())
            {
                // Version 1.2 stored each note as a plain string.
                var savedNote = item.ValueKind == JsonValueKind.Object ? item.Deserialize<SavedNote>() : null;
                var entry = item.ValueKind switch
                {
                    JsonValueKind.String => StudioMessage.Create(item.GetString(), null),
                    JsonValueKind.Object when savedNote is { } note =>
                        StudioMessage.Create(note.Text, note.Name),
                    _ => null
                };
                if (entry != null)
                {
                    pending.Add(entry);
                    if (savedNote?.Ticket is { } ticket && ticket.Browser != Guid.Empty && entry.MusicCommand && ticket.Id != Guid.Empty)
                        tickets[entry] = ticket;
                }
                if (pending.Count == Capacity) break;
            }
        }
        catch (Exception e) { Paths.Log("Cannot read the studio inbox: " + e.GetType().Name); }
    }
    internal ChatArchive Snapshot()
    {
        lock (gate) return new(Chat.Read(false,null), pending.Select(note => Chat.Find(note)?.Id ?? 0).ToArray(), Chat.SaveReactions());
    }
    internal void Restore(ChatArchive history) => Chat.Restore(history, pending);
    public int Count { get { lock (gate) return pending.Count; } }
    internal StudioMessage[] Pending() { lock (gate) return pending.ToArray(); }
    internal StudioChat.Post? MidSongQuestion(StudioMessage? assigned, HashSet<StudioMessage> attempted)
    {
        var waiting = Pending();
        attempted.RemoveWhere(n => !waiting.Any(p => ReferenceEquals(n,p)));
        foreach (var note in waiting)
        {
            if (ReferenceEquals(note,assigned) || attempted.Contains(note) || note.MusicCommand) continue;
            if (Chat.Find(note) is { } post && Environment.TickCount64 >= post.ReadyAt) return post;
        }
        return null;
    }
    public StudioMessage? Peek(bool canSpeak = true, StudioMessage? reserved = null)
    {
        lock (gate) return pending.FirstOrDefault(s => !ReferenceEquals(s,reserved) && (canSpeak || !needsHost.Contains(s)));
    }
    internal StudioMessage? BeginProduction(bool canSpeak, StudioMessage? reserved)
    {
        lock (gate) return generating = Peek(canSpeak,reserved);
    }
    internal void EndProduction() { lock (gate) generating = null; }

    internal bool Shortlisted(StudioMessage message)
    {
        lock (gate) return tickets.GetValueOrDefault(message)?.Priority == true;
    }

    // Preserve the work already claimed by the producer and FIFO within
    // the priority group. There is no offer if the request cannot move up.
    int PrioritySlot() => pending.FindIndex(m => !ReferenceEquals(m,generating) && !Shortlisted(m));

    // Only the trusted desktop and private web player use null. A guest
    // with cookies disabled has an empty ID and cannot claim those tickets.
    internal QueueRow[] Queue(Guid? browser)
    {
        lock (gate) return pending.Select(n => new QueueRow(n.Text,n.Name.Length == 0 ? "Listener" : n.Name,
            Shortlisted(n),Offer(n,browser))).ToArray();
    }

    internal Guid? Offer(StudioMessage message, Guid? browser)
    {
        lock (gate)
        {
            if (browser == Guid.Empty || !tickets.TryGetValue(message,out var ticket) ||
                ticket.Priority || ticket.Browser != browser || ReferenceEquals(message,generating)) return null;
            int slot = PrioritySlot();
            return slot >= 0 && slot < pending.FindIndex(n => ReferenceEquals(n,message)) ? ticket.Id : null;
        }
    }

    internal bool Promote(Guid? browser, Guid request)
    {
        lock (gate)
        {
            int index = pending.FindIndex(m => Offer(m,browser) == request);
            if (index < 0) return false;
            int slot = PrioritySlot();
            var message = pending[index];
            var previous = tickets[message];
            tickets[message] = previous with { Priority = true };
            pending.RemoveAt(index);
            pending.Insert(slot,message);
            if (Save()) { Chat.QueueChanged(); return true; }
            pending.RemoveAt(slot);
            pending.Insert(index,message);
            tickets[message] = previous;
            return false;
        }
    }

    public void HoldForHost(StudioMessage note) { lock (gate) needsHost.Add(note); }
    internal bool Post(StudioMessage message, bool direct, Guid? browser = null)
    {
        if (direct) return TryAdd(message.Text, message.Name, browser);
        Chat.Add(message, false);
        return true;
    }
    public bool TryAdd(string? text, string? name = null, Guid? browser = null)
    {
        var message = StudioMessage.Create(text, name);
        if (message == null) return false;
        lock (gate)
        {
            if (pending.Count >= Capacity) return false;
            pending.Add(message);
            if (browser != Guid.Empty && message.MusicCommand) tickets[message] = new(browser,Guid.NewGuid());
            if (Save()) { Chat.Add(message, true); return true; }
            tickets.Remove(message);
            pending.RemoveAt(pending.Count - 1);
            return false;
        }
    }
    public void Delivered(StudioMessage note)
    {
        lock (gate)
        {
            int index = pending.FindIndex(p => ReferenceEquals(p,note));
            if (index < 0) index = pending.IndexOf(note);
            if (index < 0) return;
            tickets.Remove(pending[index]);
            pending.RemoveAt(index);
            needsHost.Remove(note);
            Save();
        }
    }
    bool Save()
    {
        try
        {
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(pending.Select(n => new SavedNote(n.Text,n.Name,tickets.GetValueOrDefault(n)))));
            File.Move(file + ".new", file, true);
            return true;
        }
        catch (Exception e) { Paths.Log("Cannot save the studio inbox: " + e.GetType().Name); return false; }
    }
}

internal record ReplyContext(string Text, string Host, bool Banter, string Mode, string First, string Second);

internal record ListenerIdea(string Genre, string Theme, string Reply, string Name)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ReplyContext? Context { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Emotion { get; init; }
    public bool? Singing { get; init; }
    public string Language { get; init; } = "";
    public string Voice { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public StudioMessage? OnAir => Context == null ? null : new(Context.Text, Name.Length == 0 ? "Listener" : Name);
    public bool Music => Genre != "" || Theme != "";
    public static Tune Prepare(ListenerIdea? idea, Settings settings, string? previous, HashSet<string> used)
    {
        bool forced = !string.IsNullOrEmpty(idea?.Genre);
        var pool = forced ? settings with { Genres = [idea!.Genre] } : settings;
        var t = Tune.Pick(pool, previous, forced ? [] : used).Arrange(settings.Seconds, Random.Shared, settings.RandomRange);
        if (!string.IsNullOrEmpty(idea?.Theme))
            t = t with { Prompt = $"Instrumental {t.Genre}, {t.Bpm} BPM. Central theme: {idea.Theme}. " +
                Nightwave.Genre.All.First(g => g.Name == t.Genre).Sound + ". Develop this idea, resolve with a clean outro. No vocals." };
        // The listener can choose the format of this song in Mixed. The
        // station's instrumental-only switch takes precedence over requests.
        bool sing = settings.Mixed && (idea?.Singing ?? (t.Seed % 2 == 0));
        return t with
        {
            Listener = idea, Vocals = sing,
            VocalLanguage = sing && !string.IsNullOrEmpty(idea?.Language) ? idea.Language : null,
            VocalStyle = sing && !string.IsNullOrEmpty(idea?.Voice) ? idea.Voice : null
        };
    }
}
