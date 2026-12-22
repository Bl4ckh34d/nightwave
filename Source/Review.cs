#if DEBUG
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nightwave;

// Offscreen WPF integration test with real playback code and a short in-memory test signal.
static class Review
{
    static void Capture(FrameworkElement root, string destination, double dpi = 96)
    {
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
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
            new Settings().Save();
            var wizard = new SetupWindow(new Models { Ace = "", VoiceModel = "" });
            Open(wizard);
            wizard.LocationBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nightwave", "Engines");
            await Task.Delay(650);
            if (!wizard.Go.IsEnabled || wizard.Space.Text.Length == 0) throw new Exception("First-run folder");
            Capture(wizard.SetupBoard, Path.Combine(destination,"setup.png"));
            wizard.Close();
            var player = new Player();
            Open(player);
            await Task.Delay(150);
            Capture(player.Case, Path.Combine(destination, "ready.png"));
            void VerifySize(int width, int height)
            {
                if (Math.Abs(player.ActualWidth - width) > 1 || Math.Abs(player.ActualHeight - height) > 1)
                    throw new Exception($"Unexpected player size {player.ActualWidth} x {player.ActualHeight}");
            }
            VerifySize(285, 193);
            var radio = player.Station;
            {
                var tone = new float[Song.Hz * 2 * 25];
                for (int i = 0; i < tone.Length; i += 2)
                {
                    double t = i / (2d * Song.Hz);
                    tone[i] = tone[i+1] = (float)(.37*Math.Sin(2*Math.PI*93*t)*Math.Exp(-6*(t%.5))+.09*Math.Sin(2*Math.PI*3800*t));
                }
                var one = new Song(new Tune("Signal One","Techno",120,"","",97), tone, "");
                var two = new Song(new Tune("Signal Two","Trance",130,"","",99), tone, "");
                var three = new Song(new Tune("After Hours","Space Ambient",78,"","",123),tone,"");
                using (var raw = new MemoryStream())
                {
                    using (var wav = new NAudio.Wave.WaveFileWriter(raw, new NAudio.Wave.WaveFormat(Song.Hz, 16, 2)))
                        wav.WriteSamples(tone, 0, tone.Length);
                    var master = raw.ToArray();
                    foreach (var track in new[] { one, two, three })
                        await track.Download.Encode(master, CancellationToken.None);
                }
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
                Capture(player.Case, Path.Combine(destination, "onair150.png"), 144);
                var frame = radio.Bus.State.Frame;
                player.SwitchSize();
                await Task.Delay(80);
                VerifySize(570, 386);
                Capture(player.Case, Path.Combine(destination, "full.png"));
                player.SwitchSize();
                await Task.Delay(80);
                VerifySize(285, 193);
                if (radio.Bus.State.Frame != frame || radio.Bus.State.Now != one || radio.Bus.State.Next != two)
                    throw new Exception("Resizing changed the music");
                void KeyPress(Key key)
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(player), 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    player.RaiseEvent(args);
                    if (!args.Handled) throw new Exception("Unhandled " + key);
                }
                if (!player.DownloadButton.IsEnabled || player.DownloadButton.Tag is not Guid id || id != one.Download.Id)
                    throw new Exception("Missing current track download");
                KeyPress(Key.L);
                var playlist = player.Playlist;
                await Task.Delay(80);
                if (playlist.Rows.Items.Count != 2 || playlist.Empty.IsVisible) throw new Exception("Playlist rows");
                VerifySize(557, 193);
                KeyPress(Key.L);
                await Task.Delay(65);
                VerifySize(285, 193);
                var visual = new VisualWindow();
                Open(visual);
                for (int step = 0; step < 100 && !visual.Ready; step++) await Task.Delay(100);
                if (!visual.Ready) throw new Exception("WebView2 initialization");
                for (int i = 0; i < 30; i++)
                {
                    radio.Bus.Read(pcm, 0, pcm.Length);
                    player.Bars.Show(radio.Bus, true);
                    visual.Push(radio.Options with { Visual = 47, VisualSeconds = 0 }, player.Bars, true, 120, radio.Bus.State.Frame / (double)Song.Hz);
                    await Task.Delay(43);
                }
                var view = JsonNode.Parse(await visual.Inspect())!.AsArray();
                if (view[0]!.GetValue<int>() != 47 || view[1]!.GetValue<int>() != 0 ||
                    view[2]!.GetValue<double>() <= 0 || !view[3]!.GetValue<bool>()) throw new Exception("Native visual " + view.ToJsonString());
                using (var target = File.Create(Path.Combine(destination, "native-visual.png"))) await visual.Capture(target);
                visual.Close();
                KeyPress(Key.Home);
                if (radio.Bus.State.Frame != 0) throw new Exception("Restart");
                KeyPress(Key.M);
                if (player.Volume.Value != 0) throw new Exception("Mute");
                KeyPress(Key.M);
                if (player.Volume.Value <= 0) throw new Exception("Unmute");
                player.ListenerName.Text = "Lena";
                if (player.SendNote.IsEnabled) throw new Exception("A name alone cannot be sent");
                player.Note.Text = "Greetings to the studio!";
                player.AddressHost.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                player.SendNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var sent = new StudioMessage("@Mara Greetings to the studio!", "Lena");
                if (radio.Inbox.Peek() != sent || player.Note.Text != "" || player.ListenerName.Text != sent.Name)
                    throw new Exception("Studio inbox");
                two.ChatPost = radio.Inbox.Chat.Find(radio.Inbox.Peek()!);
                radio.Bus.Narrate(new(one.Track.Seed,two.Track.Seed,"Mara",new float[Song.Hz],Script:"Hey Lena! This next bit of trance is for you."));
                radio.Inbox.Delivered(sent);
                player.ListenerName.Text = "Alex";
                player.Note.Text = "Anyone else listening on the night bus?";
                player.SendNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (radio.Inbox.Count != 0 || radio.Inbox.Chat.Recent().Json == null) throw new Exception("Room conversation");
                player.ListenerName.Clear();
                KeyPress(Key.N);
                if (!radio.Bus.State.Skip) throw new Exception("Next");
                KeyPress(Key.Space);
                if (!radio.Bus.State.Paused) throw new Exception("Pause key");
                radio.Bus.Pause(true);
                var oldFrame = radio.Bus.State.Frame;
                radio.Bus.Read(pcm, 0, pcm.Length);
                if (oldFrame != radio.Bus.State.Frame || pcm.Any(x => x != 0)) throw new Exception("Pause");
                radio.Bus.Pause(false);
                radio.Bus.Read(pcm, 0, pcm.Length);
                radio.Bus.Load(three);
                player.RefreshUI();
                KeyPress(Key.C);
                KeyPress(Key.L);
                var list = player.Playlist;
                await Task.Delay(80);
                if (list.Rows.Items.Count != 3 || ((PlaylistLine)list.Rows.Items[2]).Track.Id != one.Download.Id)
                    throw new Exception("Playlist handoff");
                VerifySize(829, 193);
                if (player.Messages.Items.Count != 2 || ((ChatLine)player.Messages.Items[0]).Host != "Mara" ||
                    !player.ChatPanel.IsVisible || !list.IsVisible) throw new Exception("Side panels");
                Capture(player.Receiver, Path.Combine(destination,"panels-compact.png"));
                player.SwitchSize();
                await Task.Delay(80);
                VerifySize(1242, 386);
                Capture(player.Receiver, Path.Combine(destination,"panels.png"));
                Capture(list.Board, Path.Combine(destination,"playlist.png"));
                for (int step = 0; step < 11; step++)
                {
                    for (int part = 0; part < 220; part++) radio.Bus.Read(pcm, 0, pcm.Length);
                    radio.Bus.Load(new Song(two.Track with { Title = "New take " + step },tone,""));
                    radio.Bus.Skip();
                }
                list.Refresh(radio);
                await Task.Delay(80);
                list.Scroll.ScrollToEnd();
                await Task.Delay(80);
                if (list.Scroll.VerticalOffset < 1 || list.Rows.Items.Count < 11) throw new Exception("Long playlist");
                Capture(list.Board, Path.Combine(destination,"playlist-long.png"));
                KeyPress(Key.L);
                KeyPress(Key.C);
                player.SwitchSize();
                radio.Running = false;
                radio.Bus.Clear();
                var message = new ListenerIdea("", "", "Chocolate, Alex!", "Alex")
                    { Context = new("Chocolate or vanilla? And why?", "Mara", true, "choice", "Chocolate", "Vanilla") };
                radio.Bus.Load(new Song(one.Track with { Listener = message }, one.Pcm, ""));
                player.RefreshUI();
                await Task.Delay(70);
                if (!player.OnAirPost.IsVisible || player.OnAirName.Text != "Alex" || player.ActualHeight <= 193)
                    throw new Exception("Listener post");
                Capture(player.Case, Path.Combine(destination, "post.png"));
                radio.Bus.Clear();
                player.RefreshUI();
                await Task.Delay(70);
                VerifySize(285, 193);
            }
            var dialog = new OptionsWindow(radio.Options);
            Open(dialog);
            await Task.Delay(100);
            Capture(dialog.ShellBoard, Path.Combine(destination, "settings.png"));
            if (dialog.ActualWidth < 670) throw new Exception("Settings scaled with player");
            dialog.Scroll.ScrollToEnd();
            await Task.Delay(60);
            if (dialog.Scroll.VerticalOffset < 1) throw new Exception("Scroll");
            Capture(dialog.ShellBoard, Path.Combine(destination, "bottom.png"));
            CheckBox[] Boxes() => dialog.Groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>()
                .SelectMany(x => x.Children.OfType<CheckBox>()).ToArray();
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (Boxes().Length != Genre.PageSize) throw new Exception("First page");
            Click(dialog.RemoveGenres);
            if (dialog.SaveButton.IsEnabled) throw new Exception("Empty pool");
            Click(dialog.AddGenres);
            Click(dialog.ForwardPage);
            if (!dialog.BackPage.IsEnabled || Boxes().Any(x => x.IsChecked != true) ||
                !dialog.Count.Text.StartsWith(Genre.All.Length + " of ") || !dialog.SaveButton.IsEnabled) throw new Exception("Select entire catalogue");
            dialog.Search.Text = "Zydeco";
            if (Boxes().Length != 2 || !Boxes().Any(x => x.ToolTip?.ToString() == "Zydeco")) throw new Exception("Last page search");
            Click(dialog.RemoveGenres);
            if (!Boxes().All(x => x.IsChecked == false)) throw new Exception("Filtered removal");
            dialog.Search.Text = "Neue Deutsche Harte";
            if (Boxes().Length != 1 || Boxes()[0].IsChecked != true) throw new Exception("Accent-free search");
            dialog.Search.Text = "Zydeco";
            Click(dialog.AddGenres);
            dialog.Search.Text = "ambient";
            if (dialog.Groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Sum(g => g.Children.Count) < 3)
                throw new Exception("Filtered results");
            dialog.Search.Text = "nothing_like_this";
            if (dialog.Groups.Children.Count != 1) throw new Exception("Empty search");
            dialog.Search.Clear();
            dialog.EnableHost.IsChecked = false;
            if (dialog.Female.IsEnabled || dialog.Male.IsEnabled || dialog.Banter.IsEnabled) throw new Exception("Narrator disabled");
            dialog.EnableHost.IsChecked = true;
            dialog.Male.IsChecked = true;
            if (dialog.Female.IsChecked == true) throw new Exception("Voice group");
            dialog.VisualTab.IsChecked = true;
            await Task.Delay(90);
            if (!dialog.VisualPage.IsVisible || dialog.Presets.Children.Count != 48 || dialog.Shuffle.IsChecked != true || dialog.Interval.Text != "30 sec")
                throw new Exception("Visual settings");
            Capture(dialog.ShellBoard, Path.Combine(destination, "visual-settings.png"));
            dialog.VisualPage.ScrollToBottom();
            await Task.Delay(80);
            Capture(dialog.ShellBoard, Path.Combine(destination, "shader-settings.png"));
            dialog.EnablePhone.IsChecked = true;
            dialog.EnableGuests.IsChecked = true;
            dialog.PhoneTab.IsChecked = true;
            for (int wait = 0; wait < 50 && dialog.GuestUrl.Text.StartsWith("Checking"); wait++) await Task.Delay(110);
            if (dialog.GuestCopy.IsEnabled && !dialog.GuestUrl.Text.Contains("/listen/")) throw new Exception("Guest invitation");
            dialog.UpdateLayout();
            Capture(dialog.ShellBoard, Path.Combine(destination, "phone-settings.png"));
            dialog.ModelsTab.IsChecked = true;
            await Task.Delay(70);
            Capture(dialog.ShellBoard, Path.Combine(destination, "models.png"));
            dialog.PhoneTab.IsChecked = true;
            await Task.Delay(600);
            if (!dialog.PhonePage.IsVisible || dialog.ModelsPage.IsVisible) throw new Exception("Phone tab");
            Capture(dialog.ShellBoard, Path.Combine(destination, "phone-tab.png"));
            dialog.Close();
            var saveTest = new OptionsWindow(radio.Options) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -15000, Top = -15000 };
            saveTest.ContentRendered += (_, _) =>
            {
                saveTest.Male.IsChecked = true;
                saveTest.Instrumental.IsChecked = true;
                ((RadioButton)saveTest.Presets.Children[47]).IsChecked = true;
                saveTest.Shuffle.IsChecked = false;
                saveTest.KeepMusic.IsChecked = true;
                saveTest.KeepNarrator.IsChecked = false;
                saveTest.Banter.IsChecked = false;
                saveTest.EnableHost.IsChecked = false;
                saveTest.RandomLength.IsChecked = true;
                saveTest.EnablePhone.IsChecked = true;
                saveTest.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            if (saveTest.ShowDialog() != true || Settings.Load() is not { KeepMusic: true, KeepNarrator: false, Visual: 47, VisualSeconds: 0, Mixed: false, Male: true, Narrator: false, ExplicitBanter: false, Seconds: 0, Compact: true, PhoneEnabled: true })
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
