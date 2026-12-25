using Nightwave;

internal static class LiveChecks
{
    static void ResumeBooking(Action<bool,string> check)
    {
        var opts=new Settings{Volume=100,SetPreset="Dubstep",Genres=["Techno"],MusicFiles=Retention.None};
        var station=new Radio(opts);
        var current=new Song(new Tune("Current","Techno",136,"","",23),new float[2*Song.Hz*23],"");
        var ready=new Song(current.Track with {Seed=24},new float[2*Song.Hz*23],"");
        station.Bus.Load(current); station.Bus.Load(ready);
        var wish=new StudioMessage("@Mara 170 BPM please","River");
        check(SetStyles.Initial(opts.SetPreset)=="Dubstep" &&
            station.StartOwnerSet(160,"Neurofunk","Machines in a cave","Rae") &&
            station.Bus.State.Now==current && station.Bus.Production.Next==ready &&
            station.Inbox.Post(wish,true,Guid.NewGuid()),"owner booking leaves ready radio intact and unrelated requests pending");
        var id=station.Bus.Production.Guest!.Id;
        station.Stop(resumeOnOpen:true).GetAwaiter().GetResult();
        var reopen=new Radio(Settings.Load());
        check(reopen.ResumeSession(),"station restores a pending set reservation");
        check(reopen.Bus.Production.Guest is {Owner:true,Opening.Text:"Machines in a cave"} opener &&
            opener.Id==id && reopen.Options.EffectiveBpm==160,"opening text, owner and tempo survive a full close");
        check(reopen.Bus.Production.Now?.Download.Id==current.Download.Id &&
            reopen.Bus.Production.Next?.Download.Id==ready.Download.Id,"prepared radio before the opening stays in order");
        check(reopen.Inbox.Count==1 && reopen.Inbox.Peek(false)==wish,"@ requests survive a full station close");
        reopen.Inbox.Delivered(wish);
        reopen.Bus.Clear();
    }

    internal static async Task Levels(Action<bool,string> check)
    {
        check(DecoderFeed.FilterStrength==1.5,"radio, sets and covers use Hissyfilter strength 1.5");
        const int hz=Song.Hz;
        var t=new Tune("Pulse","Techno",128,"","",1);
        var cover=t with {Listener=new("Techno","Blue beaches","Ok","Pilot"){ScoreGenre="Reggae"},SetKey="A minor"};
        var request=new JsonObject{["caption"]=Ace.LiveCaption(cover),["score"]="invalid",["bpm"]=128};
        int attempts=0;
        await Ace.Submit(cover,request,_=>{},default,data=>
        {
            if(++attempts==1) throw new Local.ResponseError(System.Net.HttpStatusCode.BadRequest,"bad score");
            return Task.FromResult<JsonNode>(new JsonObject());
        });
        check(attempts==2 && !request.ContainsKey("score") && request["bpm"]!.GetValue<int>()==128 &&
            request["caption"]!.ToString().Contains("Reggae") && request["caption"]!.ToString().Contains("Techno") &&
            request["caption"]!.ToString().Length+Ace.LyricBudget(cover)<=4096,
            "rejected ABC falls back once to the same wish, set genre and BPM within the caption limit");
        using(var radio=new RadioFeed(true))
        {
            int read=0;
            Task<byte[]> Raw(int from,int to,CancellationToken token)
            {
                if(read!=from) throw new InvalidDataException("Decoder read out of order");
                read=to;
                var values=new byte[8*(to-from)];
                var floats=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,float>(values);
                for(int n=0;n<to-from;n++)
                {
                    floats[2*n]=1.33f*MathF.Sin((n+from)%480*2*MathF.PI/480);
                    floats[2*n+1]=-.5f*floats[2*n];
                }
                return Task.FromResult(values);
            }
            await radio.Accept(19*hz,false,Raw,default);
            check(read==16*hz,"radio receives filtered decoder blocks while the next window renders");
            await radio.Accept(60*hz,true,Raw,default);
            byte[]? export=null;
            var recorded=Song.FromWave(radio.Wave(),t with {Bars=32,Bounds=new SongRange(60,120)},(_,wav)=>export=wav);
            check(recorded.Frames==60*hz && read==60*hz && export?.Length==44+60*hz*6 &&
                recorded.Pcm.All(float.IsFinite) && recorded.Pcm[240]>0 && Math.Abs(recorded.Pcm[240]+2*recorded.Pcm[241])<.00001f,
                "streamed radio preserves full float headroom, stereo balance, bar length and the shared MP3 master");
        }
        var deck=new LiveDeck(t,new float[72*hz*2]);
        using var stream=new LiveFeed(deck,true,_=>{});
        await stream.Accept(72*hz,true,(start,end,token)=>
        {
            byte[] data=new byte[(end-start)*8];
            var floats=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,float>(data);
            for(int i=0;i<floats.Length;i+=2)
                floats[i]=floats[i+1]=(float)Math.Sin(2*Math.PI*80*(start+i/2)/hz)*(start+i/2<60*hz?.1f:.65f);
            return Task.FromResult(data);
        },default);
        double Rms(int second)
        {
            var window=deck.Song.Pcm.AsSpan(2*hz*second,2*hz);
            double power=0;
            foreach(float x in window) power+=x*x;
            return Math.Sqrt(power/window.Length);
        }
        check(Math.Abs(Rms(40)-Rms(59))<.001,
            "a later loud section cannot pull down the preceding four seconds at a decoder boundary");
        check(Rms(40) is >.12 and <.15 && Rms(68) is >.12 and <.18,
            "a loud late drop recovers near station level without boosting a quiet intro again");
    }

