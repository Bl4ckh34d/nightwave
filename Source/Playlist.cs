namespace Nightwave;

// The playlist never owns an audio deck, a listener message or a source file path.
// Only this projection crosses the HTTP boundary.
internal sealed record PlaylistRow(string Section, string Title, string Genre, int Bpm, int Length,
    Guid? Id, string Status, string? Prompt = null)
{
    internal static PlaylistRow Draft(Tune tune) =>
        new("Up next", tune.Title, tune.Genre, tune.Bpm, 0, null, "Generating", tune.Prompt);
}

// One compressed copy per completed song, shared by the desktop and all phones.
// Retiring a deck can free its large float buffer independently of this entry.
internal sealed class TrackFile
{
    internal bool Live { get; init; }
    internal volatile int MeasuredBpm;
    internal readonly Guid Id = Guid.NewGuid();
    internal readonly string Title, Genre;
    internal readonly string? Prompt;
    internal readonly string? Lyrics;
    internal readonly int Bpm, Length;
    internal string Name => "Nightwave - " + SafeTitle(Title) + ".mp3";
    readonly bool? vocals;
    volatile byte[]? audio;
    volatile bool failed;
    internal byte[]? Audio => audio;
    internal string Status => Live ? "Off" : audio != null ? "Ready" : failed ? "Unavailable" : "Encoding";

    internal TrackFile(Tune track, int length, Guid? restoreId = null)
    {
        if (restoreId is Guid id) Id=id;
        vocals=track.Vocals;
        Lyrics=track.Vocals && !string.IsNullOrWhiteSpace(track.Lyrics) ? track.Lyrics : null;
        Title = track.Title;
        Genre = track.Genre;
        Prompt = track.Prompt;
        Bpm = track.Bpm;
        Length = length;
    }

    internal TrackFile(PlaylistRow row)
    {
        Id = row.Id!.Value;
        Title = row.Title;
        Genre = row.Genre;
        Bpm = row.Bpm;
        Length = row.Length;
        Prompt = row.Prompt;
    }

    internal PlaylistRow Row(string section) => new(section, Title, Genre, Bpm, Length, Id, Status, Prompt);

    static string SafeTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = string.Concat(title.Select(c => invalid.Contains(c) || char.IsControl(c) ||
            char.GetUnicodeCategory(c) == UnicodeCategory.Format ? '_' : c)).Trim(' ', '.');
        return clean.Length == 0 ? "Track" : clean;
    }

    // The input is the finished stereo WAV, before deck gain, crossfades or speech.
    // Drain both output pipes while writing. Never wait for FFmpeg on the mixer thread.
    internal async Task ReadSaved(Stream stream, CancellationToken stop)
    {
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes,stop);
        audio = bytes;
    }

    internal async Task Encode(byte[] wave, CancellationToken stop, bool voice = false)
    {
        using var stream = new MemoryStream(wave,false);
        await Encode(stream,stop,voice);
    }

    internal async Task Encode(Stream wave, CancellationToken stop, bool voice = false)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            using var source = new NAudio.Wave.WaveFileReader(wave);
            int samples = checked((int)source.SampleCount);
            wave.Position = 0;
            var encoder = PhoneServer.FindEncoder(Paths.Models.Ffmpeg) ?? throw new FileNotFoundException("FFmpeg unavailable");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var ct = timeout.Token;
            using var process = Local.Start(encoder, "-hide_banner", "-nostdin", "-loglevel", "error",
                "-f", "wav", "-i", "pipe:0", "-map_metadata", "-1", "-metadata", "artist=Nightwave",
                "-metadata", "title=" + Title, "-metadata", "genre=" + Genre, "-metadata", "TBPM=" + Bpm,
                "-c:a", "libmp3lame", "-b:a", voice ? "128k" : "320k", "-ar", "48000", "-ac", voice ? "1" : "2",
                "-id3v2_version", "4", "-write_xing", "0",
                "-f", "mp3", "pipe:1");
            using var cancel = ct.Register(() => Local.End(process));
            try
            {
                using var output = new MemoryStream((Length + 1) * 40000 + 8192);
                var copy = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
                var errors = process.StandardError.ReadToEndAsync(ct);
                async Task Feed()
                {
                    await using var input = process.StandardInput.BaseStream;
                    await wave.CopyToAsync(input, ct);
                }
                await Task.WhenAll(Feed(), copy, errors, process.WaitForExitAsync(ct));
                if (process.ExitCode != 0 || output.Length < 10)
                    throw new IOException("MP3 encoding failed. " + Local.Tail(await errors));
                ct.ThrowIfCancellationRequested();
                audio = Mp3Recording.Tag(output.GetBuffer().AsSpan(0,(int)output.Length),
                    new(voice,Title,Genre,Bpm,samples,voice ? null : Prompt,voice ? null : vocals,voice ? null : Lyrics));
            }
            finally { Local.End(process); }
        }
        catch (Exception e)
        {
            failed = true;
            if (!stop.IsCancellationRequested) Paths.Log("Song download " + e.Message);
        }
    }
}
