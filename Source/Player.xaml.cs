using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Data;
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
    internal readonly GuestCredits Rewards=new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(41) };
    WaveOutEvent? device;
    internal VisualWindow? Visuals { get; private set; }
    internal readonly SideWindow Screen;
    internal readonly SideWindow ChatWindow, ListWindow, WordsWindow;
    internal bool ClosingStation => closing;
    bool positioning;
    long chatVersion;
    ChatHistory? history;
    internal void EnableChatHistory() => history = new(Station.Inbox);
    StudioMessage? post;
    QueueRow[] waitingPosts = [];
    bool adjusting, closing, canClose, editing;
    int lastUpdate;
    string? outputFailure;
    public Player()
    {
        Station = new Radio(Settings.Load());
        phones = new PhoneServer(Station, async () => await Dispatcher.InvokeAsync(() =>
        {
            if (closing || Station.Stopping || !Station.Options.PhoneEnabled) return false;
            Begin(phoneOnly: true);
            return Station.Running && device != null;
        }), change => Dispatcher.InvokeAsync(() => SaveFromPhone(change)).Task,
            ledger: Rewards, applyMode: change => Dispatcher.InvokeAsync(() => !closing && !editing && change()).Task);
        InitializeComponent();
        QueueRows.SizeChanged += (_,_) => { if (waitingPosts.Length != 0) SizePost(); };
        ChatWindow = new(this, ChatPanel, ChatButton, true, Station.Options.ChatWindow);
        ListWindow = new(this, Playlist, PlaylistButton, false, Station.Options.PlaylistWindow);
        WordsWindow = new(this, LyricsPanel, LyricsButton, false, Station.Options.LyricsWindow);
        Screen = new(this,null,VisualButton,false,Station.Options.VisualsWindow);
        Screen.IsVisibleChanged += (_,_) =>
        {
            if(Screen.IsVisible) Visuals??=new(Screen,this);
            else { Visuals?.Dispose(); Visuals=null; }
        };
        ValidatePanelLinks();
        ListenerName.LostKeyboardFocus += (_,_) => CompleteName();
        FloatName.LostKeyboardFocus += (_,_) => CompleteName();
        FloatNote.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBox.Text))
            { Source = Note, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        Note.ToolTip = FloatNote.ToolTip = "Everyone can read chat. Enter sends. Shift+Enter adds a line. Use 'Lyrics:' followed by up to 3,500 characters.";
        FloatName.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBox.Text))
            { Source = ListenerName, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        LocationChanged += (_, _) => { CloseRotation(); FollowPanels(); };
        Deactivated += (_,_) => { CloseRotation(); AudienceTip.IsOpen=false; };
        PreviewMouseDown += (_,_) => { if (!Pool.IsMouseOver && !RotationCard.IsMouseOver) CloseRotation(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Normal) ArrangePanels(); };
        ApplySize();
        Volume.Value = Station.Options.Volume;
        ShowVolume(Station.Options.Volume);
        timer.Tick += (_, _) => Tick();

        RefreshUI();
        timer.Start();
        Loaded += async (_, _) =>
        {
            // The owner must be visible before showing the saved panel group.
            if (!ChatWindow.IsVisible) ChatWindow.Toggle();
            if (!ListWindow.IsVisible) ListWindow.Toggle();
            if (Station.Bus.ResumeDesktop && Station.Bus.Production.Now!=null) Begin();
            await ConfigurePhone();
        };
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
        Width = compact ? 285 : 570;
        foreach(var window in Panels) window.MatchHeader();
        SizePost();
        ListenerName.FontSize = NameHint.FontSize = SendNote.FontSize = Note.FontSize = NoteHint.FontSize = compact ? 21 : 15;
        TextOptions.SetTextFormattingMode(Case, compact ? TextFormattingMode.Ideal : TextFormattingMode.Display);
        SetLabel.FontSize = compact ? 21 : 17;
        Wordmark.FontSize = compact ? 25 : 20;
        AceCredit.FontSize = compact ? 20 : 14;
        ListenerCount.FontSize = compact ? 21 : 14;
        TitleLine.FontSize = compact ? 27 : 23;
        Duration.FontSize = StyleName.FontSize = compact ? 21 : 15;
        PlayState.FontSize = NextName.FontSize = NarratorState.FontSize = compact ? 21 : 14;
        NextLabel.FontSize = HostLabel.FontSize = NextState.FontSize = TempoReading.FontSize = Pool.FontSize = FormatText.FontSize = compact ? 20 : 13;
        LabelsColumn.Width = new GridLength(compact ? 94 : 72);
        NextState.MaxWidth = compact ? 172 : 192;
    }
    void SizePost()
    {
        var compact = Station.Options.Compact;
        OnAirName.FontSize = OnAirText.FontSize = compact ? 21 : 15;
        CurrentMessage.Visibility = post == null ? Visibility.Collapsed : Visibility.Visible;
        QueueScroll.Visibility = waitingPosts.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OnAirPost.Visibility = post == null && waitingPosts.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        QueueRows.FontSize = compact ? 20 : 14;
        QueueScroll.MaxHeight = compact ? 150 : 107;
        // A new message may arrive before the parent has remeasured its old
        // content. Measure the actual text, then reserve up to five full lines.
        OnAirText.LineHeight = compact ? 28 : 21;
        var available = new Size(517, double.PositiveInfinity);
        OnAirText.Measure(available);
        OnAirName.Measure(available);
        OnAirScroll.Height = Math.Min(OnAirText.LineHeight * 5, Math.Ceiling(OnAirText.DesiredSize.Height));
        QueueScroll.Measure(available);
        double extra = post == null ? 0 : 2 + Math.Ceiling(OnAirName.DesiredSize.Height) + OnAirScroll.Height;
        if (waitingPosts.Length != 0) extra += Math.Min(QueueScroll.MaxHeight, Math.Ceiling(QueueScroll.DesiredSize.Height));
        Chassis.Height = 386 + (ComposerRow.Height-42) + (extra <= 0 ? 0 : 20 + extra);
        Height = Chassis.Height * (compact ? .5 : 1);
        ArrangePanels();
    }
    internal void SwitchSize()
    {
        Station.Options = Station.Options with { Compact = !Station.Options.Compact };
        ApplySize();
        RefreshUI();
    }
    internal void PrepareOutput(bool phoneOnly)
    {
        if (phoneOnly) return;
        // Only an explicit Play on the PC requests sound on its speakers.
        if (Station.Bus.Muted) Volume.Value = Station.Options.RestoreVolume;
        Station.Bus.HoldStation(false);
    }
    void Begin(bool phoneOnly = false)
    {
        if (Station.Stopping || closing) return;
        try
        {
            PrepareOutput(phoneOnly);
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
        history?.Checkpoint();
        var state = Station.Bus.State;
        bool playing = !Station.Bus.StationPaused && state.Now != null && (Station.Bus.PhoneListening || (!state.Paused && !Station.Bus.Muted));
        bool detailed = Visuals != null && SystemParameters.ClientAreaAnimation;
        var interval = TimeSpan.FromMilliseconds(playing ? (detailed ? 20 : 41) : 250);
        if (timer.Interval != interval) timer.Interval = interval;
        Bars.Show(Station.Bus, playing);
        Visuals?.Push(Station.Options, Bars, playing && SystemParameters.ClientAreaAnimation,
            state.Now?.Download.MeasuredBpm is >0 and int bpm ? bpm : state.Now?.Track.Bpm ?? 0, state.Frame / (double)Song.Hz, state.Now?.Scene ?? 0);
        if (!playing || ++lastUpdate % (detailed ? 8 : 4) == 0) RefreshUI();
    }
    static string Time(int n) => $"{n / 60:00}:{n % 60:00}";
    bool rotationPinned;
    string[]? rotationSource;
    async void PoolEnter(object sender, MouseEventArgs e)
    {
        await Task.Delay(200);
        if (!closing && Pool.IsMouseOver && IsVisible && !RotationPopup.IsOpen) ShowRotation(false);
    }
    async void PoolLeave(object sender, MouseEventArgs e)
    {
        await Task.Delay(260);
        if (!rotationPinned && !Pool.IsMouseOver && !RotationCard.IsMouseOver) CloseRotation();
    }
    void PinRotation(object sender, MouseButtonEventArgs e)=>rotationPinned=true;
    void PoolClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled=true;
        if (rotationPinned) CloseRotation();
        else ShowRotation(true);
    }
    void PoolKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { e.Handled=true; ShowRotation(true); }
    }
    void RotationKey(object sender, KeyEventArgs e)
    {
        if (e.Key==Key.Escape) { e.Handled=true; CloseRotation(); Pool.Focus(); }
    }
    void ShowRotation(bool pin)
    {
        rotationPinned=pin;
        if (!RotationPopup.IsOpen)
        {
            RefreshRotation();
            RotationPopup.IsOpen=true;
        }
        if (pin) RotationNames.Focus();
    }
    void CloseRotationClick(object sender, RoutedEventArgs e)=>CloseRotation();
    void CloseRotation()
    {
        rotationPinned=false;
        RotationPopup.IsOpen=false;
    }
    internal void RefreshRotation()
    {
        var now=Station.Bus.State.Now;
        rotationSource=SetStyles.Rotation(Station.Options,now?.Track,now?.Download.Live==true);
        RotationTitle.Text=Pool.Text;
        var genres=rotationSource.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        RotationNames.ItemsSource=genres;
        if (genres.Length>0) RotationNames.ScrollIntoView(genres[0]);
    }
    ListenerRow[] lastAudience=[];
    async void AudienceEnter(object sender,MouseEventArgs e)
    {
        await Task.Delay(200);
        if(!closing && IsVisible && Audience.IsMouseOver) OpenAudience();
    }
    async void AudienceLeave(object sender,MouseEventArgs e)
    {
        await Task.Delay(300);
        if(!Audience.IsMouseOver && !AudienceCard.IsMouseOver)
            AudienceTip.IsOpen=false;
    }
    void AudienceClick(object sender,MouseButtonEventArgs e)
    {
        e.Handled=true;
        OpenAudience();
    }
    void OpenAudience()
    {
        CloseRotation();
        ShowAudience();
        AudienceTip.IsOpen=true;
    }
    void AudienceKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape) { AudienceTip.IsOpen=false; e.Handled=true; Audience.Focus(); }
        else if(sender==Audience && e.Key is Key.Return or Key.Space)
        {
            e.Handled=true;
            OpenAudience();
            AudienceCard.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }
    internal void ShowAudience()
    {
        var rows=phones.Roster();
        if(AudienceNames.Children.Count!=0 && lastAudience.SequenceEqual(rows)) return;
        lastAudience=rows;
        AudienceNames.Children.Clear();
        if(rows.Length==0) AudienceNames.Children.Add(new TextBlock{Text="No active listeners"});
        foreach(var row in rows)
        {
            var line=new DockPanel {MinHeight=26};
            if(row.Reward is Guid ticket)
            {
                var grant=new Button {Content="+10",Height=32,Padding=new Thickness(6,0,6,0),
                    Foreground=(Brush)FindResource("Mint"),IsEnabled=row.Balance<GuestCredits.Limit,
                    ToolTip=$"Give {row.Name} 10 credits (max {GuestCredits.Limit})",Focusable=true};
                System.Windows.Automation.AutomationProperties.SetName(grant,$"Give {row.Name} 10 credits");
                DockPanel.SetDock(grant,Dock.Right);
                grant.Click+=(_,_)=>{phones.Reward(ticket); ShowAudience();};
                line.Children.Add(grant);
                var balance=new TextBlock {Text=row.Balance.ToString(),Foreground=(Brush)FindResource("Soft"),
                    FontSize=13,Margin=new Thickness(10,0,6,0),VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(balance,Dock.Right);
                line.Children.Add(balance);
            }
            line.Children.Add(new TextBlock { Text=row.Name, FontSize=14, TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Center });
            AudienceNames.Children.Add(line);
        }
    }
    void ShowSetForm()
    {
        AudienceTip.IsOpen=false;
        CloseRotation();
        SetGenre.Text=SetStyles.Initial(Station.Options.SetPreset)??"";
        GenreMatches.Visibility=Visibility.Collapsed;
        TempoInput.Clear();
        TempoHint.Text="Leave genre or BPM blank for Auto. Your genre is saved in Settings.";
        TempoPopup.IsOpen=true;
        SetGenre.Focus();
        SetGenre.SelectAll();
    }
    void GenreChanged(object sender,TextChangedEventArgs e)
    {
        if(GenreMatches==null || !TempoPopup.IsOpen) return;
        string text=SetGenre.Text.Trim();
        string[] matches=text.Length==0 ? [] : Genre.All.Select(g=>g.Name)
            .Where(name=>name.Contains(text,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(name=>name.StartsWith(text,StringComparison.OrdinalIgnoreCase))
            .ThenBy(name=>name,StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
        GenreMatches.ItemsSource=matches;
        GenreMatches.Visibility=matches.Length==0 || matches.Length==1 && matches[0].Equals(text,StringComparison.OrdinalIgnoreCase)
            ? Visibility.Collapsed : Visibility.Visible;
    }
    void SelectGenre(object sender,SelectionChangedEventArgs e)
    {
        if(GenreMatches.SelectedItem is not string selected) return;
        SetGenre.Text=selected;
        GenreMatches.Visibility=Visibility.Collapsed;
        TempoInput.Focus();
    }
    void TempoKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape) { e.Handled=true; CancelSetClick(sender,e); }
        else if(e.Key==Key.Down && SetGenre.IsKeyboardFocused && GenreMatches.IsVisible)
        { e.Handled=true; GenreMatches.SelectedIndex=0; }
        else if(e.Key==Key.Return && (TempoInput.IsKeyboardFocused || SetWish.IsKeyboardFocused))
        { e.Handled=true; TempoApply(sender,e); }
    }
    void CancelSetClick(object sender,RoutedEventArgs e)
    {
        TempoPopup.IsOpen=false;
        SetButton.Focus();
    }
    void TempoApply(object sender,RoutedEventArgs e)
    {
        if(!TempoPopup.IsOpen || editing || closing) return;
        int bpm=0;
        if(TempoInput.Text.Trim().Length!=0 && (!int.TryParse(TempoInput.Text,out bpm) || bpm==0 || !Tempo.Valid(bpm)))
        { TempoHint.Text="Enter 45–240 BPM or leave it blank for Auto."; TempoInput.Focus(); TempoInput.SelectAll(); return; }
        string genre=SetGenre.Text.Trim();
        if(genre.Length!=0 && Genre.Resolve(genre)==null)
        { TempoHint.Text="Choose a listed genre or leave it blank for Auto."; SetGenre.Focus(); return; }
        if(!Station.StartOwnerSet(bpm,genre,SetWish.Text.Trim(),Station.Names.ListeningName(StudioChat.Desktop)))
        { TempoHint.Text="Couldn’t start the set. Check the station and try again."; return; }
        SetWish.Clear();
        CancelSetClick(sender,e);
        RefreshUI();
    }
    internal void RefreshUI()
    {
        var s = Station.Options;
        var bus = Station.Bus.State;
        var song = bus.Now;
        var t = song?.Track;
        var current = bus.Comment ?? t?.Listener?.OnAir;
        var waiting = Station.StudioQueue();
        bool newPost = post != current;
        if (newPost)
        {
            post = current;
            OnAirName.Text = current?.Name ?? "";
            OnAirText.Text = current?.Text ?? "";
            OnAirScroll.ScrollToTop();
        }
        bool changed = !waitingPosts.SequenceEqual(waiting);
        if (changed)
        {
            waitingPosts = waiting;
            QueueRows.ItemsSource = waiting;
        }
        if (newPost || changed) SizePost();
        var running = Station.Running && !Station.Stopping;
        var hint = Station.Upcoming;
        var next = bus.Next?.Track ?? hint;
        bool onAir = running && song != null;
        SetButton.IsEnabled = !Station.Stopping;
        SetDot.Fill = (Brush)FindResource(s.LiveSet ? "Mint" : "Soft");
        string action=s.LiveSet ? "End live set" : Station.Bus.CanContinueSet ? "Continue this set" : "Start a live set";
        SetButton.ToolTip=action;
        System.Windows.Automation.AutomationProperties.SetName(SetButton,action);
        int audience = Station.Listeners;
        ListenerCount.Text = audience + (audience == 1 ? " listener" : " listeners");
        if (AudienceTip?.IsOpen==true) ShowAudience();
        int heard=song?.Download.MeasuredBpm??0;
        TempoReading.Text=heard>0 ? $"{heard} BPM" : song!=null ? "? BPM" : "BPM";
        TempoReading.ToolTip=(heard>0 ? $"Measured at {heard} BPM." : "No stable beat detected.")+
            (s.EffectiveBpm>0 ? $" Set target {s.EffectiveBpm} BPM." : "");
        Clock.Show(bus.Frame / Song.Hz);
        TitleLine.Text = t?.Title ?? (running ? next?.Title ?? "Tuning in" : "Nightwave Radio");
        TitleLine.ToolTip = TitleLine.Text;
        StyleName.Text = t == null ? (running ? next?.Genre ?? "Local radio" : "Private radio") :
            t.Genre;
        StyleName.ToolTip = StyleName.Text;
        Duration.Text = song == null ? "" : "/ " + Time((int)song.Length);
        FormatText.Text = t == null ? "" : "48 kHz    Stereo";
        PlayState.Text = outputFailure ?? (Station.Stopping ? "Stopping" : !running ? "Ready" :
            Station.Bus.StationPaused ? "Paused" : !Station.Bus.PhoneListening && bus.Paused ? "Paused" :
            !Station.Bus.PhoneListening && Station.Bus.Muted ? "Muted" :
            song == null ? Station.FirstTrackStatus : Station.Bus.PhoneListening ? (bus.Paused || Station.Bus.Muted ? "Phone live" : "PC + phone") :
            bus.Mixing ? "Crossfading" : bus.Waiting ? "Extending track" :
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
        var genres=SetStyles.Rotation(s,t,song?.Download.Live==true);
        Pool.Text = $"{genres.Length} {(genres.Length == 1 ? "genre" : "genres")} in rotation";
        if (RotationPopup.IsOpen && rotationSource!=genres) RefreshRotation();
        adjusting = true;
        if (!Position.IsMouseCaptureWithin) Position.Value = song != null ? 1000d * bus.Frame / song.Frames : 0;
        adjusting = false;
        Position.IsEnabled = onAir && !bus.Mixing && song?.Deck==null;
        Pause.IsEnabled = running && !Station.Bus.StationPaused && (!bus.Paused || (Station.Options.GuestKey.Length > 0 && Station.Bus.PhoneListening));
        Skip.IsEnabled = onAir && Station.Bus.CanSkip();
        Skip.ToolTip = s.LiveSet || song?.Deck!=null ? "Next is disabled during live sets" : "Next track  (N)";
        Stop.IsEnabled = running || song!=null && !Station.Stopping;
        DownloadButton.Tag = song?.Download.Id;
        string? download = Station.DownloadStatus(song?.Download);
        DownloadButton.IsEnabled = onAir && download == "Ready";
        DownloadButton.ToolTip = download switch
        {
            "Ready" => "Download " + t!.Title + " as MP3  (Ctrl+S)",
            "Encoding" => "Preparing MP3…",
            "Live mix" => "The finished set will appear in the playlist.",
            "Off" => "Music downloads are off for this track.",
            "Unavailable" => "MP3 unavailable. Check FFmpeg in Local models.",
            _ => "Play a song to download it"
        };
        if (WordsWindow.IsVisible) RefreshLyrics(song);
        LyricsButton.ToolTip = song?.Download.Lyrics != null ? "Show lyrics  (Y)" : "Lyrics  (Y)";
        if (Playlist.IsVisible) Playlist.Refresh(Station);
        if (ChatPanel.IsVisible) RefreshChat();
        Play.IsEnabled = !Station.Stopping;
        Play.ToolTip = Station.Bus.Muted ? "Unmute and play on this PC  (Space)" : "Play  (Space)";
        OptionsButton.IsEnabled = !closing;
        RefreshInbox();
    }
    void ShortlistClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QueueRow { ShortlistId: Guid request } })
            Station.Inbox.Promote(null,request);
        RefreshUI();
    }
    void RefreshInbox()
    {
        if (NoteHint == null || SendNote == null) return;
        int n = Station.Inbox.Count;
        FloatSend.IsEnabled = SendNote.IsEnabled = !closing && !string.IsNullOrWhiteSpace(Note.Text);
        FloatNameHint.Visibility = NameHint.Visibility = ListenerName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FloatNoteHint.Visibility = NoteHint.Visibility = Note.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteHint.Text = n == 0 ? "Chat or request" :
            n == ListenerInbox.Capacity ? "Chat / requests full" : $"Studio  /  {n} queued";
    }
    void Mention(object sender, RoutedEventArgs e)
    {
        var input = Window.GetWindow((DependencyObject)sender) == ChatWindow ? FloatNote : Note;
        string name = Station.Options.Narrator ? Station.Options.Host : "DJ";
        if (!Note.Text.StartsWith('@') && !Note.Text.StartsWith('/'))
        {
            string addressed = "@" + name + " " + Note.Text;
            if (addressed.ReplaceLineEndings("\n").Length > StudioMessage.TextLimit)
            {
                MessageBox.Show(this, "Shorten your message to make room for the host's name.", "Nightwave");
                return;
            }
            Note.Text = addressed;
        }
        input.Focus();
        input.CaretIndex = input.Text.Length;
    }
    void NoteChanged(object sender, RoutedEventArgs e)
    {
        if(sender==Note && Note!=null && ComposerRow!=null)
        {
            string text=Note.Text.ReplaceLineEndings("\n");
            bool expand=text.Length>48 || text.Contains('\n');
            DraftStatus.Text=expand ? $"{text.Length:N0} / {StudioMessage.TextLimit:N0}   Shift+Enter for a line" : "Visible to listeners";
            double height=expand?126:42;
            if(ComposerRow.Height!=height)
            {
                ComposerRow.Height=height;
                Note.Height=height-4;
                SizePost();
            }
        }
        if (sender == ListenerName && ListenerName != null)
        {
            if (string.IsNullOrWhiteSpace(ListenerName.Text)) Station.Names.Release(StudioChat.Desktop);
            else if (StudioMessage.ValidName(ListenerName.Text)) Station.Names.Claim(StudioChat.Desktop,ListenerName.Text);
        }
        RefreshInbox();
    }

    bool CompleteName(bool sending = false)
    {
        string requested = ListenerName.Text;
        if (!sending && string.IsNullOrWhiteSpace(requested)) return true;
        if (Station.Names.Claim(StudioChat.Desktop,requested) is not { } assigned) return false;
        if (requested != assigned) ListenerName.Text = assigned;
        ListenerName.ToolTip = FloatName.ToolTip = "Chat name: " + assigned;
        return true;
    }
    void SendClick(object sender, RoutedEventArgs e)
    {
        if (!SendNote.IsEnabled) return;
        bool separate = Window.GetWindow((DependencyObject)sender) == ChatWindow && FloatingInput.IsVisible;
        if (StudioMessage.LengthError(Note.Text) is { } error)
        {
            MessageBox.Show(this,error,"Nightwave");
            (separate ? FloatNote : Note).Focus();
            return;
        }
        if (!StudioMessage.ValidName(ListenerName.Text))
        {
            MessageBox.Show(this, StudioMessage.NameHint, "Nightwave");
            (separate ? FloatName : ListenerName).Focus();
            return;
        }
        if (!CompleteName(sending:true))
        {
            MessageBox.Show(this, "No chat names available right now. Try again shortly.", "Nightwave");
            return;
        }
        var message = StudioMessage.Create(Note.Text, ListenerName.Text);
        if (message?.Name.Length == 0) return;
        if(message!=null && SetControl.Command(message.Text) is bool liveSet)
        {
            if(Station.Options.LiveSet==liveSet || Station.SwitchSet(liveSet)) { Note.Clear(); RefreshUI(); }
            else MessageBox.Show(this,"Could not change live set mode.","Nightwave");
            return;
        }
        if (message != null && Station.Inbox.Post(message, message.ToStudio, owner:true))
        {
            Note.Clear();
            if (ChatPanel.IsVisible)
            {
                RefreshChat();
                Conversation.ScrollToEnd();
                (separate ? FloatNote : Note).Focus();
            }
            else Keyboard.ClearFocus();
        }
        else MessageBox.Show(this, Station.Inbox.Count >= ListenerInbox.Capacity
            ? "The request queue is full. You can still chat." : "You can queue two studio requests at a time. Regular chat stays open.", "Nightwave");
        RefreshInbox();
    }
    void SetClick(object sender, RoutedEventArgs e)
    {
        if(editing || closing) return;
        if(!Station.Options.LiveSet && !Station.Bus.CanContinueSet) { ShowSetForm(); return; }
        if (!Station.SwitchSet(!Station.Options.LiveSet))
            MessageBox.Show(this,"Could not change live set mode.","Nightwave");
        RefreshUI();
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
        Station.StoppedByUser = true;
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
        Station.Options = Station.Options with { Volume = level, RestoreVolume = level > 0 ? level : Station.Options.RestoreVolume };
        ShowVolume(level);
    }
    void ShowVolume(int level)
    {
        if (Volume == null || SoundIcon == null) return;
        Volume.ToolTip = $"Volume {level}%";
        SoundIcon.Data = Geometry.Parse(level == 0 ? "M13,5 L19,11 M13,11 L19,5" : "M13,5 Q16,8 13,11 M16,2 Q22,8 16,14");
    }
    void MuteClick(object sender, RoutedEventArgs e)
    {
        Volume.Value = Volume.Value > 0 ? 0 : Station.Options.RestoreVolume;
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
    internal void Shortcut(object sender, KeyEventArgs e)
    {
        if (sender==Screen && (e.Key==Key.F11 || Screen.Fullscreen && e.Key is Key.Escape or Key.V))
        {
            Visuals?.ToggleFull();
            e.Handled=true;
            return;
        }
        if (TempoPopup.IsOpen || AudienceCard.IsKeyboardFocusWithin || Audience.IsKeyboardFocused && e.Key is Key.Enter or Key.Space) return;
        if (AudienceTip.IsOpen && e.Key==Key.Escape) { AudienceTip.IsOpen=false; e.Handled=true; return; }
        if (RotationPopup.IsOpen && e.Key==Key.Escape) { RotationKey(sender,e); return; }
        if (RotationCard.IsKeyboardFocusWithin || Pool.IsKeyboardFocused && e.Key is Key.Enter or Key.Space) return;
        if (LyricsScroll.IsKeyboardFocusWithin && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (ListenerName.IsKeyboardFocusWithin || Note.IsKeyboardFocusWithin ||
            FloatName.IsKeyboardFocusWithin || FloatNote.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Enter)
            {
                if ((Note.IsKeyboardFocusWithin || FloatNote.IsKeyboardFocusWithin) &&
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
                e.Handled = true;
                if (FloatName.IsKeyboardFocusWithin) FloatNote.Focus();
                else if (ListenerName.IsKeyboardFocusWithin) Note.Focus();
                else SendClick(sender, e);
            }
            else if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); }
            return;
        }
        if (e.Key == Key.Space && sender is SideWindow) return;
        if (e.Key == Key.Space)
        {
            if (Pause.IsEnabled && (!Station.Bus.Muted || Station.Bus.PhoneListening)) PauseClick(sender, e); else Begin();
        }
        else if (e.Key == Key.N && Skip.IsEnabled) SkipClick(sender, e);
        else if (e.Key == Key.V) ToggleVisual(sender, e);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.None) ToggleChat(sender, e);
        else if (e.Key == Key.Escape && sender is SideWindow panel) panel.Toggle();
        else if (e.Key == Key.Escape && WordsWindow.IsVisible) WordsWindow.Toggle();
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.None) WordsWindow.Toggle();
        else if (e.Key == Key.Escape && Playlist.IsVisible) TogglePlaylist(sender, e);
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
    internal async Task ClearHistory()
    {
        if (MessageBox.Show(ChatWindow, "Clear chat history and Mara’s listener memories for everyone? Pending studio requests will stay in the queue.",
            "Nightwave", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Station.Inbox.Chat.Clear();
        Station.Inbox.Mara.Clear();
        RefreshChat();
        if (history != null) await history.Flush();
    }

    void RefreshChat()
    {
        var history = Station.Inbox.Chat;
        int pending = Station.Inbox.Count;
        ChatWindow.Detail.Text = pending > 0 ? $"{pending} queued" : "";
        long version = history.Revision;
        if (chatVersion == version) return;
        bool follow = Messages.Items.Count == 0 || Conversation.ScrollableHeight - Conversation.VerticalOffset < 12;
        chatVersion = version;
        var lines = history.Read(phone: false);
        Messages.ItemsSource = lines;
        ChatEmpty.Visibility = lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (follow) Conversation.ScrollToEnd();
    }

    void ToggleLyrics(object sender, RoutedEventArgs e) => WordsWindow.Toggle();

    Guid? displayedLyrics;
    void RefreshLyrics(Song? song)
    {
        if (displayedLyrics == song?.Download.Id && LyricLines.Blocks.Count != 0) return;
        displayedLyrics = song?.Download.Id;
        LyricsTitle.Text = song?.Track.Title ?? "No song playing";
        LyricLines.Blocks.Clear();
        var lines=LyricSheet.Parse(song?.Download.Lyrics);
        if (lines.Length==0)
        {
            var hint=Add(false,true);
            hint.Inlines.Add(song == null ? "Lyrics will appear when a vocal track starts." :
                song.Track.Vocals ? "No lyrics saved for this recording." : "Instrumental");
        }
        foreach (var line in lines)
        {
            var block=Add(line.Section,false);
            foreach (var span in line.Runs)
            {
                var run=new System.Windows.Documents.Run(span.Text);
                bool Has(int flag) => (span.Style & flag)!=0;
                if (Has(LyricSheet.Bold)) run.FontWeight=FontWeights.Bold;
                if (Has(LyricSheet.Italic)) run.FontStyle=FontStyles.Italic;
                if (Has(LyricSheet.Mark)) run.Foreground=(Brush)FindResource("Amber");
                if (Has(LyricSheet.Small)) run.FontSize=13;
                if (Has(LyricSheet.Underline | LyricSheet.Strike))
                {
                    var decorations=new TextDecorationCollection();
                    if (Has(LyricSheet.Underline)) decorations.Add(TextDecorations.Underline[0]);
                    if (Has(LyricSheet.Strike)) decorations.Add(TextDecorations.Strikethrough[0]);
                    run.TextDecorations=decorations;
                }
                block.Inlines.Add(run);
            }
        }
        LyricsScroll.Selection.Select(LyricLines.ContentStart,LyricLines.ContentStart);
        LyricsScroll.ScrollToHome();

        System.Windows.Documents.Paragraph Add(bool tag, bool hint)
        {
            var block=new System.Windows.Documents.Paragraph
            {
                FontSize = tag ? 14 : 16,
                Foreground = (Brush)FindResource(tag ? "Amber" : hint ? "Soft" : "Text"),
                Margin = new Thickness(0,tag || hint ? 11 : 3,0,tag ? 2 : 0),
                FontWeight = tag ? FontWeights.SemiBold : FontWeights.Normal
            };
            LyricLines.Blocks.Add(block);
            return block;
        }
    }

    void ToggleChat(object sender, RoutedEventArgs e) => ChatWindow.Toggle();
    internal void TogglePlaylist(object sender, RoutedEventArgs e) => ListWindow.Toggle();
    async void DownloadClick(object sender, RoutedEventArgs e)
    {
        if (DownloadButton.Tag is Guid id) await PlaylistPanel.Save(this, Station, id);
    }
    void SpectrumClick(object sender, MouseButtonEventArgs e) => ToggleVisual(sender, e);
    void ToggleVisual(object sender, RoutedEventArgs e)
    {
        Screen.Toggle();
    }
    void OpenAceCredit(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://acemusic.ai") { UseShellExecute = true }); }
        catch (Exception) { MessageBox.Show(this,"Visit https://acemusic.ai in your browser.", "ACE Music"); }
    }
    void ExitClick(object sender, RoutedEventArgs e) => Close();
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject obj || App.OnButton(obj)) return;
        if (e.ClickCount == 2) SwitchSize();
        else BeginDrag(this, (UIElement)sender, e);
    }
    async void ClosingPlayer(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        Station.Options = Station.Options with { ChatWindow = ChatWindow.Placement, PlaylistWindow = ListWindow.Placement, LyricsWindow = WordsWindow.Placement,
            VisualsWindow = Visuals?.Placement ?? Screen.Placement };
        try { Station.Options.Save(); } catch (Exception ex) { Paths.Log(ex.Message); }
        ChatWindow.Close();
        ListWindow.Close();
        WordsWindow.Close();
        Screen.Close();
        Visuals?.Dispose();
        Visuals=null;
        Hide();
        timer.Stop();
        await ConfigurePhone();
        ReleaseDevice();
        if (Station.Stopping) { while (Station.Stopping) await Task.Delay(75); }
        else await Station.Stop(resumeOnOpen:true);
        await Station.CloseArchive();
        if (history != null) await history.Flush();
        canClose = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
