using System.Buffers;

namespace Nightwave;

// Linear in BPM, not in seconds per beat. Integrate the common clock once
// for each WSOLA grain. Its inverse pins both decks to identical attacks.
internal readonly record struct TempoRamp(double A,double B)
{
    internal const int Beats=8;
    internal int Frames=>(int)Math.Round(2*Beats*A*B/(A+B));
    internal double Phase(int position)
    {
        if(position>=Frames) return Beats+(position-Frames)/B;
        double u=(double)position/Frames;
        return Beats*u*(2*B+(A-B)*u)/(A+B);
    }
    internal int At(int beat)=>At((double)beat);
    internal int At(double beat)
    {
        if(beat>=Beats) return Frames+(int)Math.Round((beat-Beats)*B);
        double p=(double)beat/Beats;
        return (int)Math.Round(Frames*p*(A+B)/(B+Math.Sqrt(B*B+(A*A-B*B)*p)));
    }
    internal bool Safe=>Math.Max(A/B,B/A)<=1.08;
}

internal static partial class LiveRender
{
    // If a phrase is still singing over the chosen downbeat, carry the
    // outgoing voice instead of cutting it short to make room for a pickup.
    // After eight beats the new source can be read at its original rate.
    internal static SetBlend? RampedBlend(Pairing p,LiveDeck old,LiveDeck next,CancellationToken token)
    {
        var clock=new TempoRamp(p.A.Beat,p.B.Beat);
        if(!p.Stretch || !clock.Safe) return null;
        int beats=Math.Max(TempoRamp.Beats,p.Beats);
        int length=clock.At(beats);
        int native=p.B.Frame+(int)Math.Round(TempoRamp.Beats*p.B.Beat);
        int entry=native-clock.Frames;
        if(entry<0 || entry+length+Hz/10>p.B.Limit ||
            p.A.Frame+beats*p.A.Beat+Hz/10>p.A.Limit) return null;
        var a=old.Song.Pcm;
        var b=next.Song.Pcm;
        var output=new float[2*length];
        var warped=ArrayPool<float>.Shared.Rent(2*length);
        var fresh=ArrayPool<float>.Shared.Rent(2*length);
        try
        {
            Align(a,p.A.Frame,p.A.Beat,p.B.Beat,length,warped,token,clock);
            Align(b,p.B.Frame,p.B.Beat,p.B.Beat,clock.Frames,fresh,token,clock);
            for(int i=clock.Frames-Hz/50;i<clock.Frames;i++)
            {
                float nativeMix=1-Curve((clock.Frames-i-1)/(Hz*.02f));
                for(int k=i*2;k<i*2+2;k++)
                    fresh[k]+=(b[2*entry+k]-fresh[k])*nativeMix;
            }
            Array.Copy(b,2*native,fresh,2*clock.Frames,2*(length-clock.Frames));
            var sync=p with {B=p.B with {Frame=0},Frames=length,Beats=beats,
                Release=clock.At(p.Release/p.B.Beat),Recovery=EntryLevel.End(length,p.B.Beat)};
            Mix(sync,a,fresh,output,1,warped,token);
            if(!output.All(float.IsFinite)) throw new InvalidDataException("Non-finite tempo transition");
            return new(p.A.Frame,entry,p.Kind,beats,output,p.Gain,sync.Recovery,
                $"two bars {60*Hz/p.A.Beat:F1} to {60*Hz/p.B.Beat:F1} BPM, {p.Kind}");
        }
        finally
        {
            ArrayPool<float>.Shared.Return(warped);
            ArrayPool<float>.Shared.Return(fresh);
        }
    }

    // Both measured downbeats are at the END of the pickup. The last
    // sample of the render adjoins the native incoming attack exactly.
    internal static SetBlend Ramp(Pairing p,LiveDeck old,LiveDeck next,CancellationToken token)
    {
        var clock=new TempoRamp(p.A.Beat,p.B.Beat);
        int length=clock.Frames;
        int from=p.A.Frame-(int)Math.Round(TempoRamp.Beats*p.A.Beat);
        int pickup=p.B.Frame-(int)Math.Round(TempoRamp.Beats*p.B.Beat);
        int entry=p.B.Frame-length;
        int recovery=EntryLevel.End(length,p.B.Beat);
        float gain=LiveDeck.Match(old,next,(p.A.Frame,p.A.Beat),(p.B.Frame,p.B.Beat),
            Math.Min(pickup,entry),recovery+Math.Abs(pickup-entry),p.B.Limit);
        var a=old.Song.Pcm;
        var b=next.Song.Pcm;
        var output=new float[2*length];
        var fresh=ArrayPool<float>.Shared.Rent(2*length);
        try
        {
            Align(a,from,p.A.Beat,p.A.Beat,length,output,token,clock);
            Align(b,pickup,p.B.Beat,p.B.Beat,length,fresh,token,clock);
            float bass=1-MathF.Exp(-2*MathF.PI*148/Hz),top=1-MathF.Exp(-2*MathF.PI*2400/Hz);
            Filter al=default,ar=default,bl=default,br=default;
            // Avoid thinning the outgoing groove if the pickup is a breakdown.
            bool sparse=next.Rms(pickup,p.B.Frame)<.44*p.B.Level;
            for(int i=0;i<length;i++)
            {
                if((i&8191)==0) token.ThrowIfCancellationRequested();
                int left=length-i-1;
                float t=i/(float)(length-1);
                float native=1-Curve(left/(Hz*.018f));
                float low=1-Curve(left/(Hz*.031f));
                float mid=sparse||p.B.Drop ? 1-Curve(left/(Hz*.126f)) : Curve((t-.35f)/.64f);
                float air=sparse ? .28f*Curve(t)+.72f*mid : Curve((t-.04f)/.92f);
                float body=1-.14f*Power(mid)*Power(1-mid);
                float Channel(int ch,ref Filter x,ref Filter y)
                {
                    int index=i*2+ch;
                    float dry=output[index],wet=fresh[index];
                    wet+=(b[entry*2+index]-wet)*native;
                    return x.Band(dry,1-low,Power(1-mid)*body,Power(1-air),bass,top)+
                        y.Band(wet*gain,low,Power(mid)*body,Power(air),bass,top);
                }
                output[2*i]=Channel(0,ref al,ref bl);
                output[2*i+1]=Channel(1,ref ar,ref br);
            }
            if(!output.All(float.IsFinite)) throw new InvalidDataException("Non-finite tempo ramp");
            return new(from,entry,Move.Ramp,TempoRamp.Beats,output,gain,recovery,
                $"two bars {60*Hz/p.A.Beat:F1} to {60*Hz/p.B.Beat:F1} BPM, drop {p.B.Drop}");
        }
        finally { ArrayPool<float>.Shared.Return(fresh); }
    }
}
