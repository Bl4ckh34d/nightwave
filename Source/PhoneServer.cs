using System.Net;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nightwave;

internal record TrackCommand(string Direction);
internal record NameClaim(string? Name);
internal record GuestSkip(Guid TrackId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record SetChange([property: JsonRequired] bool Enabled,int Bpm=0,string? Genre=null,string? Text=null,bool Follow=false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record RewardChange([property: JsonRequired] Guid Ticket);
internal record ListenerRow(string Name,Guid? Reward,int? Balance);
internal record Shortlist(Guid RequestId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record PhoneOptions([property: JsonRequired] string[] Genres, [property: JsonRequired] bool Narrator,
    [property: JsonRequired] bool Male, [property: JsonRequired] bool ExplicitBanter, [property: JsonRequired] int Seconds,
    [property: JsonRequired] bool Mixed, [property: JsonRequired] int Visual, [property: JsonRequired] int VisualSeconds,
    [property: JsonRequired] Retention NarratorFiles, [property: JsonRequired] Retention MusicFiles,
    [property: JsonRequired] SongRange RandomRange, bool LiveSet = false,string SetPreset=SetStyles.Auto)
{
    public static PhoneOptions From(Settings s) => new(s.Genres, s.Narrator, s.Male, s.ExplicitBanter, s.Seconds,
        s.Mixed, s.Visual, s.VisualSeconds, s.NarratorFiles, s.MusicFiles, s.RandomRange, s.LiveSet,s.SetPreset);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record PhoneChange(PhoneOptions Before, PhoneOptions After)
{
    public int Apply(Settings current, out Settings updated)
    {
        updated = current;
        if (Before?.Genres == null || After?.Genres == null ||
            After.Genres.Length == 0 || After.Genres.Length > Genre.All.Length ||
            !Enum.IsDefined(After.NarratorFiles) || !Enum.IsDefined(After.MusicFiles) ||
            !SetStyles.Valid(After.SetPreset) || !VisualOptions.Valid(After.Visual, After.VisualSeconds) ||
            !After.RandomRange.Valid || After.Seconds is not (0 or 120 or 165 or 210 or 270)) return 400;
        var valid = Genre.Valid(After.Genres);
        if (valid.Length != After.Genres.Length) return 400;
        if (!Before.Genres.SequenceEqual(current.Genres) ||
            (Before with { Genres = current.Genres }) != PhoneOptions.From(current)) return 409;
        updated = current with
        {
            Genres = valid, Narrator = After.Narrator, Male = After.Male,
            ExplicitBanter = After.ExplicitBanter, Seconds = After.Seconds, RandomRange = After.RandomRange,
            NarratorFiles = After.NarratorFiles, MusicFiles = After.MusicFiles,
            SessionBpm=current.LiveSet && After.LiveSet ? current.SessionBpm : 0,
            LiveSet = After.LiveSet, SetPreset = After.SetPreset, Mixed = After.Mixed, Visual = After.Visual, VisualSeconds = After.VisualSeconds
        };
        return 200;
    }
}

// Tailscale Serve publishes the private player. Funnel only points to the optional guest listener.
// The browser can edit the station program. Model paths and PC settings stay local.
internal sealed class PhoneServer(Radio radio, Func<Task<bool>> tuneIn,
    Func<PhoneChange, Task<int>> edit, GuestCredits? ledger = null, AdReview? adReview = null,
    Func<Func<bool>,Task<bool>>? applyMode = null)
{
    // /settings carries both snapshots, including every genre if "Select all" was used.
    internal const int BodyLimit = 256 * 1024;
    const int Port = 17864;
    public const string Address = "http://127.0.0.1:17864";
    readonly byte[] page = Local.Resource("Phone.html");
    readonly byte[] visuals = [.. Local.Resource("Shaders.js"), (byte)'\n', .. Local.Resource("Visuals.js")];
    readonly SemaphoreSlim slots = new(4, 4);
    readonly SemaphoreSlim downloads = new(4, 4);
    readonly SemaphoreSlim guestStreams = new(4,4), guestDownloads=new(3,3);
    readonly GuestLimits limits=new();

    static string ScriptPolicy()
    {
        string html=Encoding.UTF8.GetString(Local.Resource("Phone.html")).Replace("\r\n","\n");
        int first=html.IndexOf("<script>",StringComparison.Ordinal)+"<script>".Length;
        int last=html.IndexOf("</script>",first,StringComparison.Ordinal);
        var digest=System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(html[first..last]));
        return "default-src 'self'; style-src 'unsafe-inline'; script-src 'self' 'sha256-"+Convert.ToBase64String(digest)+
            "'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; form-action 'none'";
    }
    static readonly string policy=ScriptPolicy();
    readonly SemaphoreSlim changing = new(1, 1);
    WebApplication? web;
    CancellationTokenSource listeners = new();
    readonly string instance = Guid.NewGuid().ToString("N");
    string? encoder;
    readonly GuestCredits credits = ledger ?? new();
    readonly AdReview ads = adReview ?? new();
    readonly GuestPlayback playback = new();
    const string CreditCookie = "nightwave-guest";

    // Store only a derived, private key on the PC. Neither a display name
    // nor the reaction viewer ID is a credential for spending credits.
    internal static Guid BrowserId(string? cookie)
    {
        if (!Guid.TryParseExact(cookie,"N",out var id) || id == Guid.Empty) return Guid.Empty;
        return new Guid(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()).AsSpan(0,16));
    }
    static Guid Browser(HttpRequest req) => BrowserId(req.Cookies[CreditCookie]);
    // All private streams share one owner presence. Guest credentials are never elevated.
    readonly Guid privatePresence=Guid.NewGuid();
    Guid Identity(HttpRequest req,bool visitor)=>visitor ? Browser(req) : privatePresence;
    bool Playing => radio.Running && !radio.Stopping && radio.Bus.StreamingMusic;

    internal static string? FindEncoder(string configured) => File.Exists(configured) ? configured :
        (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Trim('"')).Where(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\"))
        .Select(p => Path.Combine(p, "ffmpeg.exe")).FirstOrDefault(File.Exists);

    public const string GuestAddress = "http://127.0.0.1:17865";
    const int GuestPort = 17865;
    WebApplication? guest;
    string? servingKey;
    readonly object guestPost = new();
    readonly byte[] guestPage = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Local.Resource("Phone.html"))
        .Replace("<body>","<body data-guest>"));
    public static string NewInvite() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();
    internal static bool ValidInvite(string? key) => key is { Length: 36 } && key.All(char.IsAsciiHexDigit);
    public async Task Configure(bool enabled)
    {
        await changing.WaitAsync();
        try
        {
            string? wanted = enabled && ValidInvite(radio.Options.GuestKey) ? radio.Options.GuestKey : null;
            if (guest != null && servingKey != wanted)
            {
                var old = guest;
                guest = null;
                servingKey = null;
                await old.StopAsync(TimeSpan.FromSeconds(1));
                await old.DisposeAsync();
            }
            if (!enabled && web != null)
            {
                var old = web;
                web = null;
                Disconnect();
                await old.StopAsync(TimeSpan.FromSeconds(3));
                await old.DisposeAsync();
            }
            if (!enabled) return;
            encoder = FindEncoder(Paths.Models.Ffmpeg) ?? throw new FileNotFoundException("Run setup in Local models to install FFmpeg.");
            web ??= await StartWeb(Port, null);
            if (wanted != null && guest == null)
            {
                guest = await StartWeb(GuestPort, wanted);
                servingKey = wanted;
            }
        }
        finally { changing.Release(); }
    }

    // Distinct loopback listeners and routing tables. No client-supplied
    // header, query, host or path can upgrade an invitation to owner access.
    internal async Task<WebApplication> StartWeb(int port, string? key)
    {
        bool visitor = key != null;
        if (visitor && !ValidInvite(key)) throw new ArgumentException("Invalid guest link");
        string prefix = visitor ? "/listen/" + key : "";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = Paths.Data });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = visitor ? 4096 : BodyLimit;
            if (visitor) options.Limits.MaxConcurrentConnections = 32;
            options.Listen(IPAddress.Loopback, port);
        });
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            // Only the chat endpoint needs room for a full sheet, including
            // six-byte JSON escapes. Keep the small limit on guest controls.
            if (visitor && req.Path==prefix+"/studio" &&
                ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} size)
                size.MaxRequestBodySize = 6*(StudioMessage.TextLimit+StudioMessage.NameLimit)+512;
            var host = req.Host.Host;
            bool landing = req.Path == prefix + "/";
            if (visitor && (!req.Path.StartsWithSegments(prefix, StringComparison.Ordinal) ||
                !radio.Options.PhoneEnabled || radio.Options.GuestKey != key))
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            if ((!visitor && req.Headers.ContainsKey("Tailscale-Funnel-Request")) ||
                (HttpMethods.IsPost(req.Method) && (req.Headers["X-Nightwave"] != "settings" ||
                    req.Headers["Sec-Fetch-Site"] != "same-origin" || !req.HasJsonContentType())) ||
                (host != "127.0.0.1" && host != "localhost" && !host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) ||
                (!landing && req.Headers["Sec-Fetch-Site"] == "cross-site"))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            var headers = ctx.Response.Headers;
            headers.CacheControl = "no-store";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Robots-Tag"] = "noindex, nofollow, noarchive";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Content-Security-Policy"] = policy;
            headers["Permissions-Policy"]="camera=(), microphone=(), geolocation=()";
            if (visitor && !landing)
            {
                string route=(req.Path.Value??"")[prefix.Length..].ToLowerInvariant();
                var cost=route switch {
                    "/live.mp3"=>GuestLimits.Kind.Audio, "/name"=>GuestLimits.Kind.Name,
                    "/studio"=>GuestLimits.Kind.Message, "/reaction"=>GuestLimits.Kind.Reaction,
                    "/state"=>GuestLimits.Kind.Poll, _ when route.StartsWith("/download/")=>GuestLimits.Kind.Download,
                    _=>GuestLimits.Kind.Other };
                if (!limits.Allow(Browser(req),cost))
                {
                    headers.RetryAfter="5";
                    ctx.Response.StatusCode=429;
                    return;
                }
            }
            headers["X-Content-Type-Options"] = "nosniff";
            await next(ctx);
        });
        app.MapGet(prefix + "/", (HttpContext ctx) =>
        {
            // Reopening a shared invite from a messaging site is a top-level
            // GET. Keep the existing cookie there. Writes still require same-origin.
            if (visitor && Browser(ctx.Request)==Guid.Empty)
                ctx.Response.Cookies.Append(CreditCookie,Guid.NewGuid().ToString("N"),new CookieOptions
                {
                    HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/listen/", MaxAge = TimeSpan.FromDays(365),
                    Secure = ctx.Request.IsHttps || ctx.Request.Host.Host.EndsWith(".ts.net",StringComparison.OrdinalIgnoreCase)
                });
            return Results.Bytes(visitor ? guestPage : page, "text/html; charset=utf-8");
        });
        app.MapGet(prefix + "/Visuals.js", () => Results.Bytes(visuals, "text/javascript; charset=utf-8"));
        app.MapGet(prefix + "/state", (HttpRequest req) => Snapshot(visitor, req.Query, Viewer(req), Session(req), visitor ? Browser(req) : Guid.Empty));
        app.MapPost(prefix + "/reaction", (HttpRequest req, ReactionTap tap) => React(tap, req, visitor));
        app.MapGet(prefix + "/download/{id:guid}", (HttpContext ctx,Guid id)=>Download(ctx,id,visitor));
        app.MapGet(prefix + "/live.mp3", (HttpContext ctx) => StreamAudio(ctx,visitor));
        app.MapPost(prefix + "/name", (HttpRequest req, NameClaim claim) => Reserve(Session(req),claim,Identity(req,visitor),visitor));
        app.MapGet(prefix+"/set-genres",()=>Results.Json(Genre.All.Select(g=>g.Name).Order(StringComparer.OrdinalIgnoreCase)));
        app.MapPost(prefix + "/set", (HttpRequest req, SetChange change) =>
            SetMode(change.Enabled,visitor,Session(req),Identity(req,visitor),bpm:change.Bpm,
                genre:change.Genre,text:change.Text,follow:change.Follow,cancel:req.HttpContext.RequestAborted));
        app.MapPost(prefix + "/studio", (HttpRequest req, StudioMessage note) => Submit(note,visitor,Session(req),Identity(req,visitor),req.HttpContext.RequestAborted));
        if (visitor)
        {
            app.MapPost(prefix + "/skip", (HttpRequest req, GuestSkip skip) =>
                Playing && credits.Skip(Browser(req),Session(req),()=>radio.Bus.TryGuestSkip(skip.TrackId))
                    ? Results.Ok() : Results.Conflict());
            app.MapPost(prefix + "/shortlist", (HttpRequest req, Shortlist item) =>
            {
                var browser = Browser(req);
                return credits.Shortlist(browser,Session(req),() => Playing && radio.Inbox.Promote(browser,item.RequestId))
                    ? Results.Ok() : Results.Conflict();
            });
        }
        else
        {
            app.MapPost("/reward",(RewardChange change)=>Reward(change.Ticket) is int balance ?
                Results.Json(new {balance}) : Results.Conflict());
            app.MapGet("/settings", () => Results.Json(new
            {
                current = PhoneOptions.From(radio.Options),
                visuals = VisualOptions.Names,
                genres = Genre.All.Select(g => new { g.Group, g.Name, g.Search }),
                setPresets = SetStyles.Choices(radio.Options.SetPreset).Select(name=>new { name, hint=SetStyles.Hint(name) }),
                defaults = Genre.Defaults
            }));
            app.MapPost("/settings", async (PhoneChange change) => Results.StatusCode(await edit(change)));
            app.MapPost("/track", Move);
            app.MapPost("/shortlist", (Shortlist item) =>
                radio.Inbox.Promote(null,item.RequestId) ? Results.Ok() : Results.Conflict());
            app.MapPost("/station", (TrackCommand c) =>
            {
                if (c.Direction is not ("pause" or "resume")) return Results.BadRequest();
                radio.Bus.HoldStation(c.Direction == "pause");
                return Results.Ok();
            });
        }
        try { await app.StartAsync(); return app; }
        catch { await app.DisposeAsync(); throw; }
    }

    static string Viewer(HttpRequest req) =>
        Guid.TryParseExact(req.Headers["X-Nightwave-Viewer"].ToString(), "N", out var id) && id != Guid.Empty ? id.ToString("N") : "";

    IResult React(ReactionTap tap, HttpRequest req, bool visitor)
    {
        string viewer = Viewer(req);
        if (viewer == "") return Results.BadRequest();
        lock (guestPost)
        {
            if (visitor)
            {
                if (playback.Notice(Browser(req),Session(req)) != null) return Results.Conflict();
                if (Browser(req)!=Guid.Empty) viewer=Browser(req).ToString("N");
            }
            int status = radio.Inbox.Chat.React(tap,viewer,phone:true,out bool added);
            if (visitor && added && Playing) credits.Reaction(Browser(req),Session(req),tap.Id);
            return Results.StatusCode(status);
        }
    }

    static string Session(HttpRequest req) =>
        Guid.TryParseExact(req.Headers["X-Nightwave-Session"].ToString(),"N",out var id) && id != Guid.Empty ? id.ToString("N") : "";

    IResult Reserve(string session, NameClaim claim, Guid identity, bool visitor)
    {
        if (session == "" || !StudioMessage.ValidName(claim.Name)) return Results.BadRequest();
        var lease=ListenerNames.WebSession(session,visitor);
        if (string.IsNullOrWhiteSpace(claim.Name))
        {
            radio.Names.Release(lease);
            radio.Audience.Rename(identity,session,null);
            return Results.Json(new { name = "" });
        }
        var name = radio.Names.Claim(lease,claim.Name);
        if (name!=null) radio.Audience.Rename(identity,session,name);
        return name == null ? Results.StatusCode(429) : Results.Json(new {name});
    }

    // Queue the entire operation on the desktop dispatcher before taking the
    // credit lock. The target is explicit so a stale tap cannot flip a newer state.
    internal ListenerRow[] Roster()=>radio.Bus.AudienceSessions(radio.Running && !radio.Stopping,radio.Names).Select(lease=>
    {
        var entry=credits.RewardRow(lease);
        return new ListenerRow(radio.Names.ListeningName(lease),entry.Ticket,entry.Balance);
    }).ToArray();

    internal int? Reward(Guid ticket)=>credits.Reward(ticket,radio.Bus.AudienceSessions(Playing,radio.Names));

    async Task<IResult> SetMode(bool enabled,bool visitor,string session,Guid browser,string? name=null,int bpm=0,
        string? genre=null,string? text=null,bool follow=false,CancellationToken cancel=default)
    {
        if(follow && (!visitor || !enabled)) return Results.BadRequest();
        if(session.Length==0 || !Tempo.Valid(bpm) || !enabled && bpm!=0) return Results.BadRequest();
        if(genre?.Length>100 || text?.Length>240) return Results.BadRequest();
        genre=genre?.Trim();
        text=text?.Trim()??"";
        if(!enabled && (!string.IsNullOrEmpty(genre) || text.Length!=0)) return Results.BadRequest();
        if(!string.IsNullOrEmpty(genre) && Genre.Resolve(genre)==null) return Results.BadRequest();
        if(visitor && enabled && text.Length!=0)
        {
            if(StudioMessage.Create(text,null) is not { } message || StudioGuard.Override(text) ||
                AdReview.ForSpeech(text)!=text) return Results.BadRequest();
            if(credits.Status(browser,session) is not { Active:true, Balance:>=GuestCredits.SetPrice })
                return Results.Conflict();
            if(await ads.Check(message.Text,cancel)!=false) return Results.BadRequest();
            cancel.ThrowIfCancellationRequested();
            text=message.Text;
        }
        bool Apply()
        {
            if(!radio.Options.PhoneEnabled) return false;
            if(!visitor)
            {
                if(!enabled || name!=null) return radio.SwitchSet(enabled,bpm);
                if(radio.Bus.CanContinueSet)
                    return bpm==0 && string.IsNullOrEmpty(genre) && text=="" && radio.SwitchSet(true);
                return radio.StartOwnerSet(bpm,genre,text,radio.Names.ListeningName(ListenerNames.WebSession(session,false)));
            }
            if(playback.Notice(browser,session)!=null || browser==Guid.Empty) return false;
            bool successor=enabled && radio.Bus.CanFollowGuest(browser);
            return credits.SetMode(browser,session,()=>
            {
                if(!Playing || successor && !radio.Bus.CanFollowGuest(browser)) return false;
                var order=enabled ? GuestSet.Create(radio.Options,Genre.Resolve(genre??"")?.Name,text,
                    radio.Names.ListeningName(ListenerNames.WebSession(session,true))) with {Starter=browser,Direct=follow} : null;
                return radio.SwitchSet(enabled,bpm,browser,order);
            },successor);
        }
        bool changed=applyMode==null ? Apply() : await applyMode(Apply);
        if(!changed) return Results.Json(new {setDenied=true,already=radio.Options.LiveSet==enabled},statusCode:409);
        return Results.Json(new { direct=false,name,liveSet=enabled });
    }

    async Task<IResult> Submit(StudioMessage note, bool visitor, string session, Guid browser, CancellationToken cancel)
    {
        if(StudioMessage.LengthError(note.Text) is { } reason) return Results.BadRequest(new { reason });
        var message = StudioMessage.Create(note.Text, note.Name);
        if (message == null || session == "") return Results.BadRequest();
        if (visitor)
        {
            if (playback.Notice(browser,session) is Guid notice)
                return Results.Json(new { kick = notice },statusCode:422);
            bool? advertised = await ads.Check(message.Text,cancel);
            cancel.ThrowIfCancellationRequested();
            if (advertised == null) return Results.StatusCode(503);
            if (advertised.Value)
            {
                lock (guestPost)
                {
                    credits.ResetForKick(browser);
                    return Results.Json(new { kick = playback.Kick(browser,session) },statusCode:422);
                }
            }
        }
        if(SetControl.Command(message.Text) is bool set)
        {
            // Chat is never a guest purchase, even with enough credit.
            if(visitor) return Results.Json(new { buttonOnly=true },statusCode:409);
            string? claimed=radio.Names.Claim(ListenerNames.WebSession(session,false),message.Name);
            if(claimed==null) return Results.StatusCode(429);
            return await SetMode(set,false,session,browser,claimed);
        }
        bool direct = message.ToStudio && !StudioGuard.Override(message.Text) && !StudioGuard.Override(message.Name);
        lock (guestPost)
        {
            // A different tab may have been kicked while this post was under review.
            if (visitor && playback.Notice(browser,session) is Guid kick)
                return Results.Json(new { kick },statusCode:422);
            if (visitor && direct && !limits.Allow(browser,GuestLimits.Kind.Direct)) return Results.StatusCode(429);
            string? name = radio.Names.Claim(ListenerNames.WebSession(session,visitor),message.Name);
            if (name == null) return Results.StatusCode(429);
            // With cookies disabled only the current tab can be recognised.
            var identity=browser==Guid.Empty ? Guid.ParseExact(session,"N") : browser;
            if (!radio.Inbox.Post(message with { Name=name }, direct, visitor ? browser : null, identity,owner:!visitor))
                return Results.Json(new { full=radio.Inbox.Count>=ListenerInbox.Capacity },statusCode:409);
            radio.Audience.Rename(browser,session,name);
            if (visitor && Playing) credits.Comment(browser,session);
            return Results.Json(new { direct, name });
        }
    }

    public void Disconnect()
    {
        var previous = Interlocked.Exchange(ref listeners, new());
        previous.Cancel();
        previous.Dispose();
    }

    IResult Move(TrackCommand command)
    {
        if (!radio.Running || radio.Stopping || !radio.Options.PhoneEnabled) return Results.Conflict();
        if (command.Direction != "next") return Results.BadRequest();
        return radio.Bus.Skip(resumeDesktop:false) ? Results.Ok() : Results.Conflict();
    }

    // Only the station resolves IDs, including older retained tracks. The
    // same retention check applies to every URL, even after a settings change.
    async Task Download(HttpContext ctx, Guid id,bool visitor)
    {
        var downloads=visitor ? guestDownloads : this.downloads;
        if (!downloads.Wait(0)) { ctx.Response.StatusCode = 429; return; }
        try
        {
            if(radio.SavedSet(id) is { } set)
            {
                await using var recording=set.Stream;
                await Results.File(recording,"audio/mpeg",set.Name,enableRangeProcessing:true).ExecuteAsync(ctx);
                return;
            }
            var file = await radio.Download(id,ctx.RequestAborted);
            if (file?.Audio is not { } bytes) { ctx.Response.StatusCode = 404; return; }
            await Results.File(bytes, "audio/mpeg", file.Name, enableRangeProcessing: true).ExecuteAsync(ctx);
        }
        finally { downloads.Release(); }
    }

    // Settings replace the genre array on edits. Cache the sorted public
    // view for that selection and send it only when an open list changes.
    sealed class Rotation(string[] genres)
    {
        internal readonly string Version=Guid.NewGuid().ToString("N");
        internal readonly string[] Names=genres.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<string[],Rotation> rotations=new();
    static readonly JsonSerializerOptions WebJson=new(JsonSerializerDefaults.Web);
    IResult Snapshot(bool visitor, IQueryCollection query, string viewer, string session, Guid browser)
    {
        bool playlist = query["playlist"] == "1";
        if (visitor && browser!=Guid.Empty) viewer=browser.ToString("N");
        var chat = radio.Inbox.Chat;
        long chatVersion = chat.Revision;
        var kick = visitor ? playback.Notice(browser,session) : null;
        bool readChat = long.TryParse(query["chat"], out long previous) && previous != chatVersion && kick == null;
        var bus = radio.Bus.State;
        var settings = radio.Options;
        var head = radio.Bus.PhoneHead;
        var t = head?.Track ?? bus.Now?.Track;
        var file = head?.Download ?? bus.Now?.Download;
        var genres = SetStyles.Rotation(settings,t,file?.Live==true);
        var listing = playlist ? radio.ListSnapshot(file) : null;
        bool delayed = head != null && head.Track != bus.Now?.Track;
        string? speaker = head == null ? bus.Speaking : head.Speaker;
        var next = delayed ? bus.Now?.Track : bus.Next?.Track ?? radio.Upcoming;
        var balance = visitor ? credits.Status(browser,session) : null;
        if(balance!=null && !settings.LiveSet && radio.Bus.CanFollowGuest(browser))
            balance=balance with {SetCooldown=0};
        bool canSkip = visitor
            ? balance is { Active:true, Cooldown:0, Balance: >= GuestCredits.SkipPrice } && Playing &&
                file != null && radio.Bus.CanGuestSkip(file.Id)
            : radio.Running && !radio.Stopping && radio.Bus.CanSkip(phone:true);
        var state=new
        {
            liveSet = settings.LiveSet, inSet = file?.Live == true,
            setQueued = radio.Bus.SetQueued, canBookSet = visitor && radio.Bus.CanBook(browser),
            canContinueSet = !visitor && radio.Bus.CanContinueSet,
            setGenre = visitor ? null : SetStyles.Initial(settings.SetPreset),
            measuredBpm=file?.MeasuredBpm??0, targetBpm=settings.EffectiveBpm,
            title = t?.Title, genre = t?.Genre, bpm = t?.Bpm, genreCount = genres.Length,
            trackId = file?.Id, download = radio.DownloadStatus(file),
            // The buffered phone feed can be one transition behind the desktop.
            lyrics = file!=null && query.ContainsKey("lyrics") && query["lyrics"]!=file.Id.ToString()
                ? LyricSheet.Parse(file.Lyrics) : null,
            myName = session == "" ? null : radio.Names.Touch(ListenerNames.WebSession(session,visitor)),
            kick,
            instance, stopped = radio.StoppedByUser || radio.Stopping, listeners = radio.Listeners,
            listVersion = listing?.Version,
            playlist = listing != null && query["listed"] != listing.Version ? listing.Rows : null,
            visual = settings.VisualSeconds == VisualOptions.PerSong ? (head?.Scene ?? bus.Now?.Scene ?? settings.Visual) : settings.Visual,
            visualSeconds = Math.Max(0,settings.VisualSeconds), vocals = t?.Vocals == true,
            seconds = Math.Round((head?.Frame ?? bus.Frame) / (double)Song.Hz, 3),
            length = head?.Duration ?? (int)(bus.Now?.Length ?? 0),
            next = next?.Title, nextGenre = next?.Genre,
            host = speaker ?? (radio.Options.Narrator ? radio.Options.Host : null),
            speaking = speaker != null, status = delayed ? "Ready" : radio.Fault == null ? radio.QueueStatus : visitor ? "Retrying" : radio.Fault,
            stationPaused = radio.Bus.StationPaused, shared = !visitor && ValidInvite(radio.Options.GuestKey),
            studioPost = kick != null ? null : (head == null ? bus.Comment : head.ChatPost?.Subject) ?? t?.Listener?.OnAir,
            studioQueue = kick != null ? null : radio.StudioQueue(file,visitor ? browser : null), messages = radio.Inbox.Count, chatVersion,
            emojis = readChat && previous == 0 ? StudioChat.Emojis : null,
            chat = readChat ? chat.Read(phone: true, viewer) : null,
            canSkip, credits = balance,
            live = radio.Bus.PhoneListening || (radio.Running && !bus.Paused && !radio.Bus.Muted)
        };
        bool audience=!visitor && query["audience"]=="1";
        var rotation=query.ContainsKey("rotation") ? rotations.GetValue(genres,static g=>new Rotation(g)) : null;
        if (rotation!=null && query["rotation"]==rotation.Version) rotation=null;
        if (!audience && rotation==null) return Results.Json(state);
        var expanded=JsonSerializer.SerializeToNode(state,WebJson)!.AsObject();
        if (audience)
        {
            var rows=Roster();
            expanded["tunedIn"]=JsonSerializer.SerializeToNode(rows.Select(r=>r.Name));
            expanded["rewards"]=JsonSerializer.SerializeToNode(rows.Select(r=>new {ticket=r.Reward,balance=r.Balance}));
            expanded["listeners"]=rows.Length;
        }
        if (rotation!=null)
        {
            expanded["rotationVersion"]=rotation.Version;
            expanded["rotation"]=JsonSerializer.SerializeToNode(rotation.Names);
        }
        return Results.Json(expanded);
    }

    internal static async Task SendBuffered(Stream output,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send, CancellationToken token)
    {
        // Chromium can start a real-time MP3 with just a fraction of a second
        // in reserve. Deliver the first six seconds as one burst instead.
        const int bytesPerSecond = 192000 / 8;
        var buffer = new byte[bytesPerSecond * Mixer.PhoneLeadSeconds];
        int batch = buffer.Length;
        while (!token.IsCancellationRequested)
        {
            int n = await output.ReadAtLeastAsync(buffer.AsMemory(0, batch), batch, false, token);
            if (n == 0) break;
            await send(buffer.AsMemory(0, n), token);
            batch = 8 * 576; // Eight 24 ms MP3 frames per write.
        }
    }

    async Task StreamAudio(HttpContext ctx, bool visitor)
    {
        var slots=visitor ? guestStreams : this.slots;
        if (ctx.Request.Headers["Sec-Purpose"].ToString().Contains("prefetch") || !slots.Wait(0))
        {
            ctx.Response.StatusCode = 503;
            return;
        }
        try
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, listeners.Token);
            string session = Guid.TryParseExact(ctx.Request.Query["session"],"N",out var tab) && tab != Guid.Empty
                ? tab.ToString("N") : "";
            var browser = Identity(ctx.Request,visitor);
            using var subscription = visitor ? playback.Join(browser,session,ctx.Request.Query.ContainsKey("resume"),end) : null;
            if (visitor && subscription == null) { ctx.Response.StatusCode = 409; return; }
            var token = end.Token;
            if (token.IsCancellationRequested || (ctx.Request.Query.ContainsKey("resume") && radio.StoppedByUser) ||
                !await tuneIn())
            {
                ctx.Response.StatusCode = 503;
                return;
            }
            encoder ??= FindEncoder(Paths.Models.Ffmpeg) ?? throw new FileNotFoundException("FFmpeg unavailable.");
            using var process = Local.Start(encoder, "-hide_banner", "-nostdin", "-loglevel", "error",
                "-probesize", "32", "-analyzeduration", "0", "-f", "f32le", "-ar", "48000", "-ac", "2",
                "-i", "pipe:0", "-af", "volume=-2.5dB", "-c:a", "libmp3lame", "-b:a", "192k", "-write_xing", "0",
                "-flush_packets", "1", "-f", "mp3", "pipe:1");
            var errors = process.StandardError.ReadToEndAsync();
            // WaveOut provides a block every 40 ms. Allow the six-second
            // pre-roll plus ten seconds of backpressure. Never splice out
            // samples mid-song if this client stops reading.
            var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(400)
            {
                FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true
            });
            void Offer(byte[] data)
            {
                if (!queue.Writer.TryWrite(data) && !token.IsCancellationRequested) _ = end.CancelAsync();
            }
            async Task Feed()
            {
                await foreach (var data in queue.Reader.ReadAllAsync(token))
                    await process.StandardInput.BaseStream.WriteAsync(data, token);
            }
            using var meter = visitor ? credits.Open(browser,session) : null;
            // Direct MP3 clients may omit the browser tab ID. Keep the
            // server-assigned access path for these anonymous streams too.
            var lease=ListenerNames.WebSession(session.Length>0?session:Guid.NewGuid().ToString("N"),visitor);
            bool joined=false;
            async ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken ct)
            {
                await ctx.Response.Body.WriteAsync(bytes, ct);
                await ctx.Response.Body.FlushAsync(ct);
                if (!joined && Playing && session.Length!=0 && browser!=Guid.Empty)
                {
                    radio.Audience.Open(browser,session,radio.Names.Touch(lease),owner:!visitor);
                    joined=true;
                }
                meter?.Sent(Playing);
            }
            ctx.Response.ContentType = "audio/mpeg";
            ctx.Response.Headers.AcceptRanges = "none";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            radio.Bus.Connect(lease,Offer,visitor?browser:Guid.Empty);
            var feed = Feed();
            var send = SendBuffered(process.StandardOutput.BaseStream, Send, token);
            try
            {
                await Task.WhenAny(feed, send, Task.Delay(Timeout.Infinite, token));
            }
            finally
            {
                radio.Bus.Disconnect(Offer);
                end.Cancel();
                Local.End(process);
                try { await Task.WhenAll(feed, send); }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
                finally { if (joined) radio.Audience.Close(browser,session); }
                var diagnostic = await errors;
                if (diagnostic.Length > 0) Paths.Log("MP3 " + Local.Tail(diagnostic));
            }
        }
        catch (Exception e) when (ctx.RequestAborted.IsCancellationRequested || e is OperationCanceledException) { }
        catch (Exception e)
        {
            Paths.Log("Phone " + e.Message);
            if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 503;
        }
        finally { slots.Release(); }
    }

    // Read only. Sharing is enabled separately in Tailscale.
    public static async Task<string?> FindLink(bool publicLink = false)
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        if (!File.Exists(exe)) return null;
        try
        {
            using var cli = Local.Start(exe, "serve", "status", "--json");
            using var timeout = new CancellationTokenSource(3000);
            using var stop = timeout.Token.Register(() => Local.End(cli));
            var data = await cli.StandardOutput.ReadToEndAsync();
            await cli.WaitForExitAsync();
            if (cli.ExitCode != 0) return null;
            var routes = JsonNode.Parse(data);
            if (routes?["Web"] is not JsonObject sites) return null;
            foreach (var (name, site) in sites)
                if (site?["Handlers"]?["/"]?["Proxy"]?.ToString().TrimEnd('/') == (publicLink ? GuestAddress : Address) &&
                    (routes?["AllowFunnel"]?[name]?.GetValue<bool>() == true) == publicLink &&
                    Uri.TryCreate("https://" + name + "/", UriKind.Absolute, out var url) && url.Host.EndsWith(".ts.net"))
                    return url.AbsoluteUri;
        }
        catch (Exception e) { Paths.Log("Serve status " + e.Message); }
        return null;
    }
}
