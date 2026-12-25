using Nightwave;

internal static class MixAudit
{
    const int Hz=Song.Hz;

    // Read-only local replay of a radio handoff. A recorded set may already
    // contain a previous mix, so report the exact source range for listening.
    internal static async Task RadioEntry(string previous,string incoming,string style,int seconds,string file,Action<bool,string> check,bool prefixOnly)
    {
        var rows=RecordingLibrary.Scan(false).Where(e=>!e.Legacy).ToList();
        var encoder=PhoneServer.FindEncoder(Paths.Models.Ffmpeg)??throw new IOException("FFmpeg missing");
        async Task<Song> Open(string name,int seed,bool live)
        {
            var row=rows.First(e=>e.Row?.Title==name);
            var pcm=await Replay.Decode(encoder,row,default);
            var tune=new Tune(name,live?style:row.Row!.Genre,row.Row!.Bpm,"","",seed) {Vocals=row.Vocals==true};
            if(!live) return new Song(tune,pcm,"");
            Array.Resize(ref pcm,Math.Min(2*145*Hz,pcm.Length));
            return new LiveDeck(tune,pcm).Song;
        }
        var old=await Open(previous,1,false);
        var first=await Open(incoming,2,true);
        var bus=new Mixer();
        bus.Load(old);
        bus.Seek(seconds/(old.Length-1));
        bus.Apply(new Settings {LiveSet=true,Narrator=false,Volume=100});
        var deck=first.Deck!;
        deck.Publish(Math.Min(first.Frames,56*Hz),false);
        bus.Load(first);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        bus.PrepareSetMix(default);
        var plan=bus.Auditioned?.Normal??throw new InvalidDataException("No radio entry plan on first PCM prefix");
        Console.WriteLine($"prefix {timer.ElapsedMilliseconds} ms, {plan.Kind} A {plan.From/(double)Hz:F3}, B {plan.Entry/(double)Hz:F3}, {plan.Summary}");
        if(!prefixOnly)
        {
            deck.Publish(first.Frames,true);
            bus.PrepareSetMix(default);
            plan=bus.Auditioned!.Normal;
        }
        Console.WriteLine($"chosen {timer.ElapsedMilliseconds} ms, {plan.Kind} A {plan.From/(double)Hz:F3}, B {plan.Entry/(double)Hz:F3}, length {plan.Audio.Length/(2d*Hz):F3}, gain {plan.Gain:F3}, {plan.Summary}");
        var samples=new float[Hz*2/100];
        int start=Math.Max(bus.State.Frame,plan.From-4*Hz),until=plan.From+12*Hz;
        using var stream=file=="-" ? null : new FileStream(file,FileMode.CreateNew,FileAccess.Write);
        using var writer=stream==null ? null : new NAudio.Wave.WaveFileWriter(stream,new NAudio.Wave.WaveFormat(Hz,24,2));
        for(int n=bus.State.Frame;n<until;n+=samples.Length/2)
        {
            bus.Read(samples,0,samples.Length);
            if(!samples.All(float.IsFinite)) throw new InvalidDataException("Non-finite radio entry");
            if(n>=start) writer?.WriteSamples(samples,0,samples.Length);
        }
        Console.WriteLine($"aired {bus.LastMove}, pos {bus.State.Frame/(double)Hz:F3}, loop {first.Repeat?.From/(double)Hz:F3} to {first.Repeat?.Entry/(double)Hz:F3}");
        check(bus.State.Now==first && bus.LastMove==plan.Kind,"radio plan reaches the audio callback with real audio");
        if(prefixOnly) deck.Publish(first.Frames,true);
        bus.Apply(new Settings {LiveSet=false,Narrator=false,Volume=100});
        var block=new float[Hz*2];
        for(int i=0;i<155 && !bus.State.Waiting;i++) bus.Read(block,0,block.Length);
        double quiet=1;
        for(int i=0;i<47;i++)
        {
            bus.Read(block,0,block.Length);
            quiet=Math.Min(quiet,Math.Sqrt(block.Average(x=>x*x)));
        }
        check(bus.State.Waiting && quiet>.001,$"47s off-tape hold, quietest second {20*Math.Log10(quiet):F1} dBFS");
    }

