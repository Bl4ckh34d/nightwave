namespace Nightwave;

// One local balance per anonymous guest browser. Only the encoder's successful
// writes advance time. A second player in the same browser cannot multiply it.
internal sealed class GuestCredits
{
    internal const int SkipPrice = 30, ShortlistPrice = 10, SetPrice = 100, Limit = 200;
    const int Minute = 60000, BonusInterval = 3 * Minute, MaxGap = 3000, Capacity = 512;
    readonly Func<long> clock;
    readonly object gate = new();
    readonly string path = Path.Combine(Paths.Data, "credits.json");
    readonly HashSet<Connection> streams = [];
    readonly Dictionary<Guid, Account> accounts = [];
    long nextSkip, nextSet;
    bool dirty;

    sealed class Account
    {
        public int Balance { get; set; }
        public long Listening { get; set; }
        public long NextChat { get; set; }
        public long NextEmoji { get; set; }
        public Queue<long> Reacted { get; set; } = [];
        public long LastVisit { get; set; }
        internal long Through;
    }
    sealed record Saved(long CooldownUntil, Dictionary<Guid, Account> Accounts, long SetUntil = 0);
    internal record View(int Balance, int ProgressMs, bool Active, int Cooldown,
        int SkipCost = SkipPrice, int ShortlistCost = ShortlistPrice, int Max = Limit, int SetCost = SetPrice, int SetCooldown = 0);

