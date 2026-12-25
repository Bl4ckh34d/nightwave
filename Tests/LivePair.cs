using Nightwave;

internal static class LivePair
{
    // Use locally installed engines and a scratch station. No phone server
    // or audio device. Replay the first raw deck, request the second from ACE.
    internal static async Task Show(string fixture,string destination,Action<bool,string> check)
    {
        Paths.Models=Models.Load();
        if(Directory.Exists(destination)) throw new IOException("Use a fresh output folder");
        Paths.Data=Directory.CreateDirectory(destination).FullName;
        Paths.Songs=Path.Combine(Paths.Data,"Songs");
        var opts=new Settings{LiveSet=true,MusicFiles=Retention.Limited,Volume=100,Genres=["Techno"],Mixed=false};
        var radio=new Radio(opts);
        radio.OpenArchive();
        var raw=File.ReadAllBytes(Path.Combine(fixture,"Cloud Glass.f32"));
        var floats=new float[raw.Length/4];
        Buffer.BlockCopy(raw,0,floats,0,raw.Length);
        var deck=new LiveDeck(LiveDeck.Arrange(new Tune("Cloud Glass","Techno",128,"","Pulsing D minor synths",222),128),floats);
        deck.Publish(floats.Length/2,true);
        var bus=radio.Bus;
        bus.Load(deck.Song);
        var stereo=new float[Song.Hz/10*2];
        bus.Read(stereo,0,stereo.Length);
        radio.Inbox.Post(new("Blue lightning over the city tonight","Cloud"),false);
        radio.Inbox.Post(new("@Mara play melodic Trance about a midnight thunderstorm","Sky"),true,owner:true);
        var clock=Stopwatch.StartNew();
        radio.Start();
        try
        {
            double mark=0;
            while(clock.Elapsed.TotalSeconds<180 && bus.State.Next?.Deck?.Complete!=true)
            {
                if(radio.Fault!=null) throw new IOException(radio.Fault);
                if(clock.Elapsed.TotalSeconds>=mark)
                {
                    Console.WriteLine($"{mark}s {radio.Status} {radio.VoiceState}");
                    mark+=10;
                }
                // Drive the mix in real time. Preserve a late section for the inspection.
                if(bus.State.Frame<89*Song.Hz) bus.Read(stereo,0,stereo.Length);
                await Task.Delay(100);
            }
            check(bus.State.Next?.Deck?.Complete==true && bus.State.Next.Track.Listener?.Music==true &&
                bus.State.Next.Track.Genre!="Techno" && bus.State.Next.Track.Bpm==128 && !bus.State.HasBreak,
                "live producer binds the music wish and tempo without a spoken transition");
            bus.Skip();
            bool voiced=false;
            for(int i=0;i<800 && (bus.State.Now==deck.Song || bus.State.Mixing);i++)
            {
                bus.Read(stereo,0,stereo.Length);
                voiced|=bus.State.Speaking!=null;
                if(i%5==0) await Task.Delay(25);
            }
            check(!voiced && bus.State.Now!=deck.Song && bus.State.Now?.Track.Listener?.Name=="Sky",
                "silent host and the right requester after a musical skip");
            bus.Pause(true);
        }
        finally { await radio.Stop(); await radio.CloseArchive(); }
        var row=radio.Playlist().Single(r=>r.Status=="Ready");
        Console.WriteLine("Saved mix "+row.Title+" "+row.Length+" seconds");
    }