    internal static void Verify(LiveDeck a,LiveDeck b,Action<bool,string> check)
    {
        var sine=new float[2*Hz*7];
        var stretched=new float[2*Hz*6];
        for(int i=0;i<sine.Length/2;i++)
        {
            sine[2*i]=(float)Math.Sin(2*Math.PI*440*i/Hz);
            sine[2*i+1]=-.5f*sine[2*i];
        }
        LiveRender.Align(sine,Hz/4,24000,23500,stretched.Length/2,stretched,default);
        int cycles=0;
        bool coherent=true;
        for(int i=2;i<stretched.Length;i+=2)
        {
            if(stretched[i-2]<0 && stretched[i]>=0) cycles++;
            coherent&=Math.Abs(stretched[i]*.5f+stretched[i+1])<.0001f;
        }
        check(Math.Abs(cycles-440*6)<9 && coherent,"tempo correction respects pitch and stereo phase");
        var tight=LivePlanner.Audition(a,b,a.Cue,a.Cue,0,CancellationToken.None)!;
        check(tight!=null && tight.Heard>=4 && tight.Normal.Kind is Move.Cut or Move.Echo or Move.Drop,
            "a four percent tempo conflict uses an auditioned cut without a pitch jump");
        var longA=LiveGrooveChecks.Beat(104,128,4800,178);
        var longB=LiveGrooveChecks.Beat(105,128.4,6500,170);
        var program=new Mixer();
        program.Apply(new Settings{LiveSet=true,Narrator=false,Volume=100});
        program.Load(longA.Song);
        program.Load(longB.Song);
        program.PrepareSetMix(default);
        var trial=program.Auditioned!;
        check(trial.Heard>=8 && trial.Normal.Beats>=64 && trial.Normal.Kind==Move.Flow,
            "matching sustained grooves can overlap for sixteen or thirty-two bars");
        var cut=trial.Normal;
        check(cut.From>=longA.Cue+90*Hz && cut.Entry>12*Hz && cut.Audio.All(float.IsFinite) &&
            cut.Audio.Length/2+cut.Entry<longB.Available,"no pre-roll, NaNs or unpublished audio in a plan");
        var block=new float[2*Hz/50];
        int count=0;
        while(program.State.Now==longA.Song && count++<8000) program.Read(block,0,block.Length);
        check(program.State.Now==longB.Song && program.State.Frame>=cut.Entry &&
            program.State.Frame<cut.Entry+block.Length/2 && program.LastMove==Move.Flow,
            "audio clock uses the exact winner rather than a single-deck estimate");
        for(int i=0;i<cut.Audio.Length/block.Length+2;i++) program.Read(block,0,block.Length);
        check(!program.State.Mixing && block.All(float.IsFinite),"long mix returns to the native clock");
        LiveDeck WithVocals(LiveDeck instrumental)
        {
            var deck=new LiveDeck(instrumental.Song.Track with { Vocals=true },instrumental.Song.Pcm);
            deck.Publish(instrumental.Available,true);
            return deck;
        }
        var singers=LivePlanner.Audition(WithVocals(longA),WithVocals(longB),longA.Cue,longA.Cue,0,default);
        check(singers?.Normal.Kind is Move.Cut or Move.Echo or Move.Drop,
            "two vocal flags prevent long overlays even if tempo and harmony fit");
        var partial=new LiveDeck(longB.Song.Track,longB.Song.Pcm);
        partial.Publish(56*Hz,false);
        var filling=LivePlanner.Audition(longA,partial,longA.Cue,longA.Cue,0,default);
        check(filling!=null && filling.Normal.Entry+filling.Normal.Audio.Length/2<=partial.Available-2*Hz,
            "early mix respects a partially filled decoder buffer");
        VerifyRepeat(check);
        var changing=new Mixer();
        changing.Apply(new Settings{LiveSet=true,Volume=100});
        changing.Load(a.Song); changing.Load(b.Song);
        changing.PrepareSetMix(default);
        changing.Apply(new Settings{LiveSet=false,Volume=100});
        check(changing.Auditioned==null,"leaving a set invalidates the pre-rendered pair");
    }

