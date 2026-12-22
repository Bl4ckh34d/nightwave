using System.Text.RegularExpressions;

namespace Nightwave;

// A request is text until the next production slot opens. A queue of requests
// never creates more work in advance and never wakes a paused station.
internal sealed class ListenerInbox
{
    public const int Capacity = 8;
    readonly object gate = new();
    readonly string file = Path.Combine(Paths.Data, "inbox.json");
    readonly List<string> pending = [];
    readonly HashSet<string> needsHost = [];

    public ListenerInbox()
    {
        try
        {
            if (File.Exists(file))
                pending.AddRange((JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? [])
                    .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 240).Take(Capacity));
        }
        catch (Exception e) { Paths.Log("Cannot read the studio inbox: " + e.GetType().Name); }
    }
    public int Count { get { lock (gate) return pending.Count; } }
    public string? Peek(bool canSpeak = true)
    {
        lock (gate) return pending.FirstOrDefault(s => canSpeak || !needsHost.Contains(s));
    }
    public void HoldForHost(string text) { lock (gate) needsHost.Add(text); }
    public bool TryAdd(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 240) return false;
        string message = Regex.Replace(value.Trim(), @"\s+", " ");
        if (message.Any(char.IsControl)) return false;
        lock (gate)
        {
            if (pending.Count >= Capacity) return false;
            pending.Add(message);
            if (Save()) return true;
            pending.RemoveAt(pending.Count - 1);
            return false;
        }
    }
    public void Delivered(string text)
    {
        lock (gate)
        {
            if (!pending.Remove(text)) return;
            needsHost.Remove(text);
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

internal record ListenerIdea(string Genre, string Theme, string Reply, string Name)
{
    public bool Music => Genre != "" || Theme != "";
    public static Tune Prepare(ListenerIdea? idea, Settings settings, string? previous, HashSet<string> used)
    {
        bool forced = !string.IsNullOrEmpty(idea?.Genre);
        var pool = forced ? settings with { Genres = [idea!.Genre] } : settings;
        var t = Tune.Pick(pool, previous, forced ? [] : used).Arrange(settings.Seconds, Random.Shared);
        if (!string.IsNullOrEmpty(idea?.Theme))
            t = t with { Prompt = $"Instrumental {t.Genre}, {t.Bpm} BPM. Central theme: {idea.Theme}. " +
                Nightwave.Genre.All.First(g => g.Name == t.Genre).Sound + ". Develop this idea, resolve with a clean outro. No vocals." };
        return t with { Listener = idea };
    }
}
