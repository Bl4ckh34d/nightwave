using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Nightwave;

internal static class Local
{
    public static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    { Timeout = TimeSpan.FromSeconds(90) };

    public static async Task<JsonNode> Json(string url, object? body, CancellationToken ct)
    {
        using var response = body == null ? await Http.GetAsync(url, ct) : await Http.PostAsJsonAsync(url, body, ct);
        var data = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"Local service {(int)response.StatusCode} {data[..Math.Min(data.Length, 160)]}");
        return JsonNode.Parse(data) ?? throw new IOException("Missing response from local model");
    }

    public static Process Start(string exe, params string[] args)
    {
        if (!File.Exists(exe)) throw new FileNotFoundException($"Missing {Path.GetFileName(exe)}", exe);
        var info = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Paths.Data,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["HF_HUB_OFFLINE"] = "1";
        info.Environment["TRANSFORMERS_OFFLINE"] = "1";
        info.Environment["OMP_NUM_THREADS"] = "9";
        info.Environment["MKL_NUM_THREADS"] = "9";
        info.Environment["ACEMUSIC_HOST"] = "http://127.0.0.1:23765";
        return Process.Start(info) ?? throw new IOException("Cannot start " + exe);
    }

    public static void End(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) { Paths.Log(e.Message); }
    }

    public static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nightwave." + name)
            ?? throw new IOException("Missing resource " + name);
        using var b = new MemoryStream();
        s.CopyTo(b);
        return b.ToArray();
    }

    public static string Tail(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length > 650 ? trimmed[^650..] : trimmed;
    }
}

