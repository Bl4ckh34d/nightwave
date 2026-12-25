using System.Text.RegularExpressions;

namespace Nightwave;

// A reservation belongs to a live player session, not to chat history or an account.
// Every post claims again under the same lock. Owner devices can share a
// chosen nickname, but each device still renews and releases its own lease.
internal sealed class ListenerNames(Func<long>? clock = null)
{
    sealed record Lease(string Name, string Key, bool Automatic, long Seen);
    readonly Dictionary<string,Lease> leases = new();
    const int MaxSessions = 256;
    int next;
    long Now => clock?.Invoke() ?? Environment.TickCount64;

    void Expire(long now)
    {
        foreach (var id in leases.Where(pair => pair.Key != StudioChat.Desktop &&
            now - pair.Value.Seen >= 120000).Select(pair => pair.Key).ToArray())
            leases.Remove(id);
    }

    // The server supplies the access path. Client session IDs are parsed
    // GUIDs, so a Funnel tab cannot use the desktop or private namespace.
    internal static string WebSession(string session,bool visitor) =>
        session.Length==0 ? "" : (visitor ? "guest:" : "private:")+session;
    internal static bool OwnerSession(string id)=>id==StudioChat.Desktop || id.StartsWith("private:",StringComparison.Ordinal);

    // Identity and spelling are independent of Gemma's on-air pronunciation.
    internal static string Eligible(string? value)
    {
        string name=value?.Trim()??"";
        if (name.Length==0 || !StudioMessage.ValidName(name) || Regex.IsMatch(name,@"^(?:Listener|Mara|Miles)\d*$",RegexOptions.IgnoreCase) ||
            AdReview.ForSpeech(name)!=name || StudioGuard.Override(name)) return "";
        return name;
    }

    static readonly Dictionary<string,string> readings=new(StringComparer.Ordinal);
    internal static string? Reading(string name)
    {
        if (Eligible(name).Length==0) return "";
        lock (readings) return readings.GetValueOrDefault(name);
    }
    internal static string Remember(string name,string? suggestion)
    {
        string value=suggestion?.Trim()??"";
        if (Eligible(name).Length==0) return "";
        if (value.Length>38 || Eligible(value).Length==0 || Regex.IsMatch(value,@"\b(?:Mara|Miles)\b",RegexOptions.IgnoreCase) ||
            !Regex.IsMatch(value,@"\A[\p{L}\p{M}’'-]+(?: [\p{L}\p{M}’'-]+){0,3}\z") ||
            StudioGuard.Override(value)) return "";
        lock (readings)
        {
            if (readings.TryGetValue(name,out var saved)) return saved;
            if (readings.Count>=256) readings.Remove(readings.Keys.First());
            return readings[name]=value;
        }
    }
    internal static void ClearReadings() { lock (readings) readings.Clear(); }

    internal string? Touch(string id)
    {
        lock (leases)
        {
            long now = Now;
            Expire(now);
            if (!leases.TryGetValue(id,out var lease)) return null;
            leases[id] = lease with { Seen = now };
            return lease.Name;
        }
    }

    // Preserve desktop-first order, but prefer a chosen nickname over an
    // automatic number. Merely viewing the roster must not claim every tab.
    internal string? NamedSession(List<string> active)
    {
        lock (leases)
        {
            Expire(Now);
            return active.FirstOrDefault(id=>leases.TryGetValue(id,out var lease) && !lease.Automatic);
        }
    }

    internal string ListeningName(string id)
    {
        lock (leases) return Touch(id) ?? Claim(id,null) ?? "Listener";
    }

    internal void Release(string id)
    {
        lock (leases) leases.Remove(id);
    }

    internal string? Claim(string id, string? requested)
    {
        if (id.Length == 0 || !StudioMessage.ValidName(requested)) return null;
        var preferred = StudioMessage.Create("name",requested)!.Name;
        lock (leases)
        {
            long now = Now;
            Expire(now);
            if (!leases.TryGetValue(id,out var prior) && leases.Count >= MaxSessions) return null;
            bool automatic = preferred.Length == 0;
            string name = automatic && prior?.Automatic == true ? prior.Name : preferred;
            static string Key(string name) => name.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            bool shared=OwnerSession(id) && !automatic && !Regex.IsMatch(Key(preferred),@"^LISTENER\d+$");
            var busy=leases.Where(p=>p.Key!=id && (!shared || !OwnerSession(p.Key) || p.Value.Automatic))
                .Select(p=>p.Value.Key).ToHashSet(StringComparer.Ordinal);
            busy.UnionWith(["MARA","MILES","LISTENER"]);
            if (automatic)
            {
                while (name.Length == 0 || busy.Contains(Key(name))) name = "Listener" + ++next;
            }
            else for (int n = 2; busy.Contains(Key(name)); n++)
            {
                string suffix = n.ToString(CultureInfo.InvariantCulture);
                int count = Math.Min(preferred.Length,StudioMessage.NameLimit - suffix.Length);
                if (char.IsHighSurrogate(preferred[count-1])) count--;
                name = preferred[..count].TrimEnd() + suffix;
            }
            leases[id] = new(name,Key(name),automatic,now);
            return name;
        }
    }
}
