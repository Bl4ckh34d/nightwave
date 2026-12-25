using System.Runtime.InteropServices;

namespace Nightwave;

// No titles, messages or personal information. Keep only the two-hour exclusion window.
internal sealed class Replay(Func<long>? clock=null)
{
    readonly string file=Path.Combine(Paths.Data,"recent-plays.json");
    readonly Dictionary<int,long> played=[];
    long Now=>clock?.Invoke()??DateTime.UtcNow.Ticks;
    const long Gap=2*TimeSpan.TicksPerHour;
    bool loaded,failed;
    void Load()
    {
        if (loaded) return;
        loaded=true;
        try
        {
            if (!File.Exists(file)) return;
            if (new FileInfo(file).Length>1048576) throw new InvalidDataException();
            foreach (var item in JsonSerializer.Deserialize<Dictionary<int,long>>(File.ReadAllBytes(file))??[])
                if (item.Value>Now-Gap) played[item.Key]=item.Value;
        }
        catch (Exception e) { failed=true; Paths.Log("Replay unavailable "+e.GetType().Name); }
    }
    internal void Record(Mixer bus,bool closing=false)
    {
        if (bus.Played.IsEmpty && !closing) return;
        Load();
        while (bus.Played.TryDequeue(out var prior)) played[prior.Seed]=prior.Last;
        if (closing && bus.Production.Now is { } live) played[live.Track.Seed]=Now;
        if (failed) return;
        foreach (var key in played.Where(p=>p.Value<=Now-Gap).Select(p=>p.Key).ToArray()) played.Remove(key);
        try
        {
            File.WriteAllBytes(file+".new",JsonSerializer.SerializeToUtf8Bytes(played));
            File.Move(file+".new",file,true);
        }
        catch (Exception e) { failed=true; Paths.Log("Replay history "+e.GetType().Name); }
    }
    internal Tune? Candidate(RecordingLibrary.Entry item,ProgramQueue queue,Settings options)
    {
        Load();
        if (failed || !options.KeepMusic || item.Legacy || item.Stamp>Now-Gap || !options.Mixed && (item.Vocals!=false || item.HasVocals) ||
            item.Row is not { Bpm: >0 and <=300, Length: >= 20 and <=610 } row || !options.Genres.Contains(row.Genre)) return null;
        var stem=Path.GetFileNameWithoutExtension(item.Path);
        int cut=stem.LastIndexOf(" - ",StringComparison.Ordinal);
        if (cut<0 || !int.TryParse(stem[(cut+3)..],out int seed) ||
            queue.Now?.Track.Seed==seed || queue.Next?.Track.Seed==seed || queue.Second?.Track.Seed==seed ||
            played.TryGetValue(seed,out long last) && last>Now-Gap) return null;
        return new Tune(row.Title,row.Genre,row.Bpm,"",row.Prompt??"",seed) { Vocals=item.HasVocals, Lyrics=item.Lyrics };
    }

    internal static async Task<float[]> Decode(string exe,RecordingLibrary.Entry entry,CancellationToken stop)
    {
        using var input=RecordingLibrary.Open(entry);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        using var decoder=Local.Start(exe,"-v","error","-nostdin","-protocol_whitelist","pipe","-f","mp3","-i","pipe:0",
            "-vn","-f","f32le","-ar","48000","-ac","2","pipe:1");
        using var kill=token.Register(()=>Local.End(decoder));
        try
        {
            async Task Feed()
            {
                try { await input.CopyToAsync(decoder.StandardInput.BaseStream,token); }
                finally { decoder.StandardInput.Close(); }
            }
            var output=decoder.StandardOutput.BaseStream;
            var data=new float[(entry.Row!.Length+2)*Song.Hz*2];
            int Read()
            {
                int size=0;
                var buffer=MemoryMarshal.AsBytes(data.AsSpan());
                while (size<buffer.Length)
                {
                    int n=output.Read(buffer[size..]);
                    if (n==0) break;
                    size+=n;
                }
                if (size==buffer.Length || size%8!=0 || size<20*Song.Hz*8) throw new InvalidDataException("Bad MP3 size");
                return size/4;
            }
            var errors=decoder.StandardError.ReadToEndAsync(token);
            var feed=Feed();
            int samples=await Task.Run(Read,token);
            await Task.WhenAll(feed,decoder.WaitForExitAsync(token),errors);
            if (decoder.ExitCode!=0) throw new InvalidDataException("Cannot decode MP3");
            Array.Resize(ref data,samples);
            double energy=0;
            foreach (float sample in data) energy+=sample*sample;
            double rms=Math.Sqrt(energy/data.Length);
            if (!double.IsFinite(rms) || rms<.0007) throw new InvalidDataException("Invalid audio");
            float gain=(float)Math.Clamp(.134/rms,.08,22);
            for (int i=0;i<data.Length;i++) data[i]*=gain;
            AudioMaster.Process(data,2);
            return data;
        }
        finally { Local.End(decoder); }
    }
}

internal sealed partial class Radio
{
    readonly Replay replay=new();
    Task standbyJob=Task.CompletedTask;
    async Task PrepareStandby(ProgramQueue queue,Settings selected,CancellationToken token)
    {
        try { await TryRefill(queue,selected,token); }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex) { Paths.Log("Set standby unavailable "+ex.GetType().Name); }
    }
    internal async Task<bool> TryRefill(ProgramQueue queue,Settings selected,CancellationToken token)
    {
        if (archive==null || !selected.KeepMusic || Inbox.Count!=0 || queue.Now==null || queue.Second!=null ||
            PhoneServer.FindEncoder(Paths.Models.Ffmpeg) is not { } exe) return false;
        bool reserve=queue.Now.Deck!=null;
        if(reserve && (selected.LiveSet || queue.Next!=null)) return false;
        var files=archive.Available.Values.ToArray();
        Random.Shared.Shuffle(files);
        // Prefer a complete lyric sheet or a known instrumental. Older
        // vocal recordings can still cover a gap if nothing else fits.
        foreach (var item in files.OrderBy(e=>e.HasVocals && string.IsNullOrWhiteSpace(e.Lyrics)))
        {
            if (replay.Candidate(item,queue,selected) is not { } track) continue;
            try
            {
                if(!reserve) Status="Loading saved song";
                var song=new Song(track,await Replay.Decode(exe,item,token),"",item.Row!.Id);
                token.ThrowIfCancellationRequested();
                if (Options!=selected || !archive.Contains(item) || Bus.StationPaused) return false;
                if (reserve) return Inbox.WhileEmpty(()=>Bus.ArmStandby(queue.Now,song));
                if (!Inbox.WhileEmpty(()=>Bus.Enqueue(queue.Tail,song))) return false;
                Remember(track);
                used.Add(track.Genre);
                return true;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                Paths.Log("Saved song unavailable "+e.GetType().Name);
                return false;
            }
        }
        return false;
    }
}