internal static class Host
{
    // The process is private to one request. No persistent ports or GPU reservation.
    static async Task<string> Complete(string prompt, bool json, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(52));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        string root = $"http://127.0.0.1:{port}";
        using var model = Local.Start(Paths.Llama, "serve", "-m", Paths.Gemma, "--offline",
            "--host", "127.0.0.1", "--port", port.ToString(), "--device", "none", "-ngl", "0",
            "-c", "2048", "-np", "1", "-t", "9", "--no-webui", "--reasoning", "off", "--no-warmup");
        var err = model.StandardError.ReadToEndAsync();
        _ = model.StandardOutput.ReadToEndAsync();
        try
        {
            for (; ; )
            {
                ct.ThrowIfCancellationRequested();
                if (model.HasExited) throw new IOException("Gemma failed to load. " + Local.Tail(await err));
                try
                {
                    using var ready = await Local.Http.GetAsync(root + "/health", ct);
                    if (ready.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(240, ct);
            }
            var payload = new Dictionary<string, object>
            {
                ["messages"] = new[] { new { role = "user", content = prompt } },
                ["max_tokens"] = json ? 245 : 105,
                ["temperature"] = json ? .94 : .73,
                ["top_p"] = .9,
                ["stream"] = false
            };
            if (json) payload["response_format"] = new { type = "json_object" };
            var answer = await Local.Json(root + "/v1/chat/completions", payload, ct);
            return answer["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
        }
        finally { Local.End(model); }
    }

    public static async Task<Tune> Design(Tune draft, Tune[] recent, CancellationToken ct)
    {
        var avoid = string.Join("\n", recent.TakeLast(5).Select(t => t.Title + " / " + t.Color));
        string prompt = $"""
            You are the music director of an eclectic private radio station. Invent ONE distinctive instrumental track.
            Stay inside {draft.Genre} at {draft.Bpm} BPM. Treat this sketch as a starting point, not the final title.
            {draft.Prompt}
            Random creative cue: {draft.Title}. Go somewhere unexpected. Do not use the cue verbatim.
            Avoid repeating these recent titles, themes and instruments:
            {avoid}
            Reply only as a flat JSON object with exactly these six English string fields:
            "title" (two to four short, pronounceable words, just letters and spaces, no artist),
            "theme" (an evocative concrete scene in five words),
            "mood" (two adjectives), "style" (specific variation of the requested genre),
            "instruments" (three distinct sound sources or playing techniques),
            "arrangement" (a short instruction describing how a motif develops and resolves).
            Keep the whole answer under 90 words. No artists, lyrics, vocals or brand names.
            """;
        var design = JsonNode.Parse(await Complete(prompt, true, ct))!;
        string Field(string key, int limit)
        {
            var raw = design[key]?.GetValue<string>()?.Trim() ?? "";
            string text = Regex.Replace(raw, @"\s+", " ").Trim(' ', '.', '"');
            if (text.Length < 2 || text.Length > limit) throw new InvalidDataException($"Gemma field {key}");
            return text;
        }
        string title = Regex.Replace(Field("title", 60), "[^a-zA-Z '-]", "").Trim(' ', '-', '\'');
        if (title.Length is < 3 or > 34 || recent.Any(t => string.Equals(title, t.Title, StringComparison.OrdinalIgnoreCase))) title = draft.Title;
        string theme = Field("theme", 120), mood = Field("mood", 70), style = Field("style", 115);
        string instruments = Field("instruments", 220), form = Field("arrangement", 390);
        string cue = $"{theme}. {mood}. {style}. {instruments}.";
        string core = Genre.All.First(g => g.Name == draft.Genre).Sound;
        string direction = $"Instrumental {draft.Genre}, {draft.Bpm} BPM. {core}. {cue} {form}. Detailed stereo mix, strong opening, smooth outro. Strictly instrumental, no vocals or speech.";
        return draft with { Title = title, Color = cue, Prompt = direction };
    }

    public static async Task<string> Write(Tune last, Tune next, string name, CancellationToken cancel)
    {
        string texture(Tune t) => t.Prompt[..Math.Min(410, t.Prompt.Length)];
        string prompt = $"""
                You are {name}, the English-speaking late-night DJ on Nightwave. Write the words for ONE radio transition.
                The track ending now is "{last.Title}" ({last.Genre}). Notes: {texture(last)}
                The track fading in is "{next.Title}" ({next.Genre}). Notes: {texture(next)}
                Write exactly two short spoken English sentences, 20 to 32 words TOTAL.
                First, make a relaxed, specific observation about a sound in {last.Title}. Then introduce {next.Title} by its exact name and hint at one audible change.
                Mention both exact titles in order. Sound like you are talking to one listener. Vary your phrasing.
                No greeting, stage directions, quotes, markdown, label, artist, numbers, clichés, or explanation. Output only those two sentences.
                """;
        string script = await Complete(prompt, false, cancel);
        script = Regex.Replace(script, @"\s+", " ").Replace("\"", "").Replace("“", "").Replace("”", "").Trim();
        if (script.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) script = script[(name.Length + 1)..].Trim();
        int a = script.IndexOf(last.Title, StringComparison.OrdinalIgnoreCase);
        int b = script.LastIndexOf(next.Title, StringComparison.OrdinalIgnoreCase);
        if (a < 0 || b <= a || script.Length is < 42 or > 245 || script.Split(' ').Length > 43
            || Regex.IsMatch(script, @"[<>\[\]#*|{}]") || !".!?".Contains(script[^1]))
            throw new InvalidDataException("Gemma returned an unsuitable break");
        return script;
    }

    public static async Task<float[]> Speak(string script, string name, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(110));
        var ct = timeout.Token;
        using var py = Local.Start(Paths.Vox, "-B", "-u", "-c", Encoding.UTF8.GetString(Local.Resource("voice.py")));
        using var cancellation = ct.Register(() => Local.End(py));
        var err = py.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        try
        {
            var job = new { path = Paths.VoiceModel, text = script, profile = Local.Resource(name + ".wav"), seed = Random.Shared.Next(1, int.MaxValue) };
            var read = py.StandardOutput.BaseStream.CopyToAsync(output, ct);
            await py.StandardInput.WriteAsync(JsonSerializer.Serialize(job).AsMemory(), ct);
            py.StandardInput.Close();
            await Task.WhenAll(read, py.WaitForExitAsync(ct));
            if (py.ExitCode != 0 || output.Length % 4 != 0 || output.Length is < 320000 or > 3500000)
                throw new IOException("VoxCPM2 could not produce speech. " + Local.Tail(await err));
            var pcm = new float[output.Length / 4];
            Buffer.BlockCopy(output.GetBuffer(), 0, pcm, 0, (int)output.Length);
            if (pcm.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1)) throw new InvalidDataException("Invalid speech samples");
            return pcm;
        }
        finally { Local.End(py); }
    }
}

internal static class Ace
{
    const string Root = "http://127.0.0.1:23765/api/";
    static Task<JsonNode> Api(string path, object? data, CancellationToken ct) => Local.Json(Root + path, data, ct);
    static async Task Ensure(CancellationToken ct)
    {
        JsonNode info;
        try { info = await Api("info", null, ct); }
        catch (HttpRequestException)
        {
            using var startup = Local.Start(Paths.Ace, "service", "start", "--port", "23765");
            var err = startup.StandardError.ReadToEndAsync();
            _ = startup.StandardOutput.ReadToEndAsync();
            try
            {
                await startup.WaitForExitAsync(ct);
                if (startup.ExitCode != 0) throw new IOException("ACE failed to start. " + Local.Tail(await err));
            }
            finally { Local.End(startup); }
            info = await Api("info", null, ct);
        }
        if (info["readiness"]?.ToString() == "cold") await Api("model/wake", new { }, ct);
        while (info["readiness"]?.ToString() != "ready")
        {
            if (info["readiness"]?.ToString() is not ("cold" or "warming" or "profiling"))
                throw new IOException("ACE Music is unavailable");
            await Task.Delay(1300, ct);
            info = await Api("info", null, ct);
        }
    }

