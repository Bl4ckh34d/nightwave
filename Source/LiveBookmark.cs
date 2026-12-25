namespace Nightwave;

// Keep full compressed frames in the private handover file. A few real
// samples from the join warm up the new encoder. The original compressed
// prefix never needs to go through a second lossy generation.
internal sealed record SetBookmark(int Bpm,long Frames,int? Previous,SetTitle.State Title)
{
    const int Samples=1152,Bytes=960,Preroll=4;
    internal const int TailBytes=7*Samples*8;
    internal string? Path;
    internal byte[] Tail=[];
    long Blocks=>Frames/Samples>=6 ? Frames/Samples-2 : 0;
    internal int SkipBytes=>Blocks==0 ? 0 : Preroll*Bytes;
    int Carry=>(int)(Frames-(Blocks==0?0:Blocks-Preroll)*Samples)*8;
    long Prefix=>Blocks*Bytes;

    internal void Save(BinaryWriter output)
    {
        using var file=File.OpenRead(Path!);
        file.Position=Mp3Recording.SetHeader;
        output.Write(Tail.AsSpan(Tail.Length-Carry));
        Transfer(file,output.BaseStream,Prefix);
    }

    internal void Load(BinaryReader input,bool enabled)
    {
        if(Frames is <1 or >96000000000L || Bpm is <40 or >300 || TailBytes<Carry ||
            input.BaseStream.Length-input.BaseStream.Position!=Carry+Prefix)
            throw new InvalidDataException("Bad set bookmark");
        if(!enabled) {input.BaseStream.Seek(Carry+Prefix,SeekOrigin.Current);return;}
        Tail=input.ReadBytes(Carry);
        RecordingLibrary.VerifyFolder(Paths.Songs);
        Directory.CreateDirectory(Paths.Songs);
        var file=System.IO.Path.Combine(Paths.Songs,".live-"+Guid.NewGuid().ToString("N")+".part");
        try
        {
            using var dst=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            Path=file;
            dst.Position=Mp3Recording.SetHeader;
            Transfer(input.BaseStream,dst,Prefix);
        }
        catch
        {
            if(Path!=null) File.Delete(Path);
            throw;
        }
    }

    static void Transfer(Stream src,Stream dst,long remaining)
    {
        byte[] chunk=new byte[131072];
        while(remaining>0)
        {
            int size=(int)Math.Min(chunk.Length,remaining);
            src.ReadExactly(chunk,0,size);
            dst.Write(chunk,0,size);
            remaining-=size;
        }
    }
}
