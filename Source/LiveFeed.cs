namespace Nightwave;

// First operation on Flash's raw f32le decoder stream. Never feed a WAV,
// loudness-normalized PCM or MP3 back into this network.
internal abstract class DecoderFeed(bool native,int capacity) : IDisposable
{
    // Native and local paths are mutually exclusive. One polar gain pass per render.
    internal const double FilterStrength=1.5;
    protected const int Hz=Song.Hz;
    const int Slice=8*Hz, Context=3*Hz/4;
    Process? worker;
    Task<string>? errors;
    protected int written;
    protected abstract void Write(byte[] pcm,int offset,int frames);
    protected virtual void Finish() {}
    protected virtual void Close() {}

    async Task<byte[]> Filter(byte[] pcm,CancellationToken ct)
    {
        if(native) return pcm;
        if(worker==null)
        {
            worker=Local.Start(Paths.Vox,"-I","-B","-c",Encoding.UTF8.GetString(Local.Resource("hissy.py")),
                FilterStrength.ToString(CultureInfo.InvariantCulture));
            errors=worker.StandardError.ReadToEndAsync();
        }
        using var quit=ct.Register(()=>Local.End(worker));
        try
        {
            var input=worker.StandardInput.BaseStream;
            await input.WriteAsync(BitConverter.GetBytes(pcm.Length/8),ct);
            await input.WriteAsync(pcm,ct);
            await input.FlushAsync(ct);
            await worker.StandardOutput.BaseStream.ReadExactlyAsync(pcm,ct);
            return pcm;
        }
        catch(IOException e) when (!ct.IsCancellationRequested)
        {
            Local.End(worker);
            throw new InvalidDataException("Hissyfilter unavailable: "+Local.Tail(await errors!),e);
        }
    }

    // Hold back a right halo until more PCM arrives. The interior of each
    // window has full neural and STFT context and stays on the 10 ms grid.
    internal async Task Accept(int available,bool final,Func<int,int,CancellationToken,Task<byte[]>> read,CancellationToken ct)
    {
        int context=native?0:Context;
        if(available<written) throw new InvalidDataException("Decoder position moved backwards");
        int total=Math.Min(available,capacity);
        while(written<total && (final || written+Slice+context<=available))
        {
            int end=Math.Min(written+Slice,total);
            int from=Math.Max(0,written-context);
            int to=Math.Min(available,end+context);
            var data=await read(from,to,ct);
            if(data.Length!=8*(to-from)) throw new InvalidDataException("Short decoder stream");
            var filtered=await Filter(data,ct);
            if(!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
            Write(filtered,(written-from)*8,end-written);
            written=end;
        }
        if(final) Finish();
    }

    public void Dispose()
    {
        Close();
        if(worker==null) return;
        try { worker.StandardInput.Close(); if(!worker.WaitForExit(1500)) Local.End(worker); }
        catch(IOException) { Local.End(worker); }
        finally { worker.Dispose(); }
    }
}

internal sealed class LiveFeed(LiveDeck deck,bool native,Action<Song> ready) : DecoderFeed(native,deck.Song.Frames)
{
    internal LiveDeck Deck => deck;
    float reference,gain;
    double power;
    bool started;
    protected override void Write(byte[] pcm,int offset,int frames)
    {
        Buffer.BlockCopy(pcm,offset,deck.Song.Pcm,written*8,frames*8);
        int end=written+frames;
        if(!started && end>=56*Hz)
        {
            Master(0,end);
            deck.Publish(end,false);
            started=true;
            ready(deck.Song);
        }
        else if(started)
        {
            Master(deck.Available,end);
            deck.Publish(end,false);
        }
    }
    protected override void Finish()
    {
        if(!started) throw new InvalidDataException("ACE ended too early for a live set");
        deck.Publish(written,true);
    }
    protected override void Close()
    {
        if(started && !deck.Complete) deck.Publish(deck.Available,true);
    }

    // The first published preview establishes one fixed reference. After
    // that the level follower consumes only samples behind the play position.
    // Keep its memory across decoder windows, even across a short last slice.
    void Master(int start,int end)
    {
        var pcm=deck.Song.Pcm;
        if(start==0)
        {
            double sum=0;
            for(int i=0;i<end*2;i++) sum+=pcm[i]*pcm[i];
            power=sum/(2*end);
            double rms=Math.Sqrt(power);
            if(!double.IsFinite(rms) || rms<.0007) throw new InvalidDataException("Bad live section");
            reference=gain=(float)Math.Clamp(.134/rms,.08,22);
        }
        const int hop=Hz/50;
        for(int from=start;from<end;from+=hop)
        {
            int frames=Math.Min(hop,end-from);
            double seconds=frames/(double)Hz;
            // A large sustained overload needs more headroom quickly. Normal
            // beats should barely move the fader. Return to unity very slowly.
            double target=Math.Min(reference,.155/Math.Sqrt(Math.Max(power,1e-10)));
            double error=20*Math.Log10(target/gain);
            double fall=error< -5 ? 24 : 1.25;
            double change=Math.Clamp(error,-fall*seconds,.48*seconds);
            float next=start==0 ? reference : (float)(gain*Math.Pow(10,change/20));
            double sum=0;
            for(int j=0;j<frames;j++)
            {
                float scale=gain+(next-gain)*(j+1)/frames;
                int left=(from+j)*2;
                for(int i=left;i<left+2;i++)
                {
                    float raw=pcm[i];
                    sum+=raw*raw;
                    float x=raw*scale;
                    pcm[i]=Math.Abs(x)<.78f ? x : MathF.CopySign(.78f+.16f*MathF.Tanh((Math.Abs(x)-.78f)/.16f),x);
                }
            }
            if(!double.IsFinite(sum)) throw new InvalidDataException("Bad live section");
            if(start!=0) power+=(sum/(2*frames)-power)*(1-Math.Exp(-seconds/1.55));
            gain=next;
        }
    }

}
