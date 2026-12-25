using Nightwave;

// Test signals have a 128 BPM pulse at .100 s, then every 22500 frames.
// The pitched test carrier is independent of the kick and the caption.
internal static class PhraseChecks
{
    const int Hz=Song.Hz;

    static LiveDeck TestDeck(int seed,bool voice,int seconds,Func<double,double> envelope,bool wide=false)
    {
        var drum=LiveGrooveChecks.Beat(seed,128,Hz/10,seconds);
        var data=drum.Song.Pcm;
        for(int i=0;i<data.Length/2;i++)
        {
            double t=i/(double)Hz;
            double level=envelope(t);
            if(level<=0) continue;
            double phase=2*Math.PI*385*t+.48*Math.Sin(28*t);
            float x=(float)(level*(.116*Math.Sin(phase)+.062*Math.Sin(2*phase)+.035*Math.Sin(3*phase)));
            data[2*i]+=x;
            data[2*i+1]+=wide?-x:x;
        }
        var result=new LiveDeck(drum.Song.Track with {Vocals=voice},data);
        result.Publish(data.Length/2,true);
        return result;
    }

    internal static void Run(Action<bool,string> check)
    {
        ShortBuffer(check);
        FadeEnds(check);
        var syllable=TestDeck(931,true,34,t=>t>15.01 && t<16.2 ? 1:0);
        check(syllable.Song.Phrases.Crossing(15*Hz+Hz/10,syllable.Available)>.5 &&
            syllable.Song.Phrases.Crossing(15*Hz-Hz/10,syllable.Available)<.16,
            "protect a syllable beginning 90 ms before a downbeat without vetoing the clean pickup");
        var drums=TestDeck(912,true,154,_=>0);
        MatchLevels(drums,check);
        var sung=TestDeck(913,true,153,t=>t>87 && t<118 && Math.Abs(t-105.1)>.045 ? 1:0);
        var choice=LivePlanner.Audition(sung,drums,sung.Cue,sung.Cue,0,default)!;
        check(choice.Normal.From>118*Hz && (choice.Early==null || choice.Early.From>118*Hz),
            "normal and early exits wait another eight bars instead of cutting a line at a 90 ms syllable gap");
        var melody=TestDeck(914,false,153,t=>t>=87 && t<118 && Math.Abs(t-105.1)>.038 ? 1:0,true);
        var instrumental=LivePlanner.Audition(melody,drums,melody.Cue,melody.Cue,0,default)!;
        check(instrumental.Normal.From>118*Hz,"a wide stereo lead gets phrase protection without a vocal tag");
        var pickup=TestDeck(915,true,165,t=>t>11 && t<58 && Math.Abs((t+7.4)%15-7.5)>.045 ? 1:0);
        var incoming=LivePlanner.Audition(drums,pickup,drums.Cue,drums.Cue,0,default)!;
        check(incoming.Normal.Entry>58*Hz && (incoming.Early==null || incoming.Early.Entry>58*Hz),
            "the incoming line cannot start halfway through a sustained phrase");
        // A short release after every possible boundary. No fully clean
        // alternative exists. The actual rendered stereo must carry the note.
        var held=TestDeck(916,true,142,t=>(t+2.9)%15<3.64 ? 1:0);
        var tail=LivePlanner.Audition(held,drums,held.Cue,held.Cue,0,default)!.Normal;
        check(Amplitude(tail.Audio,.21,.39,385)>.046 && Amplitude(tail.Audio,.49,.59,385)>.028,
            "a short unfinished lead stays audible over the next drums");
        check(Amplitude(tail.Audio,.48,.55,75)>.13 && Amplitude(tail.Audio,.93,1.03,385)<.012,
            "the incoming kick stays present and the old note clears after its release");
        var hook=TestDeck(918,true,143,t=>(t+.7)%15<3.26 ? 1:0);
        var lift=LivePlanner.Audition(hook,drums,hook.Cue,hook.Cue,0,default)!.Normal;
        check(lift.Audio.Length/2>=8*22500-200 && Amplitude(lift.Audio,2.06,2.19,385)>.036 &&
            Amplitude(lift.Audio,2.84,3.08,385)<.012,
            "a newly started melody spans the downbeat and finishes inside a two-bar handoff");
        // Both parts restart on the one. Silence at the bar line allows
        // a clean cut, but their simultaneous melodies would fight.
        var full=TestDeck(919,false,173,t=>(t+14.9)%15<14.5 ? 1:0);
        var dense=TestDeck(920,false,168,t=>(t+14.9)%15<14.5 ? .92:0);
        var bus=new Mixer();
        bus.Apply(new Settings{LiveSet=true,Narrator=false,Volume=100});
        bus.Load(full.Song);
        bus.Load(dense.Song);
        bus.PrepareSetMix(default);
        var swap=bus.Auditioned!.Normal;
        check(swap.Kind==Move.Cut,"two dense melodic phrases with a clean common attack use a direct cut");
        var solo=new Mixer();
        solo.Apply(new Settings{LiveSet=true,Narrator=false,Volume=100});
        solo.Load(full.Song);
        float[] planned=new float[8192], untouched=new float[8192];
        bool identical=true;
        while(bus.State.Now==full.Song && bus.State.Frame<swap.From)
        {
            int count=Math.Min(planned.Length,2*(swap.From-bus.State.Frame));
            bus.Read(planned,0,count);
            solo.Read(untouched,0,count);
            identical&=planned.AsSpan(0,count).SequenceEqual(untouched.AsSpan(0,count));
        }
        check(identical && bus.State.Frame==swap.From && bus.State.Now==full.Song,
            "a queued cut leaves every outgoing stereo sample untouched until the exact handoff");
        var finale=TestDeck(921,true,151,t=>t>87 && t<149.4 ? 1:0);
        var wait=LivePlanner.Audition(finale,drums,finale.Cue,finale.Cue,0,default)!;
        check(wait.Normal.From>149.4*Hz && wait.Early==null,
            "a long vocal can finish at the final downbeat beyond the usual exit window");
        var loop=TestDeck(917,true,85,t=>t>59 ? 1:0);
        check(loop.Song.Repeat is { } seam && seam.From<59*Hz && seam.Entry<59*Hz,
            "a waiting loop uses instrumental boundaries when the outro has an unfinished vocal");
    }

