using System.Text.RegularExpressions;

namespace Nightwave;

internal record StudioMessage(string Text, string Name = "")
{
    // Direct address and clear requests are the exception. A conversation about
    // music between friends must not spend a production slot.
    internal bool ToStudio
    {
        get
        {
            const RegexOptions match = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            if (Regex.IsMatch(Text, @"(?:^|\s)@(?:mara|miles|dj|studio)\b|^(?:/(?:request|dj)\b|(?:song request|request|musikwunsch|wunsch)\s*:)", match))
                return true;
            if (Text.StartsWith('@')) return false;
            if (Regex.IsMatch(Text, @"^(?:(?:hey|hi|hallo|yo|hello)[\s,!]+)?(?:mara|miles|dj)\b(?!['’]s|\s+(?:ist|war|hat|is|was|has)\b)", match))
                return true;
            if (Regex.IsMatch(Text, @"^(?:(?:please|bitte)[,\s]+)?(?:(?:can|could|would|will) you (?:please )?|(?:kannst|könntest|würdest) du (?:bitte )?)?(?:play|spin|put on|drop|spiel|spiele|spielst du|leg mal|generiere|generate|ich wünsche mir|make me a (?:song|track)|can (?:we|i) (?:get|hear) (?:some|a song|a track)|how about some)\s+", match))
                return true;
            return Regex.IsMatch(Text, @"\b(?:please|next|bitte|spielen|auflegen|hören)[.!?]*$", match)
                && Genre.DirectRequest(Text) != null;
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
internal sealed record ChatLine(long Id, DateTimeOffset Time, string Name, string Text,
    bool Direct, string? Song, string? Host, string? Reply, bool Transition, string? ChatTo = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromHost => Transition || ChatTo != null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Caption => ChatTo == null ? Song : ChatTo.Length == 0 ? "In chat" : "To " + ChatTo;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Clock => Time.LocalDateTime.ToString("HH:mm");
}

internal sealed class StudioChat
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

    internal sealed class Post(StudioChat chat, StudioMessage note, bool direct, bool transition = false, string? chatTo = null)
    {
        DateTimeOffset time;
        internal StudioMessage Note => note;
        internal bool Direct => direct;
        internal bool FromHost => transition || chatTo != null;
        internal long Id { get; private set; }
        internal bool InChat => Volatile.Read(ref chat.posts[Id % Capacity]) == this;
        string? host, script;
        volatile string? song;
        volatile bool heard;

        internal void Restore(ChatLine line)
        {
            Id = line.Id;
            time = line.Time;
            host = line.Host;
            script = line.Reply;
            song = line.Song;
            heard = song != null;
            chat.posts[Id % Capacity] = this;
        }

        internal void Publish()
        {
            time = DateTimeOffset.UtcNow;
            Id = Interlocked.Increment(ref chat.sequence);
            Volatile.Write(ref chat.posts[Id % Capacity], this);
            chat.Changed();
        }

        // Called at the actual handoff. No chat lock, file access or object
        // allocation on the playback thread, even when someone is posting.
        internal void Broadcast(string title, Announcement? voice)
        {
            if (transition)
            {
                song = title;
                Publish();
                return;
            }
            host = voice?.Script == null ? null : voice.Host;
            script = voice?.Script;
            song = title;
            chat.Changed();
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
            return new(Id, time, note.Name.Length == 0 ? "Listener" : note.Name, note.Text, direct,
                title, title == null ? null : host, title == null ? null : script, transition, chatTo);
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
    // Only collect fresh conversation at voice-writing time. A cancelled render
    // leaves its discussion available. Later posts wait for the following break.
    internal readonly record struct Discussion(long Through, string? Json, Post? Last);
    long covered, typed;
    static readonly JsonSerializerOptions compact = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal Discussion Recent(bool forTyping = false)
    {
        Post[] fresh;
        lock (gate) fresh = Timeline().Where(p => !p.FromHost && (forTyping || !p.Direct) &&
            p.Id > (forTyping ? typed : covered)).TakeLast(10).ToArray();
        if (fresh.Length == 0) return default;
        // The local host has a 2048-token context. Budget UTF-8 bytes as well
        // as message count for long multilingual posts and emoji.
        var selected = new Stack<string>();
        int room = 950;
        foreach (var post in fresh.Reverse())
        {
            var note = post.Note;
            var text = note.Text;
            string Item() => JsonSerializer.Serialize(new { name = note.Name, text }, compact);
            var item = Item();
            if (selected.Count == 0 && Encoding.UTF8.GetByteCount(item) > room)
            {
                text = text[..Math.Min(100, text.Length)];
                item = Item();
            }
            room -= Encoding.UTF8.GetByteCount(item) + 1;
            if (room < 0) break;
            selected.Push(item);
        }
        return new(fresh[^1].Id, "[" + string.Join(',', selected) + "]", fresh[^1]);
    }
    // Typing and speaking have independent cursors. A text response cannot
    // claim an on-air slot, cover a discussion or spend a request.
    internal void FinishTyping(Discussion room, string host, string? answer)
    {
        lock (gate)
        {
            if (room.Through <= typed || room.Last is not { InChat: true, FromHost: false } last) return;
            typed = room.Through;
            if (!string.IsNullOrWhiteSpace(answer))
                new Post(this, new(answer, host), direct: false, chatTo: last.Note.Name).Publish();
        }
    }
    internal void Covered(long through)
    {
        if (through > 0) lock (gate) covered = Math.Max(covered, through);
    }
    internal void Add(StudioMessage message, bool direct)
    {
        lock (gate) new Post(this, message, direct).Publish();
    }
    internal Post? Find(StudioMessage message)
    {
        // Two listeners can send identical requests. Match the actual queue entry.
        lock (gate) return Timeline().FirstOrDefault(p => p.Direct && ReferenceEquals(p.Note, message));
    }
    internal ChatLine[] Read(bool phone)
    {
        lock (gate) return Timeline().Select(p => p.Read(phone)).OfType<ChatLine>().ToArray();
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
            typed = covered = sequence = line.Id;
        }
        Changed();
    }
    internal void EndSession()
    {
        lock (gate) typed = covered = Interlocked.Read(ref sequence);
    }
    internal void Clear()
    {
        lock (gate) { Array.Clear(posts); Changed(); }
    }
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

    public ListenerInbox()
    {
        try
        {
            if (!File.Exists(file)) return;
            using var saved = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var item in saved.RootElement.EnumerateArray())
            {
                // Version 1.2 stored each note as a plain string.
                var entry = item.ValueKind switch
                {
                    JsonValueKind.String => StudioMessage.Create(item.GetString(), null),
                    JsonValueKind.Object when item.Deserialize<StudioMessage>() is { } note =>
                        StudioMessage.Create(note.Text, note.Name),
                    _ => null
                };
                if (entry != null) pending.Add(entry);
                if (pending.Count == Capacity) break;
            }
        }
        catch (Exception e) { Paths.Log("Cannot read the studio inbox: " + e.GetType().Name); }
    }
    internal ChatArchive Snapshot()
    {
        lock (gate) return new(Chat.Read(false), pending.Select(note => Chat.Find(note)?.Id ?? 0).ToArray());
    }
    internal void Restore(ChatArchive history) => Chat.Restore(history, pending);
    public int Count { get { lock (gate) return pending.Count; } }
    public StudioMessage? Peek(bool canSpeak = true)
    {
        lock (gate) return pending.FirstOrDefault(s => canSpeak || !needsHost.Contains(s));
    }
    public void HoldForHost(StudioMessage note) { lock (gate) needsHost.Add(note); }
    internal bool Post(StudioMessage message, bool direct)
    {
        if (direct) return TryAdd(message.Text, message.Name);
        Chat.Add(message, false);
        return true;
    }
    public bool TryAdd(string? text, string? name = null)
    {
        var message = StudioMessage.Create(text, name);
        if (message == null) return false;
        lock (gate)
        {
            if (pending.Count >= Capacity) return false;
            pending.Add(message);
            if (Save()) { Chat.Add(message, true); return true; }
            pending.RemoveAt(pending.Count - 1);
            return false;
        }
    }
    public void Delivered(StudioMessage note)
    {
        lock (gate)
        {
            if (!pending.Remove(note)) return;
            needsHost.Remove(note);
            Save();
        }
    }
    bool Save()
    {
        try
        {
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(pending));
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
        var t = Tune.Pick(pool, previous, forced ? [] : used).Arrange(settings.Seconds, Random.Shared);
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
