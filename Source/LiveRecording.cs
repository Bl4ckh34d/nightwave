using System.Threading.Channels;

namespace Nightwave;

// Immutable pre-volume blocks from the actual station clock. The bounded pipe
// never waits on disk, FFmpeg or the naming model in the audio callback.
internal sealed class LiveRecording
{
    readonly record struct Slice(ReadOnlyMemory<byte> Stereo,Tune? Tune,long Through);
    readonly Channel<Slice> queue=Channel.CreateUnbounded<Slice>(new(){SingleReader=true,SingleWriter=true});
    readonly StudioChat chat;
    readonly SetTitle title=new();
    readonly Action<string?,string?> complete;
    readonly int bpm;
    long last;
    int buffered;
    volatile bool discard;
    int? previousSeed;
    readonly SetBookmark? resumed;
    readonly byte[] tail=new byte[SetBookmark.TailBytes];
    volatile bool suspend;
    long received;
    internal long EstimatedBytes=>Interlocked.Read(ref received)/1152*960;
    internal SetBookmark? Bookmark {get;private set;}

    internal SetBookmark? Suspend()
    {
        suspend=true;
        Finish();
        Finished.GetAwaiter().GetResult();
        return Bookmark;
    }

    void SaveTail(ReadOnlyMemory<byte> stereo)
    {
        int n=Math.Min(stereo.Length,tail.Length);
        tail.AsSpan(n).CopyTo(tail);
        stereo.Span[^n..].CopyTo(tail.AsSpan(tail.Length-n));
    }
    internal Task Finished { get; }

    internal LiveRecording(StudioChat chat,int bpm,Action<string?,string?> complete,SetBookmark? bookmark=null)
    {
        this.chat=chat;
        this.complete=complete;
        this.bpm=bpm;
        last=chat.LastPost;
        resumed=bookmark;
        if(resumed!=null)
        {
            received=resumed.Frames;
            title.Restore(resumed.Title);
            previousSeed=resumed.Previous;
            SaveTail(resumed.Tail);
        }
        Finished=Task.Run(Write);
    }

    internal void Send(ReadOnlyMemory<byte> audio,Tune? playing)
    {
        if(discard || audio.IsEmpty) return;
        if(Interlocked.Add(ref buffered,audio.Length)>16*1024*1024)
        {
            queue.Writer.TryComplete(new IOException("Set encoder overrun"));
            return;
        }
        Tune? section=playing?.Seed==previousSeed?null:playing;
        if(playing!=null) previousSeed=playing.Seed;
        Interlocked.Add(ref received,audio.Length/8);
        queue.Writer.TryWrite(new(audio,section,chat.LastPost));
    }

    internal void Finish(bool cancel=false)
    {
        if(cancel) discard=true;
        queue.Writer.TryComplete();
    }

