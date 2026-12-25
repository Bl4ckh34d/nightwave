using NAudio.Dsp;

namespace Nightwave;

// A local clock measured on the music we will actually overlap. Frame and Period
// are in stereo frames, not interleaved samples. Never use the caption as proof
// that two recordings are in sync.
internal readonly record struct BeatRun(int Frame,double Period,double Energy,double Score,bool Strong)
{
    internal bool Drop {get;init;}
}

internal sealed partial class LiveDeck
{
    sealed record Map(BeatRun Entry,BeatRun[] Runs,double Peak,float[][] Spectrum);
    volatile Map? rhythm;
    internal BeatRun MixIn => rhythm?.Entry ?? new(Cue,phraseFrames/32,0,0,false);

    // One spectrum per half second. Fold prominent notes into pitch classes.
    // This is a conservative veto on long overlays, not a key signature.
    const int Slice=Hz/2;
    readonly List<float[]> chroma=[];
    void ScanTones(int frames)
    {
        const int size=2048, stride=8;
        var fft=new Complex[size];
        var power=new float[480];
        var data=Song.Pcm;
        for(int offset=chroma.Count*Slice;offset+size*stride<=frames;offset+=Slice)
        {
            for(int n=0;n<size;n++)
            {
                float sum=0;
                int k=2*(offset+n*stride);
                for(int i=0;i<stride*2;i++) sum+=data[k+i];
                fft[n].X=sum*(float)FastFourierTransform.HannWindow(n,size)/(2*stride);
                fft[n].Y=0;
            }
            FastFourierTransform.FFT(true,11,fft);
            for(int k=47;k<power.Length;k++) power[k]=fft[k].X*fft[k].X+fft[k].Y*fft[k].Y;
            var notes=new float[12];
            for(int k=48;k<power.Length-1;k++)
            {
                if(power[k]<1e-7 || power[k]<power[k-1] || power[k]<power[k+1]) continue;
                int pitch=(int)Math.Round(12*Math.Log2(k*Hz/(double)(stride*size*440)));
                notes[(pitch+36)%12]+=MathF.Sqrt(power[k]);
            }
            chroma.Add(notes);
        }
    }

    // Called by the PCM producer only. Keep the previous map usable until a
    // complete new snapshot is ready. An intro can last longer than the first
    // published buffer, so re-evaluate the possible entrances as the deck fills.
    void ScanGroove(int frames)
    {
        int count=frames/Hop;
        if(count<1000) return;
        ScanTones(frames);
        double nominal=60d*Hz/Song.Track.Bpm/Hop;
        var weight=new float[count];
        var nearest=new int[count];
        var attacks=new List<int>();
        float maxFlux=0;
        for(int i=5;i<count;i++)
        {
            float floor=lows[i-1],hat=highs[i-1];
            for(int j=i-5;j<i-1;j++) { floor=Math.Min(floor,lows[j]); hat=Math.Min(hat,highs[j]); }
            // A sustained sub or a wash of cymbals is not a kick.
            weight[i]=Math.Max(0,lows[i]-floor)+.15f*Math.Max(0,highs[i]-hat);
            maxFlux=Math.Max(maxFlux,weight[i]);
        }
        int radius=(int)Math.Clamp(nominal*.09,3,5);
        for(int i=5;i<count-1;i++)
        {
            if(weight[i]<Math.Max(.008f,maxFlux*.115f) || weight[i]<=weight[i-1] || weight[i]<weight[i+1]) continue;
            if(attacks.Count!=0 && i-attacks[^1]<13)
            {
                if(weight[i]>weight[attacks[^1]]) attacks[^1]=i;
            }
            else attacks.Add(i);
        }
        foreach(int peak in attacks)
            for(int i=Math.Max(0,peak-radius);i<=Math.Min(count-1,peak+radius);i++) nearest[i]=peak;

        var runs=new List<BeatRun>();
        double best=0, peakScore=0;
        // In sparse genres use sustained measured energy on a phrase boundary.
        // Never select a lone loud hit followed by another quiet buildup.
        var chosen=new BeatRun(Cue,nominal*Hop,0,0,false);
        int latest=Math.Min(Math.Min(76*Hz,Song.Frames-Runway),frames-16*Hz);
        for(int n=1; Cue+Phrase(n)<=latest;n++)
        {
            int pos=Cue+Phrase(n);
            double level=Body(pos,Phrase(1)/4);
            if(level>best*1.06)
            {
                best=level;
                chosen=new(pos,nominal*Hop,level,level,false);
            }
        }
        double floorScore=best;
        best=0;
        foreach(int attack in attacks)
        {
            if(attack+nominal*8>count || weight[attack]<maxFlux*.23f) continue;
            double bestFit=0,period=nominal;
            // Match consecutive transients, then refine the winning period by
            // least squares. Do not force either song onto its requested BPM.
            for(int step=-30;step<=30;step++)
            {
                double candidate=nominal*(1+step*.003),fit=0;
                for(int n=1;n<16;n++)
                {
                    double predicted=attack+n*candidate;
                    int bin=(int)Math.Round(predicted);
                    if(bin>=count) break;
                    int hit=nearest[bin];
                    if(hit!=0) fit+=weight[hit]*(1-.48*Math.Abs(hit-predicted)/(radius+.5));
                }
                fit*=1-.002*Math.Abs(step);
                if(fit>bestFit) { period=candidate; bestFit=fit; }
            }
            double sum=0,sx=0,sy=0,xx=0,xy=0;
            int matches=0;
            for(int n=0;n<16;n++)
            {
                int bin=(int)Math.Round(attack+n*period);
                if(bin>=count) break;
                int hit=nearest[bin];
                if(hit==0 || weight[hit]<weight[attack]*.28) continue;
                double w=weight[hit];
                sum+=w; sx+=n*w; sy+=(hit-attack)*w;
                xx+=n*n*w; xy+=n*(hit-attack)*w;
                matches++;
            }
            if(matches<9) continue;
            double fitted=(sum*xy-sx*sy)/(sum*xx-sx*sx);
            if(!double.IsFinite(fitted) || Math.Abs(fitted/nominal-1)>.095) continue;
            int start=attack;
            // Locate the leading edge, rather than the maximum of the kick.
            while(start>attack-4 && weight[start-1]>.16f*weight[attack]) start--;
            int pos=start*Hop, bar=(int)Math.Round(fitted*4*Hop);
            double level=Body(pos,bar);
            double punch=sum/16;
            double score=(level+.9*punch)*Math.Pow(matches/16d,1.5);
            bool strong=matches>=12 && punch>Math.Max(.018,maxFlux*.25);
            double prior=Power(lows,pos-2*bar,pos);
            var run=new BeatRun(pos,fitted*Hop,level,score,strong)
            {
                Drop=strong && level>.034 && pos>=bar*2 && prior<level*.5 &&
                    Power(lows,pos-bar/2,pos)<.45*level
            };
            runs.Add(run);
            if(!strong) continue;
            peakScore=Math.Max(peakScore,score);
            if(pos<Phrase(1)-Hz || pos>latest || level<floorScore*.56) continue;

            // Prefer a genuine downbeat where the bass comes back. A stable
            // continuation is the second choice. Reserve useful music after it.
            double rise=Math.Clamp(1-prior/Math.Max(.001,level),0,1);
            double continuation=Power(lows,pos+4*bar,Math.Min(frames,pos+8*bar));
            double support=Math.Clamp(continuation/Math.Max(.001,level),.2,1);
            double accent=Math.Clamp(weight[attack]/punch,.5,1.65);
            double gain=score*(1+.8*rise+.17*accent)*(.64+.36*support);
            if(pos>Song.Frames-94*Hz) gain*=.84;
            if(gain>best*1.045) { best=gain; chosen=run; }
        }
        rhythm=new(chosen,runs.ToArray(),peakScore,chroma.ToArray());
    }