    internal static async Task Web(Action<bool,string> check)
    {
        long now=1;
        var wallet=new GuestCredits(()=>now);
        string key=PhoneServer.NewInvite(),tab=Guid.NewGuid().ToString("N");
        var opts=new Settings{PhoneEnabled=true,GuestKey=key};
        var radio=new Radio(opts){Running=true};
        var http=new PhoneServer(radio,()=>Task.FromResult(true),_=>Task.FromResult(200),wallet);
        await using var guest=await http.StartWeb(0,key);
        await using var owner=await http.StartWeb(0,null);
        using var client=new HttpClient{BaseAddress=new Uri(guest.Urls.Single()+"/listen/"+key+"/")};
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site","same-origin");
        client.DefaultRequestHeaders.Add("X-Nightwave","settings");
        client.DefaultRequestHeaders.Add("X-Nightwave-Session",tab);
        using var landing=await client.GetAsync("");
        var cookie=landing.Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=')[1];
        var id=PhoneServer.BrowserId(cookie);
        radio.Bus.Load(new Song(new Tune("Pulse","Techno",128,"","",1),new float[96000*60],""));
        radio.Bus.PhoneMix+=_=>{};
        using var stream=wallet.Open(id,tab);
        stream.Sent(true);
        async Task<int> Post(string text,bool privatePage=false)
        {
            using var reply=await client.PostAsJsonAsync(privatePage?owner.Urls.Single()+"/studio":"studio",
                new StudioMessage(text,"Alex"));
            return (int)reply.StatusCode;
        }
        async Task<int> Button(bool enabled,bool privatePage=false,int bpm=0)
        {
            using var reply=await client.PostAsJsonAsync(privatePage?owner.Urls.Single()+"/set":"set",new { enabled,bpm });
            return (int)reply.StatusCode;
        }
        check(await Button(true)==409 && !radio.Options.LiveSet,"insufficient funds keep the guest button off");
        for(int i=0;i<2020;i++) { now+=3000;stream.Sent(true); }
        check(await Post("@Mara start live set")==409 && await Post("Mara, please start the set!")==409 &&
            await Post("/set on")==409 && !radio.Options.LiveSet && radio.Inbox.Count==0 && wallet.Status(id,tab).Balance==101,
            "even fully funded guest chat cannot change mode, queue a track or spend credits");
        check(await Button(false)==409 && wallet.Status(id,tab).Balance==101,
            "stale button already at the desired mode costs nothing");
        async Task<int> OwnerTempo(int bpm,bool privatePage)
        {
            using var reply=await client.PostAsJsonAsync(privatePage?owner.Urls.Single()+"/tempo":"tempo",new {bpm});
            return (int)reply.StatusCode;
        }
        check(await OwnerTempo(126,true)==404 && await OwnerTempo(99,false)==404 &&
            await Button(true,false,301)==400 && wallet.Status(id,tab).Balance==101,
            "no global tempo control and invalid set BPM rejected before billing");
        check(await Button(true,false,172)==200 && radio.Options.LiveSet && radio.Options.EffectiveBpm==172 &&
            Settings.Load().EffectiveBpm==172 && wallet.Status(id,tab).Balance==1 &&
            Settings.Load().LiveSet, "Funnel button switches the saved station mode for exactly 100 credits");
        check(await Button(true)==409 && await Button(false)==409 && wallet.Status(id,tab).Balance==1 &&
            wallet.Status(id,tab).SetCooldown==900, "no repeat, no double billing");
        check(await OwnerTempo(142,true)==404 && radio.Options.EffectiveBpm==172 &&
            Settings.Load().EffectiveBpm==172,"a guest booking keeps its set tempo");
        check(await Post("Mara, could you stop the set please?",true)==200 && radio.Options.EffectiveBpm==0 && !radio.Options.LiveSet &&
            radio.Inbox.Count==0 && wallet.Status(id,tab).Balance==1,"owner can tell Mara to stop during guest cooldown");
        check(await Post("Hey Mara, start the Set!",true)==200 && radio.Options.LiveSet &&
            await Button(false,true)==200 && !radio.Options.LiveSet && wallet.Status(id,tab).Balance==1,
            "owner can address Mara or use the private button for free");
        using var start=await client.PostAsJsonAsync(owner.Urls.Single()+"/set",
            new {enabled=true,bpm=167,genre="Neurofunk",text="Robots on the moon"});
        var saved=Settings.Load();
        check(start.IsSuccessStatusCode && saved.EffectiveBpm==167 &&
            SetStyles.For(saved,null).Genres.SequenceEqual(["Neurofunk"]) &&
            radio.Bus.Production.Guest is {Genre:"Neurofunk",Opening.Text:"Robots on the moon"} &&
            radio.Bus.SetQueued && wallet.Status(id,tab).Balance==1,
            "private form reserves a new opener and stores the exact genre and tempo for free");
        check(await Button(false,true)==200 && Settings.Load().SetPreset==saved.SetPreset && Settings.Load().EffectiveBpm==0,
            "radio retains the owner set genre and returns to auto BPM");
        using var missing=await client.PostAsJsonAsync(owner.Urls.Single()+"/set",new {owner=true});
        check((int)missing.StatusCode==400,"a missing set target never defaults to off");
        for(int i=0;i<2000;i++) { now+=3000;stream.Sent(true); }
        check(await Post("Mara start the set",true)==200 && await Post("Mara stop the set")==409 && radio.Options.LiveSet &&
            await Button(false)==200 && !radio.Options.LiveSet && wallet.Status(id,tab).Balance==1,
            "guest needs the paid button to stop the set too");
        Action<byte[]> receiver=_=>{};
        radio.Bus.Connect(ListenerNames.WebSession(tab,true),receiver);
        var roster=http.Roster();
        var ticket=roster.Single(row=>row.Reward!=null).Reward!.Value;
        Action<byte[]> parallel=_=>{};
        using(var overlap=wallet.Open(id,tab))
        {
            overlap.Sent(true);
            // Same tab overlaps a request without the browser cookie and one with it.
            radio.Bus.Connect(ListenerNames.WebSession(tab,true),parallel,id);
            var during=http.Roster();
            check(during.Length==roster.Length && radio.Listeners==roster.Length &&
                during.Single(row=>row.Reward!=null).Reward==ticket,
                "a guest reconnect with a missing cookie keeps one row and one usable reward");
            var view=await client.GetFromJsonAsync<JsonObject>(owner.Urls.Single()+"/state?audience=1");
            check(view!["listeners"]!.GetValue<int>()==roster.Length &&
                view["tunedIn"]!.AsArray().Count==roster.Length &&
                view["rewards"]!.AsArray().Count(row=>row?["ticket"]!=null)==1,
                "owner web roster, listener count and reward targets stay in sync through a mixed reconnect");
            Action<byte[]> different=_=>{};
            var otherBrowser=Guid.NewGuid();
            using(var otherWallet=wallet.Open(otherBrowser,tab))
            {
                otherWallet.Sent(true);
                radio.Bus.Connect(ListenerNames.WebSession(tab,true),different,otherBrowser);
                check(http.Roster().Length==roster.Length && http.Roster().All(row=>row.Reward==null)
                    && http.Reward(ticket)==null && wallet.Status(otherBrowser,tab).Balance==0,
                    "a lease with conflicting cookies cannot be rewarded or link two wallets");
                radio.Bus.Disconnect(different);
            }
            radio.Bus.Disconnect(parallel);
        }
        async Task<int> Reward(bool privatePage)
        {
            using var reply=await client.PostAsJsonAsync(privatePage?owner.Urls.Single()+"/reward":"reward",new {ticket});
            return (int)reply.StatusCode;
        }
        check(await Reward(false)==404 && await Reward(true)==200 && await Reward(true)==200 &&
            wallet.Status(id,tab).Balance==21,"only the owner can give ten credits per click");
        radio.Bus.Disconnect(receiver);
        check(await Reward(true)==409 && wallet.Status(id,tab).Balance==21,"retired listener row cannot be rewarded");
        stream.Dispose();
        using var replacement=wallet.Open(Guid.NewGuid(),tab);
        replacement.Sent(true);
        radio.Bus.Connect(ListenerNames.WebSession(tab,true),receiver);
        check(await Reward(true)==409,"a stale button cannot reward the next browser using the same name or session");
        var secondTicket=http.Roster().Single(row=>row.Reward!=null).Reward!.Value;
        for(int n=1;n<=20;n++)
            if(http.Reward(secondTicket)!=n*10) throw new InvalidDataException("Reward counter");
        check(http.Reward(secondTicket)==null && http.Roster().Single(row=>row.Reward!=null).Balance==200,
            "owner rewards respect the existing 200-credit ceiling");
        radio.Bus.Disconnect(receiver);

        // Two distinct guest wallets. A guest ends a real section and the
        // other reserves a fresh opener before the first section is over.
        using var peer=new HttpClient{BaseAddress=client.BaseAddress};
        string peerTab=Guid.NewGuid().ToString("N");
        peer.DefaultRequestHeaders.Add("Sec-Fetch-Site","same-origin");
        peer.DefaultRequestHeaders.Add("X-Nightwave","settings");
        peer.DefaultRequestHeaders.Add("X-Nightwave-Session",peerTab);
        using var welcome=await peer.GetAsync("");
        var peerId=PhoneServer.BrowserId(welcome.Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=')[1]);
        using var listen=wallet.Open(peerId,peerTab);
        listen.Sent(true);
        using var first=wallet.Open(id,tab);
        first.Sent(true);
        for(int i=0;i<4020;i++) { now+=3000;listen.Sent(true);first.Sent(true); }
        radio.Bus.Clear();
        radio.SwitchSet(true,120);
        var part=LiveGrooveChecks.Beat(960,120,4800);
        radio.Bus.Load(part.Song);
        var spare=LiveGrooveChecks.Beat(961,120,4800);
        radio.Bus.Load(spare.Song);
        async Task NoNext(string phase)
        {
            string root=owner.Urls.Single();
            var privateState=await client.GetFromJsonAsync<JsonObject>(root+"/state");
            var publicState=await client.GetFromJsonAsync<JsonObject>("state");
            var before=wallet.Status(id,tab);
            using var privateMove=await client.PostAsJsonAsync(root+"/track",new {direction="next"});
            using var publicMove=await client.PostAsJsonAsync("skip",new {trackId=part.Song.Download.Id});
            check(privateState!["canSkip"]!.GetValue<bool>()==false && publicState!["canSkip"]!.GetValue<bool>()==false &&
                (int)privateMove.StatusCode==409 && (int)publicMove.StatusCode==409 &&
                !radio.Bus.State.Skip && wallet.Status(id,tab)==before,
                "private and funded guest HTTP skips are refused without charging while "+phase);
        }
        await NoNext("mixing a live set");
        radio.Options=radio.Options with {SetPreset="Trance",Genres=["Reggae","Rock"]};
        var genres=SetStyles.For(radio.Options,part.Song.Track).Genres.Order(StringComparer.OrdinalIgnoreCase);
        async Task<string> VerifyRotation(string phase)
        {
            var state=await client.GetFromJsonAsync<JsonObject>("state?rotation=");
            var ownerState=await client.GetFromJsonAsync<JsonObject>(owner.Urls.Single()+"/state?rotation=");
            check(state!["genreCount"]!.GetValue<int>()==genres.Count() &&
                state["rotation"]!.AsArray().Select(n=>n!.GetValue<string>()).SequenceEqual(genres) &&
                JsonNode.DeepEquals(state["rotation"],ownerState!["rotation"]),"rotation follows audible set on both web players "+phase);
            return state["rotationVersion"]!.GetValue<string>();
        }
        var activeVersion=await VerifyRotation("before a booking");
        async Task<int> Queue(HttpClient account)
        {
            using var reply=await account.PostAsJsonAsync("set",new {enabled=true,follow=true,bpm=126,genre="House",text="Midnight rain"});
            return (int)reply.StatusCode;
        }
        var race=await Task.WhenAll(Queue(client),Queue(peer));
        check(race.Order().SequenceEqual(new[]{200,409}) && radio.Options.LiveSet &&
            radio.Bus.Production.Next==spare.Song && radio.Bus.Production.Guest?.Opening?.Text=="Midnight rain" &&
            wallet.Status(id,tab).Balance+wallet.Status(peerId,peerTab).Balance==300,
            "one paid successor wins concurrent orders, preserving the prepared live section");
        for(int i=0;i<2020;i++) { now+=3000;listen.Sent(true);first.Sent(true); }
        check(await VerifyRotation("with a queued successor")==activeVersion,"queued guest leaves the active rotation cached");
        check(await Queue(peer)==409 && await Button(false)==409 && wallet.Status(peerId,peerTab).Balance==200,
            "a booked successor cannot be displaced, cancelled by another guest or charged twice");
        radio.SwitchSet(false);
        radio.Bus.Clear();
        radio.SwitchSet(true,120);
        radio.Bus.Load(part.Song);
        radio.Bus.Load(spare.Song);
        check(await Button(false)==200 && !radio.Options.LiveSet,"first guest pays to end this live section");
        await NoNext("finishing the last set piece");
        async Task<int> Order(string genre,string text)
        {
            using var reply=await peer.PostAsJsonAsync("set",new {enabled=true,bpm=172,genre,text});
            return (int)reply.StatusCode;
        }
        check(await Order("No such genre","Rain")==400 && await Order("Neurofunk",new string('a',241))==400 &&
            wallet.Status(peerId,peerTab).Balance==200,"reject invalid opening requests before charging the guest");
        check(await Button(true)==409 && await Order("Neurofunk","A storm over the ocean")==200 &&
            radio.Options.EffectiveBpm==172 && wallet.Status(peerId,peerTab).Balance==100 &&
            await Order("Techno","new order")==409,"another guest can queue one new set during the ending, only one payment");
        check(radio.Bus.State.Next is {Deck:null,Download.Live:false} ready && ready.Track.Seed==spare.Song.Track.Seed &&
            radio.Bus.State.Now==part.Song,"a guest start puts the old backup on regular radio, never back in the live mix");
        var booking=radio.Bus.Production.Guest!;
        var draft=booking.Prepare(new ListenerIdea("Rock","a storm at 84 BPM","","Model"),radio.Options,radio.Bus.Production.Tail?.Track,[]);
        check(draft.OpensSet && draft.Genre=="Neurofunk" && draft.Bpm==172 && draft.LockedTempo &&
            draft.Listener?.OnAir is {Text:"A storm over the ocean"} request &&
            request.Name==booking.Opening!.Name && request.Name!="Model" && draft.Listener.Theme.Contains("172 BPM"),
            "the opener uses the paying listener, studio wish, chosen genre and locked BPM");
        check(SetStyles.Rotation(radio.Options,draft,true).SequenceEqual(["Neurofunk"]) &&
            SetStyles.Rotation(radio.Options,draft,false)==radio.Options.Genres,
            "a guest set shows its booked genre, a radio interlude restores the owner's rotation");
        var opening=new LiveDeck(draft,new float[Song.Hz*4]);
        opening.Publish(opening.Song.Frames,true);
        check(radio.QueueProduction(radio.Bus.Production.Tail,opening.Song,null,null) &&
            radio.Bus.Production.Second==opening.Song && radio.Bus.Production.Guest?.Opening==null,
            "the opener queues after the retained radio backup and consumes only its own wish");
        var follow=radio.Bus.Production.Guest!.Prepare(null,radio.Options,draft,[]);
        check(!follow.OpensSet && follow.Listener==null && follow.Genre=="Neurofunk" && follow.Bpm==172 &&
            follow.SetKey==draft.SetKey && follow.GuestSetId==draft.GuestSetId,
            "later guest pieces keep the genre, key and BPM without repeating the opening text");
    }

    internal static void Run(Action<bool,string> check)
    {
        ResumeBooking(check);
        var normal=new Song(new Tune("Air","Techno",128,"","",71),new float[256],"");
        var live=new LiveDeck(normal.Track,new float[256]).Song;
        var forced=new Settings();
        var baseTrack=(normal.Track with {Prompt="Techno, 128 BPM"}).Arrange(165,Random.Shared);
        var wish=baseTrack with {Listener=new("Techno","late night","", ""){Context=new("please play techno at 146 BPM","Mara",false,"","","")}};
        check(Tempo.Radio(baseTrack) is {Bpm:128,LockedTempo:false} && Tempo.Radio(wish).Bpm==146 &&
            Tempo.Radio(baseTrack).Bpm==128 && new StudioMessage("@Mara 143 BPM please").MusicCommand &&
            new StudioMessage("@Miles BPM 175").MusicCommand && !new StudioMessage("@Mara was that 143 BPM?").MusicCommand,
            "a BPM-only request uses a music slot and overrides the automatic tempo once");
        var setTrack=LiveDeck.Arrange(wish with {Prompt="146 bpm"},195);
        check(setTrack.Bpm==195 && setTrack.Prompt=="195 BPM" && setTrack.LockedTempo &&
            (forced with {SessionBpm=180}).EffectiveBpm==0,"set lock overrides requests, including outside the automatic range");
        var guestSet=forced with {LiveSet=true,SessionBpm=175};
        var leave=PhoneOptions.From(guestSet);
        check(new PhoneChange(leave,leave with {LiveSet=false}).Apply(guestSet,out var returned)==200 &&
            returned.SessionBpm==0 && returned.EffectiveBpm==0,
            "ending a guest set through settings restores automatic tempo");
        check(Tempo.Radio(wish with { Listener=wish.Listener! with {Context=wish.Listener!.Context! with {Text="BPM 152, please"}}}).Bpm==152,
            "explicit request accepts BPM before the number");
        var clicks=new float[2*Song.Hz*31];
        for(int k=0;k<65;k++)
        {
            int start=(int)Math.Round(k*Song.Hz*60d/131);
            for(int n=0;n<2200;n++) clicks[2*(start+n)]=clicks[2*(start+n)+1]=.4f*(float)Math.Sin(n*.011)*(1-n/2200f);
        }
        check(new Song(baseTrack,clicks,"").Download.MeasuredBpm==131 &&
            new Song(baseTrack,new float[clicks.Length],"").Download.MeasuredBpm==0,
            "actual 131 BPM detected over a 128 BPM prompt, silence never claims a measurement");
        check(Radio.RadioIntro(false,normal,normal) && !Radio.RadioIntro(true,normal,live) &&
            !Radio.RadioIntro(true,live,live) && !Radio.RadioIntro(false,live,normal),
            "only normal radio records spoken transitions");
        var settings=new Settings();
        var change=new PhoneChange(PhoneOptions.From(settings),PhoneOptions.From(settings) with {LiveSet=true});
        var style=PhoneOptions.From(settings) with {SetPreset="Drum & Bass"};
        check(new PhoneChange(PhoneOptions.From(settings),style).Apply(settings,out var themed)==200 &&
            themed.SetPreset=="Drum & Bass" && themed.Genres.SequenceEqual(settings.Genres) &&
            new PhoneChange(style,style with {SetPreset="Unknown"}).Apply(themed,out _)==400,
            "private preset selection keeps normal rotation untouched and validates the wire value");
        var locked=SetStyles.For(themed with {LiveSet=true},null);
        check(locked.Genres.Contains("Liquid DnB") && locked.Genres.Contains("Techstep") &&
            !locked.Genres.Contains("Techno") && locked.Accepts("Neurofunk",false) &&
            !locked.Accepts("Post-rock",false) && locked.Accepts("Post-rock",true) && locked.Accepts("",false),
            "distinguish a direct stylistic match from a request that requires arrangement");
        var island=new ListenerIdea("Reggae","Blue beaches, 81 BPM","OK","Pilot")
            {Context=new("private request body","Mara",true,"request","","")};
        var adapted=locked.ArrangeRequest(island,false)!;
        var remix=LiveDeck.Arrange(ListenerIdea.Prepare(adapted,themed,null,[]),172,true,"A minor");
        var score=Ace.ScoreOptions(remix);
        check(locked.Genres.Contains(remix.Genre) && remix.Listener?.ScoreGenre=="Reggae" &&
            remix.Listener.Context==island.Context && remix.Listener.Name==island.Name &&
            !score["music"]!.GetValue<bool>() && score["abc"]!.GetValue<bool>() &&
            score["bpm"]!.GetValue<int>()==172 && score["timesignature"]!.ToString()=="4" &&
            score["keyscale"]!.ToString()=="A minor" && score["caption"]!.ToString().Contains("Reggae") &&
            !score.ToJsonString().Contains("private request body") && !score.ToJsonString().Contains("81 BPM"),
            "off-theme wishes keep credit and generate an original score in the source style on the locked set grid");
        string abc="X:1\nM:4/4\nQ:1/4=172\nL:1/32\nK:Am\nz32|z32|";
        check(Ace.FitsSet(abc,remix) && !Ace.FitsSet(abc.Replace("172","81"),remix) &&
            !Ace.FitsSet(abc.Replace("4/4","3/4"),remix) && !Ace.FitsSet(abc+"[Q:1/4=60]",remix),
            "reject mismatched meter, tempo or an embedded tempo change before sending the cover");
        var matching=island with {Genre="Neurofunk"};
        check(locked.ArrangeRequest(matching,false)==matching && locked.ArrangeRequest(null,false)==null &&
            SetStyles.For(themed with {SetPreset=SetStyles.Open},null).ArrangeRequest(island,false)==island,
            "direct wishes and open sets do not pay for a score session");
        var order=GuestSet.Create(themed,"House","","Pilot") with {Opening=null};
        var houseIdea=order.Style(themed).ArrangeRequest(island,true);
        var cover=order.Prepare(houseIdea,themed with {LiveSet=true,SessionBpm=126},null,[]);
        check(cover.Genre=="House" && cover.Bpm==126 && cover.Listener?.ScoreGenre=="Reggae" &&
            order.Style(themed).ArrangeRequest(island with {Genre="Acid House"},true)!.ScoreGenre=="Acid House",
            "locked guest sets arrange every other genre under the booked style");
        var auto=SetStyles.For(settings with {LiveSet=true,Genres=["Deep House","Organic House","Techno","Post-rock"]},
            new Tune("Test","Deep House",120,"","",5){SetAnchor="Deep House"});
        check(auto.Genres.SequenceEqual(new[]{"Deep House","Organic House"}) && auto.Accepts("French House",false) &&
            !auto.Accepts("Hard Techno",false),"Auto keeps the opening style and still admits related requests outside rotation");
        check(SetStyles.Names.All(n=>SetStyles.For(settings with {LiveSet=true,SetPreset=n},null).Genres
            is {Length:>0} g && g.All(st=>Genre.Resolve(st)!=null)),"every set preset has a usable catalogue");
        check(SetStyles.For(settings with {LiveSet=true,SetPreset="Open format"},null).Accepts("Dubstep",false),
            "open format keeps guest genre overrides");
        var roots=SetStyles.For(settings with {LiveSet=true,SetPreset="Reggae"},null);
        var rock=SetStyles.For(settings with {LiveSet=true,SetPreset="Rock"},null);
        var postRock=SetStyles.For(settings with {LiveSet=true,SetPreset="Post-rock"},null);
        check(roots.Tempo==78 && roots.Accepts("Dub",false) && roots.Accepts("Roots Reggae",false) &&
            !roots.Accepts("Dubstep",false) && rock.Accepts("Classic Rock",false) && !rock.Accepts("Hard Techno",false) &&
            postRock.Accepts("Post-metal",false) && postRock.Accepts("Shoegaze",false),"reggae, rock and post-rock each have a dedicated request pool");
        var oneDrop=LiveDeck.Arrange(baseTrack with {Genre="Reggae",Bpm=78},null);
        check(oneDrop.Bpm==78 && Ace.LiveCaption(oneDrop).Contains("one-drop") &&
            Ace.LiveCaption(setTrack with {Genre="Dubstep"}).Contains("half-time") &&
            Ace.LiveCaption(setTrack with {Genre="Drum & Bass"}).Contains("breakbeat") &&
            Ace.LiveCaption(setTrack with {Genre="Classic Rock"}).Contains("backbeat"),
            "live prompts distinguish one-drop, half-time, breaks and rock backbeats");
        check(!settings.LiveSet && change.Apply(settings,out var selected)==200 && selected.LiveSet &&
            change.Apply(selected,out _)==409, "set is opt-in and stale settings cannot override it");
        check(SetControl.Command("@Mara start live set!") == true && SetControl.Command("/set off")==false &&
            SetControl.Command("@Miles, stop the live set.")==false && SetControl.Command("Mara start live set")==true &&
            SetControl.Command("Mara, turn set mode on")==true && SetControl.Command("@Mara switch off the set")==false &&
            SetControl.Command("Mara, can you please start a set for us?")==true &&
            SetControl.Command("Mara, don't start the set")==null && SetControl.Command("Could Mara start the set?")==null &&
            SetControl.Command("Mara stop the set after this track")==null && SetControl.Command("Start the set")==null &&
            SetControl.Command("@Mara play live set music")==null && SetControl.Command("@Mara start live set or not?")==null,
            "only a clear owner direction to a host or the private shortcut selects a set mode");
        long clock=1;
        var wallet=new GuestCredits(()=>clock);
        var id=Guid.NewGuid();
        using var stream=wallet.Open(id,"test");
        stream.Sent(true);
        void Minutes(int n) { for(int i=0;i<n*20;i++) { clock+=3000; stream.Sent(true); } }
        Minutes(99);
        check(!wallet.SetMode(id,"test",()=>true),"99 credits cannot start a set");
        Minutes(1);
        check(!wallet.SetMode(id,"idle",()=>true) && !wallet.SetMode(id,"test",()=>false) &&
            wallet.Status(id,"test").Balance==100, "wrong tab and no-op leave the balance alone");
        Minutes(100);
        check(wallet.SetMode(id,"test",()=>true) && wallet.Status(id,"test").Balance==100 &&
            !wallet.SetMode(id,"test",()=>true), "guest set changes cost 100 and share a cooldown");
        Minutes(15);
        check(wallet.SetMode(id,"test",()=>true) && wallet.Status(id,"test").Balance==15, "cooldown expires");
        var t=new Tune("Pulse","Techno",128,"","",73);
        var plan=LiveDeck.Arrange(t,128);
        check(plan.Bars%8==0 && plan.BeatsPerBar==4 && plan.RenderSeconds()>=135 &&
            LiveDeck.Arrange(t with {Bpm=170},128).Bpm==128, "live requests keep grid and context past minimum length");
        var shortCover=LiveDeck.Arrange(t,172,true);
        check(shortCover.Bars==104 && shortCover.RenderSeconds() is >145 and <146 &&
            LiveDeck.Arrange(t,128,true).Bars==80 && LiveDeck.Arrange(t,125,true).Bars==80,
            "shorter follow-ups leave intact eight-bar groups at drum and bass, techno and house tempos");
        var audio=new float[2*Song.Hz*135];
        int hz=Song.Hz;
        for(int i=0;i<288;i++)
        {
            // Phase 100 ms. A breakdown and snare rise before the drop at bar 56.
            int pos=4800+i*22500;
            for(int k=0;k<4500;k++)
            {
                float pulse=(float)Math.Sin(k*Math.PI*2*80/hz)*.3f;
                if(i>=192 && i<224) pulse=(float)Math.Sin(k*Math.PI*2*6000/hz)*.003f*(i-190);
                audio[(pos+k)*2]=audio[(pos+k)*2+1]=pulse;
            }
        }
        var section=new LiveDeck(plan,audio);
        section.Publish(135*hz,true);
        check(Math.Abs(section.Cue-4800)<1100, "grid follows the kick offset");
        int cut=section.Exit(0,true);
        check(Math.Abs(cut-(120*hz+4800))<1100, "protect the build and let the drop play eight bars");
        var bus=new Mixer();
        bus.Apply(settings with { LiveSet=true });
        var a=section.Song;
        var b=new LiveDeck(plan with {Seed=74},audio);
        b.Publish(135*hz,true);
        bus.Load(a);bus.Load(b.Song);
        bus.Seek(.91);
        check(bus.State.Frame<12000,"set cannot seek into unrendered PCM");
        bus.Pause(true);
        bus.Skip();
        check(!bus.State.Skip && bus.State.Paused && bus.State.Now==a,
            "owner Next cannot arm a live skip or unpause the PC");
        bus.Pause(false);
        var block=new float[hz*2];
        for(int i=0;i<120;i++) bus.Read(block,0,block.Length);
        check(bus.State.Now==a, "automatic mix protects the phrase without a skip");
        for(int i=0;i<24 && bus.State.Now==a;i++) bus.Read(block,0,block.Length);
        check(bus.State.Now==b.Song && block.All(float.IsFinite),"sets still hand off automatically");
        var shortPart=new LiveDeck(plan with {Seed=76},audio);
        shortPart.Publish(56*hz,true);
        var stalled=new Mixer();
        stalled.Apply(settings with {LiveSet=true});
        stalled.Load(shortPart.Song);
        stalled.Load(a);
        for(int i=0;i<145;i++) stalled.Read(block,0,block.Length);
        check(stalled.State.Now==a,"a decoder failure after early publication cannot trap the station on one loop");
        Minutes(20);
        var reserve=new Mixer();
        var clean=new LiveDeck(plan,new float[2*Song.Hz*135]);
        clean.Publish(135*hz,true);
        reserve.Apply(settings with {LiveSet=true});
        reserve.PhoneMix+=_=>{};
        reserve.Load(clean.Song); reserve.Load(a);
        bool PaidSkip()=>wallet.Skip(id,"test",()=>reserve.TryGuestSkip(clean.Song.Download.Id));
        check(!reserve.CanGuestSkip(clean.Song.Download.Id) && !PaidSkip() &&
            !reserve.State.Skip && wallet.Status(id,"test") is {Balance:35,Cooldown:0},
            "live skips cannot reserve guest credits or start a cooldown");
        reserve.Apply(settings);
        reserve.Load(new Song(t,audio,""));
        reserve.Skip(false);
        check(!reserve.State.Skip && !PaidSkip() && wallet.Status(id,"test").Balance==35,
            "the last live piece is still protected after End");
        reserve.Clear();
        var standard=new Mixer();
        var regular=new Song(t,audio,"");
        var parked=new Song(t with {Seed=75},audio,"");
        standard.Load(regular);standard.Load(parked);
        standard.Apply(settings with {LiveSet=true});
        standard.Skip();
        check(standard.Production.Next==null && !standard.State.Skip,"no manual skip while a set is starting");
        standard.Apply(settings);
        check(standard.Production.Next==parked,"return the original regular queue");
        standard.Skip();
        check(standard.State.Skip,"private Next returns on radio");
        check(SetTitle.Clean("Lunar Rush")=="Lunar Rush" && SetTitle.Clean("this title is way too long")==null &&
            SetTitle.Clean("http://spam")==null && SetTitle.Clean("../path")==null, "titles are short and file-safe");
    }
}
