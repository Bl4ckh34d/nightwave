using NAudio.Dsp;

namespace Nightwave;

// A lead can be a voice, a synth or a guitar. Track sustained narrow-band
// energy independently of the kick grid and of the metadata supplied to ACE.
// The producer appends to this map before publishing the corresponding PCM.
internal sealed class PhraseMap
{
    const int Hz=Song.Hz, Step=Hz/50, Size=512, Decimate=8, Half=Size*Decimate/2;
    static readonly float[] Hann=Enumerable.Range(0,Size)
        .Select(i=>(float)FastFourierTransform.HannWindow(i,Size)/Decimate).ToArray();
    readonly float[] lead;
    int written;

    internal PhraseMap(int frames,bool streaming)
    {
        lead=new float[frames/Step+1];
        // Ordinary tracks only need the end covered by the standby loop.
        written=streaming ? 0 : Math.Max(0,lead.Length-100*Hz/Step);
    }

    internal void Scan(float[] pcm,int frames)
    {
        int end=Math.Max(0,(frames-Half)/Step);
        if(end<=written) return;
        var fft=new Complex[Size];
        Span<float> spectrum=stackalloc float[214];
        for(int n=Math.Max(written,3);n<end;n++)
        {
            int origin=(n*Step-Half)*2;
            for(int k=0;k<Size;k++)
            {
                int off=origin+2*k*Decimate;
                float left=0,right=0;
                for(int j=0;j<2*Decimate;j+=2)
                {
                    left+=pcm[off+j];
                    right+=pcm[off+j+1];
                }
                fft[k].X=left*Hann[k];
                fft[k].Y=right*Hann[k];
            }
            // One complex transform for both stereo channels. Summing
            // mirrored bin powers protects even an out-of-phase stereo lead.
            FastFourierTransform.FFT(true,9,fft);
            float energy=0,peak=0;
            for(int k=16;k<=211;k++)
            {
                var a=fft[k]; var b=fft[Size-k];
                float power=(a.X*a.X+a.Y*a.Y+b.X*b.X+b.Y*b.Y)*.25f;
                spectrum[k]=power;
                energy+=power;
                if(k>=18) peak=Math.Max(peak,power+spectrum[k-1]+spectrum[k-2]);
            }
            // At 6 kHz the band spans 188–2473 Hz. A pitched note keeps a
            // high share in a few adjacent bins. Snares and hats spread out.
            float rms=MathF.Sqrt(peak*(16f/3));
            float share=MathF.Sqrt(peak/(energy+1e-10f));
            lead[n]=Math.Clamp((rms-.013f)/.020f,0,1)*Math.Clamp((share-.30f)/.26f,0,1);
        }
        Volatile.Write(ref written,end);
    }

    float Activity(int start,int end,int limit)
    {
        start=Math.Max(0,start);
        end=Math.Min(end,limit);
        if(start>=end) return 0;
        float sum=0;
        for(int i=start;i<end;i++) sum+=lead[i];
        return sum/(end-start);
    }

    internal float Occupancy(int start,int end,int frames) =>
        Activity(start/Step,end/Step,Limit(frames));

    int Limit(int frames)=>Math.Min(Volatile.Read(ref written),(frames-Half)/Step);

    // Measure both sides, bridging short consonants and spaces between
    // notes. A real rest or the clear onset of a new phrase is safe.
    internal float Crossing(int frame,int frames)
    {
        int point=frame/Step,limit=Limit(frames);
        float left=Activity(point-16,point-2,limit);
        float right=Activity(point+2,point+16,limit);
        // Words can begin just ahead of the kick. A wide mean alone misses
        // the first syllable after a rest, or clips its tail on the other side.
        float pickup=Activity(point-5,point,limit);
        float tail=Activity(point,point+5,limit);
        float edge=Math.Max(Math.Min(pickup,right),Math.Min(left,tail));
        float across=Math.Max(Math.Min(left,right),.85f*edge);
        if(across<.16f) return 0;
        int quiet=0,longest=0;
        for(int i=Math.Max(0,point-9);i<Math.Min(limit,point+10);i++)
        {
            quiet=lead[i]<.19f ? quiet+1 : 0;
            longest=Math.Max(longest,quiet);
        }
        if(longest>=10) return 0;
        return Math.Clamp((across-.16f)/.56f,0,1);
    }

    // Find the first stable release of the foreground after a downbeat.
    // A single missing pitch frame never counts as the end of a phrase.
    internal int Release(int frame,int frames,int maxDuration)
    {
        int limit=Limit(frames);
        int origin=frame/Step,end=Math.Min(limit-14,origin+maxDuration/Step);
        for(int i=origin+4;i<end;i++)
        {
            if(Activity(i,i+10,limit)>.16f || Activity(i+5,i+14,limit)>.26f) continue;
            return i*Step-frame;
        }
        return 0;
    }
}
