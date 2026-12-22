#if DEBUG
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nightwave;

// Native, offscreen WPF review. No synthetic titles, timing or spectrum.
static class Review
{
    static void Capture(FrameworkElement root, string destination)
    {
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        using var file = File.Create(destination);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        enc.Save(file);
    }
    static void Open(Window w)
    {
        w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -15000; w.Top = -15000;
        w.Show();
        w.UpdateLayout();
    }
    public static async void Run(string destination)
    {
        Directory.CreateDirectory(destination);
        try
        {
            Paths.Data = destination;
            var player = new Player();
            Open(player);
            await Task.Delay(150);
            Capture(player.Case, Path.Combine(destination, "ready.png"));
            var radio = player.Station;
            var library = Song.Library().Take(2).ToArray();
            if (library.Length >= 2)
            {
                var one = Song.Open(library[0].File, library[0].Track);
                var two = Song.Open(library[1].File, library[1].Track);
                radio.Bus.Load(one);
                radio.Bus.Load(two);
                radio.Bus.Seek(.44);
                radio.Running = true;
                var pcm = new float[4096];
                for (int i = 0; i < 30; i++)
                {
                    radio.Bus.Read(pcm, 0, pcm.Length);
                    player.Bars.Show(radio.Bus, true);
                }
                player.RefreshUI();
                await Task.Delay(55);
                Capture(player.Case, Path.Combine(destination, "onair.png"));
                void KeyPress(Key key)
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(player), 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    player.RaiseEvent(args);
                    if (!args.Handled) throw new Exception("Unhandled " + key);
                }
                KeyPress(Key.Home);
                if (radio.Bus.State.Frame != 0) throw new Exception("Restart");
                KeyPress(Key.M);
                if (player.Volume.Value != 0) throw new Exception("Mute");
                KeyPress(Key.M);
                if (player.Volume.Value <= 0) throw new Exception("Unmute");
                KeyPress(Key.N);
                if (!radio.Bus.State.Skip) throw new Exception("Next");
                KeyPress(Key.Space);
                if (!radio.Bus.State.Paused) throw new Exception("Pause key");
                radio.Bus.Pause(true);
                var oldFrame = radio.Bus.State.Frame;
                radio.Bus.Read(pcm, 0, pcm.Length);
                if (oldFrame != radio.Bus.State.Frame || pcm.Any(x => x != 0)) throw new Exception("Pause");
                radio.Bus.Pause(false);
                radio.Running = false;
                radio.Bus.Clear();
            }
            var dialog = new OptionsWindow(radio.Options);
            Open(dialog);
            await Task.Delay(100);
            Capture(dialog.ShellBoard, Path.Combine(destination, "settings.png"));
            dialog.Scroll.ScrollToEnd();
            await Task.Delay(60);
            if (dialog.Scroll.VerticalOffset < 1) throw new Exception("Scroll");
            Capture(dialog.ShellBoard, Path.Combine(destination, "bottom.png"));
            var checks = dialog.Groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().SelectMany(x => x.Children.OfType<CheckBox>()).ToArray();
            foreach (var box in checks) box.IsChecked = false;
            if (dialog.SaveButton.IsEnabled) throw new Exception("Empty pool");
            foreach (var box in checks) box.IsChecked = true;
            if (checks.Length != 48 || !dialog.SaveButton.IsEnabled) throw new Exception("Select all");
            dialog.Search.Text = "ambient";
            if (dialog.Groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Sum(g => g.Children.Count) < 3)
                throw new Exception("Filtered results");
            dialog.Search.Text = "nothing_like_this";
            if (dialog.Groups.Children.Count != 1) throw new Exception("Empty search");
            dialog.Search.Clear();
            dialog.EnableHost.IsChecked = false;
            if (dialog.Female.IsEnabled || dialog.Male.IsEnabled) throw new Exception("Narrator disabled");
            dialog.EnableHost.IsChecked = true;
            dialog.Male.IsChecked = true;
            if (dialog.Female.IsChecked == true) throw new Exception("Voice group");
            dialog.ModelsTab.IsChecked = true;
            await Task.Delay(70);
            Capture(dialog.ShellBoard, Path.Combine(destination, "models.png"));
            dialog.Close();
            var saveTest = new OptionsWindow(radio.Options) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -15000, Top = -15000 };
            saveTest.ContentRendered += (_, _) =>
            {
                saveTest.Male.IsChecked = true;
                saveTest.EnableHost.IsChecked = false;
                saveTest.Long.IsChecked = true;
                saveTest.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            if (saveTest.ShowDialog() != true || Settings.Load() is not { Male: true, Narrator: false, Seconds: 210 })
                throw new Exception("Settings roundtrip");
            File.WriteAllText(Path.Combine(destination, "review.log"), "OK");
            Application.Current.Shutdown(0);
        }
        catch (Exception err)
        {
            File.WriteAllText(Path.Combine(destination, "review.log"), err.ToString());
            Application.Current.Shutdown(1);
        }
    }
}
#endif