    public static async Task<Song> Create(Tune track, int duration, Action<string> status, Action<Tune> planned, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        var disk = new DriveInfo(Path.GetPathRoot(Paths.Songs)!);
        if (disk.AvailableFreeSpace < 1024L * 1024 * 1024) throw new IOException("Less than 1 GB free for songs");
        status("Starting ACE Music");
        await Ensure(ct);
        var request = new
        {
            caption = track.Prompt,
            lyrics = "[Instrumental]",
            music = true,
            streaming = true,
            abc = false,
            concurrency = 1,
            duration,
            bpm = track.Bpm,
            seed = track.Seed
        };
        ct.ThrowIfCancellationRequested();
        // Finish receiving the private session ID even when Stop is pressed during the POST.
        var session = await Api("sessions", request, CancellationToken.None);
        string id = session["id"]?.ToString() ?? "";
        if (!Regex.IsMatch(id, "^[a-f0-9]{32}$")) throw new InvalidDataException("ACE session ID missing");
        bool done = false, archived = false;
        int seen = 0;
        string url = "sessions/" + id;
        var timer = Stopwatch.StartNew();
        try
        {
            status("Composing " + track.Genre);
            for (; ; )
            {
                var page = await Api(url + "/events?since=" + seen, null, ct);
                var events = page["events"]!.AsArray();
                foreach (var entry in events)
                {
                    seen++;
                    if (entry?["event"]?.ToString() == "metadata" && entry["metadata"] is JsonNode plan)
                    {
                        var bpm = double.TryParse(plan["bpm"]?.ToString(), CultureInfo.InvariantCulture, out var n) ? (int)Math.Round(n) : track.Bpm;
                        track = track with { Bpm = bpm, Prompt = plan["caption"]?.ToString() ?? track.Prompt };
                        planned(track);
                    }
                    if (entry?["event"]?.ToString() == "audio")
                        status($"Rendering {Math.Min(99, entry["end"]!.GetValue<long>() * 100 / (48000 * duration))}%");
                    if (entry?["event"]?.ToString() == "error")
                        throw new IOException("ACE Music " + entry["message"]);
                }
                if (events.Count >= 256) continue;
                string state = page["status"]?.ToString() ?? "";
                if (state == "complete") { done = true; break; }
                if (state is "failed" or "stopped" or "paused") throw new IOException("ACE " + state);
                if (state == "queued") status("Waiting for ACE Music");
                await Task.Delay(850, ct);
            }
            status("Saving " + track.Title);
            // Once complete the song is kept, even if playback was just stopped.
            byte[] wav = await Local.Http.GetByteArrayAsync(Root + url + "/wav");
            Song song = Song.Archive(wav, track);
            archived = true;
            Paths.Log($"ACE {song.Track.Title}  {song.Length:0.0}s in {timer.Elapsed.TotalSeconds:0.0}s");
            return song;
        }
        finally
        {
            // A completed take whose WAV failed to save stays recoverable in ACE.
            if (!done || archived) await Release(id, track.Seed, !done);
            else Paths.Log($"Recover {id} from ACE Music");
        }
    }

    static async Task Release(string id, int seed, bool cancel)
    {
        using var wait = new CancellationTokenSource(6500);
        var ct = wait.Token;
        try
        {
            if (!Regex.IsMatch(id, "^[a-f0-9]{32}$")) return;
            var own = await Api("sessions/" + id, null, ct);
            if (own["id"]?.ToString() != id || own["options"]?["seed"]?.ToString() != seed.ToString()) return;
            if (cancel)
            {
                if (own["status"]?.ToString() == "complete") return;
                await Api("sessions/" + id + "/stop", new { }, ct);
            }
            for (int i = 0; ; i++)
            {
                try { await Api("library", new { action = "delete_song", id }, ct); break; }
                catch (IOException) when (i < 8) { await Task.Delay(480, ct); }
            }
        }
        catch (Exception e) { Paths.Log($"ACE session retained {id}  {e.Message}"); }
    }
}
