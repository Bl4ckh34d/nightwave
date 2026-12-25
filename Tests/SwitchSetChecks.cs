using Nightwave;

internal static class SwitchSetChecks
{
    const int Hz=Song.Hz;
    internal static void Run(LiveDeck a,LiveDeck b,Action<bool,string> check)
    {
        var settings=new Settings {LiveSet=true,Volume=100,MusicFiles=Retention.Limited};
        var radio=new Radio(settings);
        var m=radio.Bus;
        int tapes=0;
        m.NewRecording=_=>{tapes++;return null!;};
        m.Load(a.Song);
        var guest=Guid.NewGuid();
        var order=GuestSet.Create(settings,"House","Nightfall","Test") with {Starter=guest,Direct=true};
        check(radio.SwitchSet(true,131,guest,order),"a guest can order a direct transition while a set is on air");
        var draft=order.Prepare(null,radio.Options,a.Song.Track,[]);
        var fresh=new LiveDeck(draft,b.Song.Pcm);
        fresh.Publish(fresh.Song.Frames,true);
        check(m.Enqueue(a.Song,fresh.Song) && !m.Enqueue(fresh.Song,a.Song),
            "the new set accepts the fresh opener and rejects late work for the old set");
        m.PrepareSetMix(default);
        var plan=m.Auditioned!.Normal;
        check(plan.Kind==Move.Ramp && plan.Beats==8,
            "a paid handover between compatible grids selects a two-bar tempo ramp");
        int length=plan.Audio.Length/2;
        check(Math.Abs(plan.Entry+length-b.MixIn.Frame)<Hz*.03 &&
            Math.Abs(length-8d*120*Hz/(126+131))<Hz*.03,
            "the shared tempo curve lands at the detected bass return, skipping the intro");
        var block=new float[2054];
        int left=plan.From-a.Cue;
        while(left>0)
        {
            int n=Math.Min(block.Length/2,left);
            m.Read(block,0,2*n);left-=n;
        }
        var broadcast=new float[2*length];
        m.Read(broadcast,0,broadcast.Length);
        check(m.State.Now==fresh.Song && m.State.Frame==plan.Entry+length && !m.State.Mixing &&
            m.LastMove==plan.Kind && !m.SetQueued && !m.CanBook(guest) && m.CanBook(Guid.NewGuid()) && tapes==2,
            "the opener reaches the drop on the broadcast clock, starts a new tape and reopens one successor slot");
        check(Math.Abs(broadcast[0]-a.Song.Pcm[2*plan.From])<.00001 &&
            Math.Abs(broadcast[^1]-fresh.Song.Pcm[(plan.Entry+length)*2-1]*plan.Gain)<.00001,
            "the ramp joins untouched audio at both ends");
        m.Clear();
        VerifyClock(124,132,check);
        VerifyClock(132,124,check);
        var exit=a.Cues(90*Hz,116*Hz,a.MusicalEnd,false,a.Cue).First();
        var entry=b.Cues(20*Hz,62*Hz,b.MusicalEnd,true,b.Cue).First();
        var carry=new Pairing(exit,entry,Move.Carry,12,(int)Math.Round(entry.Beat*12),1,1,0,1,1,0,
            (int)Math.Round(5*entry.Beat));
        var extended=LiveRender.RampedBlend(carry,a,b,default);
        check(extended!=null && extended.Beats==12 &&
            Math.Abs(extended.Entry+extended.Audio.Length/2-entry.Frame-12*entry.Beat)<1 &&
            extended.Audio.AsSpan(extended.Audio.Length-256).SequenceEqual(b.Song.Pcm.AsSpan(
                2*extended.Entry+extended.Audio.Length-256,256)),
            "a continuing melody shares the first eight beats of tempo change and returns to native stereo");
        var fast=LiveGrooveChecks.Beat(972,174,30*Hz+4200,138);
        var jump=new LiveDeck(draft with {Bpm=174},fast.Song.Pcm);
        jump.Publish(jump.Song.Frames,true);
        var alt=LivePlanner.Audition(a,jump,0,a.Cue,0,default);
        check(alt?.Normal.Kind==Move.Cut && Math.Abs(alt.Normal.Entry-(30*Hz+4200))<Hz/50,
            "a jump from 126 to 174 BPM resets on the incoming drop without a stretched beat");
    }

    static void VerifyClock(int from,int to,Action<bool,string> check)
    {
        var grid=new TempoRamp(60d*Hz/from,60d*Hz/to);
        int frames=grid.Frames;
        var signals=new List<int[]>();
        foreach(var period in new[]{grid.A,grid.B})
        {
            // Unrelated source spacings. Pin a short click on each beat on
            // the left and a continuous 440 Hz pitch reference on the right.
            var test=new float[2*((int)Math.Ceiling(period*8)+Hz)];
            for(int i=0;i<test.Length/2;i++) test[2*i+1]=(float)Math.Sin(2*Math.PI*i*440/Hz);
            for(int beat=0;beat<8;beat++) test[2*(int)Math.Round(beat*period)]=1;
            var output=new float[2*frames];
            LiveRender.Align(test,0,period,period,frames,output,default,grid);
            var hits=new List<int>();
            int cycles=0;
            for(int i=0;i<frames;i++)
            {
                if(output[2*i]>.8) hits.Add(i);
                if(i>0 && output[2*i-1]<0 && output[2*i+1]>=0) cycles++;
            }
            check(Math.Abs((double)cycles*Hz/frames-440)<1.2,
                $"pitch preserved on {from} to {to} BPM deck ({(double)cycles*Hz/frames:F2} Hz)");
            signals.Add(hits.ToArray());
        }
        var ideal=Enumerable.Range(0,8).Select(grid.At).ToArray();
        if(!signals.All(h=>h.SequenceEqual(ideal)))
            Console.WriteLine($"Grid {string.Join(',',ideal)} vs {string.Join(',',signals[0])} vs {string.Join(',',signals[1])}");
        check(signals.All(h=>h.SequenceEqual(ideal)) && ideal.Select((at,n)=>Math.Abs(grid.Phase(at)-n)).Max()<.00005,
            $"{from} to {to} BPM both decks strike all eight beats on the same output samples");
    }

