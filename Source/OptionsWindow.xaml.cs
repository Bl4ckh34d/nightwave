using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Nightwave;

public partial class OptionsWindow : Window
{
    internal Settings Result { get; private set; }
    readonly Dictionary<string, CheckBox> genres = new();
    readonly List<TextBox> fields = [];
    internal OptionsWindow(Settings current, bool models = false)
    {
        Result = current;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        EnableHost.IsChecked = current.Narrator;
        EnablePhone.IsChecked = current.PhoneEnabled;
        Banter.IsChecked = current.ExplicitBanter;
        (current.Male ? Male : Female).IsChecked = true;
        (current.Seconds switch { 0 => RandomLength, 120 => Short, 210 => Long, 270 => Extended, _ => Normal }).IsChecked = true;
        foreach (var g in Genre.All)
        {
            var check = new CheckBox { Content = g.Name, IsChecked = current.Genres.Contains(g.Name) };
            check.Checked += Changed;
            check.Unchecked += Changed;
            genres.Add(g.Name, check);
        }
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
        foreach (var panel in Groups.Children.OfType<UniformGrid>()) panel.Children.Clear();
        Groups.Children.Clear();
        string q = Search.Text.Trim();
        Watermark.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var group in Genre.All.Where(x =>
            (x.Name + " " + x.Group + (x.Name == "Drum & Bass" ? " drum and bass dnb drum n bass" : ""))
                .Contains(q, StringComparison.OrdinalIgnoreCase)).GroupBy(x => x.Group))
        {
            var head = new TextBlock { Text = group.Key, Foreground = (Brush)FindResource("Amber"), FontWeight = FontWeights.SemiBold, FontSize = 13 };
            Groups.Children.Add(new Border { Child = head, Margin = new(2, 6, 2, 3), Padding = new(3, 4, 0, 4), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new(0, 0, 0, 1) });
            var grid = new UniformGrid { Columns = 3 };
            foreach (var g in group) grid.Children.Add(genres[g.Name]);
            Groups.Children.Add(grid);
        }
        if (Groups.Children.Count == 0) Groups.Children.Add(new TextBlock { Text = "No matching genres. Try a different search.", Margin = new Thickness(6, 12, 0, 0) });
        Scroll.ScrollToTop();
    }
    void Filter(object sender, TextChangedEventArgs e) { if (Groups != null) BuildGroups(); }
    void Changed(object sender, RoutedEventArgs e) => RefreshCount();
    void SetPool(string[] allowed)
    {
        Search.Clear();
        foreach (var pair in genres) pair.Value.IsChecked = allowed.Contains(pair.Key);
        RefreshCount();
    }
    string[] Pool => genres.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray();
    void RefreshCount()
    {
        if (Count == null) return;
        int n = Pool.Length;
        Count.Text = $"{n} of {genres.Count} selected";
        SaveButton.IsEnabled = n > 0;
        Feedback.Text = n == 0 ? "Select at least one genre." :
            ModelsTab.IsChecked == true ? "Paths are stored on this computer." :
            PhoneTab.IsChecked == true ? "The phone player uses 127.0.0.1 on port 17864." : "Changes apply to upcoming tracks.";
        Feedback.Foreground = (Brush)FindResource(n > 0 ? "Soft" : "Alert");
    }
    void AllClick(object sender, RoutedEventArgs e) => SetPool(genres.Keys.ToArray());
    void NoneClick(object sender, RoutedEventArgs e) => SetPool([]);
    void DefaultsClick(object sender, RoutedEventArgs e) => SetPool(Genre.Defaults);
    async void ShowPage(object sender, RoutedEventArgs e)
    {
        if (StationPage == null) return;
        bool models = ModelsTab.IsChecked == true;
        bool phone = PhoneTab.IsChecked == true;
        StationPage.Visibility = models || phone ? Visibility.Collapsed : Visibility.Visible;
        ModelsPage.Visibility = models ? Visibility.Visible : Visibility.Collapsed;
        PhonePage.Visibility = phone ? Visibility.Visible : Visibility.Collapsed;
        RefreshCount();
        if (!phone) return;
        string? url = await PhoneServer.FindLink();
        Link.Text = url ?? "No matching Tailscale route found";
        CopyLink.IsEnabled = url != null;
        Setup.Visibility = url == null ? Visibility.Visible : Visibility.Collapsed;
    }
    void CopyClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Link.Text); Feedback.Text = "Link copied."; }
        catch { Link.SelectAll(); Link.Focus(); Feedback.Text = "Press Ctrl+C to copy the selected link."; }
    }
    void SaveClick(object sender, RoutedEventArgs e)
    {
        if (Pool.Length == 0) return;
        var paths = fields.Select(x => x.Text.Trim().Trim('"')).ToArray();
        var updated = new Models { Ace = paths[0], Llama = paths[1], Gemma = paths[2], Vox = paths[3], VoiceModel = paths[4] };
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
            Narrator = EnableHost.IsChecked == true,
            PhoneEnabled = EnablePhone.IsChecked == true,
            ExplicitBanter = Banter.IsChecked == true,
            Male = Male.IsChecked == true,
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
    void LogsClick(object sender, RoutedEventArgs e) => App.Folder(Paths.Data);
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
