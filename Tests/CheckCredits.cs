using Nightwave;

internal static class CreditChecks
{
    static async Task Web(Song one, Song two, Song third, Action<bool,string> check)
    {
        long now = 0;
        var ledger = new GuestCredits(() => now);
        string key = PhoneServer.NewInvite(), tab = Guid.NewGuid().ToString("N");
        var station = new Radio(new Settings { PhoneEnabled=true, GuestKey=key }) { Running=true };
        var server = new PhoneServer(station,() => Task.FromResult(true),_ => Task.FromResult(200),ledger,
            new AdReview((_,_) => Task.FromResult("""{"kind":"ad","pitch":"Buy 5000 followers now"}""")));
        await using var guest = await server.StartWeb(0,key);
        await using var owner = await server.StartWeb(0,null);
        var url = guest.Urls.Single()+"/listen/"+key+"/";
        using var client = new HttpClient { BaseAddress=new Uri(url), Timeout=TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site","same-origin");
        client.DefaultRequestHeaders.Add("X-Nightwave","settings");
        client.DefaultRequestHeaders.Add("X-Nightwave-Session",tab);
        client.DefaultRequestHeaders.Add("X-Nightwave-Viewer",Guid.NewGuid().ToString("N"));
        var page = await client.GetAsync("");
        string cookie = page.Headers.GetValues("Set-Cookie").Single();
        string raw = cookie.Split(';')[0].Split('=')[1];
        var id = PhoneServer.BrowserId(raw);
        check(id != Guid.Empty && cookie.Contains("httponly",StringComparison.OrdinalIgnoreCase) &&
            cookie.Contains("samesite=lax",StringComparison.OrdinalIgnoreCase),"credit identity uses a private same-site cookie");
        async Task<JsonNode> State() => (await client.GetFromJsonAsync<JsonNode>("state"))!;
        station.Bus.Load(one);
        station.Bus.Load(two);
        station.Bus.Load(third);
        Action<byte[]> sink = _ => { };
        station.Bus.PhoneMix += sink;
        using var stream = ledger.Open(id,tab);
        stream.Sent(true);
        void Elapse(int seconds)
        {
            for (int i=0; i<seconds; i++) { now += 1000; stream.Sent(true); }
        }
        var skip = new {trackId=one.Download.Id};
        check(!(await client.PostAsJsonAsync("skip",new {trackId=one.Download.Id,balance=999})).IsSuccessStatusCode &&
            station.Bus.State.Now==one, "guest skip ignores client-supplied funds");
        station.Inbox.TryAdd("Play house","Blue");
        var target = station.Inbox.Chat.Read(true).Single();
        await client.PostAsJsonAsync("studio",new {text="Play techno", name="Amber"});
        var tap = new ReactionTap(target.Id,"🔥",true);
        await client.PostAsJsonAsync("reaction",tap);
        await client.PostAsJsonAsync("reaction",tap);
        var state = await State();
        var token = state["studioQueue"]![1]!["shortlistId"]!.GetValue<Guid>();
        check(state["credits"]!["balance"]!.GetValue<int>()==2 && !state["canSkip"]!.GetValue<bool>() &&
            !state.ToJsonString().Contains(raw) && !state.ToJsonString().Contains(id.ToString()),
            "web credits reward one accepted comment and one new reaction without leaking identities");
        Elapse(480);
        var promote = new {requestId=token};
        check((await client.PostAsJsonAsync("shortlist",promote)).IsSuccessStatusCode &&
            !(await client.PostAsJsonAsync("shortlist",promote)).IsSuccessStatusCode &&
            station.Inbox.Peek()?.Name=="Amber" && station.Bus.State.Next==two &&
            (await State())["credits"]!["balance"]!.GetValue<int>()==0,
            "guest shortlist moves only its pending request and leaves prepared music untouched");
        Elapse(1800);
        check((await State())["canSkip"]!.GetValue<bool>() &&
            !(await client.PostAsJsonAsync("skip",new {trackId=third.Download.Id})).IsSuccessStatusCode &&
            (await client.PostAsJsonAsync("skip",skip)).IsSuccessStatusCode && station.Bus.State.Now==two &&
            (await State())["credits"]!["cooldown"]!.GetValue<int>()==60,
            "funded guest skip validates the on-air song before charging");
        station.Inbox.TryAdd("Play disco","Silver");
        string ownerUrl = owner.Urls.Single();
        var ownerState = await client.GetFromJsonAsync<JsonNode>(ownerUrl+"/state");
        var ownerItem = ownerState!["studioQueue"]![2]!["shortlistId"]!.GetValue<Guid>();
        check((await State())["studioQueue"]![2]!["shortlistId"] == null &&
            (await client.PostAsJsonAsync(ownerUrl+"/shortlist",new {requestId=ownerItem})).IsSuccessStatusCode &&
            station.Inbox.Pending()[1].Name=="Silver" && ownerState["credits"]==null,
            "private shortlist is free and invisible to guest browsers");
        Elapse(95);
        var beforeKick = ledger.Status(id,tab);
        var posts = station.Inbox.Chat.Read(true).Length;
        var waiting = station.Inbox.Count;
        var peer = Guid.NewGuid();
        using var otherStream = ledger.Open(peer,"peer");
        otherStream.Sent(true);
        ledger.Comment(peer,"peer");
        var spam = await client.PostAsJsonAsync("studio",new {text="@Mara " + CheckAds.Pitch,name="Test"});
        var afterAd = (await client.GetFromJsonAsync<JsonNode>("state?chat=0"))!;
        check((int)spam.StatusCode==422 && afterAd["kick"]!=null && beforeKick is {Balance:1,ProgressMs:35000} &&
            afterAd["credits"]!["balance"]!.GetValue<int>()==0 && afterAd["credits"]!["progressMs"]!.GetValue<int>()==0 &&
            station.Inbox.Pending().Length==waiting && station.Inbox.Chat.Read(false).Length==posts,
            "kick resets a funded account without publishing the ad or deleting chat history");
        check(afterAd["chat"]==null && (int)(await client.GetAsync("live.mp3?resume=1&session="+tab)).StatusCode==409 &&
            !(await client.PostAsJsonAsync("studio",new {text="Hello again", name="Test"})).IsSuccessStatusCode &&
            !(await client.PostAsJsonAsync("reaction",tap)).IsSuccessStatusCode,
            "kick closes chat and prevents automatic rejoin");
        Elapse(60);
        ledger.Comment(id,tab);
        ledger.Reaction(id,tab,42);
        check(ledger.Status(id,tab) is {Balance:0,ProgressMs:0,Active:false} &&
            new GuestCredits(() => now).Status(id,tab) is {Balance:0,ProgressMs:0} &&
            ledger.Status(peer,"peer").Balance==1,
            "credit reset survives restart, ignores late audio and leaves another listener funded");
        using var returned = ledger.Open(id,tab);
        returned.Sent(true);
        for (int i=0;i<60;i++) { now+=1000; returned.Sent(true); }
        check(ledger.Status(id,tab) is {Balance:1,Active:true}, "kick allows earning again after manual rejoin");
        station.Bus.PhoneMix -= sink;
    }

    internal static async Task Run(Song one, Song two, Song third, Action<bool,string> check)
    {
        var root = Paths.Data;
        Paths.Data = Directory.CreateDirectory(Path.Combine(root, "guest-test")).FullName;
        try
        {
            long now = 0;
            var ledger = new GuestCredits(() => now);
            var id = Guid.NewGuid();
            var other = Guid.NewGuid();
            const string tab = "playing";
            using var first = ledger.Open(id, tab);
            using var second = ledger.Open(id, "another");
            first.Sent(true);
            second.Sent(true);
            now += 3600000;
            first.Sent(false);
            second.Sent(true);
            check(ledger.Status(id,tab) is { Balance:0, Active:false }, "credits ignore idle time, a held station and another tab's playback");
            void Listen(int seconds)
            {
                first.Sent(true);
                second.Sent(true);
                for (int n=0; n<seconds; n++) { now += 1000; first.Sent(true); second.Sent(true); }
            }
            Listen(1799);
            check(ledger.Status(id,tab).Balance == 29 && !ledger.Skip(id,tab,() => throw new Exception()),
                "two tabs cannot double listening credits or skip early");
            Listen(1);
            check(ledger.Status(id,tab).Balance == 30 && !ledger.Skip(id,tab,() => false) &&
                ledger.Status(id,tab).Balance == 30, "30 listening minutes buy one skip and rejected skips are free");
            using var peer = ledger.Open(other,tab);
            peer.Sent(true);
            for (int i=0; i<1800; i++) { now+=1000; peer.Sent(true); }
            first.Sent(true);
            var mixer = new Mixer();
            mixer.Load(one);
            Action<byte[]> receive = _ => { };
            mixer.PhoneMix += receive;
            check(!mixer.TryGuestSkip(one.Download.Id), "guest skip waits for a prepared track");
            mixer.Load(two);
            mixer.Load(third);
            mixer.HoldStation(true);
            check(!mixer.TryGuestSkip(one.Download.Id), "guest skip cannot advance a paused station");
            mixer.HoldStation(false);
            check(!mixer.TryGuestSkip(third.Download.Id), "guest skip rejects a stale track ID");
            int wins = 0;
            Parallel.For(0, 10, _ =>
            {
                if (ledger.Skip(id,tab,() => mixer.TryGuestSkip(one.Download.Id))) Interlocked.Increment(ref wins);
            });
            check(wins == 1 && mixer.State.Now == two && mixer.State.Next == third && ledger.Status(id,tab).Balance == 0 &&
                ledger.Status(other,tab).Cooldown == 60, "concurrent guest skips advance exactly once and share a one-minute cooldown");
            check(!ledger.Skip(other,tab,() => throw new Exception()) && ledger.Status(other,tab).Balance==30,
                "shared cooldown also blocks another funded guest without charging");
            peer.Dispose();
            mixer.PhoneMix -= receive;
            ledger.Comment(id,tab); // First bonus in this listening window.
            ledger.Comment(id,tab);
            ledger.Reaction(id,tab,1);
            ledger.Reaction(id,tab,2);
            ledger.Reaction(id,"idle",3);
            check(ledger.Status(id,tab).Balance == 2,"chat and reaction credits are individually capped");
            Listen(180);
            ledger.Reaction(id,tab,1);
            check(ledger.Status(id,tab) is {Balance:5, Cooldown:0}, "same post cannot farm emoji credits even after the bonus cooldown");
            ledger.Comment(id,tab);
            ledger.Reaction(id,tab,3);
            Listen(180);
            check(ledger.Status(id,tab).Balance==10 && !ledger.Shortlist(id,"idle",() => true), "only an active tab may spend browser credits");
            var box = new ListenerInbox();
            box.TryAdd("Play trance","Gray");
            var assigned = box.BeginProduction(true,null);
            box.TryAdd("Play dubstep","Green");
            box.TryAdd("Play Goa","Sky",id);
            box.TryAdd("Play Jazz","Red",other);
            box.TryAdd("@Mara chocolate or vanilla?", "Sky",id);
            var rows = box.Pending();
            var token = box.Offer(rows[2],id);
            check(token != null && box.Offer(rows[4],id)==null && box.Offer(rows[2],other)==null &&
                !ledger.Shortlist(id,tab,() => box.Promote(other,token!.Value)) && ledger.Status(id,tab).Balance==10,
                "shortlist is private to the requester and excludes chat");
            check(ledger.Shortlist(id,tab,() => box.Promote(id,token!.Value)) && ledger.Status(id,tab).Balance == 0 &&
                box.Peek()==assigned && box.Pending()[1]==rows[2] && !box.Promote(id,token!.Value),
                "shortlist leaves in-flight work alone and can only charge once");
            box.Delivered(assigned!);
            var red = box.Offer(rows[3],other);
            check(red!=null && box.Promote(other,red.Value) &&
                new ListenerInbox().Pending().Take(3).Select(n=>n.Name).SequenceEqual(new[]{"Sky","Red","Green"}),
                "shortlist order survives a restart with earlier priority requests first");
            Listen(89);
            first.Dispose();
            second.Dispose();
            var restored = new GuestCredits(() => now);
            check(restored.Status(id,tab) is {Active:false,Balance:1}, "credit balance survives a restart without a phantom stream");
            using var next = restored.Open(id,tab);
            next.Sent(true);
            for(int n=0; n<31; n++) { now+=1000; next.Sent(true); }
            check(restored.Status(id,tab).Balance==2, "partial listening credit survives a reconnect");
            foreach (var note in box.Pending()) box.Delivered(note);
            await Web(one,two,third,check);
        }
        finally
        {
            var test = Paths.Data;
            Paths.Data = root;
            foreach (var name in new[] { "inbox.json", "inbox.json.new", "credits.json", "credits.json.new", "station.log" })
                File.Delete(Path.Combine(test,name));
            Directory.Delete(test,false);
        }
    }
}
