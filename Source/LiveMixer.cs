namespace Nightwave;

internal sealed partial class Mixer
{
    bool setMode;
    int repeated, sectionStart;
    Guid finishedDeck;
    internal bool RestoringRadio { get { lock(gate) return parked!=null; } }
    internal int BlendBeats {get; private set;}
    float entryGain=1;
    int settleFrames;
    int SwitchPoint(LiveDeck deck,bool early)
    {
        if (LeavingSet && !skip)
            return deck.Complete && (next?.Deck==null || IsOpener(next)) ? Math.Max(frame,deck.MusicalEnd) : int.MaxValue;
        if(Pick(early) is { } planned) return planned.From;
        if(setMode && next?.Deck is {Complete:false} filling && filling.Available<88*Hz &&
            !filling.MixIn.Strong && deck.Available-frame>12*Hz)
            return int.MaxValue;
        return next?.Deck!=null && setMode
            ? deck.Handoff(frame,early,repeated,sectionStart,next.Deck.MixIn.Drop)
            : deck.Exit(frame,early,repeated,sectionStart);
    }

    // The regular queue can be prepared while the final section plays.
    // Retain references to the live decks until that exit actually airs.
    sealed record SetExit(Song Section,Song? Next,Song? Second,Audition? Mix,int Repeated,
        GuestSet? Guest,Guid StoppedBy);
    GuestSet? guestSet;
    bool LeavingSet=>!setMode || guestSet is {Direct:false} && now?.Deck!=null && now.Track.GuestSetId!=guestSet.Id;
    internal bool SetQueued { get { lock(gate) return guestSet!=null && now?.Track.GuestSetId!=guestSet.Id; } }
    internal bool CanBook(Guid visitor)
    {
        lock(gate) return visitor!=Guid.Empty && setMode && now?.Deck!=null && !SetQueued &&
            guestSet?.Starter!=visitor && finishedDeck!=now.Download.Id;
    }
    bool IsOpener(Song? song)=>song?.Deck!=null && song.Track.OpensSet && song.Track.GuestSetId==guestSet?.Id;
    internal bool CanFollowGuest(Guid browser)
    {
        lock(gate) return browser!=Guid.Empty && endingSet is { } stop && stop.Section==now &&
            stop.StoppedBy!=Guid.Empty && stop.StoppedBy!=browser;
    }
    SetExit? endingSet;
    internal bool CanContinueSet { get { lock(gate) return endingSet!=null && endingSet.Section==now; } }

    Song? parked, parkedSecond;
    Announcement? parkedVoice;
    void SwitchProgram(bool enabled,Guid visitor=default,GuestSet? order=null)
    {
        if(setMode==enabled)
        {
            if(enabled && order is {Direct:true})
            {
                // Only the next production job changes. The on-air pair,
                // any prepared mix and the existing queue stay intact.
                guestSet=order;
                WakeProducer();
            }
            return;
        }
        var undo=enabled && endingSet?.Section==now ? endingSet : null;
        endingSet=!enabled && now?.Deck!=null && now.Download.Id!=finishedDeck && !LeavingSet
            ? new(now,next,second,Auditioned,repeated,guestSet,visitor) : null;
        standby=null;
        returnParent=Guid.Empty;
        guestSet=order??undo?.Guest;
        setMode=enabled;
        ForgetPlan();
        skip=false;
        timeline++;
        if(enabled)
        {
            if(now?.Deck!=null && now.Download.Id==finishedDeck)
            {
                // The recording ended while waiting for an ordinary song.
                // A later start must not loop the closed recording.
                now=null;
                holdPosition=-1;
                frame=sectionStart=repeated=0;
                waiting=false;
                songPost=null;
            }
            if(order!=null)
            {
                // Guest starts are reservations for a fresh set. Preserve
                // the old queue as radio, without splicing the two tapes.
                if(undo!=null) QueueOldSections(undo);
                WakeProducer();
                return;
            }
            // A standalone version of a live request is the same song.
            // Never park that copy alongside the original live deck.
            bool wishes=undo?.Next?.Track.Listener?.Music==true || undo?.Second?.Track.Listener?.Music==true;
            if(!wishes && next?.Deck==null)
            {
                parked=next; parkedSecond=second; parkedVoice=secondVoice;
                next=second=null;
                secondVoice=null;
                Release(ref pending);
            }
            if(undo!=null)
            {
                if(wishes) { Release(ref pending); Release(ref secondVoice); }
                next=undo.Next;
                second=undo.Second;
                if(undo.Repeated==repeated && undo.Mix is { } mix && mix.Normal.From>frame)
                    Auditioned=mix;
            }
        }
        else
        {
            // Keep committed requests in order, including the reserved second
            // slot. They must play as regular songs after the final section.
            if(second?.Deck!=null && second.Track.Listener?.Music!=true) second=null;
            if(next?.Deck!=null && next.Track.Listener?.Music!=true)
            {
                next=second; second=null;
                Release(ref pending);
            }
            ReturnWishes();
            RestoreRadio();
        }
        WakeProducer();
    }

