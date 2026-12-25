using System.Globalization;
using System.Text.RegularExpressions;

namespace Nightwave;

// Only saved music metadata lives here. The mixer owns the live MP3 cache.
// Audio and paths never enter playlist JSON.
internal sealed class RecordingLibrary
{
    static readonly Regex Filename = new(
        @"^(?<time>[0-9]{8}-[0-9]{6}-[0-9]{3}) - (?<title>.{1,72}) - (?<seed>-?[0-9]{1,10})\.(?:mp3|wav)$",
        RegexOptions.CultureInvariant);
    internal sealed record Entry(string Path, long Size, long Stamp, PlaylistRow? Row,bool? Vocals=null,string? Lyrics=null)
    {
        internal bool Legacy => Path.EndsWith(".wav",StringComparison.OrdinalIgnoreCase);
        internal bool Voice => Row == null;
        internal bool HasVocals => !string.IsNullOrWhiteSpace(Lyrics) || Vocals==true ||
            Regex.IsMatch(Row?.Prompt??"", @"\b(?:sung in|lead vocals?|clear \p{L}+ singing)\b",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    sealed record Details(string Title, string Genre, int Bpm, string Prompt);
    readonly List<Entry> music = [], voices = [];
    internal volatile Dictionary<Guid,Entry> Available = new();

    internal static void VerifyFolder(string folder)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(folder));
        if (directory.Parent != null) VerifyFolder(directory.Parent.FullName);
        if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Recording folders cannot be links.");
    }