    static void VerifyRepeat(Action<bool,string> check)
    {
        const int length=84;
        var song=LiveGrooveChecks.Beat(842,128,Hz/5,length).Song;
        var audio=(float[])song.Pcm.Clone();
        for(int i=0;i<audio.Length/2;i++)
        {
            float gain=Math.Clamp((length-2-i/(float)Hz)/9f,0,1);
            float tone=.06f*MathF.Sin((float)(Math.PI*2*176*(i%Hz)/Hz));
            audio[i*2]=audio[i*2+1]=gain*(audio[i*2]+tone);
        }
        var radio=new Song(song.Track,audio,"");
        var deck=new LiveDeck(song.Track,audio);
        deck.Publish(audio.Length/2,true);
        var prefix=new LiveDeck(song.Track,audio);
        prefix.Publish(56*Hz,false);
        check(prefix.Song.Repeat is { } safe && safe.From+safe.Audio.Length/2<prefix.Available &&
            safe.From>prefix.Available-8*Hz,
            "decoder stall has a bounded loop before a complete file exists");
        foreach(var source in new[]{radio,deck.Song,prefix.Song})
        {
            var bus=new Mixer();
            bus.Apply(new Settings{LiveSet=source.Deck!=null,Volume=100,Narrator=false});
            bus.Load(source);
            var loop=source.Repeat!;
            string mode=source.Deck==null?"radio":source.Deck.Complete?"live":"streaming";
            check(loop!=null && loop.From<74*Hz && loop.From>(source.Deck?.Complete==false?30:45)*Hz &&
                Math.Abs(loop.From-loop.Entry-loop.Beats*22500)<Hz/144,
                mode+" chooses a whole phrase before the master fade");
            var slice=loop!.From-loop.Entry;
            int count=loop.From-bus.State.Frame+4*slice+Hz;
            float[] samples=new float[2*count];
            int start=loop.From-bus.State.Frame;
            for(int k=0;k<samples.Length;k+=1382) bus.Read(samples,k,Math.Min(1382,samples.Length-k));
            bool exact=samples.AsSpan(2*start,2*slice).SequenceEqual(samples.AsSpan(2*(start+3*slice),2*slice));
            double power=0,jump=0;
            for(int k=start-Hz/100;k<start+loop.Audio.Length/2+Hz/100;k++)
            {
                double x=samples[2*k];
                power+=x*x; jump=Math.Max(jump,Math.Abs(x-samples[2*k-2]));
            }
            check(exact && bus.State.Waiting && Math.Sqrt(power/(loop.Audio.Length/2+Hz/50))>.032 &&
                jump<.025 && bus.State.Now==source,mode+" repeats four times sample-exactly with no level dip or click");
        }
    }

