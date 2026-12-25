namespace Nightwave;

// Costly work is budgeted before ad classification, song reads or starting an encoder.
// Use separate browser budgets plus a station ceiling even when the client resets cookies.
internal sealed class GuestLimits(Func<long>? clock=null)
{
    internal enum Kind { Message, Direct, Reaction, Name, Audio, Download, Poll, Other }
    sealed class Window
    {
        internal readonly Queue<long> Times=[];
        internal bool Full(long now,int ms,int count)
        {
            while (Times.TryPeek(out long t) && now-t>=ms) Times.Dequeue();
            return Times.Count>=count;
        }
    }
    readonly Dictionary<(Guid,Kind),Window> visitors=new();
    readonly Dictionary<Kind,Window> total=new();

    internal bool Allow(Guid id,Kind action)
    {
        var (limit,all,ms)=action switch
        {
            Kind.Direct => (1,8,5000),
            Kind.Message => (8,32,5000),
            Kind.Reaction => (24,96,5000),
            Kind.Name => (12,60,10000),
            Kind.Audio => (6,24,30000),
            Kind.Download => (12,60,60000),
            Kind.Poll => (35,180,5000),
            _ => (20,120,5000)
        };
        lock (visitors)
        {
            long now=clock?.Invoke() ?? Environment.TickCount64;
            if (!total.TryGetValue(action,out var station)) total[action]=station=new();
            if (station.Full(now,ms,all)) return false;
            var key=(id,action);
            if (!visitors.TryGetValue(key,out var guest))
            {
                if (visitors.Count>=2048)
                {
                    foreach (var stale in visitors.Where(p=>!p.Value.Times.TryPeek(out long t) ||
                        now-t>=60000 && now-p.Value.Times.Last()>=60000).Select(p=>p.Key).ToArray()) visitors.Remove(stale);
                    if (visitors.Count>=2048) return false;
                }
                visitors[key]=guest=new();
            }
            if (guest.Full(now,ms,limit)) return false;
            guest.Times.Enqueue(now);
            station.Times.Enqueue(now);
            return true;
        }
    }
}
