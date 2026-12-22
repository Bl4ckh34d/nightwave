using System.Text.RegularExpressions;

namespace Nightwave;

internal record StudioMessage(string Text, string Name = "")
{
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

// A request is text until the next production slot opens. A queue of requests
// never creates more work in advance and never wakes a paused station.
internal sealed class ListenerInbox
{
    public const int Capacity = 8;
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
    public int Count { get { lock (gate) return pending.Count; } }
    public StudioMessage? Peek(bool canSpeak = true)
    {
        lock (gate) return pending.FirstOrDefault(s => canSpeak || !needsHost.Contains(s));
    }
    public void HoldForHost(StudioMessage note) { lock (gate) needsHost.Add(note); }
    public bool TryAdd(string? text, string? name = null)
    {
        var message = StudioMessage.Create(text, name);
        if (message == null) return false;
        lock (gate)
        {
            if (pending.Count >= Capacity) return false;
            pending.Add(message);
            if (Save()) return true;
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