    static void ShortBuffer(Action<bool,string> check)
    {
        // Force the emergency overlap to fit a short published prefix. The
        // old deck must already be silent when the two-second reserve begins.
        var tune=new Tune("Probe","Techno",128,"","",925) {Bars=8};
        var current=new Song(tune,Enumerable.Repeat(.2f,2*Hz*15).ToArray(),"");
        var partial=new LiveDeck(tune with {Seed=926},new float[2*Hz*12]);
        partial.Publish(2*Hz+Hz/50,false);
        var mixer=new Mixer();
        mixer.Apply(new Settings{LiveSet=true,Narrator=false,Volume=100});
        mixer.Load(current);
        mixer.Load(partial.Song);
        // Reach the last-second fallback. Only 20 ms of the planned 50 ms
        // cut fit in the prefix before its two-second decoder reserve.
        mixer.Seek(1);
        int start=2*(Hz-Hz/20),end=start+2*(Hz/50);
        var output=new float[end];
        mixer.Read(output,0,output.Length);
        check(mixer.State.Now==partial.Song && !mixer.State.Mixing && output[start]>.1f &&
            output[end-4]>0 && output[end-2]==0 && output[^1]==0,
            $"a shortened decoder overlap reaches zero at its real endpoint ({output[^1]:F4})");
    }

