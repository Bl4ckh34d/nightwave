namespace Nightwave;

internal enum Move { Flow, BassSwap, Lift, Carry, Drop, Cut, Echo, Dissolve, Repeat, Ramp }
internal sealed record SetBlend(int From,int Entry,Move Kind,int Beats,float[] Audio,
    float Gain,int Recovery,string Summary)
{
    internal MixLevel? Level { get; init; }
}
internal sealed record Audition(SetBlend Normal,SetBlend? Early,int Heard);
internal sealed record Pairing(MixCue A,MixCue B,Move Kind,int Beats,int Frames,
    double Rank,float Gain,int Recovery,double Harmony,double Rhythm,double Drift,int Release=0,bool CutsLine=false)
{
    internal bool Stretch=>Kind is Move.Flow or Move.BassSwap or Move.Lift or Move.Carry;
}

internal static class LivePlanner
{
    const int Hz=Song.Hz;
    internal static double Similarity(double[] x,double[] y)
    {
        double ab=0,aa=0,bb=0;
        for(int i=0;i<x.Length;i++) {ab+=x[i]*y[i];aa+=x[i]*x[i];bb+=y[i]*y[i];}
        return aa*bb<1e-9 ? .52 : ab/Math.Sqrt(aa*bb);
    }

    static double Harmony(MixCue a,MixCue b)
    {
        double dot=Similarity(a.Notes,b.Notes);
        double weight=a.Notes.Sum()*b.Notes.Sum();
        if(weight<1e-6) return .52;
        // Avoid adjacent semitones and tritones, even when the two cues
        // happen to share a prominent pitch class.
        double rub=0;
        for(int i=0;i<12;i++) rub+=a.Notes[i]*(b.Notes[(i+1)%12]+b.Notes[(i+11)%12]+.75*b.Notes[(i+6)%12]);
        return Math.Clamp(dot-.7*rub/weight,0,1);
    }

    static (double Error,int Count) Phase(MixCue a,MixCue b,int beats)
    {
        double squared=0;
        int matches=0;
        for(int n=1;n<beats;n++)
        {
            double x=a.Offsets[n],y=b.Offsets[n];
            if(!double.IsFinite(x+y)) continue;
            double diff=Math.Min(.05,Math.Abs(x-y)/Hz);
            squared+=diff*diff;
            matches++;
        }
        return (Math.Sqrt(squared/Math.Max(1,matches)),matches);
    }

