namespace Nightwave;

// Offline 48 kHz finishing for complete takes. Never run on the playback
// thread. A few milliseconds of envelope data per block replace a second
// track-sized copy of the signal.
internal static class AudioMaster
{
    const int Block = Song.Hz / 200; // 5 ms
    const int Radius = 8;

    // Symmetric, Hamming-windowed FIR, 5–13 kHz. Subtract only a fraction of
    // this band when it dominates a passage. The symmetric taps introduce
    // no time shift and preserve stereo phase and the original frame count.
    static float Presence(float[] x, int p, int c) =>
          .35153948f * x[p]
        + .12396684f * (x[p-c] + x[p+c])
        - .17787394f * (x[p-2*c] + x[p+2*c])
        - .14804831f * (x[p-3*c] + x[p+3*c])
        + .02257622f * (x[p-5*c] + x[p+5*c])
        + .00211078f * (x[p-7*c] + x[p+7*c])
        + .00581442f * (x[p-8*c] + x[p+8*c]);

    static float Ramp(float x)
    {
        x = Math.Clamp(x,0,1);
        return x*x*(3-2*x);
    }

    // Each boundary must protect BOTH adjacent blocks. Anticipate peaks
    // and recover smoothly, instead of reshaping individual sample peaks.
    static void Smooth(float[] cuts, float tail)
    {
        for (int i=cuts.Length-1; i>0; --i) cuts[i] = Math.Max(cuts[i],cuts[i-1]);
        for (int i=cuts.Length-2; i>=0; --i) cuts[i] = Math.Max(cuts[i],cuts[i+1]*.56f);
        for (int i=1; i<cuts.Length; ++i) cuts[i] = Math.Max(cuts[i],cuts[i-1]*tail);
    }

    // Affected Flash renders carry amplitude modulation that repeats on
    // the 1,920-sample latent grid. Estimate it afresh on each song. Only
    // compensate the upper band if disjoint sets of frames agree. The slow
    // envelope (including ordinary kicks) and the stereo balance stay intact.
    const int Period = Song.Hz / 25, Bin = 12, Bins = Period/Bin, Half = 16;
    static ReadOnlySpan<float> UpperTaps => [
        .50482810f, .16936199f,-.22029205f,-.12446748f,-.00009449f,-.06928319f,
       -.05159879f, .01641101f,-.00224884f,-.00781032f, .01740622f, .00964300f,
        .00007022f, .00562898f, .00333466f,-.00112903f, .00033134f
    ];

    // Symmetric 33-tap windowed sinc at 3–15.1 kHz. Centered so the
    // correction has exactly the same phase as the measurement.
    static float Upper(float[] data,int p)
    {
        var h=UpperTaps;
        float x=data[p]*h[0];
        for (int j=1;j<h.Length;j++) x+=h[j]*(data[p-2*j]+data[p+2*j]);
        return x;
    }

    internal static bool ReduceGrid(float[] data)
    {
        int cycles=data.Length/(Period*2);
        if (cycles<300) return false;
        Span<float> sums=stackalloc float[2*Bins], frame=stackalloc float[Bins];
        sums.Clear();
        int even=0, odd=0;
        // Bound analysis to two minutes, distributed across long tracks.
        int sample=Math.Min(3000,cycles-2);
        for (int n=0;n<sample;n++)
        {
            int p=(1+n*(cycles-2)/sample)*Period*2;
            float total=0;
            for (int i=0;i<Bins;i++)
            {
                float energy=0;
                for (int k=0;k<2*Bin;k++,p++) { float x=Upper(data,p); energy+=x*x; }
                total+=frame[i]=MathF.Sqrt(energy/(2*Bin));
            }
            if (total<.002f*Bins) continue;
            int offset=(n%2)*Bins;
            if (offset==0) even++; else odd++;
            for (int i=0;i<Bins;i++) sums[i+offset]+=frame[i]*(Bins/total);
        }
        if (Math.Min(even,odd)<80) return false;
        double xx=0,yy=0,xy=0;
        for (int i=0;i<Bins;i++)
        {
            float a=sums[i]/even-1, b=sums[i+Bins]/odd-1;
            xx+=a*a; yy+=b*b; xy+=a*b;
            frame[i]=(a+b)*.5f;
        }
        if (xy<=.78*Math.Sqrt(xx*yy)) return false;
        Span<float> correction=stackalloc float[Bins];
        double strength=0;
        for (int i=0;i<Bins;i++)
        {
            float mean=0;
            for (int k=-18;k<=18;k++) mean+=frame[(i+k+Bins)%Bins];
            float ripple=frame[i]-mean/37;
            strength+=ripple*ripple;
            correction[i]=Math.Clamp(1.1f*ripple/Math.Max(.5f,1+ripple),-.15f,.15f);
        }
        if (Math.Sqrt(strength/Bins) is <.027 or >.17) return false;
        // Interpolate the measured cell centers around the wrap point.
        Span<float> curve=stackalloc float[Period];
        for (int i=0;i<Period;i++)
        {
            float x=(i-(Bin-1)*.5f)/Bin;
            int index=(int)MathF.Floor(x);
            float left=correction[(index+Bins)%Bins];
            curve[i]=left+(correction[(index+1)%Bins]-left)*(x-index);
        }
        Span<float> delay=stackalloc float[2*Half];
        for (int p=delay.Length; p<data.Length-delay.Length;p++)
        {
            float corrected=data[p]-curve[p/2%Period]*Upper(data,p);
            if (p>=delay.Length*2) data[p-delay.Length]=delay[p%delay.Length];
            delay[p%delay.Length]=corrected;
        }
        for(int p=data.Length-2*delay.Length;p<data.Length-delay.Length;p++)
            data[p]=delay[p%delay.Length];
        return true;
    }

