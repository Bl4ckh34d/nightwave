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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record PhoneOptions([property: JsonRequired] string[] Genres, [property: JsonRequired] bool Narrator,
    [property: JsonRequired] bool Male, [property: JsonRequired] bool ExplicitBanter, [property: JsonRequired] int Seconds,
    [property: JsonRequired] bool Mixed, [property: JsonRequired] int Visual, [property: JsonRequired] int VisualSeconds)
{
    public static PhoneOptions From(Settings s) => new(s.Genres, s.Narrator, s.Male, s.ExplicitBanter, s.Seconds,
        s.Mixed, s.Visual, s.VisualSeconds);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record PhoneChange(PhoneOptions Before, PhoneOptions After)
{
    public int Apply(Settings current, out Settings updated)
    {
        updated = current;
        if (Before?.Genres == null || After?.Genres == null ||
            After.Genres.Length == 0 || After.Genres.Length > Genre.All.Length ||
            !VisualOptions.Valid(After.Visual, After.VisualSeconds) ||
            After.Seconds is not (0 or 120 or 165 or 210 or 270)) return 400;
        var valid = Genre.Valid(After.Genres);
        if (valid.Length != After.Genres.Length) return 400;
        if (!Before.Genres.SequenceEqual(current.Genres) ||
            (Before with { Genres = current.Genres }) != PhoneOptions.From(current)) return 409;
        updated = current with
        {
            Genres = valid, Narrator = After.Narrator, Male = After.Male,
            ExplicitBanter = After.ExplicitBanter, Seconds = After.Seconds,
            Mixed = After.Mixed, Visual = After.Visual, VisualSeconds = After.VisualSeconds
        };
        return 200;
    }
}

// Only Tailscale Serve (configured separately) publishes the loopback player.
// The browser can edit the station program. Model paths and PC settings stay local.
internal sealed class PhoneServer(Radio radio, Func<Task<bool>> tuneIn,
    Func<PhoneChange, Task<int>> edit)
{
    // /settings carries both snapshots, including every genre if "Select all" was used.
    internal const int BodyLimit = 256 * 1024;
    const int Port = 17864;
    public const string Address = "http://127.0.0.1:17864";
    readonly byte[] page = Local.Resource("Phone.html");
    readonly byte[] visuals = Local.Resource("Visuals.js");
    readonly SemaphoreSlim slots = new(4, 4);
    readonly SemaphoreSlim changing = new(1, 1);
    WebApplication? web;
    CancellationTokenSource listeners = new();
    string? encoder;

    internal static string? FindEncoder(string configured) => File.Exists(configured) ? configured :
        (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Trim('"')).Where(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\"))
        .Select(p => Path.Combine(p, "ffmpeg.exe")).FirstOrDefault(File.Exists);

    public async Task Configure(bool enabled)
    {
        await changing.WaitAsync();
        try
        {
            if (!enabled && web != null)
            {
                var old = web;
                web = null;
                Disconnect();
                await old.StopAsync(TimeSpan.FromSeconds(3));
                await old.DisposeAsync();
            }
            if (!enabled || web != null) return;
            encoder = FindEncoder(Paths.Models.Ffmpeg) ?? throw new FileNotFoundException("Run setup in Local models to install FFmpeg.");
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = Paths.Data });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = BodyLimit;
                options.Listen(IPAddress.Loopback, Port);
            });
            var app = builder.Build();
            app.Use(async (ctx, next) =>
            {
                var host = ctx.Request.Host.Host;
                // A browser on a different site must not be able to submit a form
                // or trigger a settings change through the loopback listener.
                if (HttpMethods.IsPost(ctx.Request.Method) &&
                    (ctx.Request.Headers["X-Nightwave"] != "settings" ||
                     ctx.Request.Headers["Sec-Fetch-Site"] != "same-origin" || !ctx.Request.HasJsonContentType()))
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                if ((host != "127.0.0.1" && host != "localhost" && !host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) ||
                    (ctx.Request.Path != "/" && ctx.Request.Headers["Sec-Fetch-Site"] == "cross-site"))
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                var headers = ctx.Response.Headers;
                headers.CacheControl = "no-store";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
                headers["Content-Security-Policy"] = "default-src 'self'; style-src 'unsafe-inline'; script-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
                headers["X-Content-Type-Options"] = "nosniff";
                await next(ctx);
            });
            app.MapGet("/", () => Results.Bytes(page, "text/html; charset=utf-8"));
            app.MapGet("/Visuals.js", () => Results.Bytes(visuals, "text/javascript; charset=utf-8"));
            app.MapGet("/state", Snapshot);
            app.MapGet("/settings", () => Results.Json(new
            {
                current = PhoneOptions.From(radio.Options),
                visuals = VisualOptions.Names,
                genres = Genre.All.Select(g => new { g.Group, g.Name, g.Search }),
                defaults = Genre.Defaults
            }));
            app.MapPost("/settings", async (PhoneChange change) => Results.StatusCode(await edit(change)));
            app.MapPost("/track", Move);
            app.MapPost("/studio", (StudioMessage note) =>
                radio.Inbox.TryAdd(note.Text, note.Name) ? Results.Ok() : Results.BadRequest());
            app.MapGet("/live.mp3", StreamAudio);
            try { await app.StartAsync(); web = app; }
            catch { await app.DisposeAsync(); throw; }
        }
        finally { changing.Release(); }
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
        var state = radio.Bus.State;
        if (state.Now == null || state.Mixing || state.Skip) return Results.Conflict();
        radio.Bus.Skip(resumeDesktop: false);
        return Results.Ok();
    }

    IResult Snapshot()
    {
        var bus = radio.Bus.State;
        var head = radio.Bus.PhoneHead;
        var t = head?.Track ?? bus.Now?.Track;
        bool delayed = head != null && head.Track != bus.Now?.Track;
        string? speaker = head == null ? bus.Speaking : head.Speaker;
        var next = delayed ? bus.Now?.Track : bus.Next?.Track ?? radio.Upcoming;
        return Results.Json(new
        {
            title = t?.Title, genre = t?.Genre, bpm = t?.Bpm,
            visual = radio.Options.Visual, visualSeconds = radio.Options.VisualSeconds, vocals = t?.Vocals == true,
            seconds = Math.Round((head?.Frame ?? bus.Frame) / (double)Song.Hz, 3),
            length = head?.Duration ?? (int)(bus.Now?.Length ?? 0),
            next = next?.Title, nextGenre = next?.Genre,
            host = speaker ?? (radio.Options.Narrator ? radio.Options.Host : null),
            speaking = speaker != null, status = delayed ? "Ready" : radio.Fault ?? radio.QueueStatus,
            studioPost = t?.Listener?.OnAir,
            messages = radio.Inbox.Count,
            canSkip = radio.Running && !radio.Stopping && bus.Now != null && !bus.Mixing && !bus.Skip,
            live = radio.Bus.PhoneListening || (radio.Running && !bus.Paused && !radio.Bus.Muted)
        });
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

    async Task StreamAudio(HttpContext ctx)
    {
        if (ctx.Request.Headers["Sec-Purpose"].ToString().Contains("prefetch") || !slots.Wait(0))
        {
            ctx.Response.StatusCode = 503;
            return;
        }
        try
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, listeners.Token);
            var token = end.Token;
            if (token.IsCancellationRequested || !await tuneIn())
            {
                ctx.Response.StatusCode = 503;
                return;
            }
            using var process = Local.Start(encoder!, "-hide_banner", "-nostdin", "-loglevel", "error",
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
            async ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken ct)
            {
                await ctx.Response.Body.WriteAsync(bytes, ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
            ctx.Response.ContentType = "audio/mpeg";
            ctx.Response.Headers.AcceptRanges = "none";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            radio.Bus.PhoneMix += Offer;
            var feed = Feed();
            var send = SendBuffered(process.StandardOutput.BaseStream, Send, token);
            try
            {
                await Task.WhenAny(feed, send, Task.Delay(Timeout.Infinite, token));
            }
            finally
            {
                radio.Bus.PhoneMix -= Offer;
                end.Cancel();
                Local.End(process);
                try { await Task.WhenAll(feed, send); }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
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

    // Read the existing private route only. Do not change the user's Serve configuration.
    public static async Task<string?> FindLink()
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
            if (cli.ExitCode != 0 || JsonNode.Parse(data)?["Web"] is not JsonObject sites) return null;
            foreach (var (name, site) in sites)
                if (site?["Handlers"]?["/"]?["Proxy"]?.ToString().TrimEnd('/') == Address &&
                    Uri.TryCreate("https://" + name + "/", UriKind.Absolute, out var url) && url.Host.EndsWith(".ts.net"))
                    return url.AbsoluteUri;
        }
        catch (Exception e) { Paths.Log("Serve status " + e.Message); }
        return null;
    }
}
