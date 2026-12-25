namespace Nightwave;

// All analysis runs off the audio thread on a published prefix of each recording.
internal sealed record MixCue(int Frame, double Beat, double Confidence, double Merit,
    double Level, double Bass, bool Drop, bool Rising, double[] Notes, double[] Pattern,
    double[] Offsets, int Limit, double Lead, double Drive);

internal sealed partial class LiveDeck
{
    // Choose a bar phase using accents, structural changes and repeated
    // phrase boundaries. Then snap to the measured leading edge of the hit.
    internal MixCue[] Cues(int first,int last,int limit,bool entering,int anchor)
    {
        var map=rhythm;
        if(map==null || last<first || limit<12*Hz) return [];
        int count=limit/Hop;
        var (flux,smooth)=Tempo.Envelope(lows,highs,count);
        int lo=Math.Max(0,(first-24*Hz)/Hop),hi=Math.Min(count,(last+20*Hz)/Hop);
        var (period,certainty)=Tempo.Clock(smooth,lo,hi,Song.Track.Bpm);
        int bar=(int)Math.Round(period*4*Hop);
        double phrase=period*32;
        var starts=new List<(int At,double Strength,bool Drop)>();
        var localRuns=map.Runs.Where(x=>x.Strong && x.Frame<limit && x.Frame>=lo*Hop && x.Frame<hi*Hop).ToArray();
        double phase=anchor/(double)Hop,highest=0;
        var peaks=new List<int>();
        for(int i=Math.Max(5,lo);i<Math.Min(hi,count-2);i++)
            if(smooth[i]>.025f && smooth[i]>smooth[i-1] && smooth[i]>=smooth[i+1]) peaks.Add(i);
        // Compare the accents over complete bars, including half-time backbeats.
        foreach(int peak in peaks.OrderByDescending(p=>flux[p]).Take(112))
        {
            double sum=0;
            foreach(int j in peaks)
            {
                double d=Math.Abs(Math.IEEERemainder(j-peak,phrase));
                double gap=Math.Abs(Math.IEEERemainder(d,4*period));
                if(gap<4) sum+=smooth[j]*(1-gap/5)*(d<4?2.6:1);
            }
            double rel=Math.Abs(Math.IEEERemainder(peak-anchor/(double)Hop,phrase));
            if(rel<period*.3) sum*=1.24;
            if(peak*Hop>=bar && Power(lows,peak*Hop-bar,peak*Hop)<.5*Power(lows,peak*Hop,peak*Hop+bar)) sum*=1.15;
            if(sum>highest) {highest=sum;phase=peak;}
        }
        // A hard bass return can also establish bar one. An evenly
        // accented four-on-the-floor stretch alone cannot tell 1 from 3.
        var anchorDrop=localRuns.Where(r=>r.Drop && r.Frame>8*period*Hop &&
            r.Frame+32*period*Hop<limit && Power(lows,r.Frame-(int)(2*period*Hop),r.Frame)<.35*r.Energy &&
            Power(lows,r.Frame+4*bar,r.Frame+8*bar)>.56*r.Energy).OrderByDescending(r=>r.Score).FirstOrDefault();
        if(anchorDrop.Strong &&
            Math.Abs(Math.IEEERemainder(anchorDrop.Frame/(double)Hop-phase,period))<.19*period)
            phase=anchorDrop.Frame/(double)Hop;
        double beat=period*Hop;
        for(int k=(int)Math.Floor((first/Hop-phase)/phrase)-1;;k++)
        {
            double predicted=phase+k*phrase;
            if(predicted*Hop>last+beat*.4) break;
            if(predicted*Hop<first-beat*.4) continue;
            int bin=(int)Math.Round(predicted),best=bin;
            int radius=(int)Math.Ceiling(.16*period);
            if(bin<radius+4 || bin>=count-radius-1) continue;
            for(int i=bin-radius;i<=bin+radius;i++)
                if(smooth[i]>smooth[best]) best=i;
            if(smooth[best]<.035) best=bin;
            starts.Add((Leading(best),.96,false));
        }
        // A convincing bass return is another phrase anchor. It need not
        // coincide with sample zero plus an integer number of caption beats.
        foreach(var x in localRuns)
        {
            if(x.Frame<first || x.Frame>last) continue;
            double d=Math.Abs(Math.IEEERemainder(x.Frame/Hop-phase,phrase))/period;
            if(x.Drop || d<.28)
                starts.Add((x.Frame,x.Drop?1.22:1.02,x.Drop));
        }
        // A breakbeat has no obligation to place a kick on every beat.
        // Find structural returns even when the four-on-the-floor scan
        // missed them. Require support on the local grid and a quiet pickup.
        {
            foreach(int peak in peaks.OrderByDescending(i=>flux[i]).Take(360))
            {
                int point=peak*Hop;
                if(point<first || point>last || point+(entering?8:4)*bar>limit ||
                    Math.Abs(Math.IEEERemainder(peak-phase,period))>.19*period) continue;
                double body=Power(lows,point,point+bar);
                if(body<.032 || Power(lows,point-bar,point-4*Hop)>.44*body ||
                    Power(lows,point+bar,point+4*bar)<.52*body ||
                    Power(lows,point,point+Hz/7)<body*.62) continue;
                starts.Add((Leading(peak),1.25,true));
            }
        }
        // Repeated harmonic or timbral changes on a different bar phase
        // can locate a section boundary even without a breakdown.
        AddSections(starts,map,first,last,limit,phase,period,smooth);
        if(entering && map.Entry.Strong && map.Entry.Drop) starts.Add((map.Entry.Frame,1.18,true));
        if(starts.Count==0 || highest==0)
            for(int i=first;i<=last;i+=Math.Max(Hz,(int)(phrase*Hop))) starts.Add((i,.62,false));
        int Leading(int bin)
        {
            int j=bin;
            while(j>bin-3 && flux[j-1]>flux[bin]*.22f) j--;
            return j*Hop;
        }

        var result=new List<MixCue>();
        foreach(var (at,weight,isDrop) in starts.OrderByDescending(s=>s.Strength).ThenBy(s=>s.At))
        {
            if(at<first || at>last || at<Hz || result.Any(c=>Math.Abs(c.Frame-at)<bar)) continue;
            int point=Refine(at);
            if(point<first || point>last) point=at;
            int begin=entering ? point : point-2*bar, end=entering ? point+4*bar : point;
            double bass=Power(lows,begin,end);
            double level=Rms(point,Math.Min(limit,point+2*bar));
            double before=Rms(Math.Max(0,point-2*bar),point);
            double prior=Power(lows,point-2*bar,point);
            double after=Power(lows,point,point+2*bar);
            double future=Power(lows,point+2*bar,Math.Min(limit,point+6*bar));
            // Reject a one-hit impact or a brief bass pickup before a
            // second breakdown. Check every two-bar window after the hit.
            double sustain=1;
            // Bass alone can be a sustained note under a vocal breakdown.
            // Compare the quietest pair of bars with the local top end,
            // and count recurrent attacks across all four two-bar windows.
            double bright=Power(highs,point,Math.Min(limit,point+2*bar));
            double air=1,drumsHeld=1,bodyHeld=1;
            double referenceFlux=Power(flux,point,Math.Min(limit,point+2*bar));
            for(int n=0;n<7 && point+(n+2)*bar<=limit;n++)
            {
                double window=Power(lows,point+n*bar,point+(n+2)*bar);
                sustain=Math.Min(sustain,(.004+window)/(.004+after));
                int l=point+n*bar,r=point+(n+2)*bar;
                air=Math.Min(air,(.00065+Power(highs,l,r))/(.00065+bright));
                drumsHeld=Math.Min(drumsHeld,(.002+Power(flux,l,r))/(.002+referenceFlux));
                bodyHeld=Math.Min(bodyHeld,(.005+Rms(l,r))/(.005+level));
            }
            double phaseError=Math.Abs(Math.IEEERemainder(point/Hop-phase,period*4))/period;
            int drums=0;
            for(int n=0;n<16;n++)
            {
                int j=(int)Math.Round(point/(double)Hop+n*period);
                if(j+3<count && smooth.AsSpan(j-3,7).IndexOfAnyInRange(.048f,5f)>=0) drums++;
            }
            double drive=Math.Min(Math.Min(sustain/.63,bodyHeld/.69),Math.Min(air/.55,drumsHeld/.60));
            drive=Math.Clamp(drive,0,1);
            bool structural=isDrop && prior<.38*after &&
                Math.Abs(Math.IEEERemainder(point/(double)Hop-phase,period))<.2*period;
            bool drop=point+(entering?8:4)*bar<=limit && sustain>.40 && drive>.67 && (isDrop || after>prior*2) &&
                (phaseError<.27 || structural) && certainty>.26 && drums>=(structural?4:6) && after>.027 &&
                Power(lows,point-bar/2,point)<.48*after && future>.56*after &&
                Power(lows,point,point+Hz/7)>.6*after;
            bool rising=prior<.5*Power(lows,point-6*bar,point-2*bar) && !drop && future>prior*1.5 ||
                Power(highs,point-bar,point)>1.8*Power(highs,point-3*bar,point-2*bar) && !drop && future>prior;
            double support=entering?Math.Min(1,(future+.012)/(bass+.012)):Math.Min(1,(after+.018)/(prior+.018));
            double strength=entering?level:before;
            if(drop && !entering)
            {
                // The quiet pickup is intentional. Compare the new groove
                // against the old body, never against the empty bar.
                strength=Math.Max(before,Math.Max(.80*level,Rms(Math.Max(0,point-6*bar),point-2*bar)));
                bass=Math.Max(bass,.80*after);
            }
            double merit=(drop?1.35:Math.Min(1.19,weight))*(.58+.42*support)*Math.Sqrt(Math.Max(.00001,strength+.5*bass));
            if(rising) merit*=.35;
            if(entering)
            {
                merit*=.08+.92*drive;
                if(point>Song.Frames-94*Hz) merit*=.77;
            }
            if(!entering && !drop && Protected(point,limit)) merit*=.65;
            int beats=Math.Min(128,(int)((limit-point)/beat));
            var pattern=new double[16];
            var offsets=Enumerable.Repeat(double.NaN,beats+1).ToArray();
            var notes=new double[12];
            int off=point/Slice;
            for(int i=off;i<Math.Min(map.Spectrum.Length,(point+Math.Min(8*bar,limit-point))/Slice);i++)
                for(int j=0;j<12;j++) notes[j]+=map.Spectrum[i][j];
            for(int n=0;n<Math.Min(48,beats)*4;n++)
            {
                int tick=(int)Math.Round(point/(double)Hop+n*period/4);
                for(int j=tick-2;j<=tick+2 && j<count;j++) pattern[n%16]+=smooth[j];
            }
            for(int n=0;n<=beats;n++)
            {
                double atBeat=point/(double)Hop+n*period;
                int tick=(int)Math.Round(atBeat),hit=-1;
                double strengthAt=.047;
                for(int j=tick-4;j<=tick+4 && j<count;j++)
                {
                    double value=smooth[j]*(1-.09*Math.Abs(j-atBeat));
                    if(value>strengthAt){strengthAt=value;hit=j;}
                }
                if(hit>=0) offsets[n]=Leading(hit)-point-n*beat;
            }
            // Avoid cutting a sustained foreground line. Compare the centred
            // mid-band just before the cut with its own preceding bar.
            double lead=entering?Foreground(point,point+bar/2):Foreground(point-bar/4,point);
            double bed=Foreground(point-bar,point-bar/4);
            double density=Math.Clamp(lead/(.012+.6*bed+.17*strength)-.48,0,1.6);
            // A syllable crossing a boundary has sustained midrange on
            // both sides. Ignore the attack itself and very short snare hits.
            double carry=1;
            for(int part=-3;part<3;part++)
            {
                int start=point+part*Hz/12;
                double centre=Foreground(start+Hz/90,start+Hz/12-Hz/90);
                carry=Math.Min(carry,centre/(.007+.27*strength));
            }
            density+=Math.Clamp(carry-.36,0,.88);
            result.Add(new(point,beat,certainty,merit,strength,bass,drop,rising,notes,pattern,offsets,limit,density,drive));
        }
        return result.OrderByDescending(r=>r.Drop).ThenByDescending(r=>r.Merit).Take(9).ToArray();
    }

    internal double Rms(int begin,int end)
    {
        double sum=0;
        for(int i=begin*2;i<end*2;i+=16) sum+=Song.Pcm[i]*Song.Pcm[i]+Song.Pcm[i+1]*Song.Pcm[i+1];
        return Math.Sqrt(sum*4/Math.Max(1,end-begin));
    }

    double Foreground(int start,int end)
    {
        double power=0,body=0,top=0;
        for(int n=Math.Max(0,start);n<end;n++)
        {
            double mono=(Song.Pcm[2*n]+Song.Pcm[2*n+1])*.5;
            body+=.041*(mono-body);
            top+=.32*(mono-top);
            power+=(top-body)*(top-body);
        }
        return Math.Sqrt(power/Math.Max(1,end-start));
    }

    int Refine(int frame)
    {
        // Pick a transient onset to 1 ms, not the peak of its bass cycle.
        int start=frame-15*48,best=frame;
        double max=.012;
        for(int j=0;j<34;j++)
        {
            int i=start+48*j;
            double change=Rms(i,i+96)-Rms(i-192,i);
            if(change>max){max=change;best=i;}
        }
        return best;
    }
}
