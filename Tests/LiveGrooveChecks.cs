using Nightwave;

internal static class LiveGrooveChecks
{
    const int Hz=Song.Hz;
    internal static LiveDeck Beat(int seed,double bpm,int start,int length=156)
    {
        var pcm=new float[2*Hz*length];
        int beat=0;
        while(true)
        {
            int at=(int)Math.Round(start+beat*60*Hz/bpm);
            if(at+6400>=pcm.Length/2) break;
            for(int i=0;i<6400;i++)
            {
                float x=(float)(.49*Math.Sin(i*2*Math.PI*75/Hz)*Math.Exp(-i/2800d));
                pcm[(at+i)*2]=pcm[(at+i)*2+1]=x;
            }
            beat++;
        }
        // Soft ticking in the intro must never win against a full bass groove.
        for(int n=0;n<start-1200;n+=22500)
            for(int k=0;k<1200;k++) pcm[2*(n+k)]=pcm[2*(n+k)+1]=(float)Math.Sin(k*.4)*.04f;
        var deck=new LiveDeck(new Tune("Beat","Techno",128,"","",seed),pcm);
        deck.Publish(pcm.Length/2,true);
        return deck;
    }
    internal static void Run(Action<bool,string> check)
    {
        var a=Beat(805,126,(int)(.16*Hz));
        var b=Beat(806,131,32*Hz+7300);
        var entry=b.MixIn;
        check(entry.Strong && Math.Abs(entry.Frame-32*Hz-7300)<Hz*.02 &&
            Math.Abs(60*Hz/entry.Period-131)<.25,"skip the buildup and lock the actual 131 BPM downbeat");
        var entries=b.Cues(Hz*14,70*Hz,b.Available,true,b.Cue);
        check(entries.Any(p=>p.Drop && Math.Abs(p.Frame-32*Hz-7300)<Hz/30),
            "a sustained bass return counts as an incoming drop");
        var broken=(float[])b.Song.Pcm.Clone();
        Array.Clear(broken,2*Hz*42,2*Hz*7);
        var flash=new LiveDeck(b.Song.Track,broken);
        flash.Publish(broken.Length/2,true);
        check(!flash.Cues(Hz*14,70*Hz,flash.Available,true,flash.Cue)
                .Any(p=>p.Drop && Math.Abs(p.Frame-32*Hz-7300)<Hz/30),
            "a short bass flash before a second break cannot win as a drop");
        SwitchSetChecks.Run(a,b,check);
        MixAudit.Verify(a,b,check);
        TestRadioEntry(a,b,check);
        TestQueue(a,b,check);
        var chat=new StudioChat();
        var mix=new Mixer(chat);
        mix.Apply(new Settings{LiveSet=true,Volume=100, Narrator=true,ExplicitBanter=true});
        mix.Load(a.Song); mix.Load(b.Song);
        check(!mix.Narrate(new(805,806,"Mara",new float[Hz],Script:"Up next.")),"no transition voice on a live pair");
        var data=new float[Hz*2/20];
        for(int i=0;i<600;i++) mix.Read(data,0,data.Length);
        var window=mix.CommentWindow(a.Song,0);
        check(window!=null && !mix.Comment(a.Song,window.Value,new(805,805,"Mara",new float[Hz],Script:"A normal chat response."),null),
            "ordinary chat and greetings cannot take the mic in sets");
        check(!mix.Comment(a.Song,window!.Value,new(805,805,"Mara",new float[4*Hz],Script:"Up!"){Hype=true},null),
            "long hype calls stay off air");
        int pos=mix.State.Frame;
        check(mix.Comment(a.Song,window.Value,new(805,805,"Mara",new float[Hz],Script:"Hands up!"){Hype=true},null),
            "a short crowd shout fits mid-set");
        double error=0;
        for(int n=0;n<40;n++)
        {
            mix.Read(data,0,data.Length);
            for(int i=0;i<data.Length;i++) error=Math.Max(error,Math.Abs(data[i]-a.Song.Pcm[2*pos+i]));
            pos+=data.Length/2;
        }
        check(error<.0001,"the music path stays at unity during a set shout");
        int steps=0;
        while(mix.State.Now==a.Song && steps++<2400) mix.Read(data,0,data.Length);
        check(mix.State.Now==b.Song && mix.State.Frame>=entry.Frame && mix.State.Frame<entry.Frame+data.Length/2,
            "the follow-up starts inside its groove, not at the start of the file");
        check(mix.LastMove==Move.Cut && mix.BlendBeats==0,"late unprepared handoff uses a pitch-safe cut");
        check(mix.State.Speaking==null && !mix.State.HasBreak && mix.State.Mixing,"both decks overlap without a host");
        for(int n=0;n<200;n++) mix.Read(data,0,data.Length);
        check(!mix.State.Mixing && mix.CommentWindow(b.Song,0)==null,"skipped intro time never counts towards the next shout");
    }
    static void TestRadioEntry(LiveDeck a,LiveDeck b,Action<bool,string> check)
    {
        var bus=new Mixer();
        bus.Load(a.Standalone!);
        bus.Seek(.66);
        var settings=new Settings {LiveSet=true,Volume=100,Genres=["Techno"]};
        bus.Apply(settings);
        bus.Load(b.Song);
        check(bus.NeedsPlan(),"radio into the first owner set piece needs a DJ audition");
        bus.PrepareSetMix(default);
        var blend=bus.Auditioned?.Normal;
        check(blend is {Kind:Move.Ramp,Beats:8} && blend.From>bus.State.Frame &&
            Math.Abs(blend.Entry+blend.Audio.Length/2-(32*Hz+7300))<Hz/50,
            "a two-bar radio entry lands on the first measured 131 BPM drop within 20 ms");
        var block=new float[2*1200];
        while(bus.State.Now==a.Standalone && bus.State.Frame<=blend!.From) bus.Read(block,0,block.Length);
        check(bus.State.Now==b.Song && bus.LastMove==blend!.Kind && Math.Abs(bus.State.Frame-blend.Entry)<=1200,
            "the radio callback actually uses the auditioned set entry");
        bus.Clear();
        bus.Load(a.Standalone!);
        bus.Apply(settings);
        bus.Load(b.Song);
        bus.Seek(.99);
        for(int j=0;j<150 && bus.State.Now!=b.Song;j++) bus.Read(block,0,block.Length);
        check(bus.State.Now==b.Song && bus.LastMove==Move.Cut && bus.State.Frame>=b.MixIn.Frame,
            "a late unplanned set start cannot overlap two unsynchronised drum tracks");
    }
    static void TestQueue(LiveDeck a, LiveDeck b, Action<bool,string> check)
    {
        var settings=new Settings { LiveSet=true, Volume=100, Narrator=true, Genres=["Techno"], Mixed=false };
        var radio=new Radio(settings);
        var bus=radio.Bus;
        bus.Load(a.Song);
        bus.Load(b.Song);
        var inbox=radio.Inbox;
        check(inbox.Post(new("@Mara play Dubstep","Sky"),true,Guid.NewGuid()) &&
            inbox.Post(new("@Miles play Trance","River"),true,Guid.NewGuid()),"two distinct listeners queue music in a set");
        var block=new float[2*Hz];
        void Tick(int seconds) { for(int i=0;i<seconds;i++) bus.Read(block,0,block.Length); }
        LiveDeck Fill(int seed,string expectedGenre,string author)
        {
            var queue=bus.Production;
            check(Radio.OpenSetSlot(queue,120,inbox.Count>0),"a waiting wish can fill the slot after an already prepared section");
            var note=inbox.BeginProduction(false,null)!;
            var idea=new ListenerIdea(Genre.DirectRequest(note.Text)!.Name,"","On it.",note.Name)
                { Context=new(note.Text,"Mara",true,"request","","",false) };
            var draft=LiveDeck.Arrange(ListenerIdea.Prepare(idea,settings,"Techno",[]),128,true,"D minor") with {Seed=seed};
            var c=new LiveDeck(draft,a.Song.Pcm);
            c.Publish(a.Available,true);
            check(draft.SetKey=="D minor" && draft.Genre==expectedGenre && draft.Listener?.Name==author &&
                Ace.LiveCaption(draft).Contains(expectedGenre) && draft.Bpm==128,"one listener, one requested style and the set grid reach the ACE caption");
            check(radio.QueueProduction(queue.Tail,c.Song,null,note),"bind the wish only after accepting the rendered section");
            inbox.EndProduction();
            return c;
        }
        check(!Radio.OpenSetSlot(bus.Production,120,false),"no automatic second advance generation");
        check(Radio.OpenSetSlot(new ProgramQueue(a.Song,null,null,false,false),98,false),
            "give a fresh set piece enough production time before a 100-second handoff");
        var c=Fill(807,"Dubstep","Sky");
        CancelEnding(a,b,c,check);
        check(!Host.RequestedSetPiece(a.Song.Track) && Host.RequestedSetPiece(c.Song.Track) &&
            !Host.RequestedSetPiece(GuestSet.Create(settings,"Techno","","Sam").Prepare(null,settings,null,[])),
            "only a real music wish earns a set transition line");
        var introSamples=Enumerable.Repeat(.08f,Hz).ToArray();
        c.Dedication=Task.FromResult<Announcement?>(new(b.Song.Track.Seed,c.Song.Track.Seed,"Mara",introSamples,true,"Sky, here's your Dubstep!"));
        check(bus.Production.Next==b.Song && bus.Production.Second==c.Song && inbox.Count==1 &&
            !Radio.OpenSetSlot(bus.Production,50,true),"the ready deck stays B, wish one is C, wish two waits");
        Tick(112);
        check(bus.State.Now==b.Song && bus.State.Next==c.Song,"first ready piece airs before requests");
        check(!inbox.Chat.Read(false).Any(m=>m.Transition),"no automatic chatter before the requested deck");
        var d=Fill(808,"Trance","River");
        d.Dedication=Task.FromResult<Announcement?>(new(c.Song.Track.Seed,99999,"Mara",new float[Hz],true,"Wrong deck!"));
        check(inbox.Count==0 && bus.Production.Second==d.Song && bus.Production.Next==c.Song,"wish two becomes D, exactly once");
        Tick(109);
        check(bus.State.Now==c.Song && bus.State.Next==d.Song && (bus.State.Comment??bus.State.Now.Track.Listener?.OnAir)?.Name=="Sky" && bus.State.Now.ChatPost?.Note.Name=="Sky",
            "the right listener is credited while their requested piece airs inside the set");
        Tick(8);
        check(inbox.Chat.Read(false).Count(m=>m.Transition && m.Quote?.Name=="Sky" && m.Song==c.Song.Track.Title &&
            m.Text=="Sky, here's your Dubstep!")==1 && introSamples.All(n=>n==0),
            "a set dedication airs once for its listener and is freed after playback");
        Tick(105);
        check(!inbox.Chat.Read(false).Any(m=>m.Text=="Wrong deck!"),"a stale set line cannot leak to the next listener");
        check(bus.State.Now==d.Song && (bus.State.Comment??bus.State.Now.Track.Listener?.OnAir)?.Name=="River" && bus.State.Now.ChatPost?.Note.Name=="River","second listener follows in set order");
        bus.Apply(settings with {LiveSet=false});
        var normal=new Song(a.Song.Track with {Seed=809},a.Song.Pcm,"");
        bus.Load(normal);
        int remaining=(d.MusicalEnd-bus.State.Frame)/Hz;
        Tick(remaining-1);
        check(bus.State.Now==d.Song,"turning off does not cut the last section on an early boundary");
        Tick(4);
        check(bus.State.Now==normal && !bus.State.Mixing,"full final section returns to radio once");
        var closing=new Mixer();
        closing.Apply(settings);
        closing.Load(b.Song);closing.Load(c.Song);closing.Load(d.Song);
        closing.Read(block,0,block.Length);
        closing.PrepareSetMix(default);
        var selected=closing.Auditioned?.Normal;
        var checkpoint=closing.State.Frame;
        closing.SaveResume();
        var restored=new Mixer();
        restored.Apply(settings);
        check(restored.RestoreResume(settings) && restored.State.Now?.Deck!=null &&
            restored.State.Frame==checkpoint && restored.State.Now.Download.Id==b.Song.Download.Id &&
            restored.State.Next?.Track.Listener?.Name=="Sky" && restored.Production.Second?.Track.Listener?.Name=="River" &&
            restored.Production.Second.Deck!=null && restored.Auditioned?.Normal.From==selected?.From,
            "closing a set preserves the exact deck, both ready requests, IDs and mix point");
        restored.Pause(false);
        var actual=new float[block.Length];
        closing.Read(block,0,block.Length);restored.Read(actual,0,actual.Length);
        check(actual.SequenceEqual(block),"a reopened set continues with identical stereo samples");
        restored.Clear();
        for(int i=0;i<160*100 && !closing.State.Mixing;i++) closing.Read(block,0,Hz/50);
        check(closing.State.Mixing,"fixture enters its planned transition");
        closing.SaveResume();
        var mid=new Mixer();
        mid.Apply(settings);
        check(mid.RestoreResume(settings) && mid.State.Mixing && mid.State.Frame==closing.State.Frame,
            "restart restores both sides of the on-air mix");
        mid.Pause(false);
        for(int i=0;i<12;i++)
        {
            closing.Read(block,0,block.Length); mid.Read(actual,0,actual.Length);
            if(!block.SequenceEqual(actual)) throw new Exception($"Set changed after restart at second {i}");
        }
        check(true,"the overlap and gain recovery sound identical across restart");
        closing.Clear(); mid.Clear();
        var end=new Mixer();
        end.Apply(settings);
        end.Load(a.Song); end.Load(b.Song); end.Load(c.Song);
        end.Apply(settings with {LiveSet=false});
        for(int i=0;i<160;i++) end.Read(block,0,block.Length);
        check(end.State.Now==c.Standalone && end.State.Next==null,"end drops the random backup but preserves a queued wish as ordinary radio");
        var delayed=new Mixer();
        delayed.Apply(settings);
        delayed.Load(a.Song);
        delayed.Apply(settings with {LiveSet=false});
        for(int i=0;i<161;i++) delayed.Read(block,0,block.Length);
        check(block.Any(v=>v!=0) && delayed.State.Frame==a.MusicalEnd && delayed.State.Waiting,
            "the set ends once and a phrase keeps playing on air until the radio is ready");
        bool audible=true,stream=true;
        int blocks=0;
        delayed.PhoneMix+=bytes=>
        {
            blocks++;
            var remote=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,float>(bytes.AsSpan());
            // The desktop fader approaches unity asymptotically.
            stream &= remote.Length==block.Length;
            for(int n=0;n<remote.Length;n++)
                if(Math.Abs(remote[n]-block[n])>.0001f) { stream=false; break; }
        };
        for(int i=0;i<47;i++)
        {
            delayed.Read(block,0,block.Length);
            audible &= block.All(float.IsFinite) && block.Any(v=>Math.Abs(v)>.1f);
        }
        check(audible && delayed.State.Frame==a.MusicalEnd,"no silent second during a 47-second radio delay");
        check(stream && blocks==47,"phone and desktop hear the same standby phrase for the entire delay");
        delayed.Load(normal);
        delayed.Read(block,0,block.Length);
        check(delayed.State.Now==normal && block.Any(v=>v!=0),"resume automatically when radio audio is ready");
    }

