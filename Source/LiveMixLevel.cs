namespace Nightwave;

// Off-thread automation for the rendered overlap AND its return to the
// incoming deck. The ordinary deck match alone can't see summed energy.
internal sealed class MixLevel(int bar,float[] gains)
{
    // Short symmetric ramps straddle real bar lines. Neither the entry to
    // the render nor the last sample of the render resets the gain.
    internal int Bar=>bar;
    internal float[] Values=>gains;
    internal int End => gains.Length*bar;
    internal float At(int frame)
    {
        if(frame<=0 || frame>=End) return 1;
        int n=frame/bar, pos=frame-n*bar;
        int radius=bar/8;
        float x=gains[n],y;
        float t;
        if(pos<radius)
        {
            y=x;
            x=n==0?1:gains[n-1];
            t=n==0 ? pos/(float)radius : .5f+.5f*pos/radius;
        }
        else if(bar-pos<=radius)
        {
            y=n+1==gains.Length?1:gains[n+1];
            t=n+1==gains.Length?1-(bar-pos)/(float)radius:.5f-.5f*(bar-pos)/radius;
        }
        else return x;
        return x+(y-x)*t*t*(3-2*t);
    }

    // 48 kHz K weighting, both channels. Retain filter memory across
    // the render boundary. Only differences in energy are needed here.
    struct Channel
    {
        double a,b,c,d;
        public double Energy(double sample)
        {
            double y=1.53512486*sample+a;
            a=-2.69169619*sample+1.69065929*y+b;
            b=1.19839281*sample-.73248077*y;
            double z=y+c;
            c=-2*y+1.99004745*z+d;
            d=y-.99007225*z;
            return z*z;
        }
    }

    internal static MixLevel? Plan(SetBlend mix,LiveDeck old,LiveDeck next,double beforeBeat,double afterBeat,CancellationToken ct)
    {
        int length=mix.Audio.Length/2, bar=(int)Math.Round(4*afterBeat), prior=(int)Math.Round(4*beforeBeat);
        if(bar<=0 || prior<=0 || mix.From<prior*4) return null;
        int count=Math.Min(next.Available-mix.Entry,length+6*bar)/bar;
        if(count<1) return null;
        int blocks=(int)Math.Ceiling(length/(double)bar);
        Channel left=default,right=default;
        double peak=0;
        double Db(int start,int span)
        {
            double sum=0;
            for(int t=start;t<start+span;t++)
            {
                bool native=t>=length;
                var samples=t<0 ? old.Song.Pcm : native ? next.Song.Pcm : mix.Audio;
                int k=2*(t+(t<0 ? mix.From : native ? mix.Entry : 0));
                double gain=native ? EntryLevel.At(mix.Gain,t,length,mix.Recovery) : 1;
                double l=samples[k]*gain,r=samples[k+1]*gain;
                peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));
                sum+=left.Energy(l)+right.Energy(r);
            }
            return 10*Math.Log10(Math.Max(1e-12,sum/span));
        }
        Span<double> lead=stackalloc double[4];
        for(int i=-4;i<0;i++) lead[i+4]=Db(i*prior,prior);
        double last=lead[^1];
        lead.Sort();
        // Quiet pickups are not a suitable target for the next drop.
        double reference=lead[2];
        // The bar at the boundary takes precedence when the build has
        // already risen above its average. Avoid turning a rise into a dip.
        if(last>=reference-1.8) reference=.15*reference+.85*last;
        if(reference< -42 || !double.IsFinite(reference)) return null;
        var levels=new double[count];
        var peaks=new double[count];
        for(int i=0;i<count;i++)
        {
            ct.ThrowIfCancellationRequested();
            peak=0;
            levels[i]=Db(i*bar,bar);
            peaks[i]=peak;
        }
        double body=reference;
        if(count>=blocks+3)
        {
            var tail=levels.AsSpan(blocks+1).ToArray();
            Array.Sort(tail);
            body=Math.Clamp(tail[tail.Length/2],reference-1.5,reference+1.5);
        }
        var db=new double[count+4];
        for(int i=0;i<count;i++)
        {
            double target=reference+(body-reference)*Math.Min(1,i/(double)Math.Max(4,blocks));
            double excess=levels[i]-target;
            // Correct excess over a bar, leaving individual transients intact.
            if(excess>.8) db[i]=-Math.Min(5.5,excess-.65);
            if(i>0 && i+1<count && i<blocks-1 && excess is <-1.6 and >-4 &&
                levels[i-1]>target-2 && levels[i+1]>target-2)
                db[i]=Math.Min(1.3,-excess-1);
        }
        // A distant peak can prevent the deck-wide match from lifting even
        // the first bar. Use local stereo headroom when the new groove stays
        // consistently softer. Ignore breaks and single quiet pickups.
        int land=mix.Kind switch {
            Move.Lift or Move.Ramp => Math.Max(0,blocks-1),
            Move.Flow or Move.BassSwap or Move.Dissolve => blocks/2,
            _=>0
        };
        if(land+2<count && last>=reference-2 && levels[land]<reference-2 &&
            levels[land+1]<reference-2 && levels[land+2]<reference-1.5)
        {
            double deficit=reference-levels[land];
            if(deficit<8 && Math.Abs(levels[land+1]-levels[land])<2.4)
            {
                double correction=Math.Min(3.6,deficit-1);
                for(int i=land;i<count;i++)
                {
                    double available=Math.Max(0,reference-levels[i]-1);
                    double lift=Math.Min(available,correction*Math.Min(1,(count-i)/3d));
                    if(lift<=0) break;
                    db[i]=Math.Max(db[i],lift);
                }
            }
        }
        // Include both sides of the interpolation in each peak check.
        for(int i=0;i<count;i++)
        {
            if(db[i]<=0) continue;
            double head=peaks[i];
            if(i>0) head=Math.Max(head,peaks[i-1]);
            if(i+1<count) head=Math.Max(head,peaks[i+1]);
            db[i]=Math.Min(db[i],Math.Max(0,20*Math.Log10(.79/Math.Max(.001,head))));
        }
        if(db.All(x=>x==0)) return null;
        // Constrain the release after a hot bar. No one-frame jump at the
        // end of the overlap, even when the first native bar is the loudest.
        for(int i=1;i<db.Length;i++) db[i]=Math.Min(db[i],db[i-1]+3.5);
        for(int i=db.Length-2;i>=0;i--) db[i]=Math.Min(db[i],db[i+1]+3.25);
        return new(bar,Array.ConvertAll(db,d=>(float)Math.Pow(10,d/20)));
    }
}
