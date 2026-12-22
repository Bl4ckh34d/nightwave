namespace Nightwave;

// A kick closes the affected guest's existing streams. The notice only
// prevents automatic retries. A fresh Play always succeeds immediately.
internal sealed class GuestPlayback
{
    readonly object gate = new();
    readonly record struct Player(Guid Browser, string Tab);
    readonly Dictionary<Player,Guid> notices = [];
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
            if (automatic && notices.ContainsKey(player)) return null;
            notices.Remove(player);
            var connection = new Connection(this,player,stream);
            active.Add(connection);
            return connection;
        }
    }

    public Guid? Notice(Guid browser, string session)
    {
        lock (gate) return notices.TryGetValue(new(browser,session),out var id) ? id : null;
    }

    public Guid Kick(Guid browser, string session)
    {
        var sender = new Player(browser,session);
        var id = Guid.NewGuid();
        lock (gate)
        {
            // Never treat all cookie-less guests as the same person.
            notices[sender] = id;
            foreach (var connection in active)
            {
                var player = connection.Player;
                if (player != sender && (browser == Guid.Empty || player.Browser != browser)) continue;
                notices[player] = id;
                connection.Stop();
            }
            while (notices.Count > 256) notices.Remove(notices.Keys.First());
        }
        return id;
    }
}
