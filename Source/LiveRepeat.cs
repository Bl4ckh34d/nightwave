namespace Nightwave;

// Build the standby loop on the producer. Matching two passages takes CPU
// and PCM lookahead. On air, the only work is a seek and one short PCM copy.
internal static class PhraseLoop
{
    const int Hz=Song.Hz, Step=Hz/100;
    readonly record struct Candidate(int Exit,int Start,int Beats,double Score);

    internal static SetBlend? Find(Song song,int limit,bool filling=false)
    {
        if(limit<18*Hz) return null;
        float[] pcm=song.Pcm;
        int count=Math.Min(9600,limit/Step), origin=limit-count*Step;
        var bass=new float[count];
        var treble=new float[count];
        var power=new float[count];
        float low=0,last=0;
        for(int i=0;i<count;i++)
        {
            double total=0,b=0,h=0;
            for(int j=2*(origin+i*Step);j<2*(origin+(i+1)*Step);j+=8)
            {
                float x=(pcm[j]+pcm[j+1])*.5f;
                low+=.074f*(x-low);
                b+=low*low; h+=(x-last)*(x-last); last=x;
                total+=pcm[j]*pcm[j]+pcm[j+1]*pcm[j+1];
            }
            bass[i]=(float)Math.Sqrt(4*b/Step);
            treble[i]=(float)Math.Sqrt(4*h/Step);
            power[i]=(float)Math.Sqrt(2*total/Step);
        }
        var (_,flux)=Tempo.Envelope(bass,treble,count);
        int bpm=song.Download.MeasuredBpm;
        bool pulse=bpm>0;
        double beat=6000d/(pulse?bpm:Math.Clamp(song.Track.Bpm,45,240));
        if(pulse)
        {
            var local=Tempo.Clock(flux,0,count,bpm);
            if(local.Confidence>.4) beat=local.Beat;
        }
        int tail=count-1;
        while(tail>0 && power[tail]<.001) tail--;
        if(tail<1000) tail=count-1;
        int bar=(int)Math.Round(beat*Math.Clamp(song.Track.BeatsPerBar,3,7));
        int radius=Math.Min(220,Math.Max(70,bar/2));
        // A decoder prefix still has fresh music ahead. Keep the escape
        // point within the last eight-second chunk of audible material.
        int lookback=filling ? 750 : 3850;
        int lower=Math.Max(radius+15,Math.Max(tail-lookback,(int)(tail*.57)));
        int upper=tail-radius-4;
        if(lower>=upper) return null;
        var candidates=new List<Candidate>();
        double Rms(float[] src,int lo,int hi)
        {
            double v=0;
            for(int i=lo;i<hi;i++) v+=src[i]*src[i];
            return Math.Sqrt(v/(hi-lo));
        }
        // Compare rhythm, bass, upper percussion and total power on BOTH
        // sides of a prospective join. Avoid entering a verse halfway in.
        double Overlap(int i,int j)
        {
            double error=0,scale=0;
            for(int k=-radius;k<radius;k+=2)
            {
                int a=i+k,b=j+k;
                double e=flux[a]-flux[b],l=bass[a]-bass[b],t=treble[a]-treble[b],p=power[a]-power[b];
                error+=e*e+2*l*l+t*t+p*p;
                scale+=flux[a]*flux[a]+flux[b]*flux[b]+power[a]*power[a]+power[b]*power[b];
            }
            return Math.Min(1.5,error/(.00001+scale));
        }
        double baseLevel=Rms(power,Math.Max(0,lower-4*bar),tail);
        double baseBass=Rms(bass,Math.Max(0,lower-4*bar),tail);
        int divide=Math.Clamp(song.Track.BeatsPerBar,3,7);
        foreach(int bars in new[]{16,8,4})
        {
            int beats=bars*divide;
            int duration=(int)Math.Round(beat*beats);
            if(duration+2*radius+8>upper || bars==4 && upper>8*bar+2*radius+12) continue;
            int start=Math.Max(lower,duration+radius+5);
            var peaks=new List<int>();
            for(int i=start;i<=upper;i++)
                if(flux[i]>.022 && flux[i]>flux[i-1] && flux[i]>=flux[i+1]) peaks.Add(i);
            var tries=peaks.OrderByDescending(i=>flux[i]+.00004*i).Take(90).ToArray();
            if(tries.Length<5) tries=Enumerable.Range(0,22).Select(k=>start+(upper-start)*k/21).Distinct().ToArray();
            foreach(int exit in tries)
            {
                int distance=Math.Min(12,(int)(beat*.19));
                int entry=exit-duration;
                double mismatch=double.MaxValue;
                for(int d=-distance;d<=distance;d++)
                {
                    int j=exit-duration+d;
                    if(j<=radius+4) continue;
                    double cost=Overlap(exit,j)+.007*Math.Abs(d);
                    if(cost<mismatch) {mismatch=cost;entry=j;}
                }
                double quiet=1,sub=1;
                for(int k=entry;k+bar<=exit;k+=bar)
                {
                    quiet=Math.Min(quiet,(.003+Rms(power,k,k+bar))/(.003+baseLevel));
                    sub=Math.Min(sub,(.01+Rms(bass,k,k+bar))/(.01+baseBass));
                }
                double endPower=Rms(power,exit-radius,exit),startPower=Rms(power,entry,entry+radius);
                double jump=Math.Abs(Math.Log((.004+endPower)/(.004+startPower)));
                double anchor=Math.Min(.42,Math.Min(flux[exit],flux[entry]));
                double rating=1.45*quiet+.76*sub+anchor-1.6*mismatch-1.3*jump-
                    (tail-exit)*.00050+(bars==16?.21:bars==8?.10:0);
                // Score the actual splice before the kick, not just the
                // beat it leads into. Also prefer a less vocal loop body.
                int x=origin+exit*Step,y=origin+entry*Step;
                int splice=(pulse?Hz/32:Hz/5)/2+Hz/32;
                var phrases=song.Phrases;
                double cut=phrases.Crossing(x-splice,limit)+phrases.Crossing(y-splice,limit);
                rating-=2.25*cut+.60*phrases.Occupancy(y,x,limit);
                candidates.Add(new(x,y,beats,rating));
            }
        }
        if(candidates.Count==0) return null;
        // Land just BEFORE the matched attack. Correlate both channels with
        // one common offset and a second, wider window for sustained bass.
        int size=pulse?Hz/32:Hz/5;
        int lead=size+Hz/32;
        double best=double.NegativeInfinity,rho=0;
        Candidate chosen=default;
        int delta=0;
        foreach(var c in candidates.OrderByDescending(c=>c.Score).Take(10))
        {
            int x=c.Exit-lead,y=c.Start-lead;
            if(x<size || y<size) continue;
            double score=double.NegativeInfinity,match=0;
            int offset=0;
            void Examine(int d,int stride)
            {
                double ab=0,aa=0,bb=0;
                for(int k=-size/2;k<size;k+=stride)
                {
                    int i=2*(x+k),j=2*(y+k+d);
                    float al=pcm[i],ar=pcm[i+1],bl=pcm[j],br=pcm[j+1];
                    ab+=al*bl+ar*br; aa+=al*al+ar*ar; bb+=bl*bl+br*br;
                }
                double correlation=ab/Math.Sqrt(1e-16+aa*bb);
                double value=2*ab/(.0001+aa+bb)-.00016*Math.Abs(d);
                if(value>score) {score=value;offset=d;match=correlation;}
            }
            for(int d=-324;d<=324;d+=9) Examine(d,Math.Max(9,size/180));
            int centre=offset;
            score=double.NegativeInfinity;
            for(int d=centre-9;d<=centre+9;d++) Examine(d,Math.Max(1,size/900));
            double rating=c.Score+.94*score;
            if(rating<=best) continue;
            best=rating;chosen=c;delta=offset;rho=Math.Clamp(match,0,1);
        }
        if(!double.IsFinite(best)) return null;
        int from=chosen.Exit-lead,to=chosen.Start-lead+delta;
        var seam=new float[size*2];
        for(int k=0;k<size;k++)
        {
            double t=k/(size-1d); t=t*t*(3-2*t);
            // A correlated splice must not receive a +3 dB equal-power bump.
            double gain=1/Math.Sqrt((1-t)*(1-t)+t*t+2*rho*t*(1-t));
            for(int c=0;c<2;c++) seam[2*k+c]=(float)(gain*((1-t)*pcm[2*(from+k)+c]+t*pcm[2*(to+k)+c]));
        }
        return new(from,to,Move.Repeat,chosen.Beats,seam,1,0,$"stereo correlation {rho:F2}");
    }
}
