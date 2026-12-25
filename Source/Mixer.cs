using NAudio.Wave;

namespace Nightwave;

internal record Announcement(int From, int To, string Host, float[] Data, bool ExplicitBanter = true, string? Script = null, long ChatThrough = 0)
{
    public const int MaxSeconds = 60, MaxCommentSeconds = 12;
    internal bool Hype { get; init; }
    internal StudioChat.Post? Transition { get; init; }
    internal (long Id,string Text)? RoomAnswer { get; init; }
    internal string? RequestReply { get; init; }
}
internal record View(Song? Now, Song? Next, int Frame, bool Paused, bool Mixing, bool Waiting, bool Skip, string? Speaking, bool HasBreak,
    StudioMessage? Comment = null);
internal record PhoneBlock(byte[] Audio, Tune Track, int Frame, int Duration, string? Speaker, int Scene, TrackFile Download, StudioChat.Post? ChatPost);
internal readonly record struct ProgramQueue(Song? Now, Song? Next, Song? Second, bool HasBreak, bool HasSecondBreak, GuestSet? Guest=null)
{
    public int Count => Second != null ? 2 : Next != null ? 1 : 0;
    public Song? Tail => Second ?? Next ?? Now;
}

// One 48 kHz clock drives both decks and the mono voice. No model, file or UI work in Read.
internal sealed partial class Mixer(StudioChat? chat = null) : ISampleProvider
{
    const int Hz = Song.Hz;
    readonly object gate = new();
    // One preallocated shuffle bag per station. Stamp the incoming song once.
    // A late join, seek or reopening the visual window uses the same scene.
    readonly int[] scenes = Enumerable.Range(0, VisualOptions.Names.Length).ToArray();
    int remaining, previousScene = -1;
    internal int NextScene()
    {
        if (remaining == 0)
        {
            Random.Shared.Shuffle(scenes);
            remaining = scenes.Length;
            if (scenes[^1] == previousScene) (scenes[0], scenes[^1]) = (scenes[^1], scenes[0]);
        }
        return previousScene = scenes[--remaining];
    }
    // Keep the time-shifted part of the mix in RAM. While the phone is paused
    // its unheard tail stays here. Each client only enqueues immutable blocks.
    public const int PhoneLeadSeconds = 6;
    readonly Queue<PhoneBlock> history = new();
    int heldBytes;
    bool keepHistory;
    Action<byte[]>? listeners;
    readonly Dictionary<Action<byte[]>,(string Lease,Guid Guest)> sessions=new();

    internal void Connect(string tab,Action<byte[]> offer,Guid guest=default)
    {
        lock (gate)
        {
            PhoneMix+=offer;
            sessions[offer]=(tab.Length>0 ? tab : Guid.NewGuid().ToString("N"),guest);
        }
    }
    internal void Disconnect(Action<byte[]> offer)
    {
        lock (gate)
        {
            PhoneMix-=offer;
            sessions.Remove(offer);
        }
    }
    // Count the station owner once across the desktop and the private
    // endpoint. Concurrent audio requests still receive separate audio,
    // but a guest browser gets a single row through reconnects and tabs.
    internal string[] AudienceSessions(bool running,ListenerNames? names=null)
    {
        List<string> owner=[];
        List<(string Lease,Guid Guest)> guests=[];
        lock (gate)
        {
            if (!running || held) return [];
            if (!paused && target>0) owner.Add(StudioChat.Desktop);
            if (listeners!=null)
                foreach (Action<byte[]> sink in listeners.GetInvocationList())
                {
                    if(!sessions.TryGetValue(sink,out var item)) item=("",Guid.Empty);
                    if(ListenerNames.OwnerSession(item.Lease)) owner.Add(item.Lease);
                    else guests.Add(item);
                }
        }
        // Resolve display preferences outside the audio lock.
        List<string> result=[];
        if(owner.Count>0) result.Add(names?.NamedSession(owner)??owner[0]);
        // A reconnect can overlap an audio request without its cookie. Resolve
        // each tab once before collapsing tabs from the same guest browser.
        // This is display-only. RewardRow still checks the live wallet, and
        // conflicting cookies on a lease never link two different wallets.
        var byTab=guests.Where(s=>s.Lease.Length!=0).GroupBy(s=>s.Lease).Select(tab=>
        {
            var ids=tab.Select(s=>s.Guest).Where(id=>id!=Guid.Empty).Distinct().Take(2).ToArray();
            return (Lease:tab.Key,Guest:ids.Length==1 ? ids[0] : Guid.Empty);
        });
        foreach(var group in byTab.GroupBy(s=>(s.Guest,Tab:s.Guest==Guid.Empty?s.Lease:"")))
        {
            var tabs=group.Select(s=>s.Lease).ToList();
            result.Add(tabs.Count>1 ? names?.NamedSession(tabs)??tabs[0] : tabs[0]);
        }
        // Bare audio subscribers carry no identity and remain independent.
        foreach(var item in guests) if(item.Lease.Length==0) result.Add(item.Lease);
        return result.ToArray();
    }
    public event Action<byte[]> PhoneMix
    {
        add
        {
            lock (gate)
            {
                foreach (var block in history) value(block.Audio);
                listeners += value;
                SignalAudience();
            }
        }
        remove { lock (gate) listeners -= value; }
    }
    public bool PhoneListening { get { lock (gate) return listeners != null; } }
    public bool StreamingMusic { get { lock (gate) return listeners != null && !held && now != null; } }
    public int Audience(bool running) => AudienceSessions(running).Length;
    TaskCompletionSource? audience;
    bool held;
    // Wall time to the specific radio handoff. Desktop pause can coexist
    // with an active phone, so only a held station stops optional work.
    internal double SecondsToBreak(Tune from)
    {
        lock(gate)
        {
            if(held || skip || setMode || now is not {Deck:null}) return 0;
            double left=Math.Max(0,now.Frames-frame)/(double)Hz;
            if(now.Track.Seed==from.Seed) return left;
            return next is {Deck:null} && next.Track.Seed==from.Seed ? left+next.Length : 0;
        }
    }

