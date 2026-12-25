using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Nightwave;

public partial class OptionsWindow : Window
{
    internal Settings Result { get; private set; }
    readonly HashSet<string> selected;
    Genre[] matches = [];
    int page;
    readonly List<TextBox> fields = [];
    internal OptionsWindow(Settings current, bool models = false)
    {
        Result = current;
        selected = current.Genres.ToHashSet(StringComparer.Ordinal);
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        EnableHost.IsChecked = current.Narrator;
        KeepMusic.ItemsSource = new[] { "None", "Last 100", "All" };
        KeepNarrator.ItemsSource = new[] { "None", "Last 10", "All" };
        KeepNarrator.SelectedIndex = (int)current.NarratorFiles;
        KeepMusic.SelectedIndex = (int)current.MusicFiles;
        EnablePhone.IsChecked = current.PhoneEnabled;
        invite = current.GuestKey;
        EnableGuests.IsChecked = PhoneServer.ValidInvite(invite);
        Banter.IsChecked = current.ExplicitBanter;
        (current.Male ? Male : Female).IsChecked = true;
        BuildLengthRange(current.RandomRange);
        (current.Seconds switch { 0 => RandomLength, 120 => Short, 210 => Long, 270 => Extended, _ => Normal }).IsChecked = true;
        (current.Mixed ? Mixed : Instrumental).IsChecked = true;
        SetPreset.ItemsSource=SetStyles.Choices(current.SetPreset);
        SetPreset.SelectedItem=current.SetPreset;
        LiveSet.IsChecked=current.LiveSet;
        ShowProgram();
        BuildPresets(current.Visual);
        Shuffle.IsChecked = current.VisualSeconds != 0;
        BySong.IsChecked = current.VisualSeconds == VisualOptions.PerSong;
        rate = Array.IndexOf(VisualOptions.Intervals, current.VisualSeconds > 0 ? current.VisualSeconds : 30);
        ShowInterval();
        BuildGroups();
        var m = Paths.Models;
        FileField("ACE Music executable", m.Ace);
        FileField("llama.cpp executable  (llama.exe)", m.Llama);
        FileField("Text model  (Gemma 4 E4B Instruct GGUF)", m.Gemma, "gguf");
        FileField("Python executable with VoxCPM2 installed", m.Vox);
        FileField("VoxCPM2 model folder", m.VoiceModel, "folder");
        if (models) ModelsTab.IsChecked = true;
        RefreshCount();
    }
    void BuildPresets(int active)
    {
        using var stream = new MemoryStream(Local.Resource("visuals.jpg"));
        var sheet = BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        using var other = new MemoryStream(Local.Resource("shaders.jpg"));
        var shaders = BitmapFrame.Create(other,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        for (int i = 0; i < VisualOptions.Names.Length; i++)
        {
            var tile = new CroppedBitmap(i < 24 ? sheet : shaders,new Int32Rect(i % 4 * 320 + 1, i % 24 / 4 * 180 + 1,318,178));
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Image { Source = tile, Width = 56, Height = 31, Stretch = Stretch.UniformToFill });
            content.Children.Add(new TextBlock { Text = VisualOptions.Names[i], FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) });
            var option = new RadioButton { GroupName = "Preset", Content = content, IsChecked = i == active,
                Style = (Style)FindResource("SceneChoice") };
            AutomationProperties.SetName(option,VisualOptions.Names[i]);
            Presets.Children.Add(option);
        }
    }
    void LiveSetChanged(object sender,RoutedEventArgs e) => ShowProgram();
    void SetPresetChanged(object sender,SelectionChangedEventArgs e)
    {
        if(SetHint!=null && SetPreset.SelectedItem is string name) SetHint.Text=SetStyles.Hint(name);
    }
    void ShowProgram()
    {
        bool set=LiveSet.IsChecked==true;
        TrackLength.Visibility=set?Visibility.Collapsed:Visibility.Visible;
        if(set) LengthRange.Visibility=Visibility.Collapsed;
        else LengthRange.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("IsChecked")
            { Source=RandomLength, Converter=new BooleanToVisibilityConverter() });
    }

    void BuildLengthRange(SongRange range)
    {
        foreach (var slider in new[] { MinTrack, MaxTrack })
        {
            slider.Minimum = slider == MinTrack ? SongRange.First : SongRange.First + SongRange.Step;
            slider.Maximum = slider == MaxTrack ? SongRange.Last : SongRange.Last - SongRange.Step;
            slider.SmallChange = slider.TickFrequency = SongRange.Step;
            slider.LargeChange = 60;
            slider.IsSnapToTickEnabled = true;
            slider.Value = slider == MinTrack ? range.Min : range.Max;
            slider.ValueChanged += (sender, _) => ShowLengthRange(sender == MinTrack);
        }
        ShowLengthRange(false);
    }
    void ShowLengthRange(bool minimumChanged)
    {
        if (MinTrack.Value >= MaxTrack.Value)
        {
            if (minimumChanged) MaxTrack.Value = MinTrack.Value + SongRange.Step;
            else MinTrack.Value = MaxTrack.Value - SongRange.Step;
        }
        static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
        MinTime.Text = Clock((int)MinTrack.Value);
        MaxTime.Text = Clock((int)MaxTrack.Value);
    }
    int rate;
    void ShuffleChanged(object sender, RoutedEventArgs e) => ShowInterval();
    void Shorter(object sender, RoutedEventArgs e) { rate--; ShowInterval(); }
    void Longer(object sender, RoutedEventArgs e) { rate++; ShowInterval(); }
    void ShowInterval()
    {
        BySong.Visibility = Shuffle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Speed.Visibility = Shuffle.IsChecked == true && BySong.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        Faster.IsEnabled = rate > 1;
        Slower.IsEnabled = rate < VisualOptions.Intervals.Length - 2;
        int seconds = VisualOptions.Intervals[rate];
        Interval.Text = seconds < 60 ? $"{seconds} sec" : $"{seconds/60} min";
    }
    void FileField(string title, string value, string filter = "exe")
    {
        var row = new DockPanel { Margin = new(0, 1, 0, 6) };
        var label = new TextBlock { Text = title, Margin = new(0, 5, 0, 3), FontSize = 13 };
        Fields.Children.Add(label);
        Fields.Children.Add(row);
        var input = new TextBox { Text = value, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, title);
        var browse = new Button { Content = "Browse", Margin = new(7, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        browse.Click += (_, _) =>
        {
            if (filter == "folder")
            {
                var folder = new OpenFolderDialog { Title = title };
                if (folder.ShowDialog(this) == true) input.Text = folder.FolderName;
            }
            else
            {
                var file = new OpenFileDialog { Title = title, Filter = $"Local files|*.{filter}" };
                if (file.ShowDialog(this) == true) input.Text = file.FileName;
            }
        };
        input.TextChanged += (_, _) => RefreshCount();
        fields.Add(input);
        row.Children.Add(browse);
        row.Children.Add(input);
    }
    void BuildGroups()
    {
        string q = Genre.Key(Search.Text);
        Watermark.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool only = ChosenOnly.IsChecked == true;
        matches = Genre.All.Where(g => (!only || selected.Contains(g.Name)) && g.Search.Contains(q, StringComparison.Ordinal)).ToArray();
        AddGenres.Content = q.Length == 0 ? "Select all" : "Add results";
        AddGenres.IsEnabled = !only && matches.Length > 0;
        RemoveGenres.Content = q.Length == 0 ? "Clear all" : "Clear results";
        RemoveGenres.IsEnabled = matches.Length > 0;
        DrawPage();
    }
    void DrawPage()
    {
        Groups.Children.Clear();
        int pages = (matches.Length + Genre.PageSize - 1) / Genre.PageSize;
        page = Math.Clamp(page, 0, Math.Max(0, pages - 1));
        PageCount.Text = pages == 0 ? "0 results" : $"{page + 1} / {pages}";
        BackPage.IsEnabled = page > 0;
        ForwardPage.IsEnabled = page + 1 < pages;
        foreach (var group in matches.Skip(page * Genre.PageSize).Take(Genre.PageSize).GroupBy(x => x.Group))
        {
            var head = new TextBlock { Text = group.Key, Foreground = (Brush)FindResource("Amber"), FontWeight = FontWeights.SemiBold, FontSize = 13 };
            Groups.Children.Add(new Border { Child = head, Margin = new(2, 6, 2, 3), Padding = new(3, 4, 0, 4), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new(0, 0, 0, 1) });
            var grid = new UniformGrid { Columns = 3 };
            foreach (var g in group)
            {
                var label = new TextBlock { Text = g.Name, TextTrimming = TextTrimming.CharacterEllipsis };
                var check = new CheckBox { Content = label, IsChecked = selected.Contains(g.Name), ToolTip = g.Name };
                AutomationProperties.SetName(check, g.Name);
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) selected.Add(g.Name);
                    else selected.Remove(g.Name);
                    if (ChosenOnly.IsChecked == true)
                    {
                        double offset = Scroll.VerticalOffset;
                        BuildGroups();
                        Scroll.ScrollToVerticalOffset(offset);
                    }
                    RefreshCount();
                };
                grid.Children.Add(check);
            }
            Groups.Children.Add(grid);
        }
        if (Groups.Children.Count == 0) Groups.Children.Add(new TextBlock { Text = ChosenOnly.IsChecked == true ?
            "No matching selection. Uncheck Selected only to browse all genres." : "No matching genres. Try a different search.", Margin = new Thickness(6, 12, 0, 0) });
        Scroll.ScrollToTop();
    }
    void Filter(object sender, TextChangedEventArgs e) { if (Groups != null) { page = 0; BuildGroups(); } }
    void ShowSelected(object sender, RoutedEventArgs e) { page = 0; BuildGroups(); }
    void Earlier(object sender, RoutedEventArgs e) { page--; DrawPage(); }
    void Later(object sender, RoutedEventArgs e) { page++; DrawPage(); }
    void SetMatches(bool add)
    {
        foreach (var g in matches)
            if (add) selected.Add(g.Name); else selected.Remove(g.Name);
        BuildGroups();
        RefreshCount();
    }
    string[] Pool => Genre.Valid(selected);
    void RefreshCount()
    {
        if (Count == null) return;
        int n = selected.Count;
        Count.Text = $"{n} of {Genre.All.Length} selected";
        SaveButton.IsEnabled = n > 0;
        Feedback.Text = n == 0 ? "Select at least one genre." :
            VisualTab.IsChecked == true ? "Visual settings apply to the PC and phone." :
            ModelsTab.IsChecked == true ? "Paths are stored on this computer." :
            PhoneTab.IsChecked == true ? "The phone player uses 127.0.0.1 on port 17864." : "Changes apply to upcoming tracks.";
        Feedback.Foreground = (Brush)FindResource(n > 0 ? "Soft" : "Alert");
    }
    void AllClick(object sender, RoutedEventArgs e) => SetMatches(true);
    void NoneClick(object sender, RoutedEventArgs e) => SetMatches(false);
    void DefaultsClick(object sender, RoutedEventArgs e)
    {
        selected.Clear();
        selected.UnionWith(Genre.Defaults);
        ChosenOnly.IsChecked = false;
        page = 0;
        Search.Clear();
        BuildGroups();
        RefreshCount();
    }
    async void ShowPage(object sender, RoutedEventArgs e)
    {
        if (StationPage == null) return;
        bool models = ModelsTab.IsChecked == true;
        bool phone = PhoneTab.IsChecked == true;
        bool visuals = VisualTab.IsChecked == true;
        VisualPage.Visibility = visuals ? Visibility.Visible : Visibility.Collapsed;
        StationPage.Visibility = models || phone || visuals ? Visibility.Collapsed : Visibility.Visible;
        ModelsPage.Visibility = models ? Visibility.Visible : Visibility.Collapsed;
        PhonePage.Visibility = phone ? Visibility.Visible : Visibility.Collapsed;
        RefreshCount();
        if (!phone) return;
        string? url = await PhoneServer.FindLink();
        Link.Text = url ?? "No matching Tailscale route found";
        CopyLink.IsEnabled = url != null;
        Setup.Visibility = url == null ? Visibility.Visible : Visibility.Collapsed;
        guestBase = await PhoneServer.FindLink(publicLink: true);
        UpdateInvite();
    }
    string invite = "";
    string? guestBase;
    void UpdateInvite()
    {
        bool on = EnablePhone.IsChecked == true && EnableGuests.IsChecked == true;
        if (on && !PhoneServer.ValidInvite(invite)) invite = PhoneServer.NewInvite();
        GuestCopy.IsEnabled = on && guestBase != null;
        RotateLink.IsEnabled = on;
        GuestUrl.Text = !on ? "Guest access off" : guestBase == null ? "Set up Funnel below" : guestBase + "listen/" + invite + "/";
        FunnelSetup.Visibility = on && guestBase == null ? Visibility.Visible : Visibility.Collapsed;
    }
    void GuestChanged(object sender, RoutedEventArgs e) => UpdateInvite();
    void RotateClick(object sender, RoutedEventArgs e)
    {
        invite = PhoneServer.NewInvite();
        UpdateInvite();
        Feedback.Text = "Save to disconnect guests and replace the old link.";
    }
    void CopyClick(object sender, RoutedEventArgs e)
    {
        var field = sender == GuestCopy ? GuestUrl : Link;
        try { Clipboard.SetText(field.Text); Feedback.Text = sender == GuestCopy && invite != Result.GuestKey ?
            "Invite copied. Save to activate it." : "Link copied."; }
        catch { field.SelectAll(); field.Focus(); Feedback.Text = "Press Ctrl+C to copy the selected link."; }
    }
    void SaveClick(object sender, RoutedEventArgs e)
    {
        if (Pool.Length == 0) return;
        if (KeepMusic.SelectedIndex < 0 || KeepNarrator.SelectedIndex < 0)
        {
            Feedback.Text = "Choose a limit for both music and narrator files.";
            Feedback.Foreground = (Brush)FindResource("Alert");
            (KeepMusic.SelectedIndex < 0 ? KeepMusic : KeepNarrator).Focus();
            return;
        }
        var paths = fields.Select(x => x.Text.Trim().Trim('"')).ToArray();
        var updated = Paths.Models with { Ace = paths[0], Llama = paths[1], Gemma = paths[2], Vox = paths[3], VoiceModel = paths[4],
            AceRoot = Paths.Ace == paths[0] ? Paths.Models.AceRoot : "" };
        if (updated != Paths.Models)
        {
            string[] old = [Paths.Ace, Paths.Llama, Paths.Gemma, Paths.Vox, Paths.VoiceModel];
            for (int i = 0; i < paths.Length; i++)
            {
                if (paths[i] == old[i] || paths[i] == "") continue;
                if (Path.IsPathFullyQualified(paths[i]) && !paths[i].StartsWith(@"\\") &&
                    (i == 4 ? File.Exists(Path.Combine(paths[i], "model.safetensors")) :
                    (File.Exists(paths[i]) && paths[i].EndsWith(i == 2 ? ".gguf" : ".exe", StringComparison.OrdinalIgnoreCase)))) continue;
                ModelsTab.IsChecked = true;
                Feedback.Text = i == 4 ? "Choose a folder with model.safetensors." : "Choose an existing local file.";
                Feedback.Foreground = (Brush)FindResource("Alert");
                fields[i].Focus();
                return;
            }
        }
        var result = Result with
        {
            Genres = Pool,
            LiveSet = LiveSet.IsChecked == true,
            SessionBpm = Result.LiveSet && LiveSet.IsChecked == true ? Result.SessionBpm : 0,
            SetPreset = SetPreset.SelectedItem as string ?? SetStyles.Auto,
            Mixed = Mixed.IsChecked == true,
            Visual = Presets.Children.OfType<RadioButton>().TakeWhile(r => r.IsChecked != true).Count(),
            VisualSeconds = Shuffle.IsChecked != true ? 0 : BySong.IsChecked == true ? VisualOptions.PerSong : VisualOptions.Intervals[rate],
            Narrator = EnableHost.IsChecked == true,
            NarratorFiles = (Retention)KeepNarrator.SelectedIndex, MusicFiles = (Retention)KeepMusic.SelectedIndex,
            PhoneEnabled = EnablePhone.IsChecked == true,
            GuestKey = EnableGuests.IsChecked == true && EnablePhone.IsChecked == true ? invite : "",
            ExplicitBanter = Banter.IsChecked == true,
            Male = Male.IsChecked == true,
            RandomRange = new((int)MinTrack.Value, (int)MaxTrack.Value),
            Seconds = RandomLength.IsChecked == true ? 0 : Short.IsChecked == true ? 120 : Long.IsChecked == true ? 210 : Extended.IsChecked == true ? 270 : 165
        };
        try
        {
            if (updated != Paths.Models) updated.Save();
            result.Save();
            Paths.Models = updated;
            Result = result;
            DialogResult = true;
        }
        catch (Exception err) { Feedback.Text = err.Message; }
    }
    void SongsClick(object sender, RoutedEventArgs e) => App.Folder(Paths.Songs);
    void LogsClick(object sender, RoutedEventArgs e) => App.Folder(Paths.Data);
    void RunSetup(object sender, RoutedEventArgs e)
    {
        var setup = new SetupWindow(Paths.Models) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (setup.ShowDialog() != true) return;
        var m = setup.Result;
        string[] paths = [m.Ace, m.Llama, m.Gemma, m.Vox, m.VoiceModel];
        for (int i = 0; i < paths.Length; i++) fields[i].Text = paths[i];
        Feedback.Text = "Installed and checked.";
    }
    void NoticesClick(object sender, RoutedEventArgs e)
    {
        var text = new TextBox
        {
            Text = Encoding.UTF8.GetString(Local.Resource("Notices")),
            IsReadOnly = true,
            FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Height = double.NaN,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        new Window
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 620,
            Height = Math.Min(550, SystemParameters.WorkArea.Height - 16),
            Title = "Third-party notices",
            Content = text
        }.ShowDialog();
    }
    void CancelClick(object sender, RoutedEventArgs e) => Close();
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject obj || !App.OnButton(obj)) DragMove();
    }
}