    internal static async Task Record(Action<bool,string> check)
    {
        var root=Directory.CreateTempSubdirectory("nightwave-tapes-");
        var songs=Paths.Songs;
        var models=Paths.Models;
        Paths.Songs=root.FullName;
        Paths.Models=new Models {Llama=Path.Combine(root.FullName,"absent.exe")};
        try
        {
            foreach(bool radio in new[]{false,true})
            {
                var m=new Mixer();
                var tapes=new List<LiveRecording>();
                var files=new System.Collections.Concurrent.ConcurrentBag<Mp3Recording.Info>();
                LiveRecording RecordTape(int bpm,SetBookmark? restore=null)
                {
                    var tape=new LiveRecording(new StudioChat(),bpm,(path,title)=>
                    {
                        if(path==null) return;
                        using var stream=File.OpenRead(path);
                        if(Mp3Recording.Inspect(stream,false) is { } info) files.Add(info);
                    },restore);
                    tapes.Add(tape);
                    return tape;
                }
                void Attach() {m.NewRecording=bpm=>RecordTape(bpm); m.ResumeRecording=b=>RecordTape(b.Bpm,b);}
                Attach();
                try
                {
                    var s=new Settings{LiveSet=true,Volume=100,MusicFiles=Retention.Limited,SessionBpm=120,Genres=["Techno"]};
                    m.Apply(s);
                    LiveDeck Source(Tune tune,int frames)
                    {
                        var pcm=new float[frames*2];
                        for(int n=0;n<frames;n++)
                            pcm[2*n]=pcm[2*n+1]=(float)(.2*Math.Sin(n*2*Math.PI*tune.Bpm/Hz));
                        var d=new LiveDeck(tune,pcm);
                        d.Publish(frames,true);
                        return d;
                    }
                    var old=Source(new Tune("One","House",120,"","",992),10*Hz+257);
                    m.Load(old.Song);
                    if(radio) m.Load(Source(old.Song.Track with {Seed=993},13*Hz+109).Song);
                    var chunk=new float[2*1301];
                    void Read()=>m.Read(chunk,0,chunk.Length);
                    Read();
                    var off=s with {LiveSet=false,SessionBpm=0};
                    m.Apply(off);
                    Read();
                    m.Apply(s);
                    Read();
                int restarts=radio ? 0 : 2;
                for(int close=0;close<restarts;close++)
                {
                    for(int j=0;j<113;j++) Read();
                    int frame=m.State.Frame;
                    m.SaveResume(); m.Clear();
                    m=new Mixer(); Attach(); m.Apply(s);
                    check(m.RestoreResume(s) && m.State.Frame==frame && m.State.Now?.Download.Id==old.Song.Download.Id &&
                        files.IsEmpty && tapes.Count==2+close,"restart resumes a partial MP3 without publishing it");
                    m.Pause(false);
                }
                m.Apply(off,Guid.NewGuid());
                    var guest=Guid.NewGuid();
                    var next=s with {SessionBpm=172};
                    var order=GuestSet.Create(next,"Neurofunk","","Test") with {Starter=guest};
                    m.Apply(next,guest,order);
                    var opener=Source(order.Prepare(null,next,old.Song.Track,[]),11*Hz+581);
                    check(m.Enqueue(m.Production.Tail,opener.Song),"booking accepts the opening deck");
                    bool regular=false;
                    for(int i=0;i<1400 && m.State.Now!=opener.Song;i++)
                    {
                        Read();
                        if(m.State.Now is { Deck:null,Download.Live:false }) regular=true;
                    }
                    check(m.State.Now==opener.Song && regular==radio && tapes.Count==2+restarts,
                        "owner undo preserves the first tape and a fresh set starts its own recording"+(radio?" after radio":" immediately"));
                    m.Apply(off);
                    for(int i=0;i<500 && m.State.Frame<opener.MusicalEnd;i++) Read();
                    for(int i=0;i<100;i++) Read();
                    check(m.State.Waiting && chunk.Any(x=>x!=0) && tapes.Count==2+restarts,
                        "a short final deck also has an on-air hold outside the closed tape");
                    await Task.WhenAll(tapes.Select(t=>t.Finished)).WaitAsync(TimeSpan.FromSeconds(15));
                    check(files.Count==2 && files.Any(f=>f.Bpm==120 && f.Samples==old.MusicalEnd) &&
                        files.Any(f=>f.Bpm==172 && f.Samples==opener.MusicalEnd),
                        "FFmpeg writes two sample-exact live MP3s"+(radio?" excluding the entire radio interlude":" at a mid-buffer switch"));
                }
                finally
                {
                    m.Clear();
                    foreach(var tape in tapes) tape.Finish();
                    await Task.WhenAll(tapes.Select(t=>t.Finished));
                }
            }
        }
        finally {Paths.Songs=songs;Paths.Models=models;root.Delete(false);}
    }
}
