using System.Globalization;
using System.Text.RegularExpressions;

namespace Nightwave;

// Only saved music metadata lives here. The mixer owns the live MP3 cache.
// Audio and paths never enter playlist JSON.
internal sealed class RecordingLibrary
{
    static readonly Regex Filename = new(
        @"^(?<time>[0-9]{8}-[0-9]{6}-[0-9]{3}) - (?<title>.{1,72}) - (?<seed>-?[0-9]{1,10})\.wav$",
        RegexOptions.CultureInvariant);
    internal sealed record Entry(string Path, long Size, long Stamp, PlaylistRow? Row);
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

    // Standard RIFF readers skip this optional, padded chunk. Store only ACE
    // music metadata, never the original listener or the radio host prompt.
    internal static void WriteDetails(FileStream file, Tune track)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Details(track.Title,track.Genre,track.Bpm,track.Prompt));
        if (bytes.Length > 32768) return;
        using var writer = new BinaryWriter(file,System.Text.Encoding.UTF8,leaveOpen:true);
        writer.Write("nwpl"u8);
        writer.Write(bytes.Length);
        writer.Write(bytes);
        if ((bytes.Length & 1) != 0) writer.Write((byte)0);
        file.Position = 4;
        writer.Write(checked((int)file.Length - 8));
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
            file.Length < 46 || file.Length > 180_000_000) return null;
        using var input = file.OpenRead();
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
        foreach (var path in Directory.EnumerateFiles(folder,"*.wav",SearchOption.TopDirectoryOnly)
            .OrderByDescending(Path.GetFileName,StringComparer.Ordinal))
        {
            Entry? entry = null;
            try { entry = Identify(path,voice); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { Paths.Log("Skipped recording " + error.GetType().Name); }
            if (entry != null) yield return entry;
        }
    }

    static bool Unchanged(Entry entry)
    {
        var file = new FileInfo(entry.Path);
        VerifyFolder(file.DirectoryName!);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            file.Length == entry.Size && file.LastWriteTimeUtc.Ticks == entry.Stamp;
    }

    internal static FileStream Open(Entry entry)
    {
        if (entry.Row == null || !Unchanged(entry)) throw new IOException("Recording unavailable.");
        return new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete,65536,true);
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
                items.Insert(0,entry);
            }
            int limit = mode switch { Retention.All => int.MaxValue, Retention.Last10 => 10, _ => 0 };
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
