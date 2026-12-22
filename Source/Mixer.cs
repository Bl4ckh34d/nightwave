using NAudio.Wave;

namespace Nightwave;

internal record Announcement(int From, int To, string Host, float[] Data);
internal record View(Song? Now, Song? Next, int Frame, bool Paused, bool Mixing, bool Waiting, bool Skip, string? Speaking, bool HasBreak);

// One 48 kHz clock drives both decks and the mono voice. No model, file or UI work in Read.
internal sealed class Mixer : ISampleProvider
{
    const int Hz = Song.Hz;
    readonly object gate = new();
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Hz, 2);
    Song? now, next, retiring;
    Announcement? pending, live;
    int frame, lastFrame, fadeLength, elapsed, bridge, intro;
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
    public void Pause(bool value) { lock (gate) paused = value; }
    public void Skip()
    {
        lock (gate)
        {
            if (now != null && retiring == null) { skip = true; paused = false; }
        }
    }

    public void Seek(double portion)
    {
        lock (gate)
        {
            if (now == null || retiring != null || !double.IsFinite(portion)) return;
            frame = (int)(Math.Clamp(portion, 0, 1) * (now.Frames - Hz));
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
            if (next != null && !s.Genres.Contains(next.Track.Genre))
            {
                next = null;
                Release(ref pending);
            }
            if (!s.Narrator || pending?.Host != s.Host) Release(ref pending);
            if (!s.Narrator && live != null)
            {
                Release(ref live);
                bridge = Math.Min(bridge, elapsed + Hz);
                fadeLength = Math.Min(fadeLength, bridge);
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

    void StartFade(bool loop)
    {
        retiring = now!;
        lastFrame = frame;
        elapsed = 0;
        if (loop)
        {
            // Crossfade to an earlier passage if generation is running late.
            frame = Math.Max(Hz, retiring.Frames - 35 * Hz);
            fadeLength = Math.Min(4 * Hz, retiring.Frames - lastFrame);
            waiting = true;
        }
        else
        {
            now = next!;
            next = null;
            frame = 0;
            live = pending;
            pending = null;
            fadeLength = Math.Max(1, Math.Min(retiring.Frames - lastFrame, live != null ?
                live.Data.Length + Hz * 2 : (skip ? 2 : 6) * Hz));
            skip = waiting = false;
        }
        vocalFade = live != null;
        bridge = live != null ? live.Data.Length + Hz * 2 : fadeLength;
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
            if (paused || now == null)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }
            int end = offset + count;
            for (int i = offset; i + 1 < end; i += 2)
            {
                if (retiring == null)
                {
                    int remain = now.Frames - frame;
                    int wanted = pending == null ? 6 * Hz : pending.Data.Length + 2 * Hz;
                    if (next != null && (skip || waiting || remain <= wanted)) StartFade(false);
                    else if (next == null && remain <= 4 * Hz) StartFade(true);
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
                        float release = Math.Clamp((bridge - elapsed) / (1.1f * Hz), 0, 1);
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
                    if (++elapsed >= bridge) { retiring = null; Release(ref live); vocalFade = false; }
                }
                gain += (target - gain) * .0025f;
                float volume = gain;
                if (intro > 0) volume *= 1f - intro-- / 1200f;
                left = Limit(left); right = Limit(right);
                tap[tapPos] = (left + right) * .5f;
                tapPos = (tapPos + 1) & 2047;
                buffer[i] = left * volume;
                buffer[i + 1] = right * volume;
            }
            return count;
        }
    }
    bool vocalFade;
}
