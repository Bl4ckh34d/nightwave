using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace Nightwave;

public partial class App : Application
{
    Mutex? mutex;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if DEBUG
        // Offscreen UI checks must not activate or update a running station.
        if (e.Args is ["--review" or "--review-playlist", var destination, var songs])
        {
            Paths.Songs = Path.GetFullPath(songs);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Review.Run(destination,e.Args[0]=="--review-playlist");
            return;
        }
#endif
        mutex = new Mutex(true, @"Local\Nightwave.Station.1", out var first);
        if (!first)
        {
            IntPtr hwnd = FindWindow(null, "Nightwave");
            if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
            Shutdown();
            return;
        }
        try
        {
            Directory.CreateDirectory(Paths.Data);
            Paths.Models = Models.Load();
            if (!Install.Ready(Paths.Models) || !Install.HasVcRuntime || SetupWindow.NeedsWebView() ||
                (!File.Exists(Paths.ModelsFile) && PhoneServer.FindEncoder(Paths.Models.Ffmpeg) == null))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var setup = new SetupWindow(Paths.Models);
                if (setup.ShowDialog() != true && setup.ManualRequested)
                    new OptionsWindow(Settings.Load(), models: true).ShowDialog();
                ShutdownMode = ShutdownMode.OnLastWindowClose;
            }
            Settings.ApplyPendingRetention();
            var player = new Player();
            player.Station.OpenArchive();
            player.EnableChatHistory();
            player.Station.ResumeSession();
            MainWindow = player;
            player.Show();
        }
        catch (Exception err)
        {
            Paths.Log(err.ToString());
            MessageBox.Show("Nightwave could not start.\n\n" + err.Message, "Nightwave", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? name, string title);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr handle);

    internal static bool OnButton(DependencyObject obj)
    {
        for (var item = obj; item is Visual; item = VisualTreeHelper.GetParent(item))
            if (item is ButtonBase) return true;
        return false;
    }
    internal static void Folder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Nightwave"); }
    }
}
