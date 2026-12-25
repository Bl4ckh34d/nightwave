using System.Runtime.InteropServices;

namespace Nightwave;

// Radio uses the same post-decoder windows as a live deck, but can
// choose headroom once for the entire take before the PCM24 conversion.
internal sealed class RadioFeed(bool native) : DecoderFeed(native,610*Song.Hz)
{
    readonly Queue<float[]> blocks=new();
    float peak=1;
    protected override void Write(byte[] pcm,int offset,int frames)
    {
        var block=MemoryMarshal.Cast<byte,float>(pcm.AsSpan(offset,frames*8));
        foreach(float x in block) peak=Math.Max(peak,Math.Abs(x));
        if(!float.IsFinite(peak)) throw new InvalidDataException("Invalid decoded audio");
        blocks.Enqueue(block.ToArray());
    }

    internal byte[] Wave()
    {
        int size=written*6;
        using var stream=new MemoryStream(44+size);
        using var writer=new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36+size);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(Hz);
        writer.Write(Hz*6);
        writer.Write((short)6);
        writer.Write((short)24);
        writer.Write("data"u8);
        writer.Write(size);
        var wave=stream.GetBuffer();
        double scale=8388607d/peak;
        int i=44;
        while(blocks.TryDequeue(out var block))
        foreach(float x in block)
        {
            int value=(int)Math.Round(x*scale);
            wave[i++]=(byte)value;
            wave[i++]=(byte)(value>>8);
            wave[i++]=(byte)(value>>16);
        }
        return wave;
    }
}
