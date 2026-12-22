using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;

namespace Nightwave;

public partial class Player : Window
{
    internal readonly Radio Station;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(41) };
    WaveOutEvent? device;
    Tune? preview;
    bool adjusting, closing, canClose;
    int beforeMute = 45, lastUpdate;
    string? outputFailure;
    public Player()
    {
        Station = new Radio(Settings.Load());
        InitializeComponent();
        Volume.Value = Station.Options.Volume;
        VolumeText.Text = Station.Options.Volume + "%";
        timer.Tick += (_, _) => Tick();
        RefreshPreview();
        RefreshUI();
        timer.Start();
    }
    void RefreshPreview()
    {
        preview = null;
        try { preview = Song.Library().FirstOrDefault(t => Station.Options.Genres.Contains(t.Track.Genre)).Track; }
        catch (Exception e) { Paths.Log(e.Message); }
    }

    void Begin()
    {
        if (Station.Stopping || closing) return;
        try
        {
            if (device == null)
            {
                device = new WaveOutEvent { DesiredLatency = 160, NumberOfBuffers = 4 };
                device.PlaybackStopped += DeviceStopped;
                device.Init(Station.Bus.ToWaveProvider16());
                device.Play();
            }
            outputFailure = null;
            Station.Start();
        }
        catch (Exception err)
        {
            ReleaseDevice();
            outputFailure = "Audio output unavailable";
            Paths.Log(err.ToString());
        }
        RefreshUI();
    }
    void DeviceStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception == null) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (sender != device || closing) return;
            Paths.Log(e.Exception.ToString());
            outputFailure = "Reconnect audio and press Play";
            Station.Bus.Pause(true);
            ReleaseDevice();
        }));
    }
    void ReleaseDevice()
    {
        if (device == null) return;
        var old = device;
        device = null;
        old.PlaybackStopped -= DeviceStopped;
        try { old.Stop(); old.Dispose(); }
        catch (Exception err) { Paths.Log(err.Message); }
    }
    void Tick()
    {
        var state = Station.Bus.State;
        Bars.Show(Station.Bus, state.Now != null && !state.Paused);
        if (++lastUpdate % 4 == 0) RefreshUI();
    }
    static string Time(int n) => $"{n / 60:00}:{n % 60:00}";
    internal void RefreshUI()
    {
        var s = Station.Options;
        var bus = Station.Bus.State;
        var song = bus.Now;
        var t = song?.Track ?? preview;
        var running = Station.Running && !Station.Stopping;
        var hint = Station.Upcoming;
        var next = bus.Next?.Track ?? hint;
        bool onAir = running && song != null;
        Clock.Show(bus.Frame / Song.Hz);
        TitleLine.Text = t?.Title ?? (running ? next?.Title ?? "Tuning in" : "Nightwave Radio");
        TitleLine.ToolTip = TitleLine.Text;
        StyleName.Text = t != null ? $"{t.Genre}    {t.Bpm} BPM" : running ? next?.Genre ?? "Local radio" : "Private radio";
        Duration.Text = song == null ? "" : "/ " + Time((int)song.Length);
        FormatText.Text = t == null ? "" : "48 kHz    Stereo";
        PlayState.Text = outputFailure ?? (Station.Stopping ? "Stopping" : !running ? "Ready" :
            bus.Paused ? "Paused" : song == null ? "Tuning in" : bus.Mixing ? "Crossfading" : bus.Waiting ? "Extending track" :
            bus.Skip ? "Next when ready" : "On air");
        PlayState.Foreground = (Brush)FindResource(outputFailure != null ? "Alert" : bus.Paused ? "Amber" : "Mint");
        NextName.Text = Station.Fault ?? (next == null ? (running ? "Choosing next track" : "Press Play to start") :
            (bus.Next == null && Station.Status == "Writing a track" ? next.Genre : $"{next.Title}   /   {next.Genre}"));
        NextName.ToolTip = NextName.Text;
        NextState.Text = Station.Stopping ? "Stopping" : running ? Station.Status :
            preview != null ? "Saved track ready" : File.Exists(Paths.Ace) ? "Ready" : "Check local models";
        NextState.Foreground = (Brush)FindResource(Station.Fault != null ? "Alert" : Station.DesignFallback ? "Amber" : "Mint");
        NextState.ToolTip = Station.Fault != null ? "Check Settings > Local models and the station log." :
            Station.DesignFallback ? "Text model unavailable. Using a randomized genre prompt." : Station.Status;
        NarratorState.Text = !s.Narrator ? "Off" : bus.Speaking != null ? $"{bus.Speaking}   /   On air" :
            s.Host + "   /   " + (!string.IsNullOrEmpty(Station.VoiceState) ? Station.VoiceState : s.Male ? "Male" : "Female");
        NarratorState.Foreground = (Brush)FindResource(bus.Speaking != null ? "Amber" : "Text");
        Pool.Text = $"{s.Genres.Length} {(s.Genres.Length == 1 ? "genre" : "genres")} in rotation";
        adjusting = true;
        if (!Position.IsMouseCaptureWithin) Position.Value = song != null ? 1000d * bus.Frame / song.Frames : 0;
        adjusting = false;
        Position.IsEnabled = Restart.IsEnabled = onAir && !bus.Mixing;
        Pause.IsEnabled = running && !bus.Paused;
        Skip.IsEnabled = onAir && !bus.Mixing && !bus.Skip;
        Stop.IsEnabled = running;
        Play.IsEnabled = !Station.Stopping;
        OptionsButton.IsEnabled = !closing;
    }
    void PlayClick(object sender, RoutedEventArgs e) => Begin();
    void PauseClick(object sender, RoutedEventArgs e) { Station.Bus.Pause(true); RefreshUI(); }
    async void StopClick(object sender, RoutedEventArgs e)
    {
        if (Station.Stopping) return;
        var stopped = Station.Stop();
        RefreshUI();
        ReleaseDevice();
        await stopped;
        RefreshPreview();
        RefreshUI();
    }
    void RestartClick(object sender, RoutedEventArgs e) { Station.Bus.Seek(0); RefreshUI(); }
    void SkipClick(object sender, RoutedEventArgs e) { Station.Bus.Skip(); RefreshUI(); }
    void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int level = (int)Math.Round(e.NewValue);
        Station.Bus.Volume(level);
        Station.Options = Station.Options with { Volume = level };
        if (VolumeText == null || SoundIcon == null) return;
        VolumeText.Text = level + "%";
        SoundIcon.Data = Geometry.Parse(level == 0 ? "M13,5 L19,11 M13,11 L19,5" : "M13,5 Q16,8 13,11 M16,2 Q22,8 16,14");
    }
    void MuteClick(object sender, RoutedEventArgs e)
    {
        if (Volume.Value > 0) { beforeMute = (int)Volume.Value; Volume.Value = 0; }
        else Volume.Value = beforeMute;
    }
    void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!adjusting && Position.IsEnabled) Station.Bus.Seek(e.NewValue / 1000d);
    }
    void OptionsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OptionsWindow(Station.Options, Station.Fault != null) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Station.Update(dialog.Result);
            RefreshPreview();
            RefreshUI();
        }
    }
    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            if (Station.Running && !Station.Bus.State.Paused) PauseClick(sender, e); else Begin();
        }
        else if (e.Key == Key.N && Skip.IsEnabled) SkipClick(sender, e);
        else if (e.Key == Key.M) MuteClick(sender, e);
        else if (e.Key == Key.Home && Restart.IsEnabled) RestartClick(sender, e);
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) OpenSongs(sender, e);
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) OptionsClick(sender, e);
        else return;
        e.Handled = true;
    }
    void OpenSongs(object sender, RoutedEventArgs e) => App.Folder(Paths.Songs);
    void ExitClick(object sender, RoutedEventArgs e) => Close();
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject obj && !App.OnButton(obj)) DragMove();
    }
    async void ClosingPlayer(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        try { Station.Options.Save(); } catch (Exception ex) { Paths.Log(ex.Message); }
        Hide();
        timer.Stop();
        ReleaseDevice();
        if (Station.Stopping) { while (Station.Stopping) await Task.Delay(75); }
        else await Station.Stop();
        canClose = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
