namespace Nightwave;

// A bounded decoder window. The writer only fills unpublished stereo frames.
// The mixer never waits for a decoder, a filter or the grid analysis.
internal sealed partial class LiveDeck
{
    const int Hz=Song.Hz, Hop=480;
    internal Song Song { get; }
    internal int Cue { get; private set; }
    internal int MusicalEnd {get;private set;}
    internal volatile Song? Standalone;
    internal int Available => Volatile.Read(ref published);
    internal int Phrase(int n) => (int)Math.Round(n * phraseFrames);
    internal int Runway => Song.Frames<120*Hz ? 66*Hz : 95*Hz;
    internal bool Complete => Volatile.Read(ref done);
    int published, analyzed;
    bool done;
    double phraseFrames;
    float bass, previous, previousBass;
    readonly float[] lows, highs, hits, density, peaks;
    internal LiveDeck(Tune track, float[]? samples=null,Guid? restoredId=null)
    {
        Song=new(track,samples ?? new float[2*track.FramesForBars(track.Bars)],"",restoredId,live:true) { Deck=this };
        lows=new float[Song.Frames/Hop];
        highs=new float[lows.Length];
        hits=new float[lows.Length];
        density=new float[lows.Length];
        peaks=new float[lows.Length];
        phraseFrames=32d*60*Hz/track.Bpm;
    }

    // Reserve a full phrase beyond the usable transitions, plus a crossfade.
    static readonly string[] Keys=["A minor","D minor","E minor","F minor","G minor","C minor"];
    internal static Tune Arrange(Tune tune, int? tempo, bool followUp=false,string? key=null)
    {
        int bpm=tempo is >=45 and <=240 ? tempo.Value : Math.Clamp(tune.Bpm,45,240);
        // Keep the opening compact. Reserve a complete eight-bar group
        // after 90 s of play, even for slow tempos and an interior entry.
        double seconds=followUp ? Math.Max(144,95+2*32*60d/bpm) : 135;
        int bars=(int)Math.Ceiling(seconds*bpm/(32*60))*8;
        return Tempo.Lock(tune with { BeatsPerBar=4, Bpm=bpm, Bars=bars, SetKey=key??Keys[Random.Shared.Next(Keys.Length)] },bpm);
    }

    // Analyze a radio track without changing its queue identity, PCM or downloads.
    internal static LiveDeck AnalyzeRadio(Song track)
    {
        var analysis=new LiveDeck(track.Track,track.Pcm);
        analysis.Publish(track.Frames,true,true);
        return analysis;
    }

    internal void Publish(int frames,bool finished,bool analysisOnly=false)
    {
        if (frames<Available || frames>Song.Frames) throw new InvalidDataException("Out-of-order live PCM");
        var samples=Song.Pcm;
        for(; analyzed<frames/Hop; analyzed++)
        {
            double low=0,bright=0,energy=0;
            float peak=0;
            for(int j=analyzed*2*Hop,end=j+2*Hop;j<end;j+=2)
            {
                float left=samples[j],right=samples[j+1];
                peak=Math.Max(peak,Math.Max(Math.Abs(left),Math.Abs(right)));
                energy+=.5*(left*left+right*right);
                float x=(left+right)*.5f;
                bass+=.019f*(x-bass);
                low+=bass*bass;
                bright+=(x-previous)*(x-previous);
                previous=x;
            }
            peaks[analyzed]=peak;
            // Compare stereo program energy with less weight on deep bass.
            // A lone loud sub should not turn the rest of the track down.
            density[analyzed]=(float)Math.Max(0,(energy-.55*low+.30*bright)/Hop);
            lows[analyzed]=(float)Math.Sqrt(low/Hop);
            highs[analyzed]=(float)Math.Sqrt(bright/Hop);
            hits[analyzed]=Math.Max(0,lows[analyzed]-previousBass);
            previousBass=lows[analyzed];
        }
        if (Available==0 && frames>=20*Hz) DetectPulse();
        if(frames>=20*Hz && (finished || Available<20*Hz || Available<56*Hz && frames>=56*Hz))
            Song.Download.MeasuredBpm=Tempo.Measure(lows,highs,analyzed,Song.Track.Bpm);
        if(frames>Available)
        {
            Song.Phrases.Scan(samples,frames);
            ScanGroove(frames);
        }
        if(!finished && frames>=20*Hz && (Song.Repeat==null || frames/(8*Hz)!=Available/(8*Hz)))
            Song.Repeat=PhraseLoop.Find(Song,frames,filling:true);
        Volatile.Write(ref published,frames);
        if(finished)
        {
            // Some decoder windows contain many seconds of zero padding.
            int end=analyzed;
            while(end>1 && lows[end-1]<.0006f && highs[end-1]<.0003f) end--;
            MusicalEnd=end>analyzed/2 && analyzed-end>100 ? Math.Min(frames,end*Hop+Hz/4) : frames;
            if(!analysisOnly)
            {
                Song.Repeat=PhraseLoop.Find(Song,MusicalEnd);
                Standalone=new Song(Song,MusicalEnd);
            }
            Volatile.Write(ref done,true);
        }
    }