    public bool StationPaused { get { lock (gate) return held; } }
    public void HoldStation(bool value)
    {
        lock (gate) { held = value; SignalAudience(); }
    }
    bool Listening => !held && (listeners != null || (!paused && target > 0));
    public Task WaitForAudience(CancellationToken ct)
    {
        lock (gate)
        {
            if (Listening) return Task.CompletedTask;
            audience ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return audience.Task.WaitAsync(ct);
        }
    }
    void SignalAudience()
    {
        if (audience == null || !Listening) return;
        audience.TrySetResult();
        audience = null;
    }
    public PhoneBlock? PhoneHead { get { lock (gate) return history.TryPeek(out var block) ? block : null; } }
    void ForgetHistory()
    {
        foreach (var item in history) item.ChatPost?.Heard();
        history.Clear();
        heldBytes = 0;
        TrimRecent();
    }
    readonly SemaphoreSlim changed = new(0, 1);
    public Task WaitForChange(CancellationToken ct, int timeout = Timeout.Infinite) => changed.WaitAsync(timeout, ct);
    // Called under gate. Keep a pending signal if the producer hasn't parked yet.
    void WakeProducer()
    {
        if (changed.CurrentCount == 0) changed.Release();
    }
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Hz, 2);
    Song? now, next, retiring;
    Announcement? pending, live, comment;
    StudioChat.Post? songPost, commentPost;
    bool commented;
    int lastCommentFrame;
    int commentFrame;
    long timeline;
    string? Speaker => live?.Host ?? comment?.Host;
    Song? second;
    const int RecentLimit = 10;
    readonly List<TrackFile> recent = new(RecentLimit + PhoneLeadSeconds + 2);

    // Keep the tenth phone download until that listener's six-second buffer
    // also advances. Repeated skips can place several transitions in the buffer.
    void TrimRecent()
    {
        if (recent.Count <= RecentLimit) return;
        int behind = history.TryPeek(out var head) ? recent.IndexOf(head.Download) + 1 : 0;
        int keep = RecentLimit + behind;
        if (recent.Count > keep) recent.RemoveRange(keep, recent.Count - keep);
    }

    internal TrackFile? FindTrack(Guid id)
    {
        lock (gate)
        {
            if (now?.Download.Id == id) return now.Download;
            if (next?.Download.Id == id) return next.Download;
            if (second?.Download.Id == id) return second.Download;
            return recent.Find(track => track.Id == id);
        }
    }

    // The phone can still be hearing the end of the outgoing deck. Partition
    // the same songs around the audible track instead of advancing its buttons early.
    internal PlaylistRow[] Playlist(Tune? draft, TrackFile? audible = null)
    {
        lock (gate)
        {
            var rows = new List<PlaylistRow>(RecentLimit + 3);
            int delayed = audible == null ? -1 : recent.IndexOf(audible);
            if (delayed >= 0)
            {
                rows.Add(recent[delayed].Row("Now playing"));
                for (int i = delayed - 1; i >= 0; i--) rows.Add(recent[i].Row("Up next"));
            }
            if (now != null) rows.Add(now.Download.Row(delayed < 0 ? "Now playing" : "Up next"));
            if (next != null) rows.Add(next.Download.Row("Up next"));
            if (second != null) rows.Add(second.Download.Row("Up next"));
            if (draft != null && second == null && draft.Seed != next?.Track.Seed && draft.Seed != now?.Track.Seed)
                rows.Add(PlaylistRow.Draft(draft));
            int end = Math.Min(recent.Count, delayed + 1 + RecentLimit);
            for (int i = delayed + 1; i < end; i++) rows.Add(recent[i].Row("Recently played"));
            return rows.ToArray();
        }
    }
    Announcement? secondVoice;
    internal string[] PreparedWords(string host)
    {
        lock(gate)
            return new[]{comment,live,pending,secondVoice}.Where(v=>v?.Host==host)
                .Select(v=>v!.Script).OfType<string>().ToArray();
    }
    bool narrator = true, explicitBanter = true;
    public ProgramQueue Production
    {
        get { lock (gate) return new(now, next, second, pending != null, secondVoice != null,guestSet); }
    }
    int frame, lastFrame, fadeLength, elapsed, bridge, speechEnd, intro;
    bool paused, skip, waiting;
    long lastSkip, refillUntil;
    internal bool NeedsRefill { get { lock(gate) return refillUntil>Environment.TickCount64; } }
    internal void Refilled() { lock (gate) refillUntil=0; }
    internal readonly System.Collections.Concurrent.ConcurrentQueue<(int Seed,long Last)> Played=new();
    float gain = .45f, target = .45f;
    readonly float[] tap = new float[2048];
    int tapPos;

    public View State
    {
        get { lock (gate) return new(now, next, frame, paused, retiring != null, waiting, skip, Speaker, pending != null, commentPost?.Subject); }
    }
    public void Capture(float[] dst)
    {
        lock (gate)
        {
            int count = Math.Min(dst.Length, tap.Length);
            for (int i = 0; i < count; i++) dst[i] = tap[(tapPos + tap.Length - count + i) % tap.Length];
        }
    }

    public void Volume(int percent)
    {
        lock (gate) { target = Math.Clamp(percent / 100f, 0, 1); SignalAudience(); }
    }
    public bool Muted { get { lock (gate) return target == 0; } }
    public void Pause(bool value)
    {
        lock (gate) { paused = value; SignalAudience(); }
    }
    // The switch arms before the first set piece and turns off before the
    // last piece finishes. Neither edge should admit a manual transition.
    bool RadioSkipReady => !setMode && now is {Deck:null} && retiring==null && !skip;

    internal bool CanSkip(bool phone=false)
    {
        lock(gate) return RadioSkipReady &&
            (!phone || !history.TryPeek(out var heard) || !heard.Download.Live);
    }

    public bool Skip(bool resumeDesktop=true)
    {
        lock(gate)
        {
            if(!CanSkip(phone:!resumeDesktop)) return false;
            skip=true;
            EndComment();
            if(resumeDesktop && !PhoneListening) Pause(false);
            return true;
        }
    }

    // Paid radio skips require an immediate handoff on the exact song the
    // caller is hearing. Recheck under the audio lock before any charge.
    internal bool CanGuestSkip(Guid track)
    {
        lock(gate) return RadioSkipReady && !held && listeners!=null && now!.Download.Id==track &&
            (!history.TryPeek(out var heard) || !heard.Download.Live && heard.Download.Id==track) &&
            next!=null && comment==null;
    }

    internal bool TryGuestSkip(Guid track)
    {
        lock(gate)
        {
            if(!CanGuestSkip(track)) return false;
            skip=true;
            Advance();
            return true;
        }
    }

    void Advance()
    {
        var introLine = narrator && (explicitBanter || pending?.ExplicitBanter != true) ? pending : null;
        StartFade(false,AlignedSpan(now!, introLine == null ? 6 * Hz : introLine.Data.Length + 2 * Hz));
    }

    public void Seek(double portion)
    {
        lock (gate)
        {
            if (now == null || now.Deck!=null || retiring != null || !double.IsFinite(portion)) return;
            EndComment();
            ForgetPlan();
            frame = (int)(Math.Clamp(portion, 0, 1) * (now.Frames - Hz));
            ForgetHistory();
            waiting = skip = false;
            intro = 1200;
        }
    }
    static void Release(ref Announcement? audio)
    {
        if (audio != null) Array.Clear(audio.Data);
        audio = null;
    }
    public void Apply(Settings s,Guid visitor=default,GuestSet? order=null)
    {
        lock (gate)
        {
            keepSets=s.KeepMusic;
            if(!keepSets && tape!=null) { tape.Finish(cancel:true); tape=null; }
            SwitchProgram(s.LiveSet,visitor,order);
            Volume(s.Volume);
            narrator = s.Narrator;
            currentHost=s.Host;
            explicitBanter = s.ExplicitBanter;
            keepHistory = s.PhoneEnabled;
            if (!keepHistory) ForgetHistory();
            WakeProducer();
            bool Excluded(Song? song) => !SetQueued && song != null && song.Deck==null && song.Track.Listener?.Music != true &&
                !s.Genres.Contains(song.Track.Genre);
            if(!keepSets || Excluded(standby) || !s.Mixed && standby?.Track.Vocals==true) standby=null;
            if (Excluded(second))
            {
                timeline++;
                second = null;
                Release(ref secondVoice);
            }
            if (Excluded(next))
            {
                timeline++;
                // The old second intro referred to the removed song.
                next = second;
                second = null;
                Release(ref pending);
                Release(ref secondVoice);
            }
            if (!s.Narrator || pending?.Host != s.Host || pending.ExplicitBanter != s.ExplicitBanter) Release(ref pending);
            if (!s.Narrator || secondVoice?.Host != s.Host || secondVoice.ExplicitBanter != s.ExplicitBanter) Release(ref secondVoice);
            if (!s.Narrator || comment != null && (comment.Host != s.Host || comment.ExplicitBanter != s.ExplicitBanter))
                EndComment();
            if (!s.Narrator && live != null)
            {
                Release(ref live);
                speechEnd = Math.Min(speechEnd, elapsed + Hz);
                bridge = Math.Max(speechEnd, fadeLength);
            }
        }
    }
    public void Clear()
    {
        lock (gate)
        {
            EndComment();
            commented = false;
            EndSet();
            now = next = retiring = second = null;
            songPost = null;
            guestSet=null;
            parked=parkedSecond=null;
            Release(ref parkedVoice);
            recent.Clear();
            Release(ref secondVoice);
            audience?.TrySetCanceled();
            audience = null;
            Release(ref live);
            Release(ref pending);
            frame = lastFrame = elapsed = fadeLength = repeated = sectionStart = 0;
            finishedDeck=returnParent=Guid.Empty;
            holdPosition=-1;
            standby=null;
            ForgetPlan(); onAirBlend=null; mixLevel=null; LastMove=null;
            settleFrames=0;
            held = paused = waiting = skip = false;
            lastSkip=refillUntil=0;
            Array.Clear(tap);
            ForgetHistory();
        }
    }
    public void Load(Song song)
    {
        lock (gate) Enqueue(Production.Tail, song);
    }
    // The predecessor may move from Next to Now while ACE is rendering.
    // Publish the song and any finished voice in the same audio-clock update.
    public bool Enqueue(Song? after, Song song, Announcement? voice = null)
    {
        lock (gate)
        {
            var queue = Production;
            if (queue.Second != null || !AcceptsAfter(after)) return false;
            if(song.Deck!=null && (!setMode || song.Track.GuestSetId!=(guestSet?.Id??Guid.Empty))) return false;
            if(guestSet is {Opening:not null} request)
            {
                if(!IsOpener(song) || parked!=null && !request.Direct) return false;
                guestSet=request with {Opening=null};
            }
            else if(IsOpener(song)) return false;
            standby=null;
            returnParent=Guid.Empty;
            if (now == null)
            {
                now = song; now.Scene = NextScene(); intro = 1200; frame = sectionStart = song.Deck?.Cue??0;
                BroadcastPost(null);
            }
            else if (queue.Next != null) second = song;
            else next = song;
            if (voice != null) Narrate(voice);
            return true;
        }
    }
    // Stage the line with its audio. Dropping a queued voice also drops its
    // unpublished text. The original request can age out before the handoff.
    Announcement Prepare(Announcement speech)
    {
        if (chat == null || speech.Data.Length == 0 || string.IsNullOrWhiteSpace(speech.Script)) return speech;
        return speech with { Transition = new(chat, new(speech.Script, speech.Host), direct: false, transition: true) };
    }
    public bool Narrate(Announcement speech)
    {
        lock (gate)
        {
            var pair = Production;
            if ((pair.Now?.Deck!=null && pair.Now.Track.Seed==speech.From) ||
                (pair.Next?.Deck!=null && (pair.Next.Track.Seed==speech.To || pair.Next.Track.Seed==speech.From)) ||
                (pair.Second?.Deck!=null && pair.Second.Track.Seed==speech.To))
            {
                Array.Clear(speech.Data);
                return false;
            }
            if (narrator && (explicitBanter || !speech.ExplicitBanter) &&
                pair.Now?.Track.Seed == speech.From && pair.Next?.Track.Seed == speech.To)
            {
                Release(ref pending);
                pending = Prepare(speech);
                return true;
            }
            if (narrator && (explicitBanter || !speech.ExplicitBanter) &&
                pair.Next?.Track.Seed == speech.From && pair.Second?.Track.Seed == speech.To)
            {
                Release(ref secondVoice);
                secondVoice = Prepare(speech);
                return true;
            }
            Array.Clear(speech.Data);
            return false;
        }
    }

    // Speech between transitions uses the current music clock, never a third deck.
    // Keep at least one finished song in reserve throughout the recording.
    public long? CommentWindow(Song track, int reserveSeconds)
    {
        lock (gate)
        {
            if(track.Deck!=null)
            {
                int played=frame-sectionStart+repeated;
                return setMode && Listening && narrator && now==track && !commented && !waiting && !skip &&
                    retiring==null && comment==null && played>=24*Hz && played<65*Hz &&
                    LeadSeconds>=reserveSeconds+16 ? timeline : null;
            }
            if (!Listening || !narrator || now != track || next == null || retiring != null ||
                comment!=null || (commented && frame-lastCommentFrame<75*Hz) || skip || waiting || frame < 22 * Hz) return null;
            int introSpan = AlignedSpan(track, pending == null ? 6 * Hz : pending.Data.Length + 2 * Hz);
            int space = track.Frames - frame - introSpan;
            return space >= (reserveSeconds + Announcement.MaxCommentSeconds + 10) * Hz ? timeline : null;
        }
    }

    internal bool CanType(Song track)
    {
        lock (gate)
        {
            if (!Listening || !narrator || now != track || (track.Deck==null ? next == null || second == null : LeadSeconds<64 && next==null) || skip ||
                waiting || retiring != null || comment != null) return false;
            int introSpan = AlignedSpan(track, pending == null ? 6 * Hz : pending.Data.Length + 2 * Hz);
            return track.Frames - frame - introSpan > 12 * Hz;
        }
    }
    // Reactions can run on CPU while ACE fills the second slot. They do
    // not reserve a spoken break, block generation or advance the text cursor.
    internal bool CanReact(Song track)
    {
        lock(gate)
            return Listening && narrator && now==track && !waiting && !skip && retiring==null && comment==null &&
                (next!=null || track.Deck!=null && LeadSeconds>=64) &&
                Math.Min(track.Deck?.Available??track.Frames,track.Frames)-frame>20*Hz;
    }

    public bool Comment(Song track, long window, Announcement line, StudioChat.Post? post)
    {
        lock (gate)
        {
            if (CommentWindow(track, 0) != window || post?.FromHost==true || (post==null && chat==null) || line.From != track.Track.Seed ||
                line.To != line.From || line.Data.Length is < 1 or > Announcement.MaxCommentSeconds * Hz ||
                line.ExplicitBanter != explicitBanter) return false;
            if (string.IsNullOrWhiteSpace(line.Script)) return false;
            if (track.Deck!=null && (!line.Hype || post!=null || line.Data.Length>3*Hz ||
                line.Script.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length>5)) return false;
            comment = line;
            if (post!=null) commentPost = post.StartComment(track.Track.Title, line);
            else
            {
                commentPost = new StudioChat.Post(chat!,new(line.Script,line.Host),false,transition:true,midSong:true);
                commentPost.Broadcast(track.Track.Title,line);
            }
            lastCommentFrame=frame;
            commentFrame = 0;
            commented = true;
            if (!keepHistory) commentPost.Heard();
            return true;
        }
    }
    void EndComment()
    {
        timeline++;
        Release(ref comment);
        commentPost = null;
    }
    void MixComment(ref float left, ref float right, float[] samples)
    {
        if (comment?.Hype==true)
        {
            float shout=samples[commentFrame++];
            left+=shout; right+=shout;
            if(commentFrame>=samples.Length) EndComment();
            return;
        }
        const int attack = Hz / 2, release = Hz;
        int index = commentFrame++ - attack;
        float amount = index < 0 ? (index + attack) / (float)attack :
            index < samples.Length ? 1 : 1 - (index - samples.Length) / (float)release;
        // A smooth half-second dip followed by a slower return to the original level.
        float volume = 1 - .58f * amount * amount * (3 - 2 * amount);
        float voice = (uint)index < samples.Length ? samples[index] : 0;
        left = left * volume + voice;
        right = right * volume + voice;
        if (index + 1 >= samples.Length + release) EndComment();
    }

    // Measure from the endpoint, calculating each boundary from the original
    // downbeat. Fractional frames do not accumulate over a long song.
    internal static int AlignedSpan(Song song, int minimum)
    {
        var t = song.Track;
        if (t.Bars is <= 0 or > 3000 || t.Bpm is < 1 or > 300 || t.BeatsPerBar is < 1 or > 16)
            return minimum;
        int bars = (int)Math.Ceiling(minimum * (double)t.Bpm / (60 * Hz * t.BeatsPerBar));
        return song.Frames - t.FramesForBars(Math.Max(0, t.Bars - bars));
    }

    void BroadcastPost(Announcement? announcement)
    {
        var request = now!.ChatPost is { InChat: true } original ? original : null;
        songPost = announcement?.Transition ?? request;
        if (songPost is not { } post) return;
        post.Broadcast(now.Track.Title, announcement, request);
        if (!keepHistory) post.Heard();
    }

    MixLevel? mixLevel;
    void StartFade(bool loop, int wanted)
    {
        EndComment();
        var plan=loop ? now?.Repeat : Pick(skip || next?.Track.Listener?.Music==true);
        onAirBlend=plan?.From==frame ? plan : null;
        mixLevel=onAirBlend?.Level;
        ForgetPlan();
        LastMove=onAirBlend?.Kind;
        retiring = now!;
        lastFrame = frame;
        elapsed = 0;
        settleFrames=0;
        BlendBeats=0;
        if (loop)
        {
            if(onAirBlend is { Kind:Move.Repeat } repeat)
            {
                frame=repeat.Entry;
                fadeLength=repeat.Audio.Length/2;
                if(retiring.Deck!=null) repeated=Math.Min(150*Hz,repeated+lastFrame-frame);
            }
            else if(retiring.Deck is { } deck)
            {
                frame = Math.Max(deck.Cue,lastFrame-deck.Phrase(lastFrame-deck.Cue>=deck.Phrase(2)?2:1));
                repeated=Math.Min(150*Hz,repeated+lastFrame-frame);
                fadeLength=Math.Max(1,Math.Min(deck.Available-lastFrame,Hz/32));
            }
            else
            {
                frame = Math.Max(0, retiring.Frames - AlignedSpan(retiring, 35 * Hz));
                fadeLength = Math.Max(1,Math.Min(Hz/32,retiring.Frames-lastFrame));
            }
            waiting = true;
        }
        else
        {
            if (skip)
            {
                long at=Environment.TickCount64;
                if (second==null || lastSkip>0 && at-lastSkip<=180000) refillUntil=at+180000;
                lastSkip=at;
            }
            endingSet=null;
            EndComment();
            recent.Insert(0, retiring.Download);
            TrimRecent();
            commented = false;
            now = next!;
            now.Scene = NextScene();
            next = null;
            repeated=0;
            var entry=now.Deck?.MixIn ?? default;
            frame = sectionStart = now.Deck!=null && (!IsOpener(now) || guestSet?.Direct==true)
                ? onAirBlend?.Entry??entry.Frame : now.Deck?.Cue??0;
            if(now.Deck!=null || retiring.Deck!=null) Release(ref pending);
            if (!narrator || (!explicitBanter && pending?.ExplicitBanter == true)) Release(ref pending);
            live = pending;
            BroadcastPost(live);
            pending = null;
            next = second;
            pending = secondVoice;
            second = null;
            secondVoice = null;
            RestoreRadio();
            WakeProducer();
            if(IsOpener(now) && (guestSet?.Direct!=true || retiring.Deck==null))
            {
                fadeLength=1;
                intro=1200;
                lastFrame=retiring.Frames;
            }
            else if(onAirBlend is { } mix)
            {
                fadeLength=mix.Audio.Length/2;
                BlendBeats=mix.Beats;
                entryGain=mix.Gain;
                settleFrames=mix.Recovery;
            }
            else if (retiring.Deck is { } outgoing)
            {
                if(now.Deck!=null)
                {
                    // A late decoder left no time for an audition. Keep
                    // both sources at their native pitch.
                    fadeLength=Math.Max(1,Math.Min(outgoing.Available-lastFrame,Hz/12));
                    settleFrames=EntryLevel.End(fadeLength,entry.Period);
                    entryGain=LiveDeck.Match(outgoing,now.Deck,(lastFrame,outgoing.Phrase(1)/32d),
                        (frame,entry.Period),frame,settleFrames,now.Deck.Available);
                    LastMove=Move.Cut;
                }
                else if(now.Deck==null && !skip)
                {
                    // A finished set has a clean endpoint. Keep the next
                    // regular recording completely out of its download.
                    bool holding=holdPosition>=0;
                    fadeLength=holding ? Hz/60 : 1;
                    intro=holding ? 0 : 1200;
                    lastFrame=retiring.Frames;
                }
                else fadeLength=Math.Max(1,Math.Min(outgoing.Available-lastFrame,Hz));
            }
            else if(now.Deck!=null)
            {
                fadeLength=Math.Max(1,Math.Min(Hz/20,retiring.Frames-lastFrame));
                LastMove=Move.Cut;
            }
            else fadeLength = Math.Max(1, Math.Min(retiring.Frames - lastFrame,
                skip && live == null ? 2 * Hz : wanted));
            skip = waiting = false;
        }
        vocalFade = live != null;
        speechEnd = live != null ? live.Data.Length + Hz * 2 : 0;
        // A prepared mix owns every frame through the native tail. Fit
        // unprepared fades to the real buffer before computing their curve.
        if(onAirBlend==null && now!.Deck is { } incoming)
            fadeLength=Math.Min(fadeLength,Math.Max(1,incoming.Available-frame-2*Hz));
        bridge = Math.Max(fadeLength, speechEnd);
        if(!loop) Played.Enqueue((retiring.Track.Seed,DateTime.UtcNow.AddSeconds((double)fadeLength/Hz+PhoneLeadSeconds).Ticks));
    }

    // Leave a little reconstruction headroom for the stream and MP3 archive.
    // This fixed knee does not change when the host talks.
    static float SetLimit(float x)
    {
        float v=Math.Abs(x);
        return v<.72f ? x : MathF.CopySign(.72f+.145f*MathF.Tanh((v-.72f)/.145f),x);
    }
    static float Limit(float x)
    {
        float v = Math.Abs(x);
        return v < .87f ? x : MathF.CopySign(.87f + .125f * MathF.Tanh((v - .87f) * 8), x);
    }
    public int Read(float[] buffer, int offset, int count)
    {
        lock (gate)
        {
            // Freeze both decks and their queued transitions without a listener.
            var phone = listeners;
            bool desktop = !paused && target > 0;
            if (held || (!desktop && phone == null) || now == null)
            {
                Array.Clear(buffer, offset, count);
                phone?.Invoke(new byte[count * sizeof(float)]);
                return count;
            }
            // Next changes decks at sample zero of this block. Stamp its audio,
            // song and transcript together, even when no later Read follows.
            if (skip && retiring == null && next != null && now.Deck==null) Advance();
            BeginSet();
            CheckDedication();
            int recordFrom=inside ? 0 : -1;
            int recordUntil=count;
            Tune? recorded=now.Deck==null ? null : now.Track;
            var block = phone == null && !keepHistory && tape==null && !(keepSets && next?.Deck!=null)
                ? null : new byte[count * sizeof(float)];
            if (keepHistory)
            {
                history.Enqueue(new(block!, now.Track, frame, (int)now.Length, Speaker, now.Scene, now.Download, commentPost ?? songPost));
                heldBytes += block!.Length;
                const int budget = Hz * PhoneLeadSeconds * 2 * sizeof(float);
                while (history.Count > 1 && heldBytes - history.Peek().Audio.Length >= budget)
                {
                    var passed = history.Dequeue();
                    passed.ChatPost?.Heard();
                    heldBytes -= passed.Audio.Length;
                }
                history.Peek().ChatPost?.Heard();
                TrimRecent();
            }
            var remote = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(block.AsSpan());
            int end = offset + count;
            var line = narrator && (explicitBanter || pending?.ExplicitBanter != true) ? pending : null;
            int wanted = AlignedSpan(now, line == null ? 6 * Hz : line.Data.Length + 2 * Hz);
            int loopSpan = AlignedSpan(now, 4 * Hz);
            int changeAt=ChangeAt(wanted,loopSpan);
            for (int i = offset; i + 1 < end; i += 2)
            {
                if (retiring == null && frame>=changeAt)
                {
                    if(LeavingSet && !skip && now.Deck is { Complete:true } ending)
                    {
                        if(!setMode && next==null && standby!=null)
                        {
                            returnParent=now.Download.Id;
                            next=standby;
                            standby=null;
                        }
                        if(next==null || next.Deck!=null && !IsOpener(next))
                        {
                            if(finishedDeck!=ending.Song.Download.Id)
                            {
                                finishedDeck=ending.Song.Download.Id;
                                recordUntil=i-offset;
                                waiting=true;
                                intro=1200;
                            }
                            changeAt=int.MaxValue;
                        }
                    }
                }
                if(retiring==null && frame>=changeAt)
                {
                    bool loop=next==null || WaitingForRadioCopy || (now.Deck is { } part &&
                        (comment!=null || SwitchPoint(part,skip || next.Track.Listener?.Music==true)==int.MaxValue));
                    if(!loop && IsOpener(next) && inside)
                    {
                        // A single output block can straddle two recordings.
                        // Send exactly the old prefix before opening the new one.
                        int length=i-offset-recordFrom;
                        if(tape!=null && block!=null && recordFrom>=0 && length>0)
                            tape.Send(block.AsMemory(recordFrom*4,length*4),recorded);
                        EndSet();
                        recordFrom=-1;
                    }
                    StartFade(loop, loop?loopSpan:wanted);
                    if(now.Deck!=null)
                    {
                        BeginSet();
                        recorded=now.Track;
                        if(recordFrom<0) recordFrom=i-offset;
                    }
                }
                float left,right;
                if(now!.Deck is { } heldDeck && now.Download.Id==finishedDeck)
                    HoldSample(heldDeck,out left,out right);
                else
                {
                    left=now.Pcm[frame*2]; right=now.Pcm[frame*2+1];
                    if(settleFrames>0 && frame-sectionStart<settleFrames)
                    {
                        float trim=EntryLevel.At(entryGain,frame-sectionStart,fadeLength,settleFrames);
                        left*=trim;right*=trim;
                    }
                    if(LeavingSet && now.Deck is {Complete:true} closing && closing.MusicalEnd-frame<=Hz/200)
                    {
                        float tail=(closing.MusicalEnd-frame-1)/(Hz*.005f);
                        left*=tail; right*=tail;
                    }
                    frame++;
                }
                if (retiring != null)
                {
                    float t = elapsed>=fadeLength-1 ? 1 : (float)elapsed/(fadeLength-1);
                    float a = t==1 ? 0 : MathF.Cos(t * MathF.PI * .5f);
                    float b = MathF.Sin(t * MathF.PI * .5f);
                    float duck = 1, voice = 0;
                    if (vocalFade)
                    {
                        float attack = Math.Clamp(elapsed / (.85f * Hz), 0, 1);
                        float release = Math.Clamp((speechEnd - elapsed) / (1.1f * Hz), 0, 1);
                        duck = 1 - .79f * Math.Min(attack, release);
                        int read = elapsed - Hz;
                        if (live != null && read >= 0)
                        {
                            if (read < live.Data.Length) voice = live.Data[read];
                            else Release(ref live);
                        }
                    }
                    float oldL = 0, oldR = 0;
                    if(onAirBlend is { } mix)
                    {
                        left=mix.Audio[elapsed*2];right=mix.Audio[elapsed*2+1];
                    }
                    else if(holdPosition>=0 && retiring.Deck is { } backing)
                        HoldSample(backing,out oldL,out oldR);
                    else if (lastFrame < retiring.Frames)
                    {
                        oldL = retiring.Pcm[lastFrame * 2];
                        oldR = retiring.Pcm[lastFrame * 2 + 1];
                        lastFrame++;
                    }
                    if(onAirBlend==null)
                    {
                        left = (oldL * a + left * b) * duck + voice;
                        right = (oldR * a + right * b) * duck + voice;
                    }
                    if (++elapsed >= bridge)
                    {
                        if(inside && now.Deck==null) recordUntil=i-offset+(fadeLength==1?0:2);
                        retiring = null;
                        holdPosition=-1;
                        onAirBlend=null;
                        Release(ref live);
                        vocalFade = false;
                        wanted = AlignedSpan(now, 6 * Hz);
                        loopSpan = AlignedSpan(now, 4 * Hz);
                        changeAt=ChangeAt(wanted,loopSpan);
                    }
                }
                if(mixLevel is { } ride)
                {
                    int at=frame-sectionStart-1;
                    float trim=ride.At(at);
                    left*=trim; right*=trim;
                    if(at>=ride.End) mixLevel=null;
                }
                if (comment != null && (retiring==null || comment.Hype)) MixComment(ref left, ref right, comment.Data);
                gain += (target - gain) * .0025f;
                float volume = desktop ? gain : 0;
                float start = intro > 0 ? 1f - intro-- / 1200f : 1f;
                if(now.Deck!=null)
                {
                    left=SetLimit(left)*start;
                    right=SetLimit(right)*start;
                }
                else { left = Limit(left) * start; right = Limit(right) * start; }
                if (block != null)
                {
                    remote[i - offset] = left;
                    remote[i - offset + 1] = right;
                }
                tap[tapPos] = (left + right) * .5f;
                tapPos = (tapPos + 1) & 2047;
                buffer[i] = left * volume;
                buffer[i + 1] = right * volume;
            }
            if(tape!=null && block!=null && recordFrom>=0)
                tape.Send(block.AsMemory(recordFrom*4,(recordUntil-recordFrom)*4),recorded);
            if(inside && (now.Deck==null || finishedDeck==now.Download.Id) && retiring==null) EndSet();
            if (block != null) phone?.Invoke(block);
            return count;
        }
    }
    bool vocalFade;
}
