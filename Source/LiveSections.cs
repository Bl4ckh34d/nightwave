namespace Nightwave;

internal sealed partial class LiveDeck
{
    // Compare adjacent bars, then require the same phase to explain
    // multiple changes eight or sixteen bars apart. A fill is only one
    // bar long and shouldn't shift all the downbeats that follow it.
    void AddSections(List<(int At,double Strength,bool Drop)> starts,Map map,
        int first,int last,int limit,double phase,double period,float[] attacks)
    {
        int bar=(int)Math.Round(4*period*Hop);
        int offset=(int)Math.Ceiling((Math.Max(2*bar,first-16*bar)/(double)Hop-phase)/period);
        int end=Math.Min(limit-2*bar,last+16*bar);
        var cues=new List<(int Point,double Change)>();
        for(int k=offset;;k++)
        {
            int center=(int)Math.Round((phase+k*period)*Hop);
            if(center>end) break;
            int tick=center/Hop,radius=(int)(period*.12),hit=tick;
            for(int j=tick-radius;j<=tick+radius;j++)
                if(attacks[j]>attacks[hit]) hit=j;
            int edge=attacks[hit]>.035 ? Refine(hit*Hop) : center;
            if(edge<2*bar || edge+2*bar>limit) { cues.Add((edge,0));continue; }
            double Contrast(float[] band,double floor)
            {
                double Mean(int n)=>Math.Log(floor+Power(band,edge+n*bar,edge+(n+1)*bar));
                double a=Mean(-2),b=Mean(-1),c=Mean(0),d=Mean(1);
                return Math.Max(0,Math.Abs(a+b-c-d)*.5-.55*(Math.Abs(a-b)+Math.Abs(c-d)));
            }
            double[] left=new double[12],right=new double[12];
            for(int i=(edge-2*bar)/Slice;i<Math.Min(map.Spectrum.Length,(edge+2*bar)/Slice);i++)
            {
                var dest=i*Slice+Slice/2<edge?left:right;
                for(int j=0;j<12;j++) dest[j]+=map.Spectrum[i][j];
            }
            double tonal=left.Sum()*right.Sum()<1e-6 ? 0 : 1-LivePlanner.Similarity(left,right);
            double rhythmChange=.9*Contrast(lows,.008)+.42*Contrast(attacks,.015);
            // A repeating vocal pickup can begin a few beats before every
            // phrase. Require a change in the rhythm section as well.
            double change=rhythmChange<.18 ? 0 : rhythmChange+.55*Contrast(highs,.001)+.5*tonal;
            cues.Add((edge,Math.Min(2,change)));
        }
        for(int i=1;i<cues.Count-1;i++)
        {
            var (point,change)=cues[i];
            if(point<first || point>last || change<.25 || change<cues[i-1].Change || change<cues[i+1].Change) continue;
            double support=0;
            foreach(int d in new[]{-64,-32,32,64})
                if(i+d>=0 && i+d<cues.Count) support+=Math.Min(.7,cues[i+d].Change);
            // Don't promote the snare or an isolated lead change halfway
            // through a bar without independent phrase evidence.
            bool onBar=Math.Abs(Math.IEEERemainder(point/(double)Hop-phase,4*period))<.18*period;
            if(!onBar || support<.32) continue;
            starts.Add((point,1.08+Math.Min(.11,.07*support+.04*change),false));
        }
    }
}
