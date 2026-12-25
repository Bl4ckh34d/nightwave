using System.ComponentModel;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nightwave;

internal partial class SetupWindow : Window
{
    readonly Models existing;
    CancellationTokenSource? work;
    internal bool ManualRequested { get; private set; }
    internal Models Result { get; private set; }
    internal static bool NeedsWebView()
    {
        try { return string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { return true; }
    }
    public SetupWindow(Models models)
    {
        existing = Result = models;
        InitializeComponent();
        Effects.IsChecked = models.SophonEnabled;
        LocationBox.Text = string.IsNullOrEmpty(models.InstallFolder) ? Install.DefaultFolder : models.InstallFolder;
        Components.Text = Install.Ready(models)
            ? "Your music, text and speech engines were found. Setup will check them and add any missing streaming tools."
            : "Set up ACE Music for songs, Gemma with llama.cpp for writing and VoxCPM2 for the hosts. Existing paths are reused.";
        if (Install.Ready(models)) Go.Content = "Check installation";
        Loaded += async (_, _) => Hardware.Text = await Install.Hardware(CancellationToken.None);
    }
    void Recheck(object sender, RoutedEventArgs e)
    {
        if (Space == null) return;
        try
        {
            double free = Install.FreeGiB(LocationBox.Text.Trim());
            int need = Install.SpaceEstimate(existing with { SophonEnabled=Effects.IsChecked==true });
            Space.Text = $"{free:0.#} GB free. " + (need <= 1 ? "Using configured models." :
                $"Allow about {need} GB for missing components and setup files.");
            Space.Foreground = (Brush)FindResource(free < need ? "Amber" : "Mint");
            Go.IsEnabled = free >= 1;
        }
        catch
        {
            Space.Text = "Choose an accessible folder on a local drive.";
            Space.Foreground = (Brush)FindResource("Alert");
            Go.IsEnabled = false;
        }
    }
    void Browse(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Choose a location for Nightwave engines" };
        if (pick.ShowDialog(this) == true) LocationBox.Text = Path.Combine(pick.FolderName,"Nightwave Engines");
    }
    async void StartInstall(object sender, RoutedEventArgs e)
    {
        if (work != null) { StopInstall(); return; }
        string folder = LocationBox.Text.Trim();
        var cancel = work = new CancellationTokenSource();
        Status.Foreground = (Brush)FindResource("Mint");
        Status.Text = "Checking your installation…";
        bool effects = Effects.IsChecked==true;
        Effects.IsEnabled = Choose.IsEnabled = LocationBox.IsEnabled = false;
        Manual.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Go.Content = "Cancel";
        var status = new Progress<string>(line => { if (work == cancel && !cancel.IsCancellationRequested) Status.Text = line; });
        try
        {
            bool web = NeedsWebView();
            var ready = await Task.Run(() => Install.Prepare(existing,folder,status,cancel.Token,
                installWindowsComponents: true, needsWebView: web, effects: effects),cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            ready.Save();
            Paths.Models = Result = ready;
            work = null;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Status.Foreground = (Brush)FindResource("Amber");
            Status.Text = cancel.IsCancellationRequested ? "Stopped. Restart setup to continue." :
                ex is OperationCanceledException ? "The download timed out. Retry to resume." : ex.Message;
            Go.Content = "Retry";
            Effects.IsEnabled = Choose.IsEnabled = LocationBox.IsEnabled = Go.IsEnabled = true;
            Manual.Visibility = Visibility.Visible;
            Progress.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = false;
        }
        finally { work = null; cancel.Dispose(); }
    }
    void StopInstall()
    {
        Status.Text = "Stopping setup…";
        Go.IsEnabled = false;
        work?.Cancel();
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (work != null) { e.Cancel = true; StopInstall(); }
    }
    void CloseSetup(object sender, RoutedEventArgs e) => Close();
    void UseLocal(object sender, RoutedEventArgs e) { ManualRequested = true; Close(); }
    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject item && !App.OnButton(item)) DragMove();
    }
    void License(object sender, RoutedEventArgs e)
    {
        string repo = ((Hyperlink)sender).Tag?.ToString() switch
        {
            "Sophon" => "adventists-ai/tag-tts",
            "ACE" => "ACE-Music/ACE-Music-V1-Flash", "Gemma" => "unsloth/gemma-4-E4B-it-GGUF", _ => "openbmb/VoxCPM2"
        };
        try { Process.Start(new ProcessStartInfo("https://huggingface.co/" + repo) { UseShellExecute = true }); }
        catch { Status.Text = "https://huggingface.co/" + repo; }
    }
}
