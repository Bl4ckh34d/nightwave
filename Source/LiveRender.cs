using System.Buffers;

namespace Nightwave;

// The same EQ, envelopes, echo and input gain are used by the audition
// and by the production bounce. Only the winner needs a full-rate warp.
internal static partial class LiveRender
{
    const int Hz=Song.Hz;
    // Render a short stretch of the untouched incoming signal at the end.
    // The broadcast can then leave the pre-render without a filter tail.
    internal const int NativeTail=Hz/20;
    internal static int CarryFade(double beat)=>(int)Math.Clamp(1.7*beat,.6*Hz,1.15*Hz);
    const int Stride=6; // 8 kHz stereo for ranking, 48 kHz for the broadcast.

    internal static double Listen(Pairing pair,float[] a,float[] b,CancellationToken stop)
    {
        int frames=pair.Frames/Stride;
        float[] raw=ArrayPool<float>.Shared.Rent(2*frames);
        try
        {
            Mix(pair,a,b,raw,Stride,null,stop);
            double window=pair.B.Beat/Stride;
            double peak=0,bad=0,bassHole=0,total=0,leak=0,last=pair.A.Level,lastBass=pair.A.Bass;
            int windows=0;
            float ll=0,lr=0;
            for(int start=0;start<frames;start=(int)Math.Round(windows*window))
            {
                int end=Math.Min(frames,(int)Math.Round((windows+1)*window));
                if(end-start<window*.38) break;
                double sum=0,sub=0;
                for(int j=start;j<end;j++)
                {
                    float l=raw[j*2],r=raw[j*2+1];
                    ll+=.123f*(l-ll);lr+=.123f*(r-lr);
                    sub+=ll*ll+lr*lr;
                    sum+=l*l+r*r;
                    peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));
                    if(Math.Abs(l)>.82 || Math.Abs(r)>.82) leak++;
                }
                double rms=Math.Sqrt(sum/(2*(end-start))),bass=Math.Sqrt(sub/(2*(end-start)));
                double at=(start+end)*.5/frames;
                double target=pair.A.Level*(1-at)+pair.B.Level*pair.Gain*at;
                double expectedBass=Math.Min(pair.A.Bass,pair.B.Bass);
                // Judge runs of weak beats, overload and large jumps. Individual
                // silent offbeats are normal and do not count as a breakdown.
                double ratio=(.005+rms)/(.005+target);
                bad+=Math.Max(0,Math.Abs(Math.Log(ratio))-.49);
                if(windows%2==1)
                {
                    double body=(rms+last)/2;
                    bad+=2*Math.Max(0,.72-body/(target+.001));
                    if(expectedBass>.015) bassHole+=Math.Max(0,.52-(bass+lastBass)*.5/expectedBass);
                }
                total+=rms;
                last=rms;lastBass=bass;
                windows++;
            }
            double mean=total/Math.Max(1,windows);
            double avg=(pair.A.Level+pair.B.Level*pair.Gain)*.5;
            double shift=Math.Abs(Math.Log((mean+.01)/(avg+.01)));
            return Landing(pair,a,b,raw,frames)+1.45*shift+(2*bad+4*bassHole)/Math.Max(1,windows)+
                1.6*Math.Max(0,peak-.92)+18*leak/frames;
        }
        finally {ArrayPool<float>.Shared.Return(raw);}
    }

    // Short cuts and long pre-rolls can have almost identical average
    // levels while the actual bass exchange still jolts the listener.
    // Include native music before and after the render in this comparison.
    static double Landing(Pairing pair,float[] a,float[] b,float[] mix,int length)
    {
        int centre=pair.Kind switch
        {
            Move.Lift=>(int)((pair.Beats-4)*pair.B.Beat/Stride),
            Move.Flow or Move.BassSwap or Move.Dissolve=>length/2,
            _=>0
        };
        int bar=(int)Math.Min(2.3*Hz/Stride,4*pair.B.Beat/Stride);
        (double Rms,double Bass) Measure(int begin)
        {
            double power=0,bass=0;
            float l=0,r=0;
            for(int n=begin;n<begin+bar;n++)
            {
                int pos=n*Stride;
                var data=n<0 ? a : n>=length ? b : mix;
                int index=n<0 ? pair.A.Frame+pos : n>=length ? pair.B.Frame+pos : n;
                float gain=n>=length ? EntryLevel.At(pair.Gain,pos,pair.Frames,pair.Recovery) : 1;
                float x=data[2*index]*gain,y=data[2*index+1]*gain;
                l+=.11f*(x-l); r+=.11f*(y-r);
                power+=x*x+y*y;
                bass+=l*l+r*r;
            }
            return (Math.Sqrt(power/(bar*2)),Math.Sqrt(bass/(bar*2)));
        }
        // Put the switch kick inside the second window. A few samples
        // of phase error must not put half its energy in each comparison.
        centre-=Math.Min(bar/8,Hz/(Stride*6));
        var before=Measure(centre-bar);
        var after=Measure(centre);
        if(pair.A.Drop && pair.B.Drop && pair.Kind is Move.Drop or Move.Cut or Move.Lift)
            before=(Math.Max(before.Rms,pair.A.Level),Math.Max(before.Bass,pair.A.Bass));
        double Difference(double x,double y,double allowed)
        {
            double gap=Math.Log((y+.005)/(x+.005));
            return Math.Max(0,Math.Abs(gap)-allowed)*(gap<0?1.4:1);
        }
        return 1.62*Difference(before.Rms,after.Rms,.115)+.82*Difference(before.Bass,after.Bass,.20);
    }

    internal static float[] Print(Pairing p,float[] a,float[] b,CancellationToken stop)
    {
        var destination=new float[p.Frames*2];
        float[]? warp=null;
        try
        {
            if(p.Stretch)
            {
                warp=ArrayPool<float>.Shared.Rent(p.Frames*2);
                Align(a,p.A.Frame,p.A.Beat,p.B.Beat,p.Frames,warp,stop);
            }
            Mix(p,a,b,destination,1,warp,stop);
            if(!destination.All(float.IsFinite)) throw new InvalidDataException("Non-finite set mix");
            return destination;
        }
        finally {if(warp!=null) ArrayPool<float>.Shared.Return(warp);}
    }

    // Stereo WSOLA. Keep samples at their original pitch. The clocks dictate
    // the target hop, correlation chooses a shared splice for both channels.
    // Re-anchor before every transient so drift cannot accumulate over 32 bars.
    internal static void Align(float[] input,int start,double srcBeat,double dstBeat,int count,
        float[] output,CancellationToken stop,TempoRamp? ramp=null)
    {
        const int hop=1920, seam=624, search=348;
        int written=0;
        for(int n=0;written<count;n++)
        {
            stop.ThrowIfCancellationRequested();
            int one=ramp?.At(n)??(int)Math.Round(dstBeat*n);
            int next=Math.Min(count,ramp?.At(n+1)??(int)Math.Round(dstBeat*(n+1)));
            for(int pos=one;pos<next;pos+=hop)
            {
                int end=Math.Min(next,pos+hop);
                if(next-end<seam*2) end=next;
                int overlap=pos==0?0:seam;
                double phase=pos==one ? n : ramp?.Phase(pos)??pos/dstBeat;
                int want=start+(int)Math.Round(phase*srcBeat)-overlap;
                int selected=want;
                if(overlap!=0 && pos!=one)
                {
                    double best=double.NegativeInfinity;
                    void Consider(int delta,int stride)
                    {
                        double ab=0,aa=0,bb=0;
                        for(int j=0;j<seam;j+=stride)
                        {
                            int from=(pos-seam+j)*2,to=(want+delta+j)*2;
                            double x=output[from],y=input[to],xx=output[from+1],yy=input[to+1];
                            ab+=x*y+xx*yy; aa+=x*x+xx*xx; bb+=y*y+yy*yy;
                        }
                        double value=ab/Math.Sqrt(aa*bb+1e-12)-.07*Math.Abs(delta)/search;
                        if(value>best){best=value;selected=want+delta;}
                    }
                    for(int d=-search;d<=search;d+=6) Consider(d,12);
                    int round=selected-want;best=double.NegativeInfinity;
                    for(int d=round-5;d<=round+5;d++) Consider(d,3);
                }
                for(int j=0;j<overlap;j++)
                {
                    float t=j/(float)overlap;t=t*t*(3-2*t);
                    int dst=(pos-overlap+j)*2,src=(selected+j)*2;
                    output[dst]+=(input[src]-output[dst])*t;
                    output[dst+1]+=(input[src+1]-output[dst+1])*t;
                }
                Array.Copy(input,2*(selected+overlap),output,2*pos,2*(end-pos));
                written=end;
                if(end==next) break;
            }
        }
    }

    struct Filter
    {
        float sub,body,echoLow,echoTop;
        internal float Band(float x,float lo,float mid,float air,float bass,float top)
        {
            sub+=bass*(x-sub);
            body+=top*(x-body);
            return sub*lo+(body-sub)*mid+(x-body)*air;
        }
        internal float Echo(float input,float bass,float top)
        {
            echoLow+=bass*(input-echoLow);
            echoTop+=top*(input-echoTop);
            return echoTop-echoLow;
        }
    }
    static float Curve(float x)
    {
        x=Math.Clamp(x,0,1);
        return x*x*(3-2*x);
    }
    static float Power(float x)=>MathF.Sin(MathF.PI*.5f*x);

    static void Mix(Pairing p,float[] a,float[] b,float[] output,int step,float[]? warped,CancellationToken token)
    {
        int start=p.A.Frame,entry=p.B.Frame;
        int length=p.Frames/step;
        float bass=1-MathF.Exp(-2*MathF.PI*148*step/Hz);
        float top=1-MathF.Exp(-2*MathF.PI*2400*step/Hz);
        Filter al=default,ar=default,bl=default,br=default;
        float[]? filtered=null;
        int delay=Math.Max(1,(int)Math.Round(p.B.Beat*.75));
        bool echo=p.Kind==Move.Echo;
        int finish=p.Frames-NativeTail;
        int carryFade=CarryFade(p.B.Beat);
        float liftFade=(float)Math.Clamp((p.A.Lead>.72 && p.B.Lead<.62 ? 2.4 : 1.8)*p.B.Beat,
            .65*Hz,Math.Min(1.3*Hz,4*p.B.Beat-NativeTail));
        if(echo) filtered=ArrayPool<float>.Shared.Rent(2*(delay/step+2));
        try
        {
            for(int i=0;i<length;i++)
            {
                if((i&16383)==0) token.ThrowIfCancellationRequested();
                int at=i*step;
                float gain=EntryLevel.At(p.Gain,at,p.Frames,p.Recovery);
                int dst=2*(entry+at);
                float Get(float[] pcm,int k)
                {
                    if(step==1) return pcm[k];
                    return (pcm[k]+pcm[k+2]+pcm[k+4]+pcm[k+6]+pcm[k+8]+pcm[k+10])/6f;
                }
                if(at>=finish)
                {
                    output[i*2]=Get(b,dst)*gain;
                    output[i*2+1]=Get(b,dst+1)*gain;
                    continue;
                }
                float t=at/(float)finish;
                float sub,mid,air,feedback=0;
                if(p.Kind==Move.Carry)
                {
                    float end=Curve((at-p.Release)/(float)Math.Min(carryFade,finish-p.Release));
                    sub=Curve(at/(Hz*.010f));
                    mid=.12f*Curve(at/(Hz*.12f))+.88f*end;
                    air=.64f*Curve(at/(Hz*.10f))+.36f*end;
                }
                else if(p.Kind==Move.Lift)
                {
                    float landing=(float)(p.Frames-4*p.B.Beat);
                    float local=at-landing;
                    sub=Curve((local+.084f*Hz)/(.081f*Hz));
                    mid=.09f*Curve(at/landing)+.91f*Curve((local+.32f*liftFade)/liftFade);
                    air=.58f*Curve(at/landing)+.42f*Curve(local/(finish-landing));
                }
                else if(p.Stretch)
                {
                    sub=Curve((at-p.Frames*.5f+Hz*.13f)/(Hz*.12f));
                    mid=Curve((t-.23f)/.54f);
                    air=Curve((t-.015f)/.96f);
                }
                else if(p.Kind==Move.Dissolve)
                {
                    mid=air=Curve(t);sub=Curve((t-.34f)/.32f);
                }
                else
                {
                    // Start almost exactly on the new attack. A full beat of
                    // overlapping kicks would make an uncertain cut worse.
                    sub=Curve(at/(Hz*.006f));
                    mid=Curve(at/(Hz*(p.Kind==Move.Drop?.11f:.032f)));
                    air=Curve(at/(Hz*(p.Kind==Move.Drop?.32f:.055f)));
                    if(echo) feedback=.22f*(1-t)*(1-t);
                }
                float midA=Power(1-mid),midB=Power(mid);
                float airA=Power(1-air),airB=Power(air);
                float bodyPad=1-.14f*midA*midB;
                int src=2*(start+(p.Stretch?(int)Math.Round(at*p.A.Beat/p.B.Beat):at));
                float Channel(int ch,ref Filter x,ref Filter y)
                {
                    float old=warped==null?Get(a,src+ch):warped[i*2+ch];
                    float fresh=Get(b,dst+ch)*gain;
                    if(p.Kind==Move.Cut)
                    {
                        // Only de-click the attack. No gain adjustment or
                        // spectral pre-roll of the outgoing signal.
                        float join=Curve(at/(Hz*.005f));
                        return old*(1-join)+fresh*join;
                    }
                    float mix=x.Band(old,1-sub,midA*bodyPad,airA,bass,top)+y.Band(fresh,sub,midB*bodyPad,airB,bass,top);
                    if(filtered!=null)
                    {
                        int loop=i%Math.Max(1,delay/step);
                        int k=2*loop+ch;
                        if(i<delay/step)
                            filtered[k]=x.Echo(Get(a,2*(start-delay+i*step)+ch),bass*1.36f,top*.72f);
                        float taper=Math.Min(1,Math.Min(loop,delay/step-loop)*step/(Hz*.009f));
                        mix+=filtered[k]*feedback*taper;
                    }
                    return mix;
                }
                output[i*2]=Channel(0,ref al,ref bl);
                output[i*2+1]=Channel(1,ref ar,ref br);
            }
        }
        finally {if(filtered!=null) ArrayPool<float>.Shared.Return(filtered);}
    }
}
