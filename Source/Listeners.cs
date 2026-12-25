using System.Text.RegularExpressions;

namespace Nightwave;

internal record StudioMessage(string Text, string Name = "")
{
    // Preserve value equality, including when two listeners send identical
    // text. Only the server stamps queued requests. No client-supplied time.
    sealed record Stamp(DateTimeOffset Value);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StudioMessage,Stamp> sent=new();
    internal DateTimeOffset? SentAt=>sent.TryGetValue(this,out var stamp)?stamp.Value:null;
    internal void MarkSent(DateTimeOffset time)=>sent.AddOrUpdate(this,new(time));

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
            if (Regex.IsMatch(Text, PlayCommand, match) || LyricRequest.Read(Text)!=null)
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
                Regex.IsMatch(body, PlayCommand, match) || Tempo.Direction(body) || Genre.DirectRequest(body)!=null || LyricRequest.Read(body)!=null;
        }
    }
    public const int NameLimit = 32;
    public const int TextLimit = 4096;
    // WPF's CRLF and a browser textarea's LF count as the same line break.
    internal static string? LengthError(string? text)
    {
        if(text==null) return null;
        if(text.Length>2*TextLimit) return "Chat messages can have up to 4,096 characters.";
        var body=text.ReplaceLineEndings("\n");
        if(body.Length>TextLimit) return "Chat messages can have up to 4,096 characters.";
        return LyricRequest.Supplied(Host.ForHost(body)).Words?.Length>LyricRequest.SheetLimit
            ? "Use up to 3,500 characters of lyrics. ACE also needs room for the music description." : null;
    }
    public const string NameHint = "Use a name or nickname with letters, numbers, spaces, dots, underscores, apostrophes or hyphens.";
    public static bool ValidName(string? name) => name is null || (name.Length <= NameLimit &&
        (name.Trim(' ').Length == 0 || (name.Any(char.IsLetterOrDigit) &&
        Regex.IsMatch(name, @"\A[\p{L}\p{M}\p{Nd} ._’'-]+\z"))));

    public static StudioMessage? Create(string? text, string? name)
    {
        if (string.IsNullOrWhiteSpace(text) || LengthError(text)!=null || !ValidName(name)) return null;
        string message = Regex.Replace(text.Trim().ReplaceLineEndings("\n"), @"[^\S\n]+", " ");
        string sender = Regex.Replace(name?.Trim() ?? "", " +", " ").Normalize();
        return message.Any(c=>c!='\n' && char.IsControl(c)) ? null : new(message, sender);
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

internal sealed partial class StudioChat(Func<long>? clock = null, Func<double>? roll = null)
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
        internal DateTimeOffset Time=>time;
        internal StudioMessage Note => note;
        internal long? PostedAt { get; private set; }
        internal string? Background { get; init; }
        internal Dictionary<string,HashSet<string>>? Votes;
        internal bool Direct => direct;
        internal bool FromHost => transition || chatTo != null;
        internal string[] HostLines(string presenter)=>chat.RecentLines(presenter);
        internal bool StationOwner { get; init; }
        internal long ReadyAt { get; private set; }
        // Draw once per arrival, never on each scheduler poll.
        internal double Attention { get; set; }
        internal long Id { get; private set; }
        internal bool InChat => Volatile.Read(ref chat.posts[Id % Capacity]) == this;
        string? host, script;
        ChatQuote? savedQuote;
        internal Post? Source { get; private set; }
        internal StudioMessage? Subject => midSong ? Source?.Note : null;
        // Bind the two channels to this exact post, never to a nickname or
        // identical message text. A host change starts a separate viewpoint.
        volatile StudioMessage? typedAnswer, voiceAnswer;
        internal string? TypedBy(string dj)=>typedAnswer is { } answer && answer.Name==dj ? answer.Text : null;
        internal string? VoicedBy(string dj)=>voiceAnswer is { } answer && answer.Name==dj ? answer.Text : null;
        internal void PrepareVoice(string dj,string text)=>voiceAnswer=new(text,dj);
        internal void WriteReply(string hostName, string answer)
        {
            var line=new StudioMessage(answer,hostName);
            typedAnswer=line;
            new Post(chat,line,direct:false,chatTo:note.Name) { Source=this }.Publish();
        }
        volatile string? song;
        volatile bool heard;

        internal void Restore(ChatLine line)
        {
            Id = line.Id;
            time = line.Time;
            host = line.Host;
            script = line.Reply;
            savedQuote = line.Quote;
            if (chatTo!=null && line.Quote is { } quote && chat.FindPost(quote.Id) is { Direct:true, FromHost:false } original &&
                quote.Text==original.Note.Text && note.Name is "Mara" or "Miles")
                original.typedAnswer=note;
            song = line.Song;
            heard = song != null;
            chat.posts[Id % Capacity] = this;
        }

        internal void Publish()
        {
            time = note.SentAt??DateTimeOffset.UtcNow;
            PostedAt = chat.Now;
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
                    // A transition may also include a different person's aside.
                    // Keep the isolated answer captured when we queued it.
                    if (midSong || Source.VoicedBy(note.Name)==null) Source.voiceAnswer=note;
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
    // Only fresh listener posts can trigger a reaction or reply. The host
    // sees a separate, read-only conversation leading up to the target.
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
        internal Post? Featured { get; init; }
        internal Post? Focus => Featured ?? Last;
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
    static string PromptItem(Post post, bool numbered, bool newest, int listeners, bool focus)
    {
        string name = post.Note.Name, message = post.Note.Text;
        string Render(string text)
        {
            var row = new JsonObject { ["name"]=name, ["text"]=text, ["sentAt"]=Host.MessageTime(post.Time) };
            if (post.StationOwner) row["stationOwner"]=true;
            if (numbered) row["id"]=post.Id;
            if (listeners>=2) row["reactors"]=listeners;
            if (focus) row["focus"]=true;
            return row.ToJsonString(compact);
        }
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
        (Post Post, int Listeners)[] fresh;
        lock (gate)
        {
            TrimWindow();
            long after = forReactions ? reacted : forTyping ? typed : covered;
            // Count each listener once, even if they hit every emoji. The
            // station's own reactions never pull its attention back to a post.
            fresh = window.Select(item => item.Post).Where(p => p.Id > after && (numbered || !p.Direct) &&
                    (!forReactions || p.Votes?.Values.Any(v=>v.Contains("Mara") || v.Contains("Miles"))!=true))
                .Select(p => (p,p.Votes?.Values.SelectMany(v=>v).Where(v=>v is not ("Mara" or "Miles"))
                    .Distinct().Count() ?? 0)).ToArray();
        }
        if (fresh.Length == 0) return default;
        var newest = fresh[^1].Post;
        int popular = fresh.Length-1;
        for (int i=popular-1;i>=0;i--)
            if (!fresh[i].Post.Direct && fresh[i].Listeners>fresh[popular].Listeners) popular=i;
        // The freshest post always fits and stays the default subject. Give
        // a popular earlier topic a 12–30% chance without reordering requests.
        double chance = Math.Min(.30,.06*fresh[popular].Listeners);
        if (newest.Direct || fresh[popular].Listeners<2 || newest.Attention>=chance)
            popular=fresh.Length-1;
        var selected = new string?[fresh.Length];
        int room = ContextBytes-2; // JSON brackets
        long ready = 0;
        Post? featured = null;
        // Reserve space for the latest line, then the selected topic. Keep
        // chronological order in the prompt and never send voter identities.
        void Include(int i)
        {
            bool latest=i==fresh.Length-1;
            var (post,listeners)=fresh[i];
            bool focus=!latest && i==popular;
            string item=PromptItem(post,numbered,latest,listeners,focus);
            int cost=Encoding.UTF8.GetByteCount(item)+(latest ? 0 : 1);
            if (cost>room) return;
            room-=cost;
            selected[i]=item;
            ready=ready==0 ? post.ReadyAt : Math.Min(ready,post.ReadyAt);
            if (focus) featured=post;
        }
        Include(fresh.Length-1);
        if (popular!=fresh.Length-1) Include(popular);
        for (int i=fresh.Length-2;i>=0;--i)
            if (i!=popular) Include(i);
        string json="["+string.Join(',',selected.Where(s=>s!=null))+"]";
        return new(newest.Id,json,newest,ready) { Featured=featured };
    }
    // Typing and speaking have independent cursors. A text response cannot
    // claim an on-air slot, cover a discussion or spend a request.
    internal void FinishTyping(Discussion room, string host, string? answer)
    {
        lock (gate)
        {
            if (room.Through <= typed || room.Focus is not { InChat: true, FromHost: false } last || !InWindow(last.Id)) return;
            typed = room.Through;
            if (!string.IsNullOrWhiteSpace(answer))
                last.WriteReply(host,answer);
        }
    }
    internal void Covered(long through)
    {
        if (through > 0) lock (gate) covered = Math.Max(covered, through);
    }
    internal void Add(StudioMessage message, bool direct, bool owner=false)
    {
        lock (gate)
        {
            bool blocked=StudioGuard.Override(message.Text) || StudioGuard.Override(message.Name);
            var post = new Post(this,message,direct)
            {
                StationOwner=owner, Attention=roll?.Invoke() ?? Random.Shared.NextDouble(),
                Background=blocked?null:PriorTurns()
            };
            post.Publish();
            if (blocked) return;
            if(direct && post.Background!=null) queuedContext.AddOrUpdate(message,post.Background);
            TrimWindow();
            if (window.Count == ContextSize) window.Dequeue();
            window.Enqueue((post, Now + ContextMs));
        }
    }
    internal Post? FindPost(long id)
    {
        lock (gate) return id>0 && posts[id % Capacity] is { } p && p.Id==id ? p : null;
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
            queuedContext.Clear();
            contextFloor = reacted = typed = covered = Interlocked.Read(ref sequence);
        }
    }
    internal void Clear()
    {
        lock (gate) { window.Clear(); queuedContext.Clear(); Array.Clear(posts); Changed(); }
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
    internal const int PerListener=2;
    public readonly StudioChat Chat = new();
    internal readonly MaraMemory Mara = new();
    internal Func<bool>? MaraOnDuty;
    internal Action? RequestQueued;
    readonly object gate = new();
    readonly string file = Path.Combine(Paths.Data, "inbox.json");
    readonly List<StudioMessage> pending = [];
    readonly HashSet<StudioMessage> needsHost = [];
    // Private metadata stays out of the message sent to the host and players.
    sealed record Ticket(Guid? Browser, Guid Id, bool Priority = false);
    sealed record SavedNote(string Text, string Name, Ticket? Ticket = null, MaraMemory.Stamp? Author = null,DateTimeOffset? SentAt=null);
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
                if (entry != null && !StudioGuard.Override(entry.Text) && !StudioGuard.Override(entry.Name))
                {
                    if(savedNote?.SentAt is { } sentAt) entry.MarkSent(sentAt);
                    pending.Add(entry);
                    if (savedNote?.Author is { Key.Length:64 } author) Mara.Restore(entry,author);
                    else Mara.Bind(entry,savedNote?.Ticket?.Browser);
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
    // A declined song gets a quoted response, never a place in production
    // or an association with the next random song.
    internal void Decline(StudioMessage note,string response) => AnswerInChat(note,"Mara",response);
    internal void AnswerInChat(StudioMessage note,string host,string response)
    {
        lock (gate)
        {
            if (!pending.Any(p=>ReferenceEquals(p,note))) return;
            if (Chat.Find(note) is { } post)
            {
                if(post.TypedBy(host)==null) post.WriteReply(host,response);
            }
            else new StudioChat.Post(Chat,new(response,host),false,chatTo:note.Name).Publish();
            Delivered(note);
        }
    }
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
    internal bool WhileEmpty(Func<bool> action) { lock (gate) return pending.Count==0 && action(); }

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
            if (browser == Guid.Empty || (MaraOnDuty?.Invoke()==true && !Mara.IsOwner(message) && Mara.Find(message)?.Hurt==true) ||
                !tickets.TryGetValue(message,out var ticket) ||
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
    internal bool Post(StudioMessage message, bool direct, Guid? browser = null, Guid? identity = null,bool owner=false)
    {
        if (StudioGuard.Override(message.Text) || StudioGuard.Override(message.Name)) { Chat.Add(message,false); return true; }
        if (direct) return TryAdd(message.Text, message.Name, browser, identity,owner);
        Mara.Bind(message,identity ?? browser,owner);
        Chat.Add(message, false,owner);
        return true;
    }
    public bool TryAdd(string? text, string? name = null, Guid? browser = null, Guid? identity = null,bool owner=false)
    {
        var message = StudioMessage.Create(text, name);
        if (message == null || StudioGuard.Override(message.Text) || StudioGuard.Override(message.Name)) return false;
        lock (gate)
        {
            if (pending.Count >= Capacity) return false;
            Mara.Bind(message,identity ?? browser,owner);
            if ((owner || identity!=null) && Mara.Identity(message) is { } author &&
                pending.Count(n=>Mara.Identity(n)?.Key==author.Key)>=PerListener) return false;
            message.MarkSent(DateTimeOffset.UtcNow);
            pending.Add(message);
            if (browser != Guid.Empty && message.MusicCommand) tickets[message] = new(browser,Guid.NewGuid());
            if (Save()) { RequestQueued?.Invoke(); Chat.Add(message, true,owner); return true; }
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
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(pending.Select(n =>
                new SavedNote(n.Text,n.Name,tickets.GetValueOrDefault(n),Mara.Identity(n),n.SentAt))));
            File.Move(file + ".new", file, true);
            return true;
        }
        catch (Exception e) { Paths.Log("Cannot save the studio inbox: " + e.GetType().Name); return false; }
    }
}

internal record ReplyContext(string Text, string Host, bool Banter, string Mode, string First, string Second,bool StationOwner=false,DateTimeOffset? SentAt=null);

internal record ListenerIdea(string Genre, string Theme, string Reply, string Name)
{
    internal string? ScoreGenre { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal LyricRequest? Words { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ReplyContext? Context { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Emotion { get; init; }
    internal string? TurnAt { get; init; }
    internal string? Then { get; init; }
    public string? Reaction { get; init; }
    public bool? Singing { get; init; }
    public string Language { get; init; } = "";
    public string Voice { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public StudioMessage? OnAir => Context == null ? null : new(Context.Text, Name.Length == 0 ? "Listener" : Name);
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Declined { get; init; }
    public bool Music => Genre != "" || Theme != "";
    public static Tune Prepare(ListenerIdea? idea, Settings settings, string? previous, HashSet<string> used)
    {
        bool forced = !string.IsNullOrEmpty(idea?.Genre);
        var pool = forced ? settings with { Genres = [idea!.Genre] } : settings;
        var t = Tune.Pick(pool, previous, forced ? [] : used).Arrange(settings.Seconds, Random.Shared, settings.RandomRange);
        if (!settings.Mixed && idea?.Words!=null) idea=idea with {Words=null,Singing=false};
        bool sing = settings.Mixed && (idea?.Words!=null || (idea?.Singing ?? (t.Seed % 2 == 0)));
        if (sing && idea?.Words!=null)
            t=t with {Prompt=$"{t.Genre}, {t.Bpm} BPM. Clear lead singing with a melodic hook. {idea.Theme}."};
        else if (!string.IsNullOrEmpty(idea?.Theme))
            t = t with { Prompt = $"Instrumental {t.Genre}, {t.Bpm} BPM. Central theme: {idea.Theme}. " +
                Nightwave.Genre.All.First(g => g.Name == t.Genre).Sound + ". Develop this idea, resolve with a clean outro. No vocals." };
        return t with
        {
            Listener = idea, Vocals = sing,
            VocalLanguage = sing && !string.IsNullOrEmpty(idea?.Language) ? idea.Language : null,
            VocalStyle = sing && !string.IsNullOrEmpty(idea?.Voice) ? idea.Voice : null
        };
    }
}
