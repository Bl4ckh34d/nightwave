namespace Nightwave;

internal sealed partial class Radio
{
    Task mixJob=Task.CompletedTask;

    // A single bounded job. No network requests, model calls, disk cache or
    // waits in the output callback. Music production keeps its GPU and clock.
    void PlanTransition(CancellationToken stop)
    {
        if(!mixJob.IsCompleted || !Bus.NeedsPlan()) return;
        mixJob=Task.Run(() =>
        {
            try { Bus.PrepareSetMix(stop); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            catch(Exception ex) { Paths.Log("Set audition failed "+ex.GetType().Name); }
        });
    }
}

internal sealed partial class Mixer
{
    readonly record struct PlanKey(Guid A,Guid B,int Origin,int Repeated,int Ready,bool Complete);
    PlanKey? inspected;
    internal Audition? Auditioned {get;private set;}
    internal Move? LastMove {get;private set;}
    SetBlend? onAirBlend;
    LiveDeck? radioAnalysis;
    int radioPlanAfter=-1;

    PlanKey? Key()
    {
        if(LeavingSet || now==null || now.Deck is {Complete:false} || next?.Deck is not { } b ||
            b.Available<56*Hz || skip || Auditioned!=null && Auditioned.Normal.From-frame<3*Hz) return null;
        // A fresh guest booking plays its own complete opener after the radio queue.
        if(now.Deck==null && (IsOpener(next) || now.Track.BeatsPerBar!=4 ||
            now.Track.Bpm is <40 or >300 || now.Frames-frame<4*Hz)) return null;
        // The intro and its first real drop may arrive in different chunks.
        // Limit the number of expensive auditions as the new deck fills.
        int stage=(b.Available/Hz) switch { >=120=>3, >=88=>2, >=72=>1, _=>0 };
        return new(now.Download.Id,b.Song.Download.Id,sectionStart,repeated,stage,b.Complete);
    }
    internal bool NeedsPlan()
    {
        lock(gate) return Key() is { } key && key!=inspected;
    }
    internal void PrepareSetMix(CancellationToken stop)
    {
        Song source;
        LiveDeck? a;
        LiveDeck b;
        int at;
        PlanKey key;
        lock(gate)
        {
            if(Key() is not { } k || inspected==k) return;
            key=k;
            inspected=key;
            source=now!;
            a=source.Deck??radioAnalysis;
            b=next!.Deck!;
            at=frame;
        }
        if(a==null)
        {
            a=LiveDeck.AnalyzeRadio(source);
            lock(gate)
            {
                if(inspected!=key || now!=source || next?.Deck!=b || stop.IsCancellationRequested) return;
                radioAnalysis=a;
            }
        }
        var result=LivePlanner.Audition(a,b,at,key.Origin,key.Repeated,stop,fromRadio:source.Deck==null);
        if(result==null || stop.IsCancellationRequested) return;
        lock(gate)
        {
            // A skip, another song, looping the outgoing passage or ending
            // the set invalidates pending work. Never install it mid-change.
            if(inspected!=key || !setMode || now!=source || next?.Deck!=b ||
                repeated!=key.Repeated || skip || result.Normal.From<=frame ||
                Auditioned!=null && Auditioned.Normal.From-frame<2*Hz) return;
            Auditioned=result;
        }
    }

    SetBlend? Pick(bool early)
    {
        if(!setMode || Auditioned is not { } pair) return null;
        if(early && pair.Early is { } fast && fast.From>=frame) return fast;
        return pair.Normal.From>=frame ? pair.Normal : null;
    }

    void ForgetPlan()
    {
        Auditioned=null;
        inspected=null;
        radioAnalysis=null;
        radioPlanAfter=-1;
    }
}