    static long Utc => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal GuestCredits(Func<long>? time = null)
    {
        clock = time ?? (() => Environment.TickCount64);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 2 * 1024 * 1024 ||
                JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(path)) is not { Accounts: not null } saved) return;
            nextSet = clock() + Math.Clamp(saved.SetUntil - Utc,0,15*Minute);
            nextSkip = clock() + Math.Clamp(saved.CooldownUntil - Utc,0,Minute);
            foreach (var (id, entry) in saved.Accounts.Take(Capacity))
                if (id != Guid.Empty && entry is { Balance: >= 0 and <= Limit, Listening: >= 0, Reacted.Count: <= StudioChat.Capacity })
                    accounts[id] = entry;
        }
        catch (Exception e) { Paths.Log("Cannot read guest credits: " + e.GetType().Name); }
    }

    void Save()
    {
        lock (gate)
        {
            if (!dirty) return;
            try
            {
                var data = new Saved(Utc + Math.Max(0,nextSkip-clock()),accounts,Utc+Math.Max(0,nextSet-clock()));
                File.WriteAllBytes(path + ".new", JsonSerializer.SerializeToUtf8Bytes(data));
                File.Move(path + ".new", path, true);
                dirty = false;
            }
            catch (Exception e) { Paths.Log("Cannot save guest credits: " + e.GetType().Name); }
        }
    }

    internal sealed class Connection(GuestCredits ledger, Guid browser, string session) : IDisposable
    {
        internal Guid Browser => browser;
        internal readonly Guid Ticket=Guid.NewGuid();
        internal string Session => session;
        internal long? Last;
        internal void Sent(bool playing) => ledger.OnAudio(this,playing);
        public void Dispose()
        {
            lock (ledger.gate)
                if (ledger.streams.Remove(this)) ledger.Save();
        }
    }

    internal Connection Open(Guid browser, string session)
    {
        var stream = new Connection(this,browser,session);
        lock (gate)
            if (browser != Guid.Empty && session.Length != 0) streams.Add(stream);
        return stream;
    }

    void OnAudio(Connection stream, bool playing)
    {
        lock (gate)
        {
            if (!streams.Contains(stream)) return;
            long now = clock();
            var previous = stream.Last;
            stream.Last = playing ? now : null;
            if (!playing) return;
            if (!accounts.TryGetValue(stream.Browser,out var account))
            {
                if (accounts.Count >= Capacity)
                {
                    var oldest = accounts.Where(a => !streams.Any(s => s.Browser == a.Key)).MinBy(a => a.Value.LastVisit);
                    accounts.Remove(oldest.Key);
                }
                accounts[stream.Browser] = account = new();
            }
            long start = Math.Max(previous ?? now,account.Through);
            account.Through = now;
            if (!previous.HasValue || now <= start || now-previous > MaxGap) return;
            long before = account.Listening;
            account.Listening += now-start;
            account.LastVisit = Utc;
            dirty = true;
            if (before / Minute == account.Listening / Minute) return;
            Award(account);
            _ = Task.Run(Save);
        }
    }

    static void Award(Account a) => a.Balance = Math.Min(Limit,a.Balance+1);

    Account? Active(Guid browser, string session, long now)
    {
        foreach (var s in streams)
            if (s.Browser == browser && s.Session == session && s.Last is long last && now-last <= MaxGap)
                return accounts.GetValueOrDefault(browser);
        return null;
    }

    // A reward targets one active audio connection. Its random ticket
    // expires at disconnect, and never doubles as a browser identifier.
    internal (Guid? Ticket,int? Balance) RewardRow(string lease)
    {
        lock(gate)
        {
            Connection? found=null;
            foreach(var s in streams)
            {
                if(ListenerNames.WebSession(s.Session,true)!=lease) continue;
                // Overlapping HTTP streams from one browser share a
                // wallet. Ambiguous claims from different browsers fail closed.
                if(found!=null && found.Browser!=s.Browser) return default;
                found??=s;
            }
            if(found==null || Active(found.Browser,found.Session,clock()) is not { } account) return default;
            return (found.Ticket,account.Balance);
        }
    }

    internal int? Reward(Guid ticket,string[] leases)
    {
        lock(gate)
        {
            var s=streams.FirstOrDefault(c=>c.Ticket==ticket);
            if(s==null) return null;
            string lease=ListenerNames.WebSession(s.Session,true);
            if(!leases.Contains(lease) || RewardRow(lease).Ticket!=ticket ||
                !accounts.TryGetValue(s.Browser,out var a) || a.Balance==Limit) return null;
            a.Balance=Math.Min(Limit,a.Balance+10);
            a.LastVisit=Utc;
            dirty=true;
            Save();
            return a.Balance;
        }
    }

    internal View Status(Guid browser, string session)
    {
        lock (gate)
        {
            long now = clock();
            var a = accounts.GetValueOrDefault(browser);
            return new(a?.Balance ?? 0, (int)((a?.Listening ?? 0) % Minute), Active(browser,session,now) != null,
                (int)((Math.Max(0,nextSkip-now)+999)/1000), SetCooldown:(int)((Math.Max(0,nextSet-now)+999)/1000));
        }
    }

    // Disconnect every meter for the same wallet before resetting it. A late
    // encoder write or an in-flight reaction cannot refill the old balance.
    internal void ResetForKick(Guid browser)
    {
        if (browser == Guid.Empty) return;
        lock (gate)
        {
            streams.RemoveWhere(s => s.Browser == browser);
            if (!accounts.TryGetValue(browser,out var account)) return;
            account.Balance = 0;
            // Retain bonus eligibility and reaction history across the kick.
            account.NextChat = Math.Max(0,account.NextChat-account.Listening);
            account.NextEmoji = Math.Max(0,account.NextEmoji-account.Listening);
            account.Through = account.Listening = 0;
            dirty = true;
            Save();
        }
    }

    internal void Comment(Guid browser, string session)
    {
        lock (gate)
        {
            if (Active(browser,session,clock()) is not { } a || a.Listening < a.NextChat || a.Balance == Limit) return;
            a.NextChat = a.Listening + BonusInterval;
            Award(a);
            dirty = true;
            Save();
        }
    }

    internal void Reaction(Guid browser, string session, long post)
    {
        lock (gate)
        {
            if (Active(browser,session,clock()) is not { } a || a.Listening < a.NextEmoji ||
                a.Balance == Limit || a.Reacted.Contains(post)) return;
            a.NextEmoji = a.Listening + BonusInterval;
            a.Reacted.Enqueue(post);
            if (a.Reacted.Count > StudioChat.Capacity) a.Reacted.Dequeue();
            Award(a);
            dirty = true;
            Save();
        }
    }

    // Recheck eligibility and commit the actual handoff or reordering within
    // one critical section. No queued charge can outlive the displayed track.
    internal bool Skip(Guid browser, string session, Func<bool> advance) =>
        Spend(browser,session,SkipPrice,true,advance);
    internal bool Shortlist(Guid browser, string session, Func<bool> promote) =>
        Spend(browser,session,ShortlistPrice,false,promote);

    internal bool SetMode(Guid browser,string session,Func<bool> change,bool successor=false) =>
        Spend(browser,session,SetPrice,false,change,successor);

    bool Spend(Guid browser, string session, int price, bool skip, Func<bool> perform,bool successor=false)
    {
        lock (gate)
        {
            long now = clock();
            if (skip && now < nextSkip || price==SetPrice && !successor && now < nextSet || Active(browser,session,now) is not { } a ||
                a.Balance < price || !perform()) return false;
            a.Balance -= price;
            if (price==SetPrice) nextSet=now+15*Minute;
            if (skip) nextSkip = now + Minute;
            dirty = true;
            Save();
            return true;
        }
    }
}