    // The harness only reads previously retained, station-tagged recordings.
    // No names, paths, messages or prompts enter the measurements.
    internal static async Task Compare(string folder,string[] genres,Action<bool,string> check,bool sets=false,bool trimmed=false)
    {
        if(folder!="-") Directory.CreateDirectory(folder);
        var encoder=PhoneServer.FindEncoder(Paths.Models.Ffmpeg)??throw new IOException("FFmpeg missing");
        var list=RecordingLibrary.Scan(false).Where(e=>e.Row is {Length:>=148} && !e.Legacy && e.Row.Genre!="Live Set").ToArray();
        int count=0;
        foreach(var label in genres)
        {
            var genre=label.TrimStart('~');
            var styles=genre.Split('+');
            var outgoing=list.Where(x=>x.Row!.Genre==styles[0]).ToArray();
            var incoming=list.Where(x=>x.Row!.Genre==styles[^1]).ToArray();
            // An explicit A+A requests two disjoint halves of one long
            // recording. Keep that case distinct from independent songs.
            bool halves=styles.Length==2 && styles[0]==styles[1];
            var pair=(from x in outgoing from y in incoming where (halves ? x==y && x.Row!.Length>=275 : x!=y) && (styles.Length>1 || x.Row!.Bpm<=y.Row!.Bpm)
                orderby Math.Abs(x.Row!.Bpm-y.Row!.Bpm) select (x,y)).FirstOrDefault();
            if(pair.x==null) {Console.WriteLine($"No pair for {genre}");continue;}
            if(label!=genre) pair=(pair.y,pair.x);
            var config=new Settings{LiveSet=true,Volume=100,Narrator=false};
            var order=GuestSet.Create(config,pair.y.Row!.Genre,"","Test") with {Direct=true,Starter=Guid.NewGuid()};
            async Task<LiveDeck> Load(RecordingLibrary.Entry row,int seed)
            {
                var samples=await Replay.Decode(encoder,row,default);
                if(halves)
                {
                    int middle=samples.Length/4*2;
                    samples=(seed==101)==(label==genre) ? samples[..middle] : samples[middle..];
                }
                int cap=178*Hz;
                if(trimmed)
                {
                    var t=new Tune("Test",row.Row!.Genre,row.Row.Bpm,"","",seed);
                    var take=LiveDeck.Arrange(t,t.Bpm,true);
                    cap=take.FramesForBars(take.Bars);
                }
                Array.Resize(ref samples,Math.Min(samples.Length,2*cap));
                var deck=new LiveDeck(new Tune("Private",row.Row!.Genre,row.Row.Bpm,"","",seed)
                    {Vocals=row.Vocals==true,GuestSetId=sets && seed==102 ? order.Id : Guid.Empty,OpensSet=sets && seed==102},samples);
                deck.Publish(samples.Length/2,true);
                return deck;
            }
            var a=await Load(pair.x,101);
            var b=await Load(pair.y,102);
            // Render a bounded local loop example through the actual output
            // callback, including both sides of two consecutive joins.
            if(label=="Deep House" && folder!="-" && a.Song.Repeat is { } loop)
            {
                var wait=new Mixer();
                wait.Apply(new Settings{LiveSet=true,Volume=100,Narrator=false});
                wait.Load(a.Song);
                string file=Path.Combine(folder,"Loop - Deep House.mp3");
                int first=loop.From-wait.State.Frame;
                int period=loop.From-loop.Entry;
                var buffer=new float[2*Hz/20];
                using var process=Local.Start(encoder,"-v","error","-nostdin","-n","-f","f32le","-ar","48000","-ac","2","-i","pipe:0","-b:a","320k",file);
                var output=process.StandardInput.BaseStream;
                int until=first+period+6*Hz;
                for(int n=0;n<until;n+=buffer.Length/2)
                {
                    wait.Read(buffer,0,buffer.Length);
                    int left=Math.Max(n,first-6*Hz),right=Math.Min(until,n+buffer.Length/2);
                    if(left<right) output.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(buffer.AsSpan(2*(left-n),2*(right-left))));
                }
                process.StandardInput.Close();
                if(!process.WaitForExit(15000) || process.ExitCode!=0) throw new IOException(process.StandardError.ReadToEnd());
                Console.WriteLine($"Loop at 6.000s and {6+period/(double)Hz:F3}s, {loop.Summary}");
                check(wait.State.Waiting && wait.LastMove==Move.Repeat,"real repeat through the mixer");
            }
            var bus=new Mixer();
            bus.Apply(config);
            bus.Load(a.Song);
            if(sets) bus.Apply(config,order.Starter,order);
            bus.Load(b.Song);
            var watch=Stopwatch.StartNew();
            // Prepare the next transition, as the broadcast producer does.
            bus.PrepareSetMix(default);
            var plan=bus.Auditioned;
            var entry=plan?.Normal.Entry??b.MixIn.Frame;
            Console.WriteLine($"{label} auditioned {plan?.Heard??0} in {watch.ElapsedMilliseconds}ms, {plan?.Normal.Kind}, {plan?.Normal.Summary}");
            check(plan!=null && plan.Heard>=2,"preview real audio for "+label);
            if(trimmed) check(b.Available-entry>=90*Hz,"at least 90s of music left after entering "+label);
            Console.WriteLine($"{label} {a.Song.Track.Bpm}/{b.Song.Track.Bpm} BPM, measured {a.Song.Download.MeasuredBpm}/{b.Song.Download.MeasuredBpm}, entry {entry/(double)Hz:F2}, pulse {b.MixIn.Strong}");
            int played=0;
            var block=new float[2*Hz/50];
            var excerpt=new float[2*Hz*40];
            int start=0;
            while(played<Hz*190)
            {
                bus.Read(block,0,block.Length);
                if(start==0 && bus.State.Now==b.Song)
                {
                    start=played+Hz/50-bus.State.Frame+entry;
                    Console.WriteLine($"  Out {start/(double)Hz:F3}s, beats {bus.BlendBeats}, {bus.LastMove}");
                }
                // Ring buffer before the change, then 30 seconds of the new track.
                Array.Copy(block,0,excerpt,played*2%excerpt.Length,block.Length);
                played+=Hz/50;
                if(start>0 && played>=start+30*Hz) break;
            }
            check(start>0 && excerpt.All(float.IsFinite),"continuous playback through "+label);
            if(sets) check(!bus.SetQueued && bus.State.Now==b.Song && bus.LastMove==plan!.Normal.Kind,
                "broadcast executed the selected set change for "+label);
            if(folder!="-")
            {
                var path=Path.GetFullPath(Path.Combine(folder,label.Replace('/','_').Replace((char)92,'_')+".mp3"));
                using var proc=Local.Start(encoder,"-v","error","-nostdin","-n","-f","f32le","-ar","48000","-ac","2","-i","pipe:0","-b:a","320k",path);
                int first=played*2%excerpt.Length;
                var stream=proc.StandardInput.BaseStream;
                stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(excerpt.AsSpan(first)));
                stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(excerpt.AsSpan(0,first)));
                proc.StandardInput.Close();
                if(!proc.WaitForExit(15000) || proc.ExitCode!=0) throw new IOException(proc.StandardError.ReadToEnd());
            }
            count++;
        }
        check(count==genres.Length && count>0,"all requested comparisons have recordings");
    }
}
