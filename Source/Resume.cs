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
        ReplyContext? Origin, string? Emotion, SongRange Bounds, string? Lyrics=null,Section? Live=null,string? TurnAt=null,string? Then=null,string? Score=null);
    sealed record Speech(int From,int To,string Host,bool Banter,string? Script,bool Hype=false);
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
        var recording=tape;
        try
        {
            bool performance=setMode || now?.Deck!=null || retiring?.Deck!=null || next?.Deck!=null || inside;
            if (now==null && guestSet?.Opening==null) { File.Delete(path); return; }
            Song? outgoing=retiring==now ? null : retiring;
            Song?[] songs=[now,next,second,outgoing];
            Announcement?[] voices=[pending,secondVoice,live,comment];
            long required=4L*(songs.Sum(s=>(long)(s?.Pcm.Length??0))+voices.Sum(v=>(long)(v?.Data.Length??0)));
            if(performance) required+=(tape?.EstimatedBytes??0)+4L*new[]{parked,parkedSecond,standby,endingSet?.Next,endingSet?.Second}
                .Sum(s=>(long)(s?.Pcm.Length??0));
            if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<required+64L*1024*1024)
                throw new IOException("Insufficient disk space for the queue");
            using (var output=new BinaryWriter(File.Create(temp)))
            {
                output.Write(performance ? SetMagic : Magic);
                WriteMeta(output,new ClockState(frame,lastFrame,fadeLength,elapsed,bridge,speechEnd,intro,
                    vocalFade,waiting,commented,commentFrame,songPost?.Id??0,commentPost?.Id??0,lastCommentFrame,gain,ResumeDesktop));
                void Say(Announcement? line)
                {
                    output.Write(line!=null);
                    if (line==null) return;
                    WriteMeta(output,new Speech(line.From,line.To,Host.Name,line.ExplicitBanter,line.Script,line.Hype));
                    WriteAudio(output,line.Data);
                }
                void Put(Song? song)
                {
                    output.Write(song!=null);
                    if (song==null) return;
                    var request=song.Track.Listener;
                    var deck=song.Deck;
                    var live=deck==null ? null : new Section(deck.Available,song.Track.SetKey,song.Track.GuestSetId,
                        song.Track.OpensSet,song.Track.SetAnchor,deck.DedicationStart);
                    WriteMeta(output,new Deck(song.Track,song.Download.Id,song.Scene,song.ChatPost?.Id??0,
                        request,request?.Context,request?.Emotion,song.Track.Bounds,song.Download.Lyrics,live,
                        request?.TurnAt,request?.Then,request?.ScoreGenre));
                    WriteAudio(output,song.Pcm);
                    if(deck!=null) Say(deck.Dedication is { IsCompletedSuccessfully:true } ready ? ready.Result : null);
                }
                foreach(var song in songs) Put(song);
                foreach(var voice in voices) Say(voice);
                if(performance) SavePerformance(output,Put,Say);
            }
            File.Move(temp,path,true);
            if(recording?.Bookmark?.Path is { } saved) RemoveResume(saved);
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
            int magic=input.ReadInt32();
            if (magic!=Magic && magic!=SetMagic) throw new InvalidDataException("Unknown resume format");
            bool performance=magic==SetMagic;
            var state=ReadMeta<ClockState>(input);
            Song? Take()
            {
                if (!input.ReadBoolean()) return null;
                var deck=ReadMeta<Deck>(input);
                if (deck.Track==null || deck.Track.Bpm is <=0 or >300 || deck.Id==Guid.Empty ||
                    deck.Scene<0 || deck.Scene>=VisualOptions.Names.Length) throw new InvalidDataException("Resume deck");
                var data=ReadAudio(input,610*Hz*2);
                if (data.Length%2!=0 || data.Length<(deck.Live==null?20:1)*Hz*2) throw new InvalidDataException("Resume frames");
                var request=deck.Request==null ? null : deck.Request with { Context=deck.Origin, Emotion=deck.Emotion,
                    TurnAt=deck.TurnAt,Then=deck.Then,ScoreGenre=deck.Score };
                var track=deck.Track with { Listener=request, Bounds=deck.Bounds, Lyrics=deck.Lyrics };
                if(performance && deck.Live is { } section)
                {
                    if(section.Available<Hz || section.Available>data.Length/2 || track.Bpm<40)
                        throw new InvalidDataException("Incomplete live deck");
                    track=track with { SetKey=section.Key,GuestSetId=section.Guest,OpensSet=section.Opening,
                        SetAnchor=section.Anchor,LockedTempo=true };
                    var restored=new LiveDeck(track,data,deck.Id);
                    restored.Publish(section.Available,true);
                    restored.Song.Scene=deck.Scene;
                    restored.Song.ChatPost=chat?.FindPost(deck.Post);
                    restored.DedicationStart=section.VoiceAt;
                    if(Line() is { } dedication) restored.Dedication=Task.FromResult<Announcement?>(dedication);
                    return restored.Song;
                }
                return new Song(track,data,"",retained?.Invoke(track)??deck.Id) { Scene=deck.Scene, ChatPost=chat?.FindPost(deck.Post) };
            }
            Announcement? Line()
            {
                if (!input.ReadBoolean()) return null;
                var voice=ReadMeta<Speech>(input);
                var data=ReadAudio(input,Announcement.MaxSeconds*Hz);
                // Consume the entire saved clip so the queue stays aligned, but never
                // replay a previous presenter or a break recorded under different settings.
                if (!options.Narrator || voice.Host!=Host.Name || voice.Banter!=options.ExplicitBanter) return null;
                // Prior-session chat cursors have no meaning in the next session.
                return new(voice.From,voice.To,data,voice.Banter,voice.Script){Hype=voice.Hype};
            }
            var first=Take(); var upcoming=Take(); var last=Take(); var fading=Take();
            var a=Line(); var b=Line(); var onAir=Line(); var aside=Line();
            if (state.Waiting && !performance) fading=first;
            if (first==null && !performance || last!=null && upcoming==null || state.Frame<0 || state.Frame>(first?.Frames??0) ||
                state.Intro is <0 or >1200 || state.CommentFrame<0 || state.CommentFrame>(Announcement.MaxCommentSeconds+2)*Hz ||
                fading!=null && (state.OldFrame<0 || state.OldFrame>fading.Frames ||
                    state.Elapsed<0 || state.Fade<=0 || state.Elapsed>=state.Bridge || state.Bridge>Hz*610) ||
                !performance && input.BaseStream.Position!=input.BaseStream.Length)
                throw new InvalidDataException("Resume clock");
            if (!float.IsFinite(state.Gain) || state.Gain is <0 or >1 || state.LastCommentFrame is <0 or >610*Hz)
                throw new InvalidDataException("Invalid playback level");
            lastCommentFrame=state.LastCommentFrame;
            gain=state.Gain;
            now=first; next=upcoming; second=last; retiring=fading;
            previousScene=now?.Scene??0;
            frame=state.Frame; lastFrame=state.OldFrame; fadeLength=state.Fade; elapsed=state.Elapsed;
            bridge=state.Bridge; speechEnd=state.SpeechEnd; intro=state.Intro;
            vocalFade=state.VocalFade; waiting=state.Waiting; commented=state.Commented; commentFrame=state.CommentFrame;
            songPost=chat?.FindPost(state.SongPost); commentPost=chat?.FindPost(state.CommentPost);
            if (a!=null) Narrate(a);
            if (b!=null) Narrate(b);
            live=onAir;
            comment=aside;
            if(performance)
            {
                RestorePerformance(input,options,Take,Line);
                if (input.BaseStream.Position!=input.BaseStream.Length || now==null && guestSet?.Opening==null)
                    throw new InvalidDataException("Invalid live handover");
            }
            else if(options.LiveSet) { setMode=false; SwitchProgram(true); }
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
