using System.Buffers;
using NAudio.Wave;

namespace Nightwave;

// The first ID3v2.4 PRIV frame marks a station recording. Ordinary players
// ignore it. The remaining ID3 fields and MPEG frames stay byte-for-byte intact.
internal static class Mp3Recording
{
    static ReadOnlySpan<byte> Owner => "nightwave.radio/recording/1\0"u8;
    internal sealed record Info(bool Voice, string Title, string Genre, int Bpm, long Samples, string? Prompt, bool? Vocals=null,string? Lyrics=null);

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
        if (info.Samples <= 0 || info.Samples > (info.Voice ? Announcement.MaxSeconds : info.Genre=="Live Set" ? int.MaxValue : 610)*(long)Song.Hz ||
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
        // ID3v2.4 unsynchronised lyrics. The archive retains rich text in
        // PRIV. Other players get a simple UTF-8 sheet without styling.
        byte[] words=!info.Voice && info.Vocals==true && !string.IsNullOrWhiteSpace(info.Lyrics)
            ? Encoding.UTF8.GetBytes(LyricSheet.Plain(info.Lyrics)) : [];
        int extra=words.Length==0?0:15+words.Length;
        if(tags+10+payload+extra>131072) throw new InvalidDataException("ID3 metadata too large.");
        var result = new byte[encoded.Length+10+payload+extra];
        encoded[..10].CopyTo(result);
        SetSize(result.AsSpan(6,4),tags+10+payload+extra);
        "PRIV"u8.CopyTo(result.AsSpan(10));
        SetSize(result.AsSpan(14,4),payload);
        Owner.CopyTo(result.AsSpan(20));
        json.CopyTo(result.AsSpan(20+Owner.Length));
        int pos=20+payload;
        if(extra>0)
        {
            "USLT"u8.CopyTo(result.AsSpan(pos));
            SetSize(result.AsSpan(pos+4,4),words.Length+5);
            "\u0003und\0"u8.CopyTo(result.AsSpan(pos+10));
            words.CopyTo(result,pos+15);
        }
        encoded[10..].CopyTo(result.AsSpan(pos+extra));
        return result;
    }

    // Reserve a fixed ID3 area so a multi-hour set can be named in place.
    internal const int SetHeader=4096;
    internal static void FinishSet(FileStream output,string title,int bpm,long frames)
    {
        var info=new Info(false,title,"Live Set",bpm,frames,null);
        ValidateLength(info,output.Length-SetHeader);
        var header=new byte[SetHeader];
        "ID3\x04\0\0"u8.CopyTo(header);
        SetSize(header.AsSpan(6,4),SetHeader-10);
        int pos=10;
        void Add(string id,ReadOnlySpan<byte> bytes)
        {
            Encoding.ASCII.GetBytes(id).CopyTo(header,pos);
            SetSize(header.AsSpan(pos+4,4),bytes.Length);
            bytes.CopyTo(header.AsSpan(pos+10));
            pos+=10+bytes.Length;
        }
        Add("PRIV",[.. Owner,.. JsonSerializer.SerializeToUtf8Bytes(info)]);
        Add("TIT2",[3,.. Encoding.UTF8.GetBytes(title)]);
        Add("TPE1",[3,.. "Nightwave"u8]);
        Add("TCON",[3,.. "Live Set"u8]);
        output.Position=0;
        output.Write(header);
        output.Flush(true);
        output.Position=0;
        if(Inspect(output,false)!=info) throw new IOException("Invalid set recording");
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
        // Earlier copies can have a standard lyric frame even when the
        // private text field was lost. Only read bounded, plain UTF-8 USLT.
        if(!voice && string.IsNullOrWhiteSpace(info.Lyrics) && tag-payload>=25)
        {
            int remaining=tag-10-payload;
            var frames=new byte[remaining];
            input.ReadExactly(frames);
            for(int i=0;i<=remaining-10;)
            {
                int length=Size(frames.AsSpan(i+4,4));
                if(length<=0 || length>remaining-i-10) break;
                var body=frames.AsSpan(i+10,length);
                if(frames.AsSpan(i,4).SequenceEqual("USLT"u8) && frames[i+8]==0 && frames[i+9]==0 &&
                    length is >5 and <=32768 && body[0]==3 && body[4..].IndexOf((byte)0) is >=0 and var end)
                {
                    var words=Encoding.UTF8.GetString(body[(end+5)..]).TrimEnd('\0');
                    if(!string.IsNullOrWhiteSpace(words))
                    {
                        info=info with {Lyrics=words,Vocals=true};
                        break;
                    }
                }
                i+=10+length;
            }
        }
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