    static void CancelEnding(LiveDeck a,LiveDeck b,LiveDeck wish,Action<bool,string> check)
    {
        var opts=new Settings{LiveSet=true,Volume=100,SessionBpm=128,MusicFiles=Retention.Limited};
        var radio=new Radio(opts);
        var bus=radio.Bus;
        int recordings=0;
        bus.NewRecording=_=>{ recordings++; return null!; };
        bus.Load(a.Song);bus.Load(b.Song);bus.Load(wish.Song);
        var block=new float[Hz*2];
        void Tick(int n) {for(int i=0;i<n;i++) bus.Read(block,0,block.Length);}
        Tick(8);
        bus.PrepareSetMix(default);
        var mix=bus.Auditioned!;
        check(mix!=null && radio.SwitchSet(false) && !radio.Options.LiveSet && bus.Auditioned==null,
            "switching off arms an end after this section without mixing immediately");
        Tick(4);
        int at=bus.State.Frame;
        check(radio.SwitchSet(true) && bus.State.Now==a.Song && bus.State.Frame==at &&
            bus.Production.Next==b.Song && bus.Production.Second==wish.Song,
            "cancel the pending end at the same sample, retaining both ready live sections in order");
        check(ReferenceEquals(bus.Auditioned,mix) && radio.Options.EffectiveBpm==128 &&
            Settings.Load().EffectiveBpm==128,
            "cancelling restores the original session tempo and the still-valid mix");
        for(int i=0;i<3;i++)
        {
            radio.SwitchSet(false);
            Tick(2);
            radio.SwitchSet(true);
        }
        int count=0;
        while(bus.State.Now==a.Song && count++<160) Tick(1);
        check(bus.State.Now==b.Song && bus.State.Next==wish.Song && recordings==1,
            "repeated off-on toggles keep one recorder and deliver the original next section once");
        check(radio.SwitchSet(false),"a later genuine end still works");
        Tick(170);
        check(bus.State.Now==wish.Standalone && bus.Production.Next==null,
            "a final stop hands the unplayed request back to radio just once");
        bus.Clear();
    }

