using Nightwave;

internal static class HandoffChecks
{
    const int Hz=Song.Hz, Beat=Hz/2, Bar=Beat*4;
    static void Levels(Action<bool,string> check)
    {
        var track=new Tune("Tone","House",120,"","",42);
        static float[] Signal(int bars)
        {
            var data=new float[2*bars*Bar];
            for(int i=0;i<data.Length/2;i++)
            {
                data[2*i]=.16f*MathF.Sin((i%Hz)*(2*MathF.PI*660/Hz));
                data[2*i+1]=.13f*MathF.Sin((i%Hz)*(2*MathF.PI*1320/Hz));
            }
            return data;
        }
        var old=new LiveDeck(track,Signal(12));
        old.Publish(old.Song.Frames,true);
        foreach(int hot in new[]{0,3,4})
        {
            var target=Signal(14);
            var overlap=Signal(4);
            float factor=MathF.Pow(10,4.6f/20);
            for(int i=hot*2*Bar;i<(hot+1)*2*Bar;i++)
            {
                if(i<overlap.Length) overlap[i]*=factor;
                target[i]*=factor;
            }
            var next=new LiveDeck(track,target);
            next.Publish(next.Song.Frames,true);
            var mix=new SetBlend(8*Bar,0,Move.Flow,16,overlap,1,0,"test");
            var ride=MixLevel.Plan(mix,old,next,Beat,Beat,default);
            double power=0,delta=0;
            float prev=1;
            for(int i=0;i<target.Length/2;i++)
            {
                float g=ride?.At(i)??1;
                if(i/Bar==hot) power+=g*g/Bar;
                delta=Math.Max(delta,Math.Abs(prev-g));
                prev=g;
            }
            double surge=10*Math.Log10(power*factor*factor);
            check(Math.Abs(surge)<1.3 && delta<.001 && ride!.At(0)==1 && prev==1,
                $"4.6 LU surge in bar {hot+1} at fade boundary reduced to {surge:F2} LU, smooth release to unity");
        }
        var flat=new SetBlend(8*Bar,0,Move.Cut,1,Signal(1),1,0,"test");
        check(MixLevel.Plan(flat,old,old,Beat,Beat,default)==null,"stable levels need no automation");
        var soft=Signal(14);
        float loss=MathF.Pow(10,-5.4f/20);
        for(int i=0;i<soft.Length;i++) soft[i]*=loss;
        var quieter=new LiveDeck(track,soft);
        quieter.Publish(soft.Length/2,true);
        var landing=flat with {Audio=soft[..(Beat*2)]};
        var lift=MixLevel.Plan(landing,old,quieter,Beat,Beat,default);
        check(lift!=null && lift.At(0)==1 && lift.At(Bar/2)>1.31 && lift.At(3*Bar)>1.15 && lift.At(lift.End)==1,
            "5.4 LU sustained landing loss gets a bounded lift with smooth return");
        Array.Clear(flat.Audio);
        check(MixLevel.Plan(flat,old,old,Beat,Beat,default)==null,"leave deliberate silent breaks alone");
    }

    // Feed four bars before an estimated switch and eight after it as
    // stereo 48 kHz floats. This isolates automation on a finished mix.
    internal static void Probe(int bpm)
    {
        double beat=60d*Hz/bpm;
        int bar=(int)Math.Round(4*beat);
        var data=new float[2*bar*12];
        Console.OpenStandardInput().ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
        var source=new LiveDeck(new Tune("Probe","House",bpm,"","",12),data);
        source.Publish(data.Length/2,true);
        var transition=new SetBlend(4*bar,4*bar,Move.Cut,4,data[(8*bar)..(10*bar)],1,0,"probe");
        var level=MixLevel.Plan(transition,source,source,beat,beat,default);
        for(int i=4*bar;i<12*bar;i++)
        {
            float gain=level?.At(i-4*bar)??1;
            data[i*2]*=gain;
            data[i*2+1]*=gain;
        }
        Console.OpenStandardOutput().Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
    }

    internal static void Run(Action<bool,string> check)
    {
        Levels(check);
        // The groove resumes off the nominal phrase grid. The following
        // downbeat hits harder but belongs to the second bar.
        var clock=LiveGrooveChecks.Beat(623,120,4800);
        int attack=106*Hz+4800;
        var samples=clock.Song.Pcm;
        for(int i=attack-2*Bar;i<attack;i++)
            samples[2*i]=samples[2*i+1]=.025f*MathF.Sin(.35f*i);
        for(int i=attack;i<attack+Beat;i++)
        {
            samples[2*i]*=.78f;
            samples[2*i+1]*=.78f;
        }
        for(int i=attack+Bar;i<attack+Bar+Beat;i++)
        {
            samples[2*i]*=1.45f;
            samples[2*i+1]*=1.45f;
        }
        var a=new LiveDeck(clock.Song.Track,samples);
        a.Publish(samples.Length/2,true);
        var b=LiveGrooveChecks.Beat(624,120,32*Hz+7200);
        var cues=a.Cues(90*Hz,130*Hz,a.Available,false,a.Cue);
        check(cues.Any(x=>x.Drop && Math.Abs(x.Frame-attack)<Hz*.02),
            "outgoing detection finds the first returning kick despite a louder second bar");
        var plan=LivePlanner.Audition(a,b,a.Cue,a.Cue,0,default)!.Normal;
        int exchange=plan.Kind switch {Move.Lift=>plan.Audio.Length/2-Bar,
            Move.Flow or Move.BassSwap or Move.Dissolve=>plan.Audio.Length/4,_=>0};
        check(Math.Abs(plan.From+exchange-attack)<Hz*.025 && Math.Abs(plan.Entry+exchange-32*Hz-7200)<Hz*.025,
            $"bass changes on both first drop kicks ({plan.Kind}, {(plan.From+exchange-attack)*1000/Hz}ms, {(plan.Entry+exchange-32*Hz-7200)*1000/Hz}ms)");
    }
}