    internal static string Destination(Tune track, string? host)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string title = string.Concat(track.Title.Select(c=>invalid.Contains(c) ? '_' : c).Take(64)).Trim(' ','.');
        if (title.Length == 0) title = "Track";
        string prefix = host == null ? "" : host == "Miles" ? "Miles - " : "Mara - ";
        string folder = host == null ? Paths.Songs : Path.Combine(Paths.Songs,"Announcements");
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture);
        return Path.Combine(folder,$"{stamp} - {prefix}{title} - {track.Seed}.mp3");
    }

    static Entry? Identify(string path, bool voice, Guid? id = null)
    {
        var match = Filename.Match(Path.GetFileName(path));
        string title = match.Groups["title"].Value;
        if (!match.Success || !int.TryParse(match.Groups["seed"].Value,out _) ||
            !DateTime.TryParseExact(match.Groups["time"].Value,"yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out _) || (voice ? !title.StartsWith("Mara - ") && !title.StartsWith("Miles - ") : title.Length > 64))
            return null;
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            file.Length < 46 || file.Length > 180_000_000 && !path.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)) return null;
        using var input = file.OpenRead();
        if (path.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase))
        {
            if (Mp3Recording.Inspect(input,voice) is not { } info ||
                info.Genre!="Live Set" && file.Length > 26_000_000) return null;
            PlaylistRow? saved = voice ? null : new("Saved songs",info.Title,info.Genre,info.Bpm,
                checked((int)(info.Samples / Song.Hz)),id ?? Guid.NewGuid(),"Ready",info.Prompt);
            return new(path,file.Length,file.LastWriteTimeUtc.Ticks,saved,info.Vocals,info.Lyrics);
        }
        // Original PCM recordings, with or without the 1.11 nwpl metadata chunk.
        using var reader = new BinaryReader(input);
        if (reader.ReadUInt32()!=0x46464952 || reader.ReadUInt32()!=file.Length-8 ||
            reader.ReadUInt32()!=0x45564157 || reader.ReadUInt32()!=0x20746d66) return null;
        uint fmt = reader.ReadUInt32();
        int stride = voice ? 2 : 6;
        if (fmt is not (16 or 18) || reader.ReadInt16()!=1 || reader.ReadInt16()!=(voice ? 1 : 2) ||
            reader.ReadInt32()!=Song.Hz || reader.ReadInt32()!=Song.Hz*stride || reader.ReadInt16()!=stride ||
            reader.ReadInt16()!=(voice ? 16 : 24)) return null;
        input.Position = 20 + fmt;
        if (reader.ReadUInt32()!=0x61746164) return null;
        int size = reader.ReadInt32();
        if (size <= 0 || size % stride != 0 || size > Song.Hz * stride * (voice ? Announcement.MaxSeconds : 610) ||
            input.Position + size > file.Length) return null;
        input.Position += size;
        if (voice) return input.Position == file.Length ? new(path,file.Length,file.LastWriteTimeUtc.Ticks,null) : null;
        Details? details = null;
        if (input.Position != file.Length)
        {
            if (file.Length - input.Position < 8 || reader.ReadUInt32()!=0x6c70776e) return null;
            int n = reader.ReadInt32();
            if (n is <= 0 or > 32768 || file.Length - input.Position != n + (n & 1)) return null;
            details = JsonSerializer.Deserialize<Details>(reader.ReadBytes(n));
            if (details?.Title is not { Length: > 0 and <= 128 } || details.Genre == null) return null;
        }
        var row = new PlaylistRow("Saved songs",details?.Title ?? title,details?.Genre ?? "Saved recording",
            details?.Bpm ?? 0,size / (Song.Hz * stride),id ?? Guid.NewGuid(),"Ready",details?.Prompt);
        return new(path,file.Length,file.LastWriteTimeUtc.Ticks,row);
    }

    internal static IEnumerable<Entry> Scan(bool voice)
    {
        string folder = voice ? Path.Combine(Paths.Songs,"Announcements") : Paths.Songs;
        VerifyFolder(folder);
        if (!Directory.Exists(folder)) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly)
            .Where(path=>Filename.IsMatch(Path.GetFileName(path)))
            .OrderByDescending(Path.GetFileNameWithoutExtension,StringComparer.Ordinal)
            .ThenBy(Path.GetExtension,StringComparer.Ordinal))
        {
            Entry? entry = null;
            try { entry = Identify(path,voice); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            { Paths.Log("Skipped recording " + error.GetType().Name); }
            // Prefer a valid MP3 after an interrupted migration. Never overwrite
            // a different file or count the same take twice.
            if (entry != null && seen.Add(Path.GetFileNameWithoutExtension(path))) yield return entry;
        }
    }

    static bool Unchanged(Entry entry)
    {
        var file = new FileInfo(entry.Path);
        VerifyFolder(file.DirectoryName!);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            file.Length == entry.Size && file.LastWriteTimeUtc.Ticks == entry.Stamp;
    }

    // Archive IDs are session-local. Match a saved deck to its original recording
    // on startup so the queue does not duplicate it or lose its download button.
    internal static bool Matches(Entry entry,Tune track) =>
        entry.Row is { } row && row.Title==track.Title && row.Bpm==track.Bpm && row.Genre==track.Genre &&
        Path.GetFileNameWithoutExtension(entry.Path).EndsWith(" - "+track.Seed.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal);

    internal static FileStream Open(Entry entry)
    {
        if (!Unchanged(entry)) throw new IOException("Recording unavailable.");
        return new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete,65536,true);
    }

    internal Entry[] Legacy() => music.Concat(voices).Where(e=>e.Legacy).ToArray();

    internal bool Contains(Entry old) =>
        old.Voice ? voices.Contains(old) : Available.TryGetValue(old.Row!.Id!.Value,out var item) && item == old;

    // Recheck identity and policy after encoding. A setting change or a newly
    // completed song may already have retired this entry.
    internal void Replace(Entry old, byte[] audio)
    {
        if (!Contains(old) || !Unchanged(old)) return;
        var items = old.Voice ? voices : music;
        int index = items.IndexOf(old);
        if (index < 0) return;
        string path = Path.ChangeExtension(old.Path,"mp3");
        Mp3Recording.Commit(path,audio,old.Voice);
        var saved = Identify(path,old.Voice,old.Row?.Id) ?? throw new IOException("Unreadable MP3.");
        items[index] = saved;
        if (old.Row?.Id is Guid id)
            Available = new Dictionary<Guid,Entry>(Available) { [id]=saved };
        if (Unchanged(old) && Identify(old.Path,old.Voice) != null) File.Delete(old.Path);
    }

    // Serialized by Radio, outside the audio lock. A failed delete must not
    // extend the download limit. Keep the entry to retry on the next save.
    internal string? Apply(bool voice, Retention mode, bool startup = false, string? saved = null, Guid? id = null)
    {
        var items = voice ? voices : music;
        bool failed = false;
        try
        {
            if (startup && mode != Retention.None)
            {
                items.Clear();
                items.AddRange(Scan(voice));
            }
            if (saved != null)
            {
                var entry = Identify(saved,voice,id) ?? throw new IOException("Unexpected recording format.");
                int index = items.FindIndex(e=>string.CompareOrdinal(e.Path,entry.Path)<0);
                items.Insert(index < 0 ? items.Count : index,entry);
            }
            int limit = mode switch { Retention.All => int.MaxValue, Retention.Limited => voice ? 10 : 100, _ => 0 };
            if (!voice) Available = items.Take(limit).ToDictionary(e => e.Row!.Id!.Value);
            for (int i = items.Count-1; i >= limit; i--)
            {
                var entry = items[i];
                try
                {
                    if (Unchanged(entry) && Identify(entry.Path,voice) != null) File.Delete(entry.Path);
                    items.RemoveAt(i);
                }
                catch (Exception error)
                {
                    Paths.Log("Recording cleanup " + error.GetType().Name);
                    failed = true;
                }
            }
        }
        catch (Exception error)
        {
            Paths.Log("Recording library " + error.GetType().Name);
            failed = true;
        }
        return failed ? (voice ? "Voice cleanup failed" : "Music cleanup failed") : null;
    }
}