    async Task Write()
    {
        string? temp=null;
        try
        {
            RecordingLibrary.VerifyFolder(Paths.Songs);
            Directory.CreateDirectory(Paths.Songs);
            var drive=new DriveInfo(Path.GetPathRoot(Paths.Songs)!);
            void Space()
            {
                if(drive.AvailableFreeSpace<1073741824L) throw new IOException("Less than 1 GB free for live set");
            }
            Space();
            var encoder=PhoneServer.FindEncoder(Paths.Models.Ffmpeg)??throw new IOException("FFmpeg unavailable");
            using var process=Local.Start(encoder,"-hide_banner","-nostdin","-loglevel","error",
                "-f","f32le","-ar","48000","-ac","2","-i","pipe:0","-map_metadata","-1",
                "-c:a","libmp3lame","-b:a","320k","-reservoir","0","-ar","48000","-ac","2","-write_xing","0",
                "-id3v2_version","0","-write_id3v1","0","-f","mp3","pipe:1");
            var errors=process.StandardError.ReadToEndAsync();
            string file=resumed?.Path??Path.Combine(Paths.Songs,".live-"+Guid.NewGuid().ToString("N")+".part");
            long frames=resumed?.Frames??0,checkSpace=frames+30*Song.Hz;
            try
            {
                await using var output=new FileStream(file,resumed==null?FileMode.CreateNew:FileMode.Open,FileAccess.ReadWrite,FileShare.None,65536,true);
                temp=file;
                output.Position=Math.Max(Mp3Recording.SetHeader,output.Length);
                async Task Pump()
                {
                    var source=process.StandardOutput.BaseStream;
                    if(resumed is { SkipBytes:>0 }) await source.ReadExactlyAsync(new byte[resumed.SkipBytes]);
                    await source.CopyToAsync(output);
                }
                var pump=Pump();
                var input=process.StandardInput.BaseStream;
                try
                {
                    if(resumed!=null) await input.WriteAsync(resumed.Tail);
                    await foreach(var chunk in queue.Reader.ReadAllAsync())
                    {
                        if(discard) break;
                        if(pump.IsCompleted) { await pump; throw new IOException("Encoder stopped"); }
                        SaveTail(chunk.Stereo);
                        if(chunk.Tune!=null) title.Include(chunk.Tune);
                        if(chunk.Through>last)
                        {
                            foreach(var post in chat.Inspiration(last,chunk.Through)) title.Comment(post.Text);
                            last=chunk.Through;
                        }
                        await input.WriteAsync(chunk.Stereo).AsTask().WaitAsync(TimeSpan.FromSeconds(12));
                        Interlocked.Add(ref buffered,-chunk.Stereo.Length);
                        frames+=chunk.Stereo.Length/8;
                        if(frames>=checkSpace) { Space(); checkSpace+=30*Song.Hz; }
                    }
                    process.StandardInput.Close();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    await pump;
                    if(process.ExitCode!=0) throw new IOException(Local.Tail(await errors));
                }
                finally
                {
                    Local.End(process);
                    try { await pump; } catch(IOException) { }
                }
                if(discard || frames==0) return;
                if(suspend)
                {
                    await output.FlushAsync();
                    Bookmark=new(bpm,frames,previousSeed,title.Snapshot()){Path=file,Tail=tail};
                    temp=null;
                    return;
                }
                var name=await title.Choose(CancellationToken.None);
                Mp3Recording.FinishSet(output,name,bpm,frames);
                await output.DisposeAsync();
                complete(file,name);
            }
            finally { Local.End(process); }
        }
        catch(Exception e)
        {
            if(!discard) { Paths.Log("Live set recording: "+e.Message); complete(null,null); }
        }
        finally
        {
            discard=true;
            queue.Writer.TryComplete();
            while(queue.Reader.TryRead(out _)) { }
            if(temp!=null)
                try { File.Delete(temp); } catch(IOException) { Paths.Log("Close live set temporary file failed"); }
        }
    }
}

internal sealed partial class Radio
{
    readonly System.Collections.Concurrent.ConcurrentQueue<Task> recordings=new();
    LiveRecording StartRecording(int bpm,SetBookmark? bookmark=null)
    {
        var tape=new LiveRecording(Inbox.Chat,bpm,(temp,title)=>
        {
            if(temp==null || title==null) { MusicSaveError="Set save failed"; return; }
            lock(storage)
            {
                if(archive==null || !Options.KeepMusic) return;
                var tune=new Tune(title,"Live Set",bpm,"","",Random.Shared.Next(1,int.MaxValue));
                string path=RecordingLibrary.Destination(tune,voice:false);
                RecordingLibrary.VerifyFolder(Paths.Songs);
                File.Move(temp,path);
                MusicSaveError=archive.Apply(false,Options.MusicFiles,saved:path,id:Guid.NewGuid());
            }
        },bookmark);
        while(recordings.TryPeek(out var previous) && previous.IsCompleted) recordings.TryDequeue(out _);
        recordings.Enqueue(tape.Finished);
        return tape;
    }

    internal (Stream Stream,string Name)? SavedSet(Guid id)
    {
        if(Options.KeepMusic && archive?.Available.TryGetValue(id,out var entry)==true && entry.Row is {Genre:"Live Set"} row)
        {
            try { return (RecordingLibrary.Open(entry),new TrackFile(row).Name); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
        }
        return null;
    }
}

internal sealed partial class Mixer
{
    internal Func<int,LiveRecording>? NewRecording;
    internal Func<SetBookmark,LiveRecording>? ResumeRecording;
    LiveRecording? tape;
    bool keepSets,inside;
    void BeginSet()
    {
        if(inside || now?.Deck==null || now.Download.Id==finishedDeck) return;
        inside=true;
        if(keepSets) tape=NewRecording?.Invoke(now.Track.Bpm);
    }
    void EndSet()
    {
        endingSet=null;
        tape?.Finish();
        tape=null;
        inside=false;
    }
}
