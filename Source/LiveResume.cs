namespace Nightwave;

// Private, bounded extensions of the ordinary four-deck handover. Retain the
// exact on-air overlap, return-to-radio queue and the pending guest booking.
internal sealed partial class Mixer
{
    internal int EndingTempo {get;set;}
    const int SetMagic=0x3252574e;
    sealed record Section(int Available,string? Key,Guid Guest,bool Opening,string? Anchor,int VoiceAt);
    sealed record Ride(int Bar,float[] Values);
    sealed record Overlap(int From,int Entry,Move Kind,int Beats,float Gain,int Recovery,string Summary,Ride? Level);
    sealed record Performance(bool Enabled,GuestSet? Guest,int Origin,int Repeats,int Hold,Guid Finished,
        float Entry,int Settle,Move? Move,int Beats,Ride? Level,bool Repeat,bool Inside,
        bool Ending,GuestSet? Former,Guid StoppedBy,int PriorRepeats,bool HasTape,int EndingTempo);
    static Ride? Automation(MixLevel? level)=>level==null ? null : new(level.Bar,level.Values);
    static MixLevel? Automation(Ride? ride)
    {
        if(ride==null) return null;
        if(ride.Bar is <8 or >Hz*12 || ride.Values.Length is 0 or >1024 ||
            ride.Values.Any(f=>!float.IsFinite(f) || f is <0 or >8)) throw new InvalidDataException("Set levels");
        return new(ride.Bar,ride.Values);
    }

    static void PutBlend(BinaryWriter output,SetBlend? mix)
    {
        output.Write(mix!=null);
        if(mix==null) return;
        WriteMeta(output,new Overlap(mix.From,mix.Entry,mix.Kind,mix.Beats,mix.Gain,mix.Recovery,mix.Summary,Automation(mix.Level)));
        WriteAudio(output,mix.Audio);
    }

    static SetBlend? GetBlend(BinaryReader input)
    {
        if(!input.ReadBoolean()) return null;
        var b=ReadMeta<Overlap>(input);
        var audio=ReadAudio(input,2*120*Hz);
        if((audio.Length&1)!=0 || b.From<0 || b.Entry<0 || !float.IsFinite(b.Gain))
            throw new InvalidDataException("Set mix");
        return new(b.From,b.Entry,b.Kind,b.Beats,audio,b.Gain,b.Recovery,b.Summary){Level=Automation(b.Level)};
    }

    void SavePerformance(BinaryWriter output,Action<Song?> put,Action<Announcement?> say)
    {
        var pausedTape=tape?.Suspend();
        tape=null;
        WriteMeta(output,new Performance(setMode,guestSet,sectionStart,repeated,holdPosition,finishedDeck,
            entryGain,settleFrames,LastMove,BlendBeats,Automation(mixLevel),retiring==now,inside,
            endingSet!=null,endingSet?.Guest,endingSet?.StoppedBy??Guid.Empty,endingSet?.Repeated??0,pausedTape!=null,EndingTempo));
        put(parked); put(parkedSecond); say(parkedVoice);
        put(standby);
        if(endingSet!=null) { put(endingSet.Next);put(endingSet.Second); }
        PutBlend(output,onAirBlend);
        var plan=Auditioned??endingSet?.Mix;
        PutBlend(output,plan?.Normal);
        PutBlend(output,plan?.Early);
        if(pausedTape!=null)
        {
            WriteMeta(output,pausedTape);
            pausedTape.Save(output);
        }
    }

    void RestorePerformance(BinaryReader input,Settings options,Func<Song?> take,Func<Announcement?> say)
    {
        var state=ReadMeta<Performance>(input);
        if(state.Origin is <0 or >610*Hz || state.Repeats is <0 or >150*Hz ||
            state.Settle<0 || !float.IsFinite(state.Entry)) throw new InvalidDataException("Set clock");
        setMode=state.Enabled; guestSet=state.Guest; sectionStart=state.Origin; repeated=state.Repeats;
        holdPosition=state.Hold;finishedDeck=state.Finished; entryGain=state.Entry;settleFrames=state.Settle;
        LastMove=state.Move;BlendBeats=state.Beats;mixLevel=Automation(state.Level);
        inside=state.Inside;
        if(state.Repeat) retiring=now;
        parked=take();parkedSecond=take();parkedVoice=say();
        standby=take();
        EndingTempo=Tempo.Valid(state.EndingTempo) ? state.EndingTempo : 0;
        if(state.Ending) endingSet=new(now!,take(),take(),null,state.PriorRepeats,state.Former,state.StoppedBy);
        onAirBlend=GetBlend(input);
        if(onAirBlend!=null && (retiring==null || onAirBlend.Audio.Length/2!=fadeLength ||
            elapsed>=fadeLength || bridge>fadeLength)) throw new InvalidDataException("Incomplete overlap");
        var normal=GetBlend(input);
        var early=GetBlend(input);
        var target=endingSet?.Next??next;
        if(normal!=null && target?.Deck!=null && normal.Entry+normal.Audio.Length/2<=target.Frames &&
            (early==null || early.Entry+early.Audio.Length/2<=target.Frames))
        {
            var plan=new Audition(normal,early,0);
            if(endingSet!=null) endingSet=endingSet with {Mix=plan};
            else { Auditioned=plan; inspected=Key(); }
        }
        if(holdPosition>=0)
        {
            var back=(retiring??now)?.Deck;
            int span=back?.Song.Repeat is { } rep ? rep.From-rep.Entry : back?.Phrase(1)??0;
            if(holdPosition>=span) holdPosition=-1;
        }
        if(state.HasTape)
        {
            var bookmark=ReadMeta<SetBookmark>(input);
            bookmark.Load(input,options.KeepMusic && ResumeRecording!=null);
            if(bookmark.Path!=null) tape=ResumeRecording!(bookmark);
        }
        if(setMode!=options.LiveSet) SwitchProgram(options.LiveSet);
    }
}