    double Body(int pos,int bar)
    {
        double sum=0,minimum=double.MaxValue;
        for(int i=0;i<4;i++)
        {
            int from=pos+i*bar, to=from+bar;
            double energy=Power(lows,from,to)+.28*Power(highs,from,to);
            sum+=energy;
            minimum=Math.Min(minimum,energy);
        }
        return .58*sum/4+.42*minimum;
    }

    internal BeatRun Outgoing(int frame)
    {
        if(rhythm is { } grid)
            foreach(var run in grid.Runs)
                if(run.Frame==frame) return run;
        return new(frame,phraseFrames/32,0,0,false);
    }

    internal int Handoff(int frame,bool early,int repeated,int origin,bool incomingDrop=false)
    {
        int target=Exit(Math.Max(0,frame-Phrase(1)/16),early,repeated,origin);
        if(target==int.MaxValue && !early && Complete)
            return Handoff(frame,true,repeated,origin,incomingDrop);
        if(target==int.MaxValue || rhythm is not { Peak: >0 } grid)
            return Exit(frame,early,repeated,origin);
        int floor=Math.Max(origin,Cue)+90*Hz-repeated;
        // A clear bass return on both decks gives us an alternative to
        // waiting out the full post-drop phrase. Never jump into a riser.
        if(incomingDrop)
            foreach(var run in grid.Runs)
                if(run.Drop && run.Frame>=Math.Max(floor,frame) && run.Frame>=target-Phrase(1)-Hz &&
                    run.Frame<=target && run.Score>grid.Peak*.64 &&
                    run.Frame+8*run.Period<Available &&
                    Math.Abs(Math.IEEERemainder(run.Frame-Cue,phraseFrames))<run.Period*.45)
                    return run.Frame;
        double merit=0;
        int selected=-1;
        foreach(var run in grid.Runs)
        {
            if(!run.Strong || run.Frame<floor || run.Frame>Available-8*run.Period) continue;
            double distance=Math.Abs(run.Frame-target)/run.Period;
            if(distance>2.05 || run.Score<grid.Peak*.45) continue;
            double value=run.Score/(1+distance);
            if(value>merit) { selected=run.Frame; merit=value; }
        }
        // The nominal handoff sometimes lands in an almost silent generated
        // outro. Work backwards from the end of a measured eight-bar run and
        // overlap its last four bars instead of fading intro over outro.
        if(selected<0 && Complete && target+Phrase(2)>MusicalEnd)
        {
            foreach(var run in grid.Runs)
            {
                if(!run.Strong || run.Frame>target || run.Frame<target-2*Phrase(1)) continue;
                int bar=(int)Math.Round(4*run.Period);
                double prior=Power(lows,run.Frame-2*bar,run.Frame);
                if(prior>.65*run.Energy) continue;
                for(int n=4;run.Frame+n*bar<target;n+=8)
                {
                    int aim=run.Frame+n*bar;
                    if(aim<floor) continue;
                    foreach(var tail in grid.Runs)
                    {
                        if(tail.Frame>aim+bar/4) break;
                        if(tail.Frame<floor || !tail.Strong || Math.Abs(tail.Frame-aim)>.45*run.Period) continue;
                        double value=tail.Score*(1-.5*prior/Math.Max(.001,run.Energy));
                        if(value>merit) { selected=tail.Frame; merit=value; }
                    }
                }
            }
        }
        return selected>=frame ? selected : Exit(frame,early,repeated,origin);
    }
}
