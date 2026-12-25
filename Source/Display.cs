using NAudio.Dsp;
using System.Windows;
using System.Windows.Media;

namespace Nightwave;

public sealed class LedClock : FrameworkElement
{
    static readonly int[] Mask = [63, 6, 91, 79, 102, 109, 125, 7, 127, 111];
    static readonly Rect[] Parts =
    [
        new(4,0,19,4), new(23,4,4,18), new(23,26,4,18), new(4,44,19,4),
        new(0,26,4,18), new(0,4,4,18), new(4,22,19,4)
    ];
    int seconds;
    public void Show(int n)
    {
        if (seconds == n) return;
        seconds = n;
        System.Windows.Automation.AutomationProperties.SetName(this, TimeSpan.FromSeconds(n).ToString(@"mm\:ss"));
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        var on = (Brush)FindResource("Mint");
        var off = (Brush)FindResource("Off");
        int[] digits = [seconds / 600 % 10, seconds / 60 % 10, seconds % 60 / 10, seconds % 10];
        int[] xs = [3, 39, 87, 123];
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 7; j++)
            {
                var r = Parts[j];
                r.Offset(xs[i], 0);
                dc.DrawRectangle((Mask[digits[i]] & 1 << j) != 0 ? on : off, null, r);
            }
        dc.DrawRectangle(on, null, new Rect(74, 12, 5, 5));
        dc.DrawRectangle(on, null, new Rect(74, 31, 5, 5));
    }
}

public sealed class Spectrum : FrameworkElement
{
    const int Count = 31;
    readonly float[] bands = new float[Count], peaks = new float[Count], pcm = new float[2048];
    readonly Complex[] fft = new Complex[2048];
    internal float[] Levels { get; } = new float[Count];
    internal void SampleWave(float[] wave)
    {
        for (int i = 0; i < wave.Length; i++) wave[i] = pcm[pcm.Length - (wave.Length - i) * 4];
    }
    internal void Show(Mixer bus, bool play)
    {
        if (!SystemParameters.ClientAreaAnimation) play = false;
        if (play)
        {
            bus.Capture(pcm);
            for (int i = 0; i < 2048; i++)
            {
                fft[i].X = pcm[i] * (float)FastFourierTransform.HannWindow(i, 2048);
                fft[i].Y = 0;
            }
            FastFourierTransform.FFT(true, 11, fft);
        }
        int start = 1;
        bool changed = false;
        for (int i = 0; i < Count; i++)
        {
            int end = Math.Max(start + 1, (int)Math.Round(Math.Pow(740, (i + 1.0) / Count)));
            float energy = 0;
            if (play)
                for (int k = start; k < end; k++) energy += fft[k].X * fft[k].X + fft[k].Y * fft[k].Y;
            float db = 10 * MathF.Log10(energy + 1e-10f);
            float v = Math.Clamp((db + 65f) / 45f, 0, 1) * 10;
            // The meter saturates early for readability. Give the visuals
            // another 16 dB of attack headroom for kicks and loud passages.
            Levels[i] = Math.Clamp((db + 65f) / 6.1f, 0, 10);
            float level = Math.Max(v, bands[i] - .76f);
            float peak = Math.Max(level, peaks[i] - .3f);
            changed |= (int)level != (int)bands[i] || (int)peak != (int)peaks[i];
            bands[i] = level; peaks[i] = peak;
            start = end;
        }
        if (changed) InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        Brush off = (Brush)FindResource("Off"), low = (Brush)FindResource("Sweep"), mid = (Brush)FindResource("Mint"), high = (Brush)FindResource("Amber");
        for (int i = 0; i < Count; i++)
        {
            for (int j = 0; j < 10; j++)
                dc.DrawRectangle(j >= (int)bands[i] ? off : j < 4 ? low : j < 8 ? mid : high, null, new Rect(i * 5, 30 - j * 3, 4, 2));
            if ((int)peaks[i] > 0) dc.DrawRectangle(high, null, new Rect(i * 5, 30 - (int)peaks[i] * 3, 4, 2));
        }
    }
}
