namespace Nightwave;

internal record ReactionTap(long Id, string Emoji, bool Active);
internal sealed record SavedReactions(long Id, string Emoji, string[] Voters);
internal sealed record ReactionCount(string Emoji, int Count, bool Mine, string? Hosts)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Hint => (Mine ? "Remove " : "React with ") + StudioChat.Emojis[Emoji];
}

internal sealed partial class StudioChat
{
    internal const string Desktop = "pc";
    internal static readonly Dictionary<string,string> Emojis = new()
    {
        ["❤️"]="Love", ["😂"]="Laugh", ["🔥"]="Fire", ["🤘"]="Rock on",
        ["👍"]="Thumbs up", ["👎"]="Thumbs down", ["😮"]="Wow", ["😢"]="Sad",
        ["💀"]="Dead", ["🎶"]="Music", ["🤯"]="Mind blown", ["👏"]="Clap",
        ["🖕"]="Middle finger", ["💩"]="Poo"
    };

    // Voters stay on the station. A client sees only totals, its own choices
    // and the names of hosts who joined in. Votes expire with the post.
    internal int React(ReactionTap tap, string voter, bool phone = false) =>
        React(tap,voter,phone,out _);

    internal int React(ReactionTap tap, string voter, bool phone, out bool added)
    {
        added = false;
        if (tap.Id < 1 || tap.Emoji == null || !Emojis.ContainsKey(tap.Emoji)) return 400;
        lock (gate)
        {
            var post = Volatile.Read(ref posts[tap.Id % Capacity]);
            if (post?.Id != tap.Id || (phone && post.Read(true) == null)) return 404;
            if (voter is "Mara" or "Miles" && post.FromHost) return 400;
            if (tap.Active)
            {
                var votes = post.Votes ??= new();
                if (voter is "Mara" or "Miles" && votes.Values.Count(group => group.Contains(voter)) >= 2) return 200;
                if (!votes.TryGetValue(tap.Emoji, out var voters)) votes[tap.Emoji] = voters = new();
                if (voters.Count >= 64 && !voters.Contains(voter)) return 429;
                if (voters.Add(voter)) { added = true; Changed(); }
            }
            else if (post.Votes?.TryGetValue(tap.Emoji, out var existing) == true && existing.Remove(voter))
            {
                if (existing.Count == 0) post.Votes.Remove(tap.Emoji);
                Changed();
            }
            return 200;
        }
    }

    static ReactionCount[]? Counts(Post post, string viewer)
    {
        if (post.Votes is not { Count: > 0 } votes) return null;
        return votes.Select(v =>
        {
            string? hosts = (v.Value.Contains("Mara"),v.Value.Contains("Miles")) switch
            {
                (true,true) => "Mara & Miles", (true,false) => "Mara", (false,true) => "Miles", _ => null
            };
            return new ReactionCount(v.Key, v.Value.Count, v.Value.Contains(viewer), hosts);
        }).ToArray();
    }

    internal SavedReactions[] SaveReactions()
    {
        lock (gate) return Timeline().Where(p => p.Votes != null)
            .SelectMany(p => p.Votes!.Select(v => new SavedReactions(p.Id, v.Key, v.Value.ToArray()))).ToArray();
    }
    void RestoreReactions(SavedReactions[]? saved)
    {
        if (saved == null) return;
        foreach (var entry in saved)
        {
            if (entry?.Voters == null) continue;
            foreach (var voter in entry.Voters.Take(64))
                if (voter is Desktop or "Mara" or "Miles" || Guid.TryParseExact(voter,"N",out _))
                    React(new(entry.Id,entry.Emoji,true),voter);
        }
    }
}