    internal static void Process(float[] data, int channels)
    {
        if (channels is not (1 or 2) || data.Length % channels != 0)
            throw new ArgumentException("Expected interleaved mono or stereo.");
        if (channels == 2) ReduceGrid(data);
        int frames = data.Length / channels;
        int count = (frames + Block-1)/Block;
        var cuts = new float[count+1];
        bool voice = channels == 1;
        // Ignore silence. A bright mix under a loud kick and a breath in a
        // quiet phrase need different treatment. Link detection across ears.
        for (int i=0; i<count; ++i)
        {
            int begin = Math.Max(Radius,i*Block)*channels;
            int end = Math.Min(frames-Radius,(i+1)*Block)*channels;
            float total = 0, bright = 0;
            for (int p=begin; p<end; p++)
            {
                float value = Presence(data,p,channels);
                total += data[p]*data[p];
                bright += value*value;
            }
            if (total<1e-8f || end<=begin) continue;
            float rms = MathF.Sqrt(bright/(end-begin));
            float fraction = MathF.Sqrt(bright/total);
            cuts[i] = voice
                ? .46f * Ramp((fraction-.24f)/.45f) * Ramp((rms-.003f)/.011f)
                : .33f * Ramp((fraction-.30f)/.43f) * Ramp((rms-.006f)/.019f);
        }
        Smooth(cuts,.84f);

        // Hold the unfiltered neighbours for the centered FIR in a ring.
        // The second pass also measures the *resulting* peaks for headroom.
        Span<float> delay = stackalloc float[(Radius+1)*2];
        float limit = voice ? .62f : .82f;
        for (int i=0; i<count; ++i)
        {
            float cut = cuts[i], step = (cuts[i+1]-cut)/Block, peak = 0;
            int end = Math.Min(frames,(i+1)*Block);
            for (int f=i*Block; f<end; f++,cut+=step)
            {
                int p = f*channels;
                for (int ch=0; ch<channels; ch++,p++)
                {
                    float sample = data[p];
                    if (cut>1e-5f && f>=Radius && f<frames-Radius)
                        sample -= cut*Presence(data,p,channels);
                    peak = Math.Max(peak, Math.Abs(sample));
                    int old = p-delay.Length;
                    if (old>=0) data[old]=delay[p%delay.Length];
                    delay[p%delay.Length]=sample;
                }
            }
            cuts[i]=peak>limit ? 1-limit/peak : 0;
        }
        for (int p=Math.Max(0,data.Length-delay.Length); p<data.Length; p++)
            data[p]=delay[p%delay.Length];
        cuts[count]=0;
        Smooth(cuts,.91f);
        for (int i=0; i<count; i++)
        {
            if (cuts[i]<1e-6f && cuts[i+1]<1e-6f) continue;
            int end = Math.Min(frames,(i+1)*Block);
            for (int f=i*Block; f<end; f++)
            {
                float gain = 1-cuts[i]-(cuts[i+1]-cuts[i])*Ramp((f-i*Block)/(float)Block);
                data[f*channels]*=gain;
                if (!voice) data[f*channels+1]*=gain;
            }
        }
    }
}