    internal static Audition? Audition(LiveDeck old,LiveDeck next,int frame,int origin,int repeated,CancellationToken ct,bool fromRadio=false)
    {
        int aMax=old.Complete?old.MusicalEnd:old.Available;
        int bMax=next.Complete?next.MusicalEnd:next.Available;
        // A radio song can be anywhere when the first set piece appears.
        // Keep its real phrase origin, but rank exits relative to this request.
        int earliest=fromRadio ? frame+2*Hz : Math.Max(frame+Hz,origin+90*Hz-repeated);
        int last=Math.Min(aMax-2*Hz,fromRadio ? earliest+Math.Clamp(old.Phrase(2),20*Hz,36*Hz) :
            Math.Max(earliest+18*Hz,origin+131*Hz-repeated));
        int runway=next.Runway;
        int latestEntry=Math.Min(96*Hz,Math.Min(next.Song.Frames-runway,bMax-Math.Max(17*Hz,next.Phrase(1)+2*Hz)));
        if(earliest>=last || latestEntry<8*Hz || aMax<30*Hz || bMax<36*Hz) return null;
        // Look back a bar as well. A render that became available one
        // kick too late must wait for another phrase, not chase that drop.
        var nearby=old.Cues(Math.Max(Hz,earliest-4*Hz),last,aMax,false,origin);
        var exits=nearby.Where(x=>x.Frame>=earliest).ToArray();
        var outLine=old.Song.Phrases;
        var inLine=next.Song.Phrases;
        // If every plausible exit splits a phrase, allow up to two more
        // eight-bar groups. A short direct switch can use the final downbeat.
        int extra=Math.Min(aMax-Hz/3,last+old.Phrase(2));
        if(extra>last && exits.All(x=>x.Rising || x.Drop || outLine.Crossing(x.Frame,aMax)>.42f))
            exits=[..exits,..old.Cues(last+1,extra,aMax,false,origin)];
        var entries=next.Cues(Math.Max(8*Hz,next.Phrase(1)-Hz),latestEntry,bMax,true,next.Cue);
        if(exits.Length==0 || entries.Length==0) return null;
        ct.ThrowIfCancellationRequested();
        // Reject an imminent breakdown when an equally viable sustained
        // groove exists. Keep a short emergency option on sparse material.
        if(entries.Any(e=>e.Drive>.87 && e.Level>.047 && e.Bass>.029 && !e.Rising))
            entries=entries.Where(e=>e.Drive>.66 && e.Level>.032 && e.Bass>.018).ToArray();
        bool leads=old.Song.Track.Vocals && next.Song.Track.Vocals;
        var styles=new[]{SetStyles.FamilyName(old.Song.Track.Genre),SetStyles.FamilyName(next.Song.Track.Genre)};
        bool guitar=styles.Any(name=>name is "Rock" or "Post-rock");
        bool offbeat=styles.Contains("Reggae");
        var ideas=new List<Pairing>();
        double topA=exits.Max(c=>c.Merit),topB=entries.Max(c=>c.Merit);
        var dropsA=nearby.Concat(exits).Where(c=>c.Drop).DistinctBy(c=>c.Frame).ToArray();
        var dropsB=entries.Where(c=>c.Drop).ToArray();
        static double Landing(int point,MixCue[] drops)
        {
            foreach(var cue in drops)
            {
                double delta=(point-cue.Frame)/cue.Beat;
                if(Math.Abs(delta)<.075) return 1;
                if(delta is >0 and <4.35) return -3;
                if(delta is >4.35 and <30) return -1.2;
                if(delta is <0 and >-3.9) return -.9;
            }
            return 0;
        }
        void Offer(Pairing p)
        {
            // Judge the moment the lead changes hands, including the actual
            // drop after a pickup and the centre of a long blend.
            int handover=p.Kind switch {
                Move.Lift=>p.Beats-4,
                Move.Flow or Move.BassSwap or Move.Dissolve=>p.Beats/2,
                _=>0
            };
            int x=p.A.Frame+(int)Math.Round(handover*(p.Stretch?p.A.Beat:p.B.Beat));
            int y=p.B.Frame+(int)Math.Round(handover*p.B.Beat);
            double da=Landing(x,dropsA),db=Landing(y,dropsB);
            double resolve=da+db+(da>0 && db>0 ? 1.6 : 0);
            // A bass change four bars into a long blend sounds early
            // when there is a viable exchange on the eight-bar line.
            if(handover%32!=0 && da<=0 && db<=0) resolve-=.33;
            double leave=p.Kind==Move.Carry ? 0 : outLine.Crossing(x,aMax);
            double enter=inLine.Crossing(y,bMax);
            double clash=0;
            if(handover>0)
            {
                // Two busy foregrounds need a handoff, even at identical BPM
                // and key. A cue at the start of each line can still be clean.
                int span=(int)Math.Round(Math.Min(8,p.Beats/2)*p.B.Beat);
                clash=Math.Min(outLine.Occupancy(x-span,x+span,aMax),inLine.Occupancy(y-span,y+span,bMax));
                if(p.Kind is Move.Flow or Move.BassSwap)
                    leave=Math.Max(leave,.65*outLine.Crossing(p.A.Frame,aMax));
            }
            double cost=3.2*leave+3.4*enter+3.5*Math.Max(0,clash-.22);
            float gain=LiveDeck.Match(old,next,(x,p.A.Beat),(y,p.B.Beat),p.B.Frame,p.Recovery,p.B.Limit);
            ideas.Add(p with { Gain=gain, Rank=p.Rank-cost+resolve, CutsLine=leave>.48 || enter>.48 || clash>.59 || da<=-3 || db<=-3 });
        }
        foreach(var a in exits)
        foreach(var b in entries)
        {
            double pace=Math.Abs(a.Beat/b.Beat-1);
            double rhythm=Similarity(a.Pattern,b.Pattern);
            double harmony=Harmony(a,b);
            double confidence=Math.Min(a.Confidence,b.Confidence);
            double jump=Math.Abs(Math.Log((.01+b.Level)/(.01+a.Level)));
            double energy=Math.Min(1,b.Bass/Math.Max(.015,a.Bass));
            bool ambient=a.Bass<.014 && b.Bass<.014;
            double delay=fromRadio ? (a.Frame-frame)/(double)Hz :
                Math.Abs((a.Frame-origin+repeated)/(double)Hz-106);
            double merit=1.85*a.Merit/topA+2.35*b.Merit/topB+1.3*energy-.78*jump+
                .42*rhythm+.32*harmony-(fromRadio?.046:.022)*delay;
            if(b.Frame+93*Hz+next.Phrase(1)>next.Song.Frames) merit-=.62;
            if(!ambient) merit-=3.2*(1-b.Drive);
            if(a.Rising || b.Rising) merit-=3;
            if(old.Song.Track.Vocals) merit-=.9*a.Lead;
            if(next.Song.Track.Vocals) merit-=.42*b.Lead;
            if(a.Drop && !b.Drop) merit-=.38;
            if(b.Drop && !offbeat) merit+=.12;
            if(guitar) merit-=.68*a.Lead+.48*b.Lead;
            merit-=.73*a.Lead+.25*b.Lead;
            if(ambient) merit+=.5;
            void Add(Move move,int beats,double bonus,double drift=0,int release=0)
            {
                int length=(int)Math.Round(b.Beat*beats);
                int source=move is Move.Flow or Move.BassSwap or Move.Carry?(int)Math.Ceiling(a.Beat*beats):length;
                if(length<=0 || b.Frame+length+Hz*3>bMax || a.Frame+source+Hz/10>aMax) return;
                Offer(new(a,b,move,beats,length,merit+bonus,1,EntryLevel.End(length,b.Beat),
                    harmony,rhythm,drift,release));
            }
            int aBar=(int)Math.Round(4*a.Beat),bBar=(int)Math.Round(4*b.Beat);
            double outgoing=outLine.Crossing(a.Frame,aMax),incoming=inLine.Crossing(b.Frame,bMax);
            double bed=inLine.Occupancy(b.Frame,b.Frame+2*bBar,bMax);
            bool clear=outgoing<.3 && incoming<.3 && !a.Rising && !b.Rising;
            bool conflict=bed>.38 && outLine.Occupancy(a.Frame,a.Frame+2*aBar,aMax)>.38;
            bool punch=clear && !ambient && b.Drive>.78 && confidence>.42 &&
                (conflict || b.Drop && (a.Drop || harmony<.6 || pace>.015 || rhythm<.75));
            Add(Move.Cut,1,punch ? 1.94 : (confidence>.28?.21:-.3)-.27*a.Lead);
            // Hand the low end to the new drums immediately. Keep an
            // unfinished lead at native pitch until its first real rest.
            if(outgoing>.38 && incoming<.46 && !a.Rising && !b.Rising && b.Drive>.65 &&
                pace<.04 && confidence>.32 && rhythm>.5)
            {
                int release=outLine.Release(a.Frame,aMax,Math.Min(8*Hz,4*aBar));
                int tail=(int)Math.Round(release*b.Beat/a.Beat);
                int finish=tail+LiveRender.CarryFade(b.Beat)+LiveRender.NativeTail;
                int bars=(int)Math.Ceiling(finish/(4*b.Beat));
                if(release>Hz/7 && bars<=4)
                {
                    double room=inLine.Occupancy(b.Frame,b.Frame+finish,bMax);
                    if(room<.36 && (harmony>.28 || room<.18))
                        Add(Move.Carry,4*bars,1.65+.45*rhythm-1.4*room-.13*(bars-1),release:tail);
                }
            }
            Add(Move.Echo,3,offbeat ? .62 : pace>.025 || harmony<.35 || rhythm<.55 ? .48:.04);
            if(ambient || confidence<.25) Add(Move.Dissolve,8,ambient?1.08:.12);
            if(b.Drop && !a.Rising && !offbeat)
            {
                Add(Move.Drop,2,(a.Drop?1.33:.43)-.2*a.Lead);
                // Quietly introduce hats from the pickup. Only expose the
                // incoming bass at the measured first kick of its drop.
                if(!leads && !guitar && b.Drive>.78 && pace<.023 && confidence>.42 && rhythm>.58 && harmony>.33)
                foreach(int prior in new[]{32,16})
                {
                    int from=a.Frame-(int)Math.Round(prior*a.Beat);
                    int entry=b.Frame-(int)Math.Round(prior*b.Beat);
                    if(from<earliest || entry<Hz*8 || a.Frame+4*a.Beat+Hz/10>aMax ||
                        b.Frame+4*b.Beat+3*Hz>bMax) continue;
                    double body=old.Rms(from,a.Frame);
                    if(body<.65*a.Level || next.Rms(entry,b.Frame)<.16*b.Level) continue;
                    // A pre-roll also needs a safe exit. Never land in the
                    // middle of two sustained lead phrases.
                    if(a.Lead>.88 && b.Lead>.88) continue;
                    int length=(int)Math.Round((prior+4)*b.Beat);
                    double bonus=.96+.42*rhythm-13*pace+(prior==32?.17:0);
                    Offer(new(a with {Frame=from},b with {Frame=entry},Move.Lift,prior+4,length,
                        merit+bonus,1,EntryLevel.End(length,b.Beat),harmony,rhythm,0));
                }
            }
            if(leads || ambient || b.Drive<.78 || a.Rising || b.Rising || b.Drop || rhythm<.58 ||
                pace>.027 || confidence<.37 || harmony<.35 || jump>.65) continue;
            foreach(int bars in new[]{8,16,32})
            {
                int beats=bars*4;
                if(a.Offsets.Length<=beats || b.Offsets.Length<=beats) continue;
                if(bars>=16 && (pace>.016 || confidence<.54 || harmony<.46 || rhythm<.73)) continue;
                if(bars==32 && (pace>.009 || harmony<.7 || rhythm<.86)) continue;
                var (error,matches)=Phase(a,b,beats);
                if(matches<beats*.27 || error>(bars==8?.028:.019)) continue;
                // Live kits can drift between phrase boundaries. Only use a
                // long guitar overlap with an unusually steady drummer.
                if(guitar && (bars>16 || error>.012 || rhythm<.83 || harmony<.67)) continue;
                // Reject a breakdown half way through an otherwise clean mix.
                bool safe=true;
                for(int n=0;n<beats;n+=8)
                {
                    double aa=old.Rms(a.Frame+(int)(n*a.Beat),a.Frame+(int)((n+8)*a.Beat));
                    double bb=next.Rms(b.Frame+(int)(n*b.Beat),b.Frame+(int)((n+8)*b.Beat));
                    if(aa<a.Level*.49 || bb<b.Level*.50 || aa>a.Level*1.9 || bb>b.Level*1.9) {safe=false;break;}
                }
                if(!safe) continue;
                double match=1.1*rhythm+.84*harmony+.7*confidence-.68-20*error-16*pace;
                Add(bars>8?Move.Flow:Move.BassSwap,beats,match+(bars==32?.69:bars==16?.48:.23),error);
            }
        }
        if(ideas.Count==0) return null;
        // Preserve alternatives for an early skip and at least one of each
        // possible technique. The rest of the budget goes to the best pairs.
        var clean=ideas.Where(p=>!p.CutsLine && !p.A.Rising && !p.B.Rising).ToList();
        var ordered=(clean.Count>0?clean:ideas).OrderByDescending(p=>p.Rank).ToArray();
        var trials=ordered.DistinctBy(p=>p.Kind).Concat(ordered.DistinctBy(p=>p.A.Frame))
            .Concat(ordered.GroupBy(p=>p.Kind).SelectMany(g=>g.Take(3))).Concat(ordered).Distinct().Take(24).ToArray();
        var heard=new List<(Pairing Pair,double Score)>();
        foreach(var pair in trials)
        {
            ct.ThrowIfCancellationRequested();
            double score=pair.Rank-LiveRender.Listen(pair,old.Song.Pcm,next.Song.Pcm,ct);
            if(double.IsFinite(score)) heard.Add((pair,score));
        }
        if(heard.Count==0) return null;
        var ranked=heard.OrderByDescending(p=>p.Score).ToArray();
        var winner=ranked[0];
        if(fromRadio || next.Song.Track.OpensSet)
        {
            // Rank actual downbeats for the new set. An old-set buildup
            // can resolve into the new drop without layering two bass lines.
            var cuts=ranked.Where(x=>x.Pair.Kind==Move.Cut && !x.Pair.CutsLine && !x.Pair.B.Rising &&
                (!x.Pair.A.Rising || x.Pair.B.Drop)).OrderByDescending(x=>x.Score+(x.Pair.B.Drop?1.9:0));
            foreach(var (p,score) in cuts)
            {
                var clock=new TempoRamp(p.A.Beat,p.B.Beat);
                int start=p.A.Frame-(int)Math.Round(TempoRamp.Beats*p.A.Beat);
                int pickup=p.B.Frame-(int)Math.Round(TempoRamp.Beats*p.B.Beat);
                if(!clock.Safe || Math.Min(p.A.Confidence,p.B.Confidence)<.38 ||
                    start<earliest || Math.Min(pickup,p.B.Frame-clock.Frames)<Hz/2 || p.B.Drive<.65 ||
                    score<winner.Score-3.2 || old.Rms(start,p.A.Frame)<p.A.Level*.35) continue;
                if(outLine.Occupancy(start,p.A.Frame,aMax)>.38 &&
                    inLine.Occupancy(pickup,p.B.Frame,bMax)>.38) continue;
                return new(Balance(LiveRender.Ramp(p,old,next,ct),p),null,heard.Count);
            }
            // A large tempo difference or a weak pulse makes it safer
            // to exchange attacks than to stretch a breakbeat unnaturally.
            var reset=cuts.FirstOrDefault();
            if(reset.Pair!=null && !new TempoRamp(reset.Pair.A.Beat,reset.Pair.B.Beat).Safe)
                return new(Bounce(reset.Pair),null,heard.Count);
        }
        // An early skip must genuinely save time and meet the same safety floor.
        var faster=ranked.FirstOrDefault(p=>p.Pair.A.Frame+4*Hz<winner.Pair.A.Frame &&
            !p.Pair.A.Rising && !p.Pair.B.Rising && p.Score>winner.Score-2.15);
        SetBlend Balance(SetBlend mix,Pairing p)=>mix with {Level=MixLevel.Plan(mix,old,next,p.A.Beat,p.B.Beat,ct)};
        SetBlend Bounce(Pairing p)
        {
            ct.ThrowIfCancellationRequested();
            if((fromRadio || next.Song.Track.OpensSet) && p.Stretch &&
                LiveRender.RampedBlend(p,old,next,ct) is { } overlap) return Balance(overlap,p);
            var audio=LiveRender.Print(p,old.Song.Pcm,next.Song.Pcm,ct);
            return Balance(new(p.A.Frame,p.B.Frame,p.Kind,p.Beats,audio,p.Gain,p.Recovery,
                $"pulse {p.A.Confidence:F2}/{p.B.Confidence:F2}, tempo {60*Hz/p.A.Beat:F1}/{60*Hz/p.B.Beat:F1}, tonal {p.Harmony:F2}, groove {p.Rhythm:F2}, entry {20*Math.Log10(p.Gain):+0.0;-0.0;0.0} dB, RMS drift {p.Drift*1000:F0}ms"),p);
        }
        return new(Bounce(winner.Pair),faster.Pair==null?null:Bounce(faster.Pair),heard.Count);
    }
}
