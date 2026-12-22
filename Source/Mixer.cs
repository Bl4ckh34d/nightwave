using NAudio.Wave;

namespace Nightwave;

internal record Announcement(int From, int To, string Host, float[] Data, bool ExplicitBanter = true);
internal record View(Song? Now, Song? Next, int Frame, bool Paused, bool Mixing, bool Waiting, bool Skip, string? Speaking, bool HasBreak);
internal record PhoneBlock(byte[] Audio, Tune Track, int Frame, int Duration, bool Speaking);

// One 48 kHz clock drives both decks and the mono voice. No model, file or UI work in Read.
internal sealed class Mixer : ISampleProvider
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
            }
        }
        remove { lock (gate) listeners -= value; }
    }
    public bool PhoneListening { get { lock (gate) return listeners != null; } }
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

    public void Volume(int percent) { lock (gate) target = Math.Clamp(percent / 100f, 0, 1); }
    public bool Muted { get { lock (gate) return target == 0; } }
    public void Pause(bool value) { lock (gate) paused = value; }
    public void Skip()
    {
        lock (gate)
        {
            if (now != null && retiring == null) { skip = true; if (!PhoneListening) paused = false; }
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
            keepHistory = s.PhoneEnabled;
            if (!keepHistory) ForgetHistory();
            WakeProducer();
            if (next != null && !s.Genres.Contains(next.Track.Genre))
            {
                next = null;
                Release(ref pending);
            }
            if (!s.Narrator || pending?.Host != s.Host || pending.ExplicitBanter != s.ExplicitBanter) Release(ref pending);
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
            now = next = retiring = null;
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
        lock (gate)
        {
            if (now == null) { now = song; intro = 1200; frame = 0; }
            else if (next == null) next = song;
        }
    }
    public void Narrate(Announcement speech)
    {
        lock (gate)
        {
            if (now?.Track.Seed == speech.From && next?.Track.Seed == speech.To)
            {
                Release(ref pending);
                pending = speech;
            }
            else Array.Clear(speech.Data);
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
            WakeProducer();
            frame = 0;
            live = pending;
            pending = null;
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
            // With no listener, freeze both decks. The producer can fill its
            // single next-track slot once and then waits for it to be consumed.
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
                history.Enqueue(new(block!, now.Track, frame, (int)now.Length, live != null));
                heldBytes += block!.Length;
                const int budget = Hz * PhoneLeadSeconds * 2 * sizeof(float);
                while (history.Count > 1 && heldBytes - history.Peek().Audio.Length >= budget)
                    heldBytes -= history.Dequeue().Audio.Length;
            }
            var remote = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(block.AsSpan());
            int end = offset + count;
            int wanted = AlignedSpan(now, pending == null ? 6 * Hz : pending.Data.Length + 2 * Hz);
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
