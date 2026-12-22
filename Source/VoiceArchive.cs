using NAudio.Wave;

namespace Nightwave;

// The station identifies a transition by the seeds of both full-length tracks.
// Keep the untouched mono samples separate from the music and store the
// actual outgoing frame at which the crossfade started.
internal static class VoiceArchive
{
    // Bound corrupt files and runaway synthesis, not the editor's word count.
    public const int MaxSeconds = 60;
    sealed record Transition(int From, int To, string? Host, bool Explicit, int Cue);
    static string Folder => Path.Combine(Paths.Songs, "Announcements");
    static string Index(int to) => Path.Combine(Folder, $"{to}.json");
    static string Recording(int from, int to, string host, bool banter) =>
        Path.Combine(Folder, $"{from}-{to}-{host}-{(banter ? "explicit" : "clean")}.wav");

    public static void Save(Announcement line)
    {
        Directory.CreateDirectory(Folder);
        var path = Recording(line.From, line.To, line.Host, line.ExplicitBanter);
        var temp = path + ".part";
        try
        {
            using (var writer = new WaveFileWriter(temp, WaveFormat.CreateIeeeFloatWaveFormat(Song.Hz, 1)))
                writer.WriteSamples(line.Data, 0, line.Data.Length);
            File.Move(temp, path, true);
            Mark(line.From, line.To, line.Host, line.ExplicitBanter, -1);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Mark(int from, int to, string? host, bool banter, int cue)
    {
        Directory.CreateDirectory(Folder);
        string path = Index(to);
        File.WriteAllText(path + ".part", JsonSerializer.Serialize(new Transition(from, to, host, banter, cue)));
        File.Move(path + ".part", path, true);
    }

    static Transition? Link(int to)
    {
        try
        {
            string path = Index(to);
            if (File.Exists(path) && new FileInfo(path).Length < 4096)
            {
                var link = JsonSerializer.Deserialize<Transition>(File.ReadAllText(path));
                if (link?.To == to && link.From != to) return link;
            }
        }
        catch (Exception e) { Paths.Log("History " + e.Message); }
        return null;
    }
    public static Announcement? Read(int from, int to)
    {
        try
        {
            var meta = Link(to);
            if (meta == null || meta.From != from || meta.Host is not ("Mara" or "Miles")) return null;
            using var wav = new WaveFileReader(Recording(from, to, meta.Host, meta.Explicit));
            if (wav.WaveFormat.Encoding != WaveFormatEncoding.IeeeFloat || wav.WaveFormat.Channels != 1 ||
                wav.WaveFormat.SampleRate != Song.Hz || wav.WaveFormat.BitsPerSample != 32 ||
                wav.SampleCount < 1 || wav.SampleCount > Song.Hz * MaxSeconds) return null;
            var data = new float[wav.SampleCount];
            var samples = wav.ToSampleProvider();
            int count = 0;
            while (count < data.Length)
            {
                int n = samples.Read(data, count, data.Length - count);
                if (n == 0) return null;
                count += n;
            }
            if (data.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1)) return null;
            return new(from, to, meta.Host, data, meta.Explicit, meta.Cue);
        }
        catch (Exception e) { Paths.Log("Archived voice " + e.Message); return null; }
    }

    // Prefer the real aired predecessor. Older music from before the archive
    // was introduced falls back to the order of saved songs.
    public static (string File, Tune Track)[] Earlier((string File, Tune Track)[] newestFirst, int start)
    {
        var list = new List<(string File, Tune Track)>();
        for (int i = start; i + 1 < newestFirst.Length; )
        {
            var link = Link(newestFirst[i].Track.Seed);
            int linked = link == null ? -1 : Array.FindIndex(newestFirst, i + 1, item => item.Track.Seed == link.From);
            i = linked > i ? linked : i + 1;
            list.Add(newestFirst[i]);
        }
        list.Reverse();
        return list.ToArray();
    }
}
