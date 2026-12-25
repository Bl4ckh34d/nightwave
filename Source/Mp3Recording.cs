using System.Buffers;
using NAudio.Wave;

namespace Nightwave;

// The first ID3v2.4 PRIV frame marks a station recording. Ordinary players
// ignore it. The remaining ID3 fields and MPEG frames stay byte-for-byte intact.
internal static class Mp3Recording
{
    static ReadOnlySpan<byte> Owner => "nightwave.radio/recording/1\0"u8;
    internal sealed record Info(bool Voice, string Title, string Genre, int Bpm, int Samples, string? Prompt, bool? Vocals=null);

    static int Size(ReadOnlySpan<byte> bytes)
    {
        int n = 0;
        foreach (byte b in bytes)
        {
            if (b >= 128) throw new InvalidDataException("Invalid ID3 length.");
            n = (n << 7) | b;
        }
        return n;
    }

    static void SetSize(Span<byte> bytes, int n)
    {
        for (int i = 3; i >= 0; --i, n >>= 7) bytes[i] = (byte)(n & 127);
    }

    static int Tags(ReadOnlySpan<byte> header)
    {
        if (header.Length < 10 || !header[..6].SequenceEqual("ID3\x04\0\0"u8))
            throw new InvalidDataException("Expected ID3v2.4.");
        return Size(header.Slice(6,4));
    }

    // 48 kHz, MPEG-1 Layer III, CBR. Each frame represents 1152 samples.
    static int ValidateLength(Info info, long bytes)
    {
        int frameSize = info.Voice ? 384 : 960;
        long padding = bytes / frameSize * 1152 - info.Samples;
        if (info.Samples <= 0 || info.Samples > (info.Voice ? Announcement.MaxSeconds : 610)*Song.Hz ||
            bytes % frameSize != 0 || padding is < 0 or > 2304)
            throw new InvalidDataException("Unexpected MP3 duration.");
        return frameSize;
    }

    static void CheckFrame(ReadOnlySpan<byte> frame, bool voice)
    {
        if (frame.Length < 4 || frame[0]!=0xff || (frame[1] & 0xfe)!=0xfa ||
            (frame[2] & 0xfe)!=(voice ? 0x94 : 0xe4) || ((frame[3] & 0xc0)==0xc0)!=voice)
            throw new InvalidDataException("Unexpected MP3 frame.");
    }

    internal static byte[] Tag(ReadOnlySpan<byte> encoded, Info info)
    {
        int tags = Tags(encoded);
        var audio = encoded[(10+tags)..];
        int frameSize = ValidateLength(info,audio.Length);
        for (int at=0; at<audio.Length; at+=frameSize) CheckFrame(audio[at..],info.Voice);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(info);
        int payload = Owner.Length + json.Length;
        if (payload > 65536) throw new InvalidDataException("Recording metadata too large.");
        var result = new byte[encoded.Length+10+payload];
        encoded[..10].CopyTo(result);
        SetSize(result.AsSpan(6,4),tags+10+payload);
        "PRIV"u8.CopyTo(result.AsSpan(10));
        SetSize(result.AsSpan(14,4),payload);
        Owner.CopyTo(result.AsSpan(20));
        json.CopyTo(result.AsSpan(20+Owner.Length));
        encoded[10..].CopyTo(result.AsSpan(20+payload));
        return result;
    }

    internal static Info? Inspect(Stream input, bool voice)
    {
        Span<byte> header = stackalloc byte[20];
        if (input.Length<20) return null;
        input.ReadExactly(header);
        if (!header[10..14].SequenceEqual("PRIV"u8)) return null;
        int tag = Tags(header);
        int payload = Size(header[14..18]);
        if (tag > 131072 || payload<Owner.Length || payload>65536 || payload+10>tag || tag+14>input.Length) return null;
        var data = new byte[payload];
        input.ReadExactly(data);
        if (!data.AsSpan().StartsWith(Owner)) return null;
        var info = JsonSerializer.Deserialize<Info>(data.AsSpan(Owner.Length));
        if (info == null || info.Voice != voice || info.Title is not { Length: > 0 and <= 128 } || info.Genre == null) return null;
        int frameSize = ValidateLength(info,input.Length-tag-10);
        input.Position = 10 + tag;
        input.ReadExactly(header[..4]);
        CheckFrame(header,voice);
        input.Position = input.Length-frameSize;
        input.ReadExactly(header[..4]);
        CheckFrame(header,voice);
        return info;
    }

    internal static byte[] VoiceWave(float[] voice)
    {
        using var output = new MemoryStream();
        using (var writer = new WaveFileWriter(output,new WaveFormat(Song.Hz,16,1)))
            writer.WriteSamples(voice,0,voice.Length);
        return output.ToArray();
    }

    // Stage in the destination directory. A short write, full disk or naming
    // collision leaves the original recording and any existing file alone.
    internal static void Commit(string path, byte[] audio, bool voice)
    {
        string folder = Path.GetDirectoryName(path)!;
        RecordingLibrary.VerifyFolder(folder);
        Directory.CreateDirectory(folder);
        RecordingLibrary.VerifyFolder(folder);
        if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < 1073741824L + audio.Length)
            throw new IOException("Less than 1 GB would remain after the export.");
        string temp = Path.Combine(folder,$".{Guid.NewGuid():N}.part");
        bool created = false;
        try
        {
            using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536))
            {
                created = true;
                file.Write(audio);
                file.Flush(true);
                file.Position = 0;
                if (file.Length != audio.Length || Inspect(file,voice) == null) throw new IOException("Invalid saved audio.");
                file.Position = 0;
                byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    for (int pos=0;pos<audio.Length;pos+=buffer.Length)
                    {
                        var block = buffer.AsSpan(0,Math.Min(buffer.Length,audio.Length-pos));
                        file.ReadExactly(block);
                        if (!block.SequenceEqual(audio.AsSpan(pos,block.Length))) throw new IOException("Incomplete saved audio.");
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            File.Move(temp,path,overwrite:false);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