    void QueueOldSections(SetExit exit)
    {
        Song? Ready(Song? song)
        {
            if(song?.Deck is not { } deck) return song;
            if(deck.Standalone is { } copy) {copy.ChatPost=song.ChatPost;return copy;}
            // ACE has already published a playable prefix. Wait for its
            // final frame count before treating it as an ordinary song.
            return song;
        }
        var first=Ready(exit.Next);
        var last=Ready(exit.Second);
        if(first==null && last==null) return;
        if(exit.Next?.Track.Listener?.Music!=true && exit.Second?.Track.Listener?.Music!=true)
        {
            // Ordinary radio could have resumed preparing during the wait.
            parked=next; parkedSecond=second; parkedVoice=secondVoice;
        }
        next=first??last;
        second=first==null?null:last;
        secondVoice=null;
        Release(ref pending);
    }

    void ReturnWishes()
    {
        Song? Regular(Song? item)
        {
            if(item?.Deck?.Standalone is not { } regular || item.Track.GuestSetId==guestSet?.Id) return item;
            regular.ChatPost=item.ChatPost;
            return regular;
        }
        next=Regular(next);
        second=Regular(second);
    }

    void RestoreRadio()
    {
        if(setMode && (guestSet?.Opening==null || guestSet.Direct) || parked==null || next!=null) return;
        next=parked; second=parkedSecond; secondVoice=parkedVoice;
        parked=parkedSecond=null; parkedVoice=null;
        if(now==null)
        {
            now=next; next=second; second=null; pending=secondVoice; secondVoice=null;
            frame=0; intro=1200; now.Scene=NextScene(); BroadcastPost(null);
        }
    }


    internal int LeadSeconds
    {
        get { lock(gate) return now?.Deck is { } deck ? Math.Max(0,deck.Available-frame)/Hz : 0; }
    }
    internal int ProgramLead
    {
        get
        {
            lock(gate)
                return now?.Deck is { } deck ? Math.Max(0,Math.Min(deck.Available,sectionStart+110*Hz)-frame)/Hz : 0;
        }
    }
    int RepeatAt(int fallback)
    {
        // A seek or a newer decoder window may have passed a former join.
        // Do not retroactively cut to it partway through a bar.
        return now!.Repeat is { } r && frame<=r.From ? r.From : fallback;
    }
    bool WaitingForRadioCopy=>next?.Deck!=null && (!setMode ||
        guestSet is {Direct:false} && next.Track.GuestSetId!=guestSet.Id);
    int ChangeAt(int wanted,int loopSpan)
    {
        if((LeavingSet || guestSet is {Direct:false} && now?.Deck==null) &&
            (next?.Deck!=null || second?.Deck!=null)) ReturnWishes();
        if(now!.Deck is { } deck)
        {
            if(LeavingSet && !skip)
            {
                if(deck.Complete) return deck.MusicalEnd;
                return RepeatAt(deck.LoopAt(deck.Available));
            }
            if(next!=null && comment==null)
            {
                int cut=SwitchPoint(deck,skip || next.Track.Listener?.Music==true);
                if(cut!=int.MaxValue) return cut;
            }
            return RepeatAt(deck.LoopAt(deck.Complete ? deck.MusicalEnd : deck.Available));
        }
        if(WaitingForRadioCopy) return RepeatAt(now.Frames-loopSpan);
        if(IsOpener(next) && !waiting) return now.Frames;
        if(next?.Deck!=null && !IsOpener(next))
        {
            if(Pick(next.Track.Listener?.Music==true) is { } ready) return ready.From;
            // Give the off-thread audition time to arrive. A late or unsupported
            // entry gets one short cut instead of free-running two drum kits.
            if(radioPlanAfter<0) radioPlanAfter=frame+2*Hz;
            int earliest=Math.Max(frame,radioPlanAfter);
            int cut=now.Frames-Hz/20;
            if(now.Track.Bpm<=0 || now.Track.Bars<=0) return Math.Min(cut,earliest);
            int bars=(int)Math.Ceiling(earliest*(double)now.Track.Bpm/(8*60*Hz*now.Track.BeatsPerBar))*8;
            return Math.Min(cut,now.Track.FramesForBars(bars));
        }
        if(next==null) return RepeatAt(now.Frames-loopSpan);
        if(waiting && now.Repeat is { } repeat)
        {
            // A late radio song can take the next downbeat. Do not run
            // through a repeated thirty-second phrase plus another outro.
            double bar=(repeat.From-repeat.Entry)*(double)Math.Clamp(now.Track.BeatsPerBar,3,7)/repeat.Beats;
            int first=repeat.Entry+repeat.Audio.Length/2+Hz/32;
            int n=Math.Max(0,(int)Math.Ceiling((frame-first-.5)/bar));
            return Math.Min(now.Frames-wanted,first+(int)Math.Round(n*bar));
        }
        return now.Frames-wanted;
    }
}
