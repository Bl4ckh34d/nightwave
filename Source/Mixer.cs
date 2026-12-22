using NAudio.Wave;

namespace Nightwave;

internal record Announcement(int From, int To, string Host, float[] Data, bool ExplicitBanter = true, int Cue = -1);
internal record View(Song? Now, Song? Next, int Frame, bool Paused, bool Mixing, bool Waiting, bool Skip, string? Speaking, bool HasBreak);
internal record PhoneBlock(byte[] Audio, Tune Track, int Frame, int Duration, string? Speaker);
internal readonly record struct ProgramQueue(Song? Now, Song? Next, Song? Second, bool HasBreak, bool HasSecondBreak)
{
    public int Count => Second != null ? 2 : Next != null ? 1 : 0;
    public Song? Tail => Second ?? Next ?? Now;
}

// One 48 kHz clock drives both decks and the mono voice. No model, file or UI work in Read.
internal sealed class Mixer(bool recordHistory = false) : ISampleProvider
{
    const int Hz = Song.Hz;
    readonly object gate = new();
    // Keep the time-shifted part of the mix in RAM. While the phone is paused
    // its unheard tail stays here. Each client only enqueues immutable blocks.
    public const int PhoneLeadSeconds = 6;
    readonly Queue<PhoneBlock> history = new();
    int heldBytes;
    bool keepHistory;
    Action<byte[]>? listeners;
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
    TaskCompletionSource? audience;
    bool Listening => listeners != null || (!paused && target > 0);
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
        history.Clear();
        heldBytes = 0;
    }
    readonly SemaphoreSlim changed = new(0, 1);
    public Task WaitForChange(CancellationToken ct) => changed.WaitAsync(ct);
    // Called under gate. Keep a pending signal if the producer hasn't parked yet.
    void WakeProducer()
    {
        if (changed.CurrentCount == 0) changed.Release();
    }
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Hz, 2);
    Song? now, next, retiring;
    Announcement? pending, live;
    // The producer owns the live queue, even when the listener rewinds.
    // The second slot never participates in replay until it moves to first.
    Song? second;
    Announcement? secondVoice;
    // The rest of the history stores file references, never full PCM tracks.
    readonly List<(string File, Tune Track)> playlist = [];
    Song? anchor, reserved;
    Announcement? reservedVoice;
    bool narrator = true, explicitBanter = true;
    int cursor = -1;
    readonly SemaphoreSlim navigation = new(1, 1);
    Task archiveWork = Task.CompletedTask;
    public bool Replaying { get { lock (gate) return anchor != null; } }
    public bool CanGoBack { get { lock (gate) return cursor > 0; } }
    public Task FinishWrites() { lock (gate) return archiveWork; }
    public ProgramQueue Production
    {
        get
        {
            lock (gate) return anchor == null
                ? new(now, next, second, pending != null, secondVoice != null)
                : new(anchor, reserved, second, reservedVoice != null, secondVoice != null);
        }
    }
    public void SeedHistory((string File, Tune Track)[] older)
    {
        lock (gate) if (now == null) playlist.AddRange(older);
    }
    public async Task<bool> Previous(Func<string, Tune, Song>? open = null)
    {
        await navigation.WaitAsync();
        try
        {
            Song expected;
            (string File, Tune Track) entry;
            lock (gate)
            {
                if (now == null || cursor < 1) return false;
                entry = playlist[cursor - 1];
                expected = now;
            }
            await FinishWrites();
            var prior = await Task.Run(() => (open ?? Song.Open)(entry.File, entry.Track));
            var line = await Task.Run(() => VoiceArchive.Read(prior.Track.Seed, expected.Track.Seed));
            lock (gate)
            {
                if (now != expected || cursor < 1) return false;
                if (anchor == null) { anchor = now; reserved = next; reservedVoice = pending; }
                else Release(ref pending);
                Release(ref live);
                cursor--;
                next = retiring = now;
                now = prior;
                pending = line;
                lastFrame = frame;
                frame = elapsed = speechEnd = intro = 0;
                fadeLength = bridge = Hz / 5;
                skip = waiting = vocalFade = false;
                return true;
            }
        }
        catch (Exception e) { Paths.Log("Previous " + e.Message); return false; }
        finally { navigation.Release(); }
    }

    // Called under the mixer lock on the first frame of the incoming song.
    void AdvanceProgram(Song outgoing, Song incoming, Announcement? voice, int cue)
    {
        cursor++;
        if (anchor == null)
        {
            next = second;
            pending = secondVoice;
            second = null;
            secondVoice = null;
            // Replays load the actual recording. Do not hold listener notes in history.
            playlist.Add((incoming.FileName, incoming.Track with { Listener = null }));
            if (recordHistory && incoming.FileName.Length > 0)
            {
                int from = outgoing.Track.Seed, to = incoming.Track.Seed;
                string? name = voice?.Host;
                bool banter = voice?.ExplicitBanter ?? false;
                archiveWork = archiveWork.ContinueWith(_ =>
                {
                    try { VoiceArchive.Mark(from, to, name, banter, cue); }
                    catch (Exception e) { Paths.Log("Cue " + e.Message); }
                }, TaskScheduler.Default);
            }
            WakeProducer();
            return;
        }
        if (incoming == anchor)
        {
            next = reserved;
            pending = reservedVoice;
            anchor = reserved = null;
            reservedVoice = null;
            return;
        }
        var following = playlist[cursor + 1];
        var head = anchor;
        archiveWork = archiveWork.ContinueWith(_ =>
        {
            try
            {
                var song = following.Track.Seed == head.Track.Seed ? head : Song.Open(following.File, following.Track);
                var clip = VoiceArchive.Read(incoming.Track.Seed, song.Track.Seed);
                lock (gate)
                    if (now == incoming && anchor == head) { next = song; pending = clip; }
            }
            catch (Exception e)
            {
                Paths.Log("Replay " + e.Message);
                lock (gate)
                    if (now == incoming && anchor == head) { next = head; cursor = playlist.Count - 2; }
            }
        }, TaskScheduler.Default);
    }
    int frame, lastFrame, fadeLength, elapsed, bridge, speechEnd, intro;
    bool paused, skip, waiting;
    float gain = .45f, target = .45f;
    readonly float[] tap = new float[2048];
    int tapPos;

    public View State
    {
        get { lock (gate) return new(now, next, frame, paused, retiring != null, waiting, skip, live?.Host, pending != null); }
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
    public void Skip(bool resumeDesktop = true)
    {
        lock (gate)
        {
            if (now != null && retiring == null) { skip = true; if (resumeDesktop && !PhoneListening) Pause(false); }
        }
    }

    public void Seek(double portion)
    {
        lock (gate)
        {
            if (now == null || retiring != null || !double.IsFinite(portion)) return;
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
    public void Apply(Settings s)
    {
        lock (gate)
        {
            Volume(s.Volume);
            narrator = s.Narrator;
            explicitBanter = s.ExplicitBanter;
            keepHistory = s.PhoneEnabled;
            if (!keepHistory) ForgetHistory();
            WakeProducer();
            ref var coming = ref (anchor == null ? ref next : ref reserved);
            ref var clip = ref (anchor == null ? ref pending : ref reservedVoice);
            bool Excluded(Song? song) => song != null && song.Track.Listener?.Music != true &&
                !s.Genres.Contains(song.Track.Genre);
            if (Excluded(second))
            {
                second = null;
                Release(ref secondVoice);
            }
            if (Excluded(coming))
            {
                // The old second intro referred to the removed song.
                coming = second;
                second = null;
                Release(ref clip);
                Release(ref secondVoice);
            }
            if (!s.Narrator || clip?.Host != s.Host || clip.ExplicitBanter != s.ExplicitBanter) Release(ref clip);
            if (!s.Narrator || secondVoice?.Host != s.Host || secondVoice.ExplicitBanter != s.ExplicitBanter) Release(ref secondVoice);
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
            now = next = retiring = second = null;
            Release(ref secondVoice);
            audience?.TrySetCanceled();
            audience = null;
            playlist.Clear();
            cursor = -1;
            anchor = reserved = null;
            Release(ref reservedVoice);
            Release(ref live);
            Release(ref pending);
            frame = lastFrame = elapsed = fadeLength = 0;
            paused = waiting = skip = false;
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
            if (queue.Second != null || queue.Tail != after) return false;
            if (now == null)
            {
                now = song; intro = 1200; frame = 0;
                cursor = playlist.Count;
                playlist.Add((song.FileName, song.Track with { Listener = null }));
            }
            else if (queue.Next != null) second = song;
            else if (anchor != null) reserved = song;
            else next = song;
            if (voice != null) Narrate(voice);
            return true;
        }
    }
    public bool Narrate(Announcement speech)
    {
        lock (gate)
        {
            var pair = Production;
            if (narrator && (explicitBanter || !speech.ExplicitBanter) &&
                pair.Now?.Track.Seed == speech.From && pair.Next?.Track.Seed == speech.To)
            {
                ref var clip = ref (anchor == null ? ref pending : ref reservedVoice);
                Release(ref clip);
                clip = speech;
                return true;
            }
            if (narrator && (explicitBanter || !speech.ExplicitBanter) &&
                pair.Next?.Track.Seed == speech.From && pair.Second?.Track.Seed == speech.To)
            {
                Release(ref secondVoice);
                secondVoice = speech;
                return true;
            }
            Array.Clear(speech.Data);
            return false;
        }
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

    void StartFade(bool loop, int wanted)
    {
        retiring = now!;
        lastFrame = frame;
        elapsed = 0;
        if (loop)
        {
            // Crossfade to an earlier passage if generation is running late.
            frame = Math.Max(0, retiring.Frames - AlignedSpan(retiring, 35 * Hz));
            fadeLength = retiring.Frames - lastFrame;
            waiting = true;
        }
        else
        {
            now = next!;
            next = null;
            frame = 0;
            if (!narrator || (!explicitBanter && pending?.ExplicitBanter == true)) Release(ref pending);
            live = pending;
            pending = null;
            AdvanceProgram(retiring, now, live, skip ? -1 : lastFrame);
            fadeLength = Math.Max(1, Math.Min(retiring.Frames - lastFrame,
                skip && live == null ? 2 * Hz : wanted));
            skip = waiting = false;
        }
        vocalFade = live != null;
        speechEnd = live != null ? live.Data.Length + Hz * 2 : 0;
        bridge = Math.Max(fadeLength, speechEnd);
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
            if ((!desktop && phone == null) || now == null)
            {
                Array.Clear(buffer, offset, count);
                phone?.Invoke(new byte[count * sizeof(float)]);
                return count;
            }
            var block = phone == null && !keepHistory ? null : new byte[count * sizeof(float)];
            if (keepHistory)
            {
                history.Enqueue(new(block!, now.Track, frame, (int)now.Length, live?.Host));
                heldBytes += block!.Length;
                const int budget = Hz * PhoneLeadSeconds * 2 * sizeof(float);
                while (history.Count > 1 && heldBytes - history.Peek().Audio.Length >= budget)
                    heldBytes -= history.Dequeue().Audio.Length;
            }
            var remote = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(block.AsSpan());
            int end = offset + count;
            var line = narrator && (explicitBanter || pending?.ExplicitBanter != true) ? pending : null;
            int wanted = AlignedSpan(now, line == null ? 6 * Hz : line.Data.Length + 2 * Hz);
            if (line is { Cue: >= 0 } && line.Cue < now.Frames) wanted = now.Frames - line.Cue;
            int loopSpan = AlignedSpan(now, 4 * Hz);
            for (int i = offset; i + 1 < end; i += 2)
            {
                if (retiring == null)
                {
                    int remain = now.Frames - frame;
                    if (next != null && (skip || remain <= wanted)) StartFade(false, wanted);
                    else if (next == null && remain <= loopSpan) StartFade(true, loopSpan);
                }
                float left = now!.Pcm[frame * 2], right = now.Pcm[frame * 2 + 1];
                frame++;
                if (retiring != null)
                {
                    float t = Math.Min(1, (float)elapsed / fadeLength);
                    float a = MathF.Cos(t * MathF.PI * .5f);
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
                    if (lastFrame < retiring.Frames)
                    {
                        oldL = retiring.Pcm[lastFrame * 2];
                        oldR = retiring.Pcm[lastFrame * 2 + 1];
                        lastFrame++;
                    }
                    left = (oldL * a + left * b) * duck + voice;
                    right = (oldR * a + right * b) * duck + voice;
                    if (++elapsed >= bridge)
                    {
                        retiring = null;
                        Release(ref live);
                        vocalFade = false;
                        wanted = AlignedSpan(now, 6 * Hz);
                        loopSpan = AlignedSpan(now, 4 * Hz);
                    }
                }
                gain += (target - gain) * .0025f;
                float volume = desktop ? gain : 0;
                float start = intro > 0 ? 1f - intro-- / 1200f : 1f;
                left = Limit(left) * start; right = Limit(right) * start;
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
            if (block != null) phone?.Invoke(block);
            return count;
        }
    }
    bool vocalFade;
}