    static void MatchLevels(LiveDeck drums,Action<bool,string> check)
    {
        LiveDeck Scale(float factor,int seed,bool peaks=false)
        {
            var source=drums.Song.Pcm;
            float[] pcm=new float[source.Length];
            for(int i=0;i<pcm.Length;i++) pcm[i]=source[i]*factor;
            if(peaks)
                for(int n=Hz;n<pcm.Length/2;n+=3*Hz) pcm[2*n+1]=.87f;
            var result=new LiveDeck(drums.Song.Track with {Seed=seed},pcm);
            result.Publish(pcm.Length/2,true);
            return result;
        }
        SetBlend Swap(LiveDeck a,LiveDeck b)=>LivePlanner.Audition(a,b,a.Cue,a.Cue,0,default)!.Normal;
        var quiet=Scale(.5f,922);
        var reduce=Swap(quiet,drums);
        var boost=Swap(drums,quiet);
        foreach(bool prepared in new[]{true,false})
        {
            var bus=new Mixer();
            bus.Apply(new Settings{LiveSet=true,Narrator=false,Volume=100});
            bus.Load(quiet.Song);
            bus.Load(drums.Song);
            if(prepared) bus.PrepareSetMix(default);
            var output=new float[Hz/10];
            int n=0;
            while((bus.State.Now==quiet.Song || bus.State.Mixing) && n++<3300)
                bus.Read(output,0,output.Length);
            int start=bus.State.Frame;
            var heard=new float[2*Hz];
            bus.Read(heard,0,heard.Length);
            double ratio=Math.Sqrt(heard.Sum(x=>x*x)/drums.Song.Pcm.AsSpan(start*2,heard.Length).ToArray().Sum(x=>x*x));
            check(bus.State.Now==drums.Song && ratio is >.5 and <.66,
                $"{(prepared?"prepared":"late")} handoff keeps the level match through native playback ({ratio:F2})");
            for(int j=0;j<38;j++) bus.Read(heard,0,heard.Length);
            var original=drums.Song.Pcm.AsSpan((bus.State.Frame-Hz)*2,heard.Length);
            double error=0;
            for(int j=0;j<heard.Length;j++) error=Math.Max(error,Math.Abs(heard[j]-original[j]));
            check(error<.0001,"entry correction returns to the natural level before the next transition");
        }
        check(reduce.Gain is >=.49f and <.65f && boost.Gain is >1.5f and <=1.69f,
            $"a 6 dB mismatch is softened on the incoming deck in either direction ({reduce.Gain:F2}/{boost.Gain:F2})");
        check(Swap(drums,Scale(.93f,923)).Gain==1,"small differences leave the incoming level alone");
        check(Swap(drums,Scale(.5f,924,true)).Gain<=1,
            "one channel with loud transients prevents boosting an otherwise quiet incoming deck");
    }

    // Split the two decks across channels. An old midrange line stays
    // measurable independently of the new sound, even when both are loud.
    static void FadeEnds(Action<bool,string> check)
    {
        const int beat=22500;
        var source=new float[2*beat*35];
        var next=new float[source.Length];
        for(int j=0;j<source.Length/2;j++)
        {
            source[2*j]=.18f*(float)Math.Sin(2*Math.PI*700*j/Hz);
            next[2*j+1]=.16f*(float)Math.Sin(2*Math.PI*1300*j/Hz);
        }
        var cue=new MixCue(beat,beat,.9,1,.12,.05,false,false,[],[],[],source.Length/2,.4,1);
        foreach(var kind in new[]{Move.Carry,Move.Lift,Move.BassSwap,Move.Flow,Move.Dissolve})
        {
            int beats=kind switch {Move.Carry or Move.Dissolve=>8, Move.Lift=>20, _=>32};
            int frames=beats*beat;
            var pair=new Pairing(cue,cue,kind,beats,frames,1,.83f,frames+32*beat,.7,.9,0,5*beat);
            var mix=LiveRender.Print(pair,source,next,default);
            bool native=true;
            for(int i=frames-Hz/25;i<frames;i++)
            {
                float gain=pair.Gain;
                native&=mix[2*i]==0 && mix[2*i+1]==next[2*(beat+i)+1]*gain;
            }
            check(native,kind+" has 40 ms of exact incoming stereo before the render ends");
            if(kind is not (Move.Carry or Move.Lift)) continue;
            // Measure how much sustained lead can disappear in only 100 ms.
            const int window=Hz/50;
            double worst=0;
            var envelope=new List<double>();
            for(int i=0;i+window<=frames;i+=window)
            {
                double sum=0;
                for(int n=i;n<i+window;n++) sum+=mix[2*n]*mix[2*n];
                var level=Math.Sqrt(2*sum/window)/.18;
                if(envelope.Count>=5) worst=Math.Max(worst,envelope[^5]-level);
                envelope.Add(level);
            }
            check(worst<.40,$"{kind} avoids an abrupt midrange cutoff ({worst:P0} maximum loss in 100 ms)");
        }
    }

    static double Amplitude(float[] pcm,double begin,double end,double frequency)
    {
        int lo=(int)(Hz*begin),hi=(int)(Hz*end);
        double x=0,y=0;
        for(int i=lo;i<hi && 2*i<pcm.Length;i++)
        {
            double t=i*2*Math.PI*frequency/Hz;
            x+=pcm[2*i]*Math.Cos(t);y+=pcm[2*i]*Math.Sin(t);
        }
        return 2*Math.Sqrt(x*x+y*y)/(hi-lo);
    }
}