    internal static async Task Mix(string fixture,string destination,Action<bool,string> check,bool extended=false,bool voice=false)
    {
        Paths.Models=Models.Load();
        Paths.Data=Directory.CreateDirectory(destination).FullName;
        Paths.Songs=Path.Combine(Paths.Data,"Songs");
        if(Directory.Exists(Paths.Songs)) throw new IOException("Use a fresh output folder");
        var opts=new Settings{LiveSet=true,MusicFiles=Retention.Limited,Volume=100,Genres=["Techno","Trance"]};
        var radio=new Radio(opts);
        radio.OpenArchive();
        var bus=radio.Bus;
        Song Input(string title,string genre,int seed)
        {
            var data=File.ReadAllBytes(File.Exists(fixture)?fixture:Path.Combine(fixture,title+".f32"));
            var pcm=new float[data.Length/4];
            Buffer.BlockCopy(data,0,pcm,0,data.Length);
            var tune=LiveDeck.Arrange(new Tune(title,genre,128,"","",seed)
                {Listener=new ListenerIdea(genre,"a city built of storm glass","","tester")},128);
            var deck=new LiveDeck(tune,pcm);
            deck.Publish(pcm.Length/2,true);
            return deck.Song;
        }
        var a=Input("Cloud Glass","Techno",10);
        var b=Input("Ember Shift","Trance",11);
        bus.Load(a);bus.Load(b);
        var block=new float[Song.Hz/10*2];
        void Tick(int tenths)
        {
            for(int i=0;i<tenths;i++) bus.Read(block,0,block.Length);
        }
        bus.Pause(true);
        Tick(10);
        check(bus.State.Frame==a.Deck!.Cue,"no capture or playback without audience");
        radio.Inbox.Post(new("Old topic before this set","A"),false);
        bus.Pause(false);
        Tick(10);
        radio.Inbox.Post(new("These storm clouds sound electric","B"),false);
        int n=10;
        string? spoken=null;
        if(voice)
        {
            Tick(260); n+=260;
            spoken="Hands up!";
            var line=await Host.Speak(new HostLine(spoken,"excited"),"Mara",true,a.Track,default,3);
            var span=bus.CommentWindow(a,0);
            check(span!=null && bus.Comment(a,span.Value,new Announcement(10,10,"Mara",line,Script:spoken){Hype=true},null),
                "VoxCPM2 studio voice enters the live mix");
        }
        while(bus.State.Now==a && n<1550)
        {
            Tick(1); n++;
            if(n%10==0) await Task.Delay(18);
        }
        if(spoken!=null) check(radio.Inbox.Chat.Read(false).Count(p=>p.Text==spoken)==1,"one on-air transcript");
        check(bus.State.Now==b && n>=895,"actual mix holds the first phrase");
        Console.WriteLine($"Crossover near {n/10d}s");
        Tick(200); n+=200;
        if(extended)
        {
            for(int i=0;i<58;i++)
            {
                Tick(100); n+=100;
                await Task.Delay(110);
                if(radio.MusicSaveError!=null) throw new IOException(radio.MusicSaveError);
            }
            check(n>6500,"exercise a single file beyond the ordinary MP3 size cap");
        }
        check(radio.Playlist().All(row=>row.Status!="Ready"),"live decks are not advertised as downloads");
        await radio.Stop();
        await radio.CloseArchive();
        var saved=radio.Playlist().Single(row=>row.Status=="Ready");
        check(saved.Genre=="Live Set" && saved.Length==n/10 && saved.Prompt==null &&
            !saved.Title.Contains("tester"),"Mara names one finished mix without raw chat metadata");
        Console.WriteLine($"saved {saved.Title} ({saved.Length}s)");
        string invite=PhoneServer.NewInvite();
        var again=new Radio(opts with {PhoneEnabled=true,GuestKey=invite});
        again.OpenArchive();
        var row=again.Playlist().Single();
        check(row.Title==saved.Title && row.Length==saved.Length,"set persists and can be downloaded after reopening");
        using(var download=again.SavedSet(row.Id!.Value)!.Value.Stream)
            check(download.Length>saved.Length*39500,"saved MP3 download contains both decks");
        var server=new PhoneServer(again,()=>Task.FromResult(true),_=>Task.FromResult(200));
        await using var guest=await server.StartWeb(0,invite);
        await using var owner=await server.StartWeb(0,null);
        foreach(var root in new[]{guest.Urls.Single()+"/listen/"+invite,owner.Urls.Single()})
        {
            using var web=new HttpClient();
            web.DefaultRequestHeaders.Add("Sec-Fetch-Site","same-origin");
            web.DefaultRequestHeaders.Range=new(0,4095);
            var response=await web.GetAsync(root+"/download/"+row.Id);
            check((int)response.StatusCode==206 && (await response.Content.ReadAsByteArrayAsync()).Length==4096,
                "private and guest downloads serve a range from the completed set");
        }
        await again.CloseArchive();
    }

    internal static async Task Render(string folder,Action<bool,string> check)
    {
        Paths.Models=Models.Load();
        Directory.CreateDirectory(folder);
        Paths.Data=folder;
        Paths.Songs=Path.Combine(folder,"Songs");
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct=stop.Token;
        var bus=new Mixer();
        bus.Apply(new Settings {LiveSet=true,Volume=100});
        var clock=Stopwatch.StartNew();
        double Now()=>clock.Elapsed.TotalSeconds;
        var first=new Tune("Cloud Glass","Techno",128,"","Instrumental deep techno at 128 BPM. Rolling sub bass, a steady floor kick, shimmering hats, hazy analogue chords in D minor, gradual layered build then bass drop. Strictly instrumental.",Random.Shared.Next(10000000));
        var second=new Tune("Ember Shift","Trance",128,"","Melodic progressive trance at 128 BPM. D minor, unbroken four-on-the-floor kick, pulsing sub, bright plucked synths and fluttering hats, airy hushed female singing, rhythmic breakdown and lift.",Random.Shared.Next(10000000))
            {Vocals=true,Lyrics="[Intro]\n[Verse]\nBreathe in the silver lining\nRain on the edge of town\nStreetlights are softly shining\nNothing can pull us down\n[Instrumental]\n[Chorus]\nNo more waiting for the sky\nWe could build a sunrise here\n[Drop]\n[Instrumental]"};
        foreach(var t in new[]{first,second})
        {
            var info=await Local.Json("http://127.0.0.1:23765/api/info",null,ct);
            if(info["busy"]?.GetValue<bool>()==true) throw new IOException("ACE in use, deferring integration probe");
            var start=Now();
            string path=Path.Combine(folder,t.Title+".f32");
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            Console.WriteLine($"begin {t.Genre}");
            double ready=0;
            var song=await Ace.Create(LiveDeck.Arrange(t,128),_=>{},_=>{},ct,preview:s=>{
                bus.Load(s);
                ready=Now()-start;
                Console.WriteLine($"preview at {ready:F2} s with {s.Deck!.Available/48000d}s");
            });
            var deck=song.Deck!;
            check(deck.Complete && deck.Available>=120*Song.Hz && ready>0 && ready<Now()-start,"Flash raw feed publishes before render completes");
            Console.WriteLine($"duration {deck.Available/48000d:F2} s in {Now()-start:F2}s, phase {deck.Cue}, phrase {deck.Phrase(1)}, early {deck.Exit(0,true)}, normal {deck.Exit(0,false)}");
            output.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(song.Pcm.AsSpan(0,deck.Available*2)));
        }
        check(bus.Production.Count==1,"two playable decks");
    }
}
