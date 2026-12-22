using NAudio.Wave;

namespace Nightwave;

internal sealed class Song
{
    public const int Hz = 48000;
    public readonly Tune Track;
    public readonly float[] Pcm;
    public readonly string FileName;
    public int Frames => Pcm.Length / 2;
    public double Length => Frames / (double)Hz;

    internal Song(Tune tune, float[] pcm, string file)
    {
        Track = tune; Pcm = pcm; FileName = file;
    }

    // Only the original lossless render is saved. All gain and mixing happen during playback.
    public static Song Archive(byte[] wave, Tune tune)
    {
        string path = Path.Combine(Paths.Songs, $"{DateTime.Now:yyyy-MM-dd HH.mm.ss} - {tune.Title} ({tune.Genre}).wav");
        if (File.Exists(path)) path = Path.ChangeExtension(path, tune.Seed + ".wav");
        using var mem = new MemoryStream(wave, false);
        var song = Decode(mem, tune, path);
        var meta = JsonSerializer.SerializeToUtf8Bytes(tune);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(wave);
                if ((wave.Length & 1) != 0) writer.Write((byte)0);
                writer.Write("nwav"u8);
                writer.Write(meta.Length);
                writer.Write(meta);
                if ((meta.Length & 1) != 0) writer.Write((byte)0);
                stream.Position = 4;
                writer.Write(checked((int)(stream.Length - 8)));
                stream.Flush(true);
            }
            if (Info(temp)?.Seed != tune.Seed) throw new IOException("Could not verify the song.");
            File.Move(temp, path);
            return song;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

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
        // Cut only long digital silence, leaving a little room before the first transient.
        int start = Math.Max(0, first / 2 - Hz / 10);
        int end = Math.Min(data.Length / 2, last / 2 + Hz / 4);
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
