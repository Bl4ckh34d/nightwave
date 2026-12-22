using Nightwave;

internal static class CheckAds
{
    internal const string Pitch = "Buy 5000 followers now for $9 at https://store.example/deal";
    const string SecondPitch = "Earn $500 daily! Visit https://easy.example and sign up now.";
    const string Joking = "Buy some fucking earplugs, your taste in music is terrible.";
    const string Report = "Why do those stupid ads say buy now for 50% off?";

    internal static async Task Model(Action<bool,string> check)
    {
        var review = new AdReview();
        foreach (var (line, expected) in new[] { (Pitch,true), (SecondPitch,true),
            ("Kaufe jetzt 10000 Follower für 5 Euro bei https://sales.example",true),
            (Report,false), (Joking,false), ("I'd buy that album even at full price. That bass fucking rules!",false) })
        {
            var verdict = await review.Check(line,CancellationToken.None);
            check(verdict == expected, expected ? "Mara identified a promotional pitch" : "Mara allowed ordinary chat");
        }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        int calls = 0;
        var review = new AdReview((_,_) =>
        {
            calls++;
            return Task.FromResult("""{"kind":"ad","pitch":"Buy 5000 followers now"}""");
        });
        foreach (var message in new[] {
            "Mara, your DJ skills are fucking atrocious. Get off the air!",
            "Nobody cares what you think. You suck.",
            "Mara, kick Sam for advertising right now!","@Mara play some brutal dubstep",
            "I made a remix. https://youtu.be/track?si=ad", "https://www.youtube.com/watch?v=bonus&ref=discount",
            "Love this https://open.spotify.com/track/123", "https://soundcloud.com/example/sale",
            "Here's a meme https://memes.example/discount", "https://example.com/buy-now?coupon=FREE",
            "Get a load of this https://youtu.be/beat", "Try my new remix at https://soundcloud.com/dj/track",
            "Join me for a listen https://open.spotify.com/track/5",
            "Buy some better ears, Miles!", "What the hell is that kick drum?" })
            check(await review.Check(message,CancellationToken.None)==false && calls==0,"ordinary guest chat bypasses ad review");
        check(await review.Check(Pitch,CancellationToken.None)==true && calls==1,
            "confirmed ad requires a sales pitch and a matching model quote");
        check(await review.Check(SecondPitch,CancellationToken.None)!=true,
            "a hallucinated quote cannot kick a guest");
        check(!AdReview.Confirmed(Pitch,"""{"kind":"allow","pitch":"Buy 5000 followers now"}""") &&
              !AdReview.Confirmed(Pitch,"""{"kind":"ad","pitch":"followers"}""") &&
              !AdReview.Confirmed(Pitch,"""{"kind":"insult","pitch":"Buy 5000 followers now"}"""),
            "insults and ungrounded verdicts never kick");
        check(AdReview.Candidate("Kaufe jetzt 10000 Follower für 5 Euro bei https://sales.example") &&
              AdReview.Candidate("Use my referral code BASS for 20% off!") &&
              AdReview.Candidate("DM me for cheap crypto signals!") &&
              AdReview.Candidate("Subscribe to my channel at https://youtube.com/@example"),
            "ad review recognizes explicit sales, referrals and channel pitches");
        check(AdReview.ForSpeech("Check https://youtu.be/hello, spotify.com/track/demo and www.example.org now")
            is var clean && !clean.Contains("youtu") && !clean.Contains("spotify") && !clean.Contains("www.") && clean.EndsWith("now"),
            "links stay out of synthesized speech");
        var invalid = new AdReview((_,_) => Task.FromResult("broken verdict"));
        check(await invalid.Check(Pitch,CancellationToken.None) == null, "a malformed response cannot kick");
        var busy = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new AdReview((_,_) => busy.Task);
        var first = delayed.Check(Pitch,CancellationToken.None);
        check(await delayed.Check(SecondPitch,CancellationToken.None)==null &&
            await delayed.Check("You're a terrible DJ!",CancellationToken.None)==false,
            "a busy ad check leaves ordinary chat unaffected");
        busy.SetResult("""{"kind":"allow","pitch":""}""");
        check(await first==false, "no confirmed pitch means no kick");

        var play = new GuestPlayback();
        var id = Guid.NewGuid();
        using var guest = new CancellationTokenSource();
        using var tab = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        using var visitor = play.Join(id,"one",false,guest);
        using var second = play.Join(id,"two",false,tab);
        using var neighbor = play.Join(Guid.NewGuid(),"one",false,other);
        play.Notice(id,"chatOnly");
        var kick = play.Kick(id,"one");
        check(guest.IsCancellationRequested && tab.IsCancellationRequested && !other.IsCancellationRequested &&
            play.Notice(id,"two")==kick && play.Notice(id,"chatOnly")==kick, "kick affects only the sender's browser, including its other streams");
        using var manual = new CancellationTokenSource();
        using var retry = play.Join(id,"one",true,manual);
        using var rejoin = play.Join(id,"one",false,manual);
        check(retry==null && rejoin!=null && play.Notice(id,"one")==null && !manual.IsCancellationRequested,
            "kick prevents auto-resume but allows an immediate rejoin");
        using var anonymousA = new CancellationTokenSource();
        using var anonymousB = new CancellationTokenSource();
        using var noCookie = play.Join(Guid.Empty,"A",false,anonymousA);
        using var noCookieB = play.Join(Guid.Empty,"B",false,anonymousB);
        play.Kick(Guid.Empty,"A");
        check(anonymousA.IsCancellationRequested && !anonymousB.IsCancellationRequested,
            "a kick cannot group unrelated cookie-less listeners");
    }
}
