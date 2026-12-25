using System.Text.RegularExpressions;

namespace Nightwave;

internal static class Tempo
{
    const int Hz=Song.Hz, Hop=Hz/100;
    internal static bool Valid(int n)=>n==0 || n is >=45 and <=240;
    static readonly Regex bpmText=new(
        @"(?<![\w.])(?:(?<n>\d{2,3})\s*(?:bpm|beats per minute)|bpm\s*(?:[:=]\s*)?(?<n>\d{2,3}))\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(75));
    internal static string Caption(string text,int bpm)=>bpmText.Replace(text,$"{bpm} BPM");

    internal static Tune Lock(Tune draft,int bpm)=>draft with
    {
        LockedTempo=true,
        Prompt=Caption(draft.Prompt,bpm),
        Listener=draft.Listener is { } idea ? idea with {Theme=Caption(idea.Theme,bpm)} : null
    };

    internal static int Requested(string text)
    {
        var match=bpmText.Match(text);
        return int.TryParse(match.Groups["n"].Value,out int bpm) && Valid(bpm) ? bpm : 0;
    }

    // A standalone tempo direction gets a music slot, but a question about
    // the tempo of the current track still goes to the host.
    internal static bool Direction(string body) => Requested(body)>0 && Regex.IsMatch(
        bpmText.Replace(body,"#"),@"^(?:please |bitte )?(?:(?:next (?:song|track)|nächster song) (?:at |mit )?)?#(?:[ ,]+(?:please|bitte|next|for the next (?:song|track)))?[.!?]*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static Tune Radio(Tune draft)
    {
        if(draft.Listener is not {Music:true} idea) return draft;
        int bpm=Requested(LyricRequest.ForDJ(idea.Context?.Text??idea.Theme));
        return bpm>0 ? Lock(draft.WithTempo(bpm),bpm) : draft;
    }

    // On a finished radio song sample three regions. Live decks already
    // have 10 ms low and high frequency envelopes from the decoder.
    internal static int Measure(float[] stereo,int frames,int nominal)
    {
        int count=Math.Min(frames/Hop,9000);
        var low=new float[count];
        var high=new float[count];
        float bass=0,previous=0;
        for(int i=0;i<count;i++)
        {
            int section=Math.Min(2,3*i/count);
            int start=(i+(frames/Hop-count)*section/2)*Hop*2;
            double b=0,h=0;
            for(int j=start;j<start+2*Hop;j+=8)
            {
                float x=(stereo[j]+stereo[j+1])*.5f;
                bass+=.074f*(x-bass);
                b+=bass*bass; h+=(x-previous)*(x-previous); previous=x;
            }
            low[i]=(float)Math.Sqrt(4*b/Hop);
            high[i]=(float)Math.Sqrt(4*h/Hop);
        }
        return Measure(low,high,count,nominal);
    }

    internal static int Measure(float[] lows,float[] highs,int count,int nominal)
    {
        if(count<2000 || nominal<=0) return 0;
        var (_,smooth)=Envelope(lows,highs,count);
        // Remove the steady noise floor so diffuse sounds cannot look
        // perfectly periodic just because their energy stays constant.
        float average=smooth.Average();
        int peaks=0;
        for(int i=0;i<count;i++)
        {
            smooth[i]=Math.Max(0,smooth[i]-average);
            if(smooth[i]>Math.Max(.009f,average) && i>0 && smooth[i-1]<smooth[i]) peaks++;
        }
        if(peaks<12) return 0;
        var (period,confidence)=Clock(smooth,0,count,nominal,wide:true);
        int bpm=(int)Math.Round(6000d/period);
        return confidence>=.32 && bpm is >=35 and <=280 ? bpm : 0;
    }

    internal static (float[] Flux,float[] Smooth) Envelope(float[] lows,float[] highs,int count)
    {
        var flux=new float[count];
        var smooth=new float[count];
        for(int i=4;i<count;i++)
        {
            float kick=Math.Max(0,lows[i]-Math.Min(lows[i-2],lows[i-4]));
            float top=Math.Max(0,highs[i]-Math.Min(highs[i-2],highs[i-4]));
            flux[i]=Math.Min(.36f,kick+.58f*top);
        }
        for(int i=3;i<count-3;i++)
            smooth[i]=flux[i]+.8f*(flux[i-1]+flux[i+1])+.35f*(flux[i-2]+flux[i+2]);
        return (flux,smooth);
    }

    // Repeating two- and four-bar patterns also work on broken beats. A kick
    // on every quarter note is unnecessary. Never follow an isolated loud hit.
    internal static (double Beat,double Confidence) Clock(float[] pulse,int lo,int hi,int bpm,bool wide=false)
    {
        double nominal=60d*Hz/(bpm*Hop);
        double best=0,period=nominal;
        var cache=new Dictionary<int,double>();
        double Correlation(int lag)
        {
            if(cache.TryGetValue(lag,out double result)) return result;
            double aa=0,bb=0,ab=0;
            for(int i=lo;i<hi-lag;i++)
            {
                double a=pulse[i],b=pulse[i+lag];
                aa+=a*a; bb+=b*b; ab+=a*b;
            }
            return cache[lag]=ab/Math.Sqrt(1e-10+aa*bb);
        }
        int span=wide ? 500 : 180;
        for(int k=-span;k<=span;k++)
        {
            double t=nominal*(1+k*.0005);
            double Match(int beats)=>Correlation((int)Math.Round(beats*t));
            double score=(.16*Match(4)+.29*Match(8)+.32*Match(16)+.23*Match(32))*(1-.00065*Math.Abs(k));
            if(score>best) { best=score; period=t; }
        }
        // A single 10 ms lag bin can accumulate many milliseconds across
        // a long blend. Interpolate correlation peaks over several phrase
        // lengths and use the longest well-supported baselines.
        double refined=0,weight=0;
        if(best>.22)
        foreach(int beats in new[]{16,32,64,96,128})
        {
            int center=(int)Math.Round(beats*period);
            if(center+12*period>hi-lo) continue;
            int peak=center;
            int radius=Math.Max(2,(int)Math.Round(center*.0016));
            for(int k=center-radius;k<=center+radius;k++)
                if(Correlation(k)>Correlation(peak)) peak=k;
            double left=Correlation(peak-1),mid=Correlation(peak),right=Correlation(peak+1);
            double spread=2*mid-left-right;
            if(mid<Math.Max(.20,best*.60) || spread<.0001 || left>mid || right>mid) continue;
            double precise=peak+.5*(right-left)/spread;
            double w=mid*mid*beats*beats;
            refined+=w*precise/beats;
            weight+=w;
        }
        if(weight>0) period=refined/weight;
        return (period,Math.Min(1,best*1.32));
    }

}