    void DetectPulse()
    {
        // Measure the kick phase and small tempo deviations against the requested
        // 4/4 pulse. A flat or beatless passage keeps the nominal phrase clock.
        double best=0, offset=0, nominal=phraseFrames/32, beat=nominal;
        double total=0;
        int count=Math.Min(analyzed,6000);
        for(int i=0;i<count;i++) total+=hits[i];
        for(int k=-20;k<=20;k++)
        {
            double candidate=nominal*(1+k*.0005);
            double x=0,y=0;
            for(int i=0;i<count;i++)
            {
                double phase=2*Math.PI*i*Hop/candidate;
                x+=hits[i]*Math.Cos(phase);
                y+=hits[i]*Math.Sin(phase);
            }
            double strength=Math.Sqrt(x*x+y*y)*(1-.002*Math.Abs(k));
            if(strength<=best) continue;
            best=strength;
            offset=Math.Atan2(y,x)*candidate/(2*Math.PI);
            beat=candidate;
        }
        if(total<.01 || best<total*.16) return;
        if(offset < -2*Hop) offset+=beat;
        phraseFrames=beat*32;
        // Find the first strong kick on the pulse rather than assuming sample 0.
        float strongest=0;
        int search=Math.Min(count,800);
        for(int i=0;i<search;i++) strongest=Math.Max(strongest,hits[i]);
        for(int i=0;i<search;i++)
        {
            if(hits[i]<.32f*strongest) continue;
            int pulse=(int)Math.Round((i*Hop-offset)/beat);
            double start=offset+beat*pulse;
            if(Math.Abs(start-i*Hop)>.1*beat) continue;
            Cue=i*Hop;
            break;
        }
    }

    static double Power(float[] values,int start,int end)
    {
        start=Math.Max(start/Hop,0);
        end=Math.Min(end/Hop,values.Length);
        double sum=0;
        for(int i=start;i<end;i++) sum+=values[i]*values[i];
        return Math.Sqrt(sum/Math.Max(1,end-start));
    }

    bool Protected(int boundary,int available)
    {
        int bar=Phrase(1)/8;
        double before=Power(lows,boundary-2*bar,boundary);
        double earlier=Power(lows,boundary-8*bar,boundary-4*bar);
        double after=Power(lows,boundary,Math.Min(available,boundary+2*bar));
        double hats=Power(highs,boundary-bar,boundary);
        double oldHats=Power(highs,boundary-4*bar,boundary-3*bar);
        // Don't leave at the start of a break, over a riser, or on a bass return.
        // A fade without any returning bass is a useful mix-out, not a build.
        double later=0;
        for(int i=2;i<11 && boundary+i*bar<available;i++)
            later=Math.Max(later,Power(lows,boundary+i*bar,Math.Min(available,boundary+(i+1)*bar)));
        if(after<.55*before && later<.45*before && hats<=oldHats*1.5) return false;
        if(earlier>.012 && before<earlier*.45 || before>.012 && after<before*.40 ||
            after>.015 && after>before*1.75 || hats>.006 && hats>oldHats*1.7) return true;
        // A drop inside the preceding phrase deserves eight full bars too.
        for(int i=1;i<8;i++)
        {
            int t=boundary-i*bar;
            double pre=Power(lows,t-bar,t), post=Power(lows,t,t+bar);
            if(post>.022 && post>pre*2.6) return true;
        }
        return false;
    }

    internal int Exit(int frame,bool early,int repeated=0,int origin=0)
    {
        int available=Available;
        int earliest=Math.Max(frame,Math.Max(origin,Cue)+(early?90:100)*Hz-repeated);
        int end=available-Math.Max(2*Hz,Phrase(1)/4);
        for(int n=Math.Max(1,(int)((earliest-Cue)/phraseFrames));;n++)
        {
            int at=Cue+Phrase(n);
            if(at<earliest) continue;
            if(at>end) return int.MaxValue;
            if(!Protected(at,available) || Complete && Cue+Phrase(n+1)>end) return at;
        }
    }

    // Emergency boundary before enough audio is published for a matched loop.
    internal int LoopAt(int available)
    {
        int n=(int)((available-Cue-Math.Max(2*Hz,Phrase(1)/8))/phraseFrames);
        return n>=1 ? Cue+Phrase(n) : Math.Max(0,available-2*Hz);
    }
}
