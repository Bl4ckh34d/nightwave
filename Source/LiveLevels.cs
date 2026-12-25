namespace Nightwave;

internal sealed partial class LiveDeck
{
    // A typical active beat in four bars, ignoring brief gaps, final reverb
    // and isolated peaks. Measurements never read an unpublished decoder hop.
    double ProgramLevel(int from,int through,int limit)
    {
        int start=Math.Max(0,from)/Hop;
        int end=Math.Min(limit,through)/Hop;
        if(end-start<32) return 0;
        Span<double> beats=stackalloc double[16];
        double total=0;
        for(int k=0;k<beats.Length;k++)
        {
            int lo=start+(end-start)*k/16,hi=start+(end-start)*(k+1)/16;
            double sum=0;
            for(int n=lo;n<hi;n++) sum+=density[n];
            total+=beats[k]=sum/(hi-lo);
        }
        beats.Sort();
        return Math.Sqrt(Math.Max(beats[10],.5*total/16));
    }

    // Uses only the small 10 ms summaries produced by Publish, also when
    // the decoder was too late to prepare a complete mix.
    internal static float Match(LiveDeck old,LiveDeck next,(int Frame,double Beat) exit,
        (int Frame,double Beat) entry,int start,int recovery,int limit)
    {
        int span=(int)Math.Round(16*entry.Beat);
        double a=old.ProgramLevel(exit.Frame-(int)Math.Round(16*exit.Beat),exit.Frame,exit.Frame);
        double b=next.ProgramLevel(entry.Frame,entry.Frame+span,limit);
        if(a<.012 || b<.012) return 1;
        double difference=20*Math.Log10(a/b);
        if(Math.Abs(difference)<=1.25) return 1;
        // Preserve some natural contrast. Reduce by up to 6 dB or lift by
        // up to 4.5 dB when there is room on BOTH incoming channels.
        double db=Math.Clamp(difference-Math.CopySign(1.25,difference),-6,4.5);
        double gain=Math.Pow(10,db/20);
        if(gain>1)
        {
            int through=Math.Min(limit,start+recovery);
            float peak=0;
            for(int n=start/Hop;n<through/Hop;n++) peak=Math.Max(peak,next.peaks[n]);
            gain=Math.Min(gain,Math.Max(1,.80/Math.Max(.01,peak)));
            double later=next.ProgramLevel(entry.Frame+span,entry.Frame+2*span,limit);
            if(later>b) gain=Math.Min(gain,Math.Max(1,a/later));
        }
        return (float)gain;
    }
}

internal static class EntryLevel
{
    const int Hz=Song.Hz;
    // Keep the match through the exchange. Even a 32-bar overlap returns
    // to normal before another transition can start at 90 seconds.
    static int Hold(int frames)=>Math.Min(frames,50*Hz);
    internal static int End(int frames,double beat)=>Hold(frames)+(int)Math.Clamp(64*beat,20*Hz,36*Hz);
    internal static float At(float gain,int frame,int frames,int end)
    {
        if(gain==1 || frame>=end) return 1;
        int hold=Hold(frames);
        if(frame<=hold) return gain;
        float t=(frame-hold)/(float)(end-hold);
        return gain+(1-gain)*t*t*(3-2*t);
    }
}
