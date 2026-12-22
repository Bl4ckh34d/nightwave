using NAudio.Wave;
using System.Buffers.Binary;

namespace Nightwave;

internal sealed class Song
{
    public const int Hz = 48000;
    public readonly Tune Track;
    public readonly TrackFile Download;
    internal StudioChat.Post? ChatPost { get; set; }
    internal int Scene { get; set; }
    public readonly float[] Pcm;
    public readonly string FileName;
    public int Frames => Pcm.Length / 2;
    public double Length => Frames / (double)Hz;

    internal Song(Tune tune, float[] pcm, string file)
    {
        Track = tune; Pcm = pcm; FileName = file;
        Download = new(tune, (int)Length);
    }

    static int Sample24(byte[] bytes, int p) =>
        bytes[p] | bytes[p + 1] << 8 | (sbyte)bytes[p + 2] << 16;

    static void Set24(byte[] bytes, int p, double sample)
    {
        int value = (int)Math.Round(sample);
        bytes[p] = (byte)value;
        bytes[p + 1] = (byte)(value >> 8);
        bytes[p + 2] = (byte)(value >> 16);
    }

    // ACE exports 48 kHz stereo PCM24 with a standard 44-byte RIFF header.
    // Its decode clock advances in 40 ms steps and it can resolve early.
    internal static void FinishBar(ref byte[] wave, ref Tune tune)
    {
        const int header = 44, stride = 6;
        if (wave.Length < header + Hz * stride * 20 || !wave.AsSpan(36, 4).SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(20)) != 1 ||
            BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(22)) != 2 ||
            BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)) != Hz ||
            BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(34)) != 24 ||
            BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)) != wave.Length - header)
            throw new InvalidDataException("Expected ACE Music stereo PCM24 WAV");

        int available = (wave.Length - header) / stride;
        int covered = (int)Math.Ceiling((available - .5) * tune.Bpm / (Hz * 60 * tune.BeatsPerBar));
        int minimum = (int)Math.Ceiling(120d * tune.Bpm / (60 * tune.BeatsPerBar));
        // Respect a much earlier natural ending instead of looping for minutes.
        if (tune.Bars - covered > 4) tune = tune with { Bars = Math.Max(minimum, covered) };
        int frames = tune.FramesForBars(tune.Bars);
        int extra = tune.Bars - covered;
        if (extra > 0 && extra > Math.Min(8, covered / 3))
            throw new InvalidDataException("ACE ended too early to finish a two-minute track");
        Array.Resize(ref wave, header + frames * stride);
        if (extra > 0)
        {
            // Repeat only whole bars inside the arrangement. Crossfade at the
            // join and leave the original final phrase in place.
            int join = tune.FramesForBars(covered * 2 / 3);
            int shift = Math.Min(tune.FramesForBars(extra), frames - available);
            int start = header + join * stride;
            int bytes = shift * stride;
            Buffer.BlockCopy(wave, start, wave, start + bytes, (available - join) * stride);
            Buffer.BlockCopy(wave, start - bytes, wave, start, bytes);
            int blend = Math.Min(Hz / 6, join - shift);
            for (int f = 0; f < blend; f++)
            {
                double t = .5 - .5 * Math.Cos(Math.PI * f / (blend - 1));
                int index = start - (blend - f) * stride;
                for (int p = index; p < index + stride; p += 3)
                    Set24(wave, p, Sample24(wave, p) * (1 - t) + Sample24(wave, p - bytes) * t);
            }
            available += shift;
        }
        int audible = Math.Min(frames, available);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), wave.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), frames * stride);
        // Preserve the last attack. If the generator is still loud, taper its release
        // gently to zero over the second half of the final beat to prevent a click.
        int fade = (int)Math.Round(Hz * 30d / tune.Bpm);
        for (int f = 0; f < fade; f++)
        {
            var gain = .5 + .5 * Math.Cos(Math.PI * f / (fade - 1));
            int offset = header + (audible - fade + f) * stride;
            for (int i = offset; i < offset + stride; i += 3)
                Set24(wave, i, Sample24(wave, i) * gain);
        }
    }

    public static Song FromWave(byte[] wave, Tune tune, Action<Tune, byte[]>? completed = null)
    {
        if (tune.Bars > 0) FinishBar(ref wave, ref tune);
        using var mem = new MemoryStream(wave, false);
        var song = Decode(mem, tune, "");
        completed?.Invoke(tune, wave);
        return song;
    }

    // Only the offscreen review and test harness read legacy WAV fixtures.