    internal static async Task Requests(Action<bool,string> check)
    {
        var opts=new Settings{LiveSet=true,Genres=["Techno"],Mixed=false};
        foreach(var (style,detail) in new[]{("Dubstep","thunder"),("Trance","sunrise")})
        {
            var note=new StudioMessage("@Mara play "+style+" with "+detail+" and bright strings.");
            var (fields,context)=await Host.Classify(note,"Mara",true,default,false,true,null);
            fields["reply"]="On it.";
            var wish=Host.ParseNote(fields.ToJsonString()) with {Context=context};
            var song=LiveDeck.Arrange(ListenerIdea.Prepare(wish,opts,"Techno",[]),132,true,"D minor");
            check(wish.Music && song.Genre==style && song.Listener?.OnAir?.Text==note.Text &&
                Ace.LiveCaption(song).Contains(detail,StringComparison.OrdinalIgnoreCase),
                "local Gemma preserves "+style+" and its own distinct theme through the set draft");
        }
    }

    internal static void Probe(string folder,string? output,Action<bool,string> check)
    {
        LiveDeck Load(string name,int seed)
        {
            using var input=File.OpenRead(Path.Combine(folder,name+".f32"));
            var pcm=new float[input.Length/4];
            input.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan()));
            var deck=new LiveDeck(new Tune(name,"Techno",128,"","",seed),pcm);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(int sec=56;sec<pcm.Length/(2*Hz);sec+=8)
            {
                deck.Publish(sec*Hz,false);
                if(sec is 56 or 80 or 88) Console.WriteLine($"{name} {sec}s in={deck.MixIn.Frame/(double)Hz:F2}s strong={deck.MixIn.Strong}");
            }
            deck.Publish(pcm.Length/2,true);
            var launch=deck.Handoff(deck.Cue,false,0,deck.Cue);
            Console.WriteLine($"{name} scan {watch.Elapsed.TotalMilliseconds:F0}ms end {deck.MusicalEnd/(double)Hz:F2}s entrance {deck.MixIn}, exit {deck.Outgoing(launch)}");
            return deck;
        }
        var a=Load("Cloud Glass",103);
        var b=Load("Ember Shift",104);
        var bus=new Mixer();
        bus.Apply(new Settings {LiveSet=true,Volume=100,Narrator=false});
        bus.Load(a.Song);bus.Load(b.Song);
        bus.PrepareSetMix(default);
        int entry=bus.Auditioned?.Normal.Entry??b.MixIn.Frame;
        var samples=new float[Hz*2*156];
        int start=0;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<156*50;i++)
        {
            int offset=i*2*Hz/50;
            bus.Read(samples,offset,2*Hz/50);
            if(bus.State.Now!=a.Song && start==0)
            {
                start=offset/2+Hz/50-(bus.State.Frame-entry);
                Console.WriteLine($"Transition at {start/(double)Hz:F3}s, source {((start+a.Cue)/(double)Hz):F3}s -> {entry/(double)Hz:F3}s, {bus.LastMove}, beats {bus.BlendBeats}");
            }
            if(start!=0 && offset/2>start+20*Hz) break;
        }
        Console.WriteLine($"Mixer {watch.Elapsed.TotalMilliseconds:F0}ms");
        check(start>0 && samples.All(float.IsFinite),"finite overlap in a local two-deck render");
        if(output==null) return;
        var path=Path.GetFullPath(output);
        using var encoder=Local.Start(PhoneServer.FindEncoder(Models.Load().Ffmpeg)??throw new IOException("FFmpeg missing"),"-v","error","-nostdin","-n","-f","f32le","-ar","48000","-ac","2","-i","pipe:0","-b:a","320k",path);
        encoder.StandardInput.BaseStream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan(2*(start-10*Hz),2*30*Hz)));
        encoder.StandardInput.Close();
        if(!encoder.WaitForExit(15000) || encoder.ExitCode!=0) throw new IOException(encoder.StandardError.ReadToEnd());
    }
}
