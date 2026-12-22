namespace Nightwave;

// A kick closes the guest's streams and chat until a fresh Play.
// Track chat-only tabs too, without a persistent block list.
internal sealed class GuestPlayback
{
    readonly object gate = new();
    readonly record struct Player(Guid Browser, string Tab);
    readonly Dictionary<Player,(Guid? Kick,long Seen)> tabs = [];
    void Track(Player player, Guid? kick)
    {
        if (player.Tab.Length == 0) return;
        if (tabs.Count >= 256 && !tabs.ContainsKey(player))
            tabs.Remove(tabs.MinBy(t => t.Value.Seen).Key);
        tabs[player] = (kick,Environment.TickCount64);
    }
    readonly HashSet<Connection> active = [];

    sealed class Connection(GuestPlayback station, Player player, CancellationTokenSource stream) : IDisposable
    {
        public Player Player => player;
        public void Stop() => _ = stream.CancelAsync();
        public void Dispose() { lock (station.gate) station.active.Remove(this); }
    }

    public IDisposable? Join(Guid browser, string session, bool automatic, CancellationTokenSource stream)
    {
        var player = new Player(browser,session);
        lock (gate)
        {
            if (automatic && tabs.GetValueOrDefault(player).Kick != null) return null;
            Track(player,null);
            var connection = new Connection(this,player,stream);
            active.Add(connection);
            return connection;
        }
    }

    public Guid? Notice(Guid browser, string session)
    {
        lock (gate)
        {
            var player = new Player(browser,session);
            var notice = tabs.GetValueOrDefault(player).Kick;
            Track(player,notice);
            return notice;
        }
    }

    public Guid Kick(Guid browser, string session)
    {
        var sender = new Player(browser,session);
        var id = Guid.NewGuid();
        lock (gate)
        {
            // Never treat all cookie-less guests as the same person.
            if (browser != Guid.Empty)
                foreach (var tab in tabs.Keys.Where(t => t.Browser == browser).ToArray())
                    Track(tab,id);
            Track(sender,id);
            foreach (var connection in active)
            {
                var player = connection.Player;
                if (player != sender && (browser == Guid.Empty || player.Browser != browser)) continue;
                Track(player,id);
                connection.Stop();
            }
        }
        return id;
    }
}
