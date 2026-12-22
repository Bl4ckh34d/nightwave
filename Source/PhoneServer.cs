using System.Net;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nightwave;

// Only Tailscale Serve (configured separately) publishes the loopback player.
// No filesystem, station controls, prompts or model endpoints are served.
internal sealed class PhoneServer(Radio radio, Func<Task<bool>> tuneIn, Func<Tune?> preview)
{
    const int Port = 17864;
    public const string Address = "http://127.0.0.1:17864";
    readonly byte[] page = Local.Resource("Phone.html");
    readonly SemaphoreSlim slots = new(4, 4);
    readonly SemaphoreSlim changing = new(1, 1);
    WebApplication? web;
    CancellationTokenSource listeners = new();
    string? encoder;

    static string? FindEncoder() => (Environment.GetEnvironmentVariable("PATH") ?? "")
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
            encoder = FindEncoder() ?? throw new FileNotFoundException("Add FFmpeg to PATH and restart Nightwave.");
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = Paths.Data });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Listen(IPAddress.Loopback, Port);
            });
            var app = builder.Build();
            app.Use(async (ctx, next) =>
            {
                var host = ctx.Request.Host.Host;
                if ((host != "127.0.0.1" && host != "localhost" && !host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)) ||
                    (ctx.Request.Path != "/" && ctx.Request.Headers["Sec-Fetch-Site"] == "cross-site"))
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                var headers = ctx.Response.Headers;
                headers.CacheControl = "no-store";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
                headers["Content-Security-Policy"] = "default-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
                headers["X-Content-Type-Options"] = "nosniff";
                await next(ctx);
            });
            app.MapGet("/", () => Results.Bytes(page, "text/html; charset=utf-8"));
            app.MapGet("/state", Snapshot);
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

    IResult Snapshot()
    {
        var bus = radio.Bus.State;
        var t = bus.Now?.Track ?? preview();
        var next = bus.Next?.Track ?? radio.Upcoming;
        return Results.Json(new
        {
            title = t?.Title, genre = t?.Genre, bpm = t?.Bpm,
            seconds = bus.Frame / Song.Hz, length = (int)(bus.Now?.Length ?? 0),
            next = next?.Title, nextGenre = next?.Genre,
            host = radio.Options.Narrator ? radio.Options.Host : null,
            speaking = bus.Speaking != null, status = radio.Fault ?? radio.Status,
            live = radio.Bus.PhoneListening || (radio.Running && !bus.Paused && !radio.Bus.Muted)
        });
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
                "-i", "pipe:0", "-c:a", "libmp3lame", "-b:a", "192k", "-write_xing", "0",
                "-flush_packets", "1", "-f", "mp3", "pipe:1");
            var errors = process.StandardError.ReadToEndAsync();
            var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(12)
            {
                FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true
            });
            void Offer(byte[] data) => queue.Writer.TryWrite(data);
            async Task Feed()
            {
                await foreach (var data in queue.Reader.ReadAllAsync(token))
                    await process.StandardInput.BaseStream.WriteAsync(data, token);
            }
            async Task Send()
            {
                byte[] buffer = new byte[8192];
                while (await process.StandardOutput.BaseStream.ReadAsync(buffer, token) is int n && n > 0)
                {
                    await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n), token);
                    await ctx.Response.Body.FlushAsync(token);
                }
            }
            ctx.Response.ContentType = "audio/mpeg";
            ctx.Response.Headers.AcceptRanges = "none";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            radio.Bus.PhoneMix += Offer;
            var feed = Feed();
            var send = Send();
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