#if DEBUG || CHECKS
    public static Tune? Info(string path)
    {
        using var s = File.OpenRead(path);
        using var reader = new BinaryReader(s);
        if (reader.ReadUInt32() != 0x46464952) return null;
        s.Position = 12;
        while (s.Position + 8 <= s.Length)
        {
            var chunk = reader.ReadUInt32();
            long size = reader.ReadUInt32();
            if (size > s.Length - s.Position) return null;
            if (chunk == 0x7661776e && size is > 10 and < 32768)
            {
                Tune? tune = JsonSerializer.Deserialize<Tune>(reader.ReadBytes((int)size));
                if (tune?.Title?.Length is > 0 and <= 60 && tune.Prompt != null && tune.Genre != null) return tune;
                return null;
            }
            s.Position += size + (size & 1);
        }
        return null;
    }

    public static IEnumerable<(string File, Tune Track)> Library()
    {
        foreach (string path in Directory.EnumerateFiles(Paths.Songs, "*.wav").OrderDescending())
        {
            Tune? info = null;
            try { info = Info(path); } catch (Exception e) { Paths.Log(e.Message); }
            if (info != null) yield return (path, info);
        }
    }

    public static Song Open(string path, Tune track)
    {
        using var input = File.OpenRead(path);
        return Decode(input, track, path);
    }

#endif
    static Song Decode(Stream stream, Tune track, string path)
    {
        using var reader = new WaveFileReader(stream);
        if (reader.WaveFormat.SampleRate != Hz || reader.WaveFormat.Channels != 2 ||
            reader.SampleCount < Hz * 20 || reader.SampleCount > Hz * 610)
            throw new InvalidDataException("Expected stereo audio at 48 kHz, at least 20 seconds");
        var source = reader.ToSampleProvider();
        var data = new float[reader.SampleCount * 2];
        int total = 0;
        while (total < data.Length)
        {
            int n = source.Read(data, total, Math.Min(65536, data.Length - total));
            if (n <= 0) throw new InvalidDataException("Truncated WAV");
            total += n;
        }
        double energy = 0;
        int first = -1, last = -1;
        for (int i = 0; i < data.Length; i++)
        {
            float x = data[i];
            energy += x * x;
            if (MathF.Abs(x) > .004f) { if (first < 0) first = i; last = i; }
        }
        double rms = Math.Sqrt(energy / data.Length);
        if (!double.IsFinite(rms) || rms < .0007 || last - first < Hz * 30)
            throw new InvalidDataException("No usable music in render");
        // Preserve the bar origin and endpoint on timed exports. Legacy tracks
        // continue to use their original silence trimming.
        int start = track.Bars > 0 ? 0 : Math.Max(0, first / 2 - Hz / 10);
        int end = track.Bars > 0 ? data.Length / 2 : Math.Min(data.Length / 2, last / 2 + Hz / 4);
        if (end - start < Hz * 20) throw new InvalidDataException("Track is too short");
        if (start != 0 || end * 2 < data.Length)
        {
            Array.Copy(data, start * 2, data, 0, (end - start) * 2);
            Array.Resize(ref data, (end - start) * 2);
        }
        float gain = (float)Math.Clamp(.149 / rms, .08, 22);
        for (int i = 0; i < data.Length; i++) data[i] *= gain;
        return new Song(track, data, path);
    }
}
// Optional exports are made on the production worker, outside the audio lock.
// Audio never depends on the presence of an export or a writable music folder.
internal static class Recordings
{
    internal static string? Export(Settings options, Tune track, byte[]? music = null,
        float[]? speech = null, string? host = null, Action<string>? saved = null)
    {
        bool voice = speech != null;
        if (voice ? !options.KeepNarrator : !options.KeepMusic || music == null) return null;
        try
        {
            string folder = voice ? Path.Combine(Paths.Songs,"Announcements") : Paths.Songs;
            RecordingLibrary.VerifyFolder(folder);
            Directory.CreateDirectory(folder);
            RecordingLibrary.VerifyFolder(folder);
            if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < 1073741824L + (music?.Length ?? speech!.Length * 2))
                throw new IOException("Less than 1 GB would remain after the export.");
            var invalid = Path.GetInvalidFileNameChars();
            string title = string.Concat(track.Title.Select(c=>invalid.Contains(c) ? '_' : c).Take(64)).Trim(' ','.');
            string prefix = voice ? host == "Miles" ? "Miles - " : "Mara - " : "";
            string leaf = $"{DateTime.Now:yyyyMMdd-HHmmss-fff} - {prefix}{title} - {track.Seed}.wav";
            string path = Path.Combine(folder,leaf);
            using (var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536))
            {
                if (voice)
                {
                    using var writer = new WaveFileWriter(output,new WaveFormat(Song.Hz,16,1));
                    writer.WriteSamples(speech!,0,speech!.Length);
                }
                else
                {
                    output.Write(music!);
                    RecordingLibrary.WriteDetails(output,track);
                }
            }
            saved?.Invoke(path);
            return null;
        }
        catch (Exception e)
        {
            Paths.Log("Audio export " + e.Message);
            return voice ? "Voice save failed" : "Song save failed";
        }
    }
}
