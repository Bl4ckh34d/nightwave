using System.Runtime.InteropServices;

namespace Nightwave;

// A single private handover file. Write only after the device, production
// and announcer workers have stopped. Read before opening either output.
// No lossy re-encoding, no playback-thread I/O and no permanent audio archive.
internal sealed partial class Mixer
{
    internal bool ResumeDesktop { get; set; }
    const int Magic = 0x3152574e; // NWR1
    static string ResumePath => Path.Combine(Paths.Data,"resume.nw");
    sealed record Deck(Tune Track, Guid Id, int Scene, long Post, ListenerIdea? Request,
        ReplyContext? Origin, string? Emotion, SongRange Bounds);
    sealed record Speech(int From,int To,string Host,bool Banter,string? Script);
    sealed record ClockState(int Frame,int OldFrame,int Fade,int Elapsed,int Bridge,int SpeechEnd,
        int Intro,bool VocalFade,bool Waiting,bool Commented,int CommentFrame,long SongPost,long CommentPost,int LastCommentFrame,float Gain,bool Desktop);

    // Fixed slots and bounded reads keep a damaged file from creating an
    // impossible queue or allocating arbitrarily large buffers.
    static T ReadMeta<T>(BinaryReader input) where T:class
    {
        int size=input.ReadInt32();
        if (size is <=0 or >131072) throw new InvalidDataException("Invalid resume metadata");
        return JsonSerializer.Deserialize<T>(input.ReadBytes(size)) ?? throw new InvalidDataException("Missing resume metadata");
    }
    static void WriteMeta<T>(BinaryWriter output,T value)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length>131072) throw new InvalidDataException("Resume metadata too large");
        output.Write(bytes.Length);
        output.Write(bytes);
    }
    static float[] ReadAudio(BinaryReader input,int max)
    {
        int n=input.ReadInt32();
        if (n<1 || n>max || input.BaseStream.Length-input.BaseStream.Position<(long)n*4)
            throw new InvalidDataException("Truncated resume audio");
        var pcm=GC.AllocateUninitializedArray<float>(n);
        input.BaseStream.ReadExactly(MemoryMarshal.AsBytes(pcm.AsSpan()));
        return pcm;
    }
    static void WriteAudio(BinaryWriter output,float[] samples)
    {
        output.Write(samples.Length);
        output.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
    }
    internal void SaveResume()
    {
        string path=ResumePath, temp=path+".new";
        try
        {
            if (now==null) { File.Delete(path); return; }
            Song? outgoing=retiring==now ? null : retiring;
            Song?[] songs=[now,next,second,outgoing];
            Announcement?[] voices=[pending,secondVoice,live,comment];
            long required=4L*(songs.Sum(s=>(long)(s?.Pcm.Length??0))+voices.Sum(v=>(long)(v?.Data.Length??0)));
            if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<required+64L*1024*1024)
                throw new IOException("Insufficient disk space for the queue");
            using (var output=new BinaryWriter(File.Create(temp)))
            {
                output.Write(Magic);
                WriteMeta(output,new ClockState(frame,lastFrame,fadeLength,elapsed,bridge,speechEnd,intro,
                    vocalFade,waiting,commented,commentFrame,songPost?.Id??0,commentPost?.Id??0,lastCommentFrame,gain,ResumeDesktop));
                foreach (var song in songs)
                {
                    output.Write(song!=null);
                    if (song==null) continue;
                    var request=song.Track.Listener;
                    WriteMeta(output,new Deck(song.Track,song.Download.Id,song.Scene,song.ChatPost?.Id??0,
                        request,request?.Context,request?.Emotion,song.Track.Bounds));
                    WriteAudio(output,song.Pcm);
                }
                foreach (var line in voices)
                {
                    output.Write(line!=null);
                    if (line==null) continue;
                    WriteMeta(output,new Speech(line.From,line.To,line.Host,line.ExplicitBanter,line.Script));
                    WriteAudio(output,line.Data);
                }
            }
            File.Move(temp,path,true);
        }
        catch (Exception e) { Paths.Log("Cannot save playback position "+e.GetType().Name); }
        finally { RemoveResume(temp); }
    }

    static void RemoveResume(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) { Paths.Log("Resume cleanup "+e.GetType().Name); }
    }

    internal bool RestoreResume(Settings options,Func<Tune,Guid?>? retained=null)
    {
        string path=ResumePath;
        RemoveResume(path+".new");
        if (!File.Exists(path)) return false;
        try
        {
            using var input=new BinaryReader(File.OpenRead(path));
            if (input.ReadInt32()!=Magic) throw new InvalidDataException("Unknown resume format");
            var state=ReadMeta<ClockState>(input);
            Song? Take()
            {
                if (!input.ReadBoolean()) return null;
                var deck=ReadMeta<Deck>(input);
                if (deck.Track==null || deck.Track.Bpm is <=0 or >300 || deck.Id==Guid.Empty ||
                    deck.Scene<0 || deck.Scene>=VisualOptions.Names.Length) throw new InvalidDataException("Resume deck");
                var data=ReadAudio(input,610*Hz*2);
                if (data.Length%2!=0 || data.Length<20*Hz*2) throw new InvalidDataException("Resume frames");
                var request=deck.Request==null ? null : deck.Request with { Context=deck.Origin, Emotion=deck.Emotion };
                var track=deck.Track with { Listener=request, Bounds=deck.Bounds };
                return new Song(track,data,"",retained?.Invoke(track)??deck.Id) { Scene=deck.Scene, ChatPost=chat?.FindPost(deck.Post) };
            }
            Announcement? Line()
            {
                if (!input.ReadBoolean()) return null;
                var voice=ReadMeta<Speech>(input);
                var data=ReadAudio(input,Announcement.MaxSeconds*Hz);
                // Prior-session chat cursors have no meaning in the next session.
                return new(voice.From,voice.To,voice.Host,data,voice.Banter,voice.Script);
            }
            var first=Take(); var upcoming=Take(); var last=Take(); var fading=Take();
            var a=Line(); var b=Line(); var onAir=Line(); var aside=Line();
            if (state.Waiting) fading=first;
            if (first==null || last!=null && upcoming==null || state.Frame<0 || state.Frame>first.Frames ||
                state.Intro is <0 or >1200 || state.CommentFrame<0 || state.CommentFrame>(Announcement.MaxCommentSeconds+2)*Hz ||
                fading!=null && (state.OldFrame<0 || state.OldFrame>fading.Frames ||
                    state.Elapsed<0 || state.Fade<=0 || state.Elapsed>=state.Bridge || state.Bridge>Hz*610) ||
                input.BaseStream.Position!=input.BaseStream.Length)
                throw new InvalidDataException("Resume clock");
            if (!float.IsFinite(state.Gain) || state.Gain is <0 or >1 || state.LastCommentFrame is <0 or >610*Hz)
                throw new InvalidDataException("Invalid playback level");
            lastCommentFrame=state.LastCommentFrame;
            gain=state.Gain;
            now=first; next=upcoming; second=last; retiring=fading;
            previousScene=now.Scene;
            frame=state.Frame; lastFrame=state.OldFrame; fadeLength=state.Fade; elapsed=state.Elapsed;
            bridge=state.Bridge; speechEnd=state.SpeechEnd; intro=state.Intro;
            vocalFade=state.VocalFade; waiting=state.Waiting; commented=state.Commented; commentFrame=state.CommentFrame;
            songPost=chat?.FindPost(state.SongPost); commentPost=chat?.FindPost(state.CommentPost);
            if (a!=null && a.Host==options.Host) Narrate(a);
            if (b!=null && b.Host==options.Host) Narrate(b);
            if (options.Narrator && onAir?.Host==options.Host && onAir.ExplicitBanter==options.ExplicitBanter) live=onAir;
            if (options.Narrator && aside?.Host==options.Host && aside.ExplicitBanter==options.ExplicitBanter) comment=aside;
            ResumeDesktop=state.Desktop && options.Volume>0;
            paused=true;
            return true;
        }
        catch (Exception e)
        {
            Clear();
            Paths.Log("Discarded incomplete playback snapshot "+e.GetType().Name);
            return false;
        }
        finally { RemoveResume(path); }
    }
}
