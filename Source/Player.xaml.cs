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
    readonly PhoneServer phones;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(41) };
    WaveOutEvent? device;
    VisualWindow? visualWindow;
    double leftPanelWidth;
    long chatVersion;
    StudioMessage? post;
    bool adjusting, closing, canClose, editing;
    int beforeMute = 45, lastUpdate;
    string? outputFailure;
    public Player()
    {
        Station = new Radio(Settings.Load());
        phones = new PhoneServer(Station, async () => await Dispatcher.InvokeAsync(() =>
        {
            if (closing || Station.Stopping || !Station.Options.PhoneEnabled) return false;
            Begin(phoneOnly: true);
            return Station.Running && device != null;
        }), change => Dispatcher.InvokeAsync(() => SaveFromPhone(change)).Task);
        InitializeComponent();
        ApplySize();
        Volume.Value = Station.Options.Volume;
        VolumeText.Text = Station.Options.Volume + "%";
        timer.Tick += (_, _) => Tick();

        RefreshUI();
        timer.Start();
        Loaded += async (_, _) => await ConfigurePhone();
    }
    int SaveFromPhone(PhoneChange change)
    {
        if (closing || Station.Stopping || !Station.Options.PhoneEnabled) return 503;
        if (editing) return 409;
        int code = change.Apply(Station.Options, out var settings);
        if (code != 200) return code;
        try
        {
            settings.Save();
            Station.Update(settings);

            RefreshUI();
            return 200;
        }
        catch (Exception ex) { Paths.Log("Phone settings " + ex.Message); return 500; }
    }
    async Task ConfigurePhone()
    {
        try { await phones.Configure(!closing && Station.Options.PhoneEnabled); }
        catch (Exception e)
        {
            Paths.Log("Phone server " + e);
            if (!closing) MessageBox.Show(this, "Phone player unavailable.\n\n" + e.Message, "Nightwave");
        }
    }
    void ApplySize()
    {
        // Keep the original chassis, but size the type independently of the controls.
        bool compact = Station.Options.Compact;
        UpdatePanels();
        SizePost();
        ListenerName.FontSize = NameHint.FontSize = SendNote.FontSize = Note.FontSize = NoteHint.FontSize = compact ? 21 : 15;
        TextOptions.SetTextFormattingMode(Case, compact ? TextFormattingMode.Ideal : TextFormattingMode.Display);
        Wordmark.FontSize = compact ? 25 : 20;
        TitleLine.FontSize = compact ? 27 : 23;
        Duration.FontSize = StyleName.FontSize = compact ? 21 : 15;
        PlayState.FontSize = NextName.FontSize = NarratorState.FontSize = VolumeText.FontSize = compact ? 21 : 14;
        NextLabel.FontSize = HostLabel.FontSize = NextState.FontSize = Pool.FontSize = FormatText.FontSize = compact ? 20 : 13;
        LabelsColumn.Width = new GridLength(compact ? 94 : 72);
        VolumeText.Width = compact ? 56 : 41;
        NextState.MaxWidth = compact ? 172 : 192;
    }
    void SizePost()
    {
        var compact = Station.Options.Compact;
        OnAirName.FontSize = OnAirText.FontSize = compact ? 21 : 15;
        OnAirPost.Visibility = post == null ? Visibility.Collapsed : Visibility.Visible;
        OnAirPost.Measure(new Size(540, double.PositiveInfinity));
        Chassis.Height = 386 + (post == null ? 0 : Math.Ceiling(OnAirPost.DesiredSize.Height));
        Height = Chassis.Height * (compact ? .5 : 1);
    }
    internal void SwitchSize()
    {
        Station.Options = Station.Options with { Compact = !Station.Options.Compact };
        ApplySize();
        RefreshUI();
    }
    void Begin(bool phoneOnly = false)
    {
        if (Station.Stopping || closing) return;
        try
        {
            if (!phoneOnly) Station.Bus.HoldStation(false);
            if (device == null)
            {
                device = new WaveOutEvent { DesiredLatency = 160, NumberOfBuffers = 4 };
                device.PlaybackStopped += DeviceStopped;
                device.Init(Station.Bus.ToWaveProvider16());
                device.Play();
            }
            outputFailure = null;
            Station.Start(phoneOnly);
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
            phones.Disconnect();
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
        bool playing = !Station.Bus.StationPaused && state.Now != null && (Station.Bus.PhoneListening || (!state.Paused && !Station.Bus.Muted));
        var interval = TimeSpan.FromMilliseconds(playing ? 41 : 250);
        if (timer.Interval != interval) timer.Interval = interval;
        Bars.Show(Station.Bus, playing);
        visualWindow?.Push(Station.Options, Bars, playing && SystemParameters.ClientAreaAnimation,
            state.Now?.Track.Bpm ?? 0, state.Frame / (double)Song.Hz, state.Now?.Scene ?? 0);
        if (!playing || ++lastUpdate % 4 == 0) RefreshUI();
    }
    static string Time(int n) => $"{n / 60:00}:{n % 60:00}";
    internal void RefreshUI()
    {
        var s = Station.Options;
        var bus = Station.Bus.State;
        var song = bus.Now;
        var t = song?.Track;
        var current = t?.Listener?.OnAir;
        if (post != current)
        {
            post = current;
            OnAirName.Text = current?.Name ?? "";
            OnAirText.Text = current?.Text ?? "";
            SizePost();
        }
        var running = Station.Running && !Station.Stopping;
        var hint = Station.Upcoming;
        var next = bus.Next?.Track ?? hint;
        bool onAir = running && song != null;
        Clock.Show(bus.Frame / Song.Hz);
        TitleLine.Text = t?.Title ?? (running ? next?.Title ?? "Tuning in" : "Nightwave Radio");
        TitleLine.ToolTip = TitleLine.Text;
        StyleName.Text = t == null ? (running ? next?.Genre ?? "Local radio" : "Private radio") :
            s.Compact ? $"{t.Genre}  {t.Bpm} BPM" : $"{t.Genre}    {t.Bpm} BPM";
        StyleName.ToolTip = StyleName.Text;
        Duration.Text = song == null ? "" : "/ " + Time((int)song.Length);
        FormatText.Text = t == null ? "" : "48 kHz    Stereo";
        PlayState.Text = outputFailure ?? (Station.Stopping ? "Stopping" : !running ? "Ready" :
            Station.Bus.StationPaused ? "Paused" : Station.Bus.PhoneListening ? (bus.Paused || Station.Bus.Muted ? "Phone live" : "PC + phone") :
            bus.Paused ? "Paused" : Station.Bus.Muted ? "Muted" : song == null ? "Tuning in" : bus.Mixing ? "Crossfading" : bus.Waiting ? "Extending track" :
            bus.Skip ? "Next when ready" : "On air");
        PlayState.Foreground = (Brush)FindResource(outputFailure != null ? "Alert" : bus.Paused && !Station.Bus.PhoneListening ? "Amber" : "Mint");
        PlayState.ToolTip = PlayState.Text;
        string upcoming = next == null ? "" : s.Compact ? $"{next.Title} / {next.Genre}" : $"{next.Title}   /   {next.Genre}";
        NextName.Text = Station.Fault ?? Station.MusicSaveError ?? Station.VoiceSaveError ?? (next == null ? (running ? "Choosing next track" : "Press Play to start") :
            (bus.Next == null && Station.Status == "Writing a track" ? next.Genre : upcoming));
        NextName.ToolTip = NextName.Text;
        NextState.Text = Station.Stopping ? "Stopping" : running ? Station.QueueStatus :
            File.Exists(Paths.Ace) ? "Ready" : "Check local models";
        NextState.Foreground = (Brush)FindResource(Station.Fault != null ? "Alert" : Station.DesignFallback ? "Amber" : "Mint");
        NextState.ToolTip = Station.Fault != null ? "Check Settings > Local models and the station log." :
            Station.DesignFallback ? "Text model unavailable. Using a randomized genre prompt." : NextState.Text;
        if (s.Compact)
        {
            if (!running && !Station.Stopping) NextState.Text = File.Exists(Paths.Ace) ? "Ready" : "Set up ACE";
            else if (NextState.Text.StartsWith("Composing ")) NextState.Text = "Composing";
            else if (NextState.Text.StartsWith("Saving ")) NextState.Text = "Saving";
            if (next != null && NextName.Text == upcoming && (upcoming.Length > 30 || (bus.Next == null && upcoming.Length > 21)))
                NextName.Text = next.Title;
        }
        NarratorState.Text = !s.Narrator ? "Off" : bus.Speaking != null ? $"{bus.Speaking}   /   On air" :
            s.Host + "   /   " + (!string.IsNullOrEmpty(Station.VoiceState) ? Station.VoiceState : s.Male ? "Male" : "Female");
        NarratorState.Foreground = (Brush)FindResource(bus.Speaking != null ? "Amber" : "Text");
        Pool.Text = $"{s.Genres.Length} {(s.Genres.Length == 1 ? "genre" : "genres")} in rotation";
        adjusting = true;
        if (!Position.IsMouseCaptureWithin) Position.Value = song != null ? 1000d * bus.Frame / song.Frames : 0;
        adjusting = false;
        Position.IsEnabled = onAir && !bus.Mixing;
        Pause.IsEnabled = running && !Station.Bus.StationPaused && (!bus.Paused || (Station.Options.GuestKey.Length > 0 && Station.Bus.PhoneListening));
        Skip.IsEnabled = onAir && !bus.Mixing && !bus.Skip;
        Stop.IsEnabled = running;
        DownloadButton.Tag = song?.Download.Id;
        DownloadButton.IsEnabled = onAir && song!.Download.Audio != null;
        DownloadButton.ToolTip = song?.Download.Status switch
        {
            "Ready" => "Download " + t!.Title + " as MP3  (Ctrl+S)",
            "Encoding" => "Preparing MP3…",
            "Unavailable" => "MP3 unavailable. Check FFmpeg in Local models.",
            _ => "Play a song to download it"
        };
        if (Playlist.IsVisible) Playlist.Refresh(Station);
        if (ChatPanel.IsVisible) RefreshChat();
        Play.IsEnabled = !Station.Stopping;
        OptionsButton.IsEnabled = !closing;
        RefreshInbox();
    }
    void RefreshInbox()
    {
        if (NoteHint == null || SendNote == null) return;
        int n = Station.Inbox.Count;
        SendNote.IsEnabled = !closing && !string.IsNullOrWhiteSpace(Note.Text);
        NameHint.Visibility = ListenerName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteHint.Visibility = Note.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteHint.Text = n == 0 ? "Chat or request" :
            n == ListenerInbox.Capacity ? "Chat / requests full" : $"Chat  /  {n} queued";
    }
    void Mention(object sender, RoutedEventArgs e)
    {
        string name = Station.Options.Narrator ? Station.Options.Host : "DJ";
        if (!Note.Text.StartsWith('@') && !Note.Text.StartsWith('/'))
        {
            string addressed = "@" + name + " " + Note.Text;
            if (addressed.Length > Note.MaxLength)
            {
                MessageBox.Show(this, "Shorten your message to make room for the host's name.", "Nightwave");
                return;
            }
            Note.Text = addressed;
        }
        Note.Focus();
        Note.CaretIndex = Note.Text.Length;
    }
    void NoteChanged(object sender, RoutedEventArgs e) => RefreshInbox();
    void SendClick(object sender, RoutedEventArgs e)
    {
        if (!SendNote.IsEnabled) return;
        if (!StudioMessage.ValidName(ListenerName.Text))
        {
            MessageBox.Show(this, StudioMessage.NameHint, "Nightwave");
            ListenerName.Focus();
            return;
        }
        var message = StudioMessage.Create(Note.Text, ListenerName.Text);
        if (message != null && Station.Inbox.Post(message, message.ToStudio))
        {
            Note.Clear();
            if (ChatPanel.IsVisible)
            {
                RefreshChat();
                Conversation.ScrollToEnd();
                Note.Focus();
            }
            else Keyboard.ClearFocus();
        }
        else MessageBox.Show(this, Station.Inbox.Count >= ListenerInbox.Capacity
            ? "The request queue is full. You can still chat." : "Could not send your message. Please try again.", "Nightwave");
        RefreshInbox();
    }
    void PlayClick(object sender, RoutedEventArgs e) => Begin();
    void PauseClick(object sender, RoutedEventArgs e)
    {
        if (Station.Options.GuestKey.Length > 0) Station.Bus.HoldStation(true);
        else Station.Bus.Pause(true);
        RefreshUI();
    }
    async void StopClick(object sender, RoutedEventArgs e)
    {
        if (Station.Stopping) return;
        var stopped = Station.Stop();
        phones.Disconnect();
        RefreshUI();
        ReleaseDevice();
        await stopped;

        RefreshUI();
    }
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
    async void OptionsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OptionsWindow(Station.Options, Station.Fault != null) { Owner = this };
        editing = true;
        bool saved;
        try { saved = dialog.ShowDialog() == true; }
        finally { editing = false; }
        if (saved)
        {
            Station.Update(dialog.Result);

            RefreshUI();
            await ConfigurePhone();
        }
    }
    void Shortcut(object sender, KeyEventArgs e)
    {
        if (ListenerName.IsKeyboardFocusWithin || Note.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (ListenerName.IsKeyboardFocusWithin) Note.Focus();
                else SendClick(sender, e);
            }
            else if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); }
            return;
        }
        if (e.Key == Key.Space && (Playlist.IsKeyboardFocusWithin || ChatPanel.IsKeyboardFocusWithin)) return;
        if (e.Key == Key.Space)
        {
            if (Pause.IsEnabled) PauseClick(sender, e); else Begin();
        }
        else if (e.Key == Key.N && Skip.IsEnabled) SkipClick(sender, e);
        else if (e.Key == Key.V) ToggleVisual(sender, e);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.None) ToggleChat(sender, e);
        else if (e.Key == Key.Escape && Playlist.IsVisible && !ChatPanel.IsKeyboardFocusWithin) TogglePlaylist(sender, e);
        else if (e.Key == Key.Escape && ChatPanel.IsVisible) ToggleChat(sender, e);
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.None) TogglePlaylist(sender, e);
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && DownloadButton.IsEnabled)
            DownloadClick(sender, e);
        else if (e.Key == Key.M) MuteClick(sender, e);
        else if (e.Key == Key.Home && Position.IsEnabled) { Station.Bus.Seek(0); RefreshUI(); }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) SwitchSize();
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) OptionsClick(sender, e);
        else return;
        e.Handled = true;
    }
    void UpdatePanels(bool preferChat = false)
    {
        // Grow outwards from the player so that its buttons stay under the pointer.
        var area = SystemParameters.WorkArea;
        if (IsLoaded && !area.Contains(Left, Top))
            area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        bool position = IsLoaded && area.Contains(Left, Top);
        double deck = Station.Options.Compact ? 285 : 570;
        bool chat = ChatPanel.Visibility == Visibility.Visible;
        bool list = Playlist.Visibility == Visibility.Visible;
        if (position && chat && list && area.Width < deck + 500)
        {
            ChatPanel.Visibility = preferChat ? Visibility.Visible : Visibility.Collapsed;
            Playlist.Visibility = preferChat ? Visibility.Collapsed : Visibility.Visible;
            chat = preferChat;
            list = !preferChat;
        }
        int count = (chat ? 1 : 0) + (list ? 1 : 0);
        double panel = Station.Options.Compact ? 272 : 336;
        if (position && count > 0) panel = Math.Min(panel, Math.Floor((area.Width - deck) / count));
        panel = Math.Max(panel, 246);
        double oldLeft = leftPanelWidth;
        leftPanelWidth = chat ? panel : 0;
        ChatPanel.Width = Playlist.Width = panel;
        Width = deck + count * panel;
        if (position)
            Left = Math.Clamp(Left + oldLeft - leftPanelWidth, area.Left, Math.Max(area.Left, area.Right - Width));
        ChatButton.Background = (Brush)FindResource(chat ? "Sun" : "Key");
        PlaylistButton.Background = (Brush)FindResource(list ? "Sun" : "Key");
        if (list) Playlist.Refresh(Station);
        if (chat) RefreshChat();
    }

    void RefreshChat()
    {
        var history = Station.Inbox.Chat;
        int pending = Station.Inbox.Count;
        ChatCount.Text = pending > 0 ? $"{pending} queued" : "";
        long version = history.Revision;
        if (chatVersion == version) return;
        bool follow = Messages.Items.Count == 0 || Conversation.ScrollableHeight - Conversation.VerticalOffset < 12;
        chatVersion = version;
        var lines = history.Read(phone: false);
        Messages.ItemsSource = lines;
        ChatEmpty.Visibility = lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (follow) Conversation.ScrollToEnd();
    }

    void ToggleChat(object sender, RoutedEventArgs e)
    {
        ChatPanel.Visibility = ChatPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdatePanels(preferChat: true);
    }

    internal void TogglePlaylist(object sender, RoutedEventArgs e)
    {
        Playlist.Visibility = Playlist.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdatePanels();
    }
    async void DownloadClick(object sender, RoutedEventArgs e)
    {
        if (DownloadButton.Tag is Guid id) await PlaylistPanel.Save(this, Station.Bus, id);
    }
    void SpectrumClick(object sender, MouseButtonEventArgs e) => ToggleVisual(sender, e);
    void ToggleVisual(object sender, RoutedEventArgs e)
    {
        if (visualWindow != null) { visualWindow.Close(); return; }
        visualWindow = new VisualWindow { Owner = this };
        visualWindow.Closed += (_, _) => visualWindow = null;
        visualWindow.Show();
    }
    void ExitClick(object sender, RoutedEventArgs e) => Close();
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject obj || App.OnButton(obj)) return;
        if (e.ClickCount == 2) SwitchSize();
        else DragMove();
    }
    async void ClosingPlayer(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        try { Station.Options.Save(); } catch (Exception ex) { Paths.Log(ex.Message); }
        visualWindow?.Close();
        Hide();
        timer.Stop();
        await ConfigurePhone();
        ReleaseDevice();
        if (Station.Stopping) { while (Station.Stopping) await Task.Delay(75); }
        else await Station.Stop();
        canClose = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
