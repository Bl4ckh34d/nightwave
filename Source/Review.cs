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
    static void DockedSnapshot(Player player, int width, int height, string path)
    {
        var chat = player.ChatWindow;
        var list = player.ListWindow;
        if (!chat.Docked || !list.Docked || Math.Abs(chat.Left + chat.ActualWidth - player.Left) > 1 ||
            Math.Abs(list.Left - player.Left - player.ActualWidth) > 1 || chat.Top != player.Top || list.Top != player.Top ||
            Math.Abs(list.ActualWidth + player.ActualWidth + chat.ActualWidth - width) > 1 ||
            Math.Abs(chat.ActualHeight - height) > 1 || Math.Abs(list.ActualHeight - height) > 1)
            throw new Exception($"Dock geometry {chat.Left} {chat.Width} {player.Left} {list.Left} {list.Width}");
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in new FrameworkElement[] { chat.Frame, player.Receiver, list.Frame })
            strip.Children.Add(new Border { Width = item.ActualWidth, Height = item.ActualHeight, Background = new VisualBrush(item) });
        strip.Measure(new Size(width,height));
        strip.Arrange(new Rect(0,0,width,height));
        Capture(strip, path);
    }
    static void Open(Window w)
    {
        w.ShowInTaskbar = false; w.ShowActivated = false; w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -15000; w.Top = -15000;
        w.Show();
        w.UpdateLayout();
    }
    public static async void Run(string destination,bool playlistOnly=false)
    {
        Directory.CreateDirectory(destination);
        try
        {
            Paths.Data = destination;
            new Settings { MusicFiles = Retention.All }.Save();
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
            if (!player.ChatWindow.IsVisible || !player.ListWindow.IsVisible || !player.ChatPanel.IsVisible ||
                !player.Playlist.IsVisible || player.Station.Running)
                throw new Exception("Chat and playlist must open on startup without starting audio");
            if (player.SetDot.Fill!=(Brush)player.FindResource("Soft") || player.Station.Options.LiveSet)
                throw new Exception("Default set indicator");
            player.SetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!player.TempoPopup.IsOpen || player.Station.Options.LiveSet) throw new Exception("Set should ask before starting");
            player.SetGenre.Text="Neurofunk";
            player.SetWish.Text="Rolling bass over thunder";
            player.TempoInput.Text="172";
            player.SaveTempo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(player.TempoPopup.IsOpen || player.Station.Options.EffectiveBpm!=172 ||
                Settings.Load().SetPreset!="Only Neurofunk" || player.Station.Bus.Production.Guest?.Opening?.Text!="Rolling bass over thunder")
                throw new Exception("Desktop form must save the genre and book the requested opener");
            if (!player.Station.Options.LiveSet || player.SetDot.Fill!=(Brush)player.FindResource("Mint"))
                throw new Exception("Desktop set button");
            player.UpdateLayout();
            Capture(player.Chassis,Path.Combine(destination,"set-button.png"));
            player.SetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (player.Station.Options.LiveSet || player.SetDot.Fill!=(Brush)player.FindResource("Soft"))
                throw new Exception("Desktop set off");
            DockedSnapshot(player,829,193,Path.Combine(destination,"startup.png"));
            player.ChatWindow.Toggle();
            player.ListWindow.Toggle();
            await Task.Delay(80);
            Capture(player.Case, Path.Combine(destination, "ready.png"));
            void VerifySize(int width, int height)
            {
                if (Math.Abs(player.ActualWidth - width) > 1 || Math.Abs(player.ActualHeight - height) > 1)
                    throw new Exception($"Unexpected player size {player.ActualWidth} x {player.ActualHeight}");
            }
            VerifySize(285, 193);
            if(new[]{player.ListWindow,player.ChatWindow,player.WordsWindow,player.Screen}.Any(w=>w.HeaderRow.Height.Value!=21))
                throw new Exception("Compact panel headers must match the 21 DIP player bar");
            var radio = player.Station;
            {
                var tone = new float[Song.Hz * 2 * 25];
                for (int i = 0; i < tone.Length; i += 2)
                {
                    double t = i / (2d * Song.Hz);
                    tone[i] = tone[i+1] = (float)(.37*Math.Sin(2*Math.PI*93*t)*Math.Exp(-6*(t%.5))+.09*Math.Sin(2*Math.PI*3800*t));
                }
                var one = new Song(new Tune("Signal One","Techno",120,"","Deep rhythmic pulse and a clear lead vocal.",97)
                    { Vocals=true, Lyrics="[Verse 1]\nWrite our names in the <b>rain</b>\nWatch the streetlights run\n[Chorus]\nIf the night still knows our names\nSend a signal, just one\n[Verse 2]\nDown the last train line\n光が見える\nEncore une nuit\nEin kleiner Stern\n[Chorus]\nSend a signal, just one" }, tone, "");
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
                radio.Names.Claim(StudioChat.Desktop,"DJ Booth");
                string tab=Guid.NewGuid().ToString("N"),lease=ListenerNames.WebSession(tab,true);
                var visitor=Guid.NewGuid();
                radio.Names.Claim(lease,"Night Owl");
                void Receiver(byte[] samples) { }
                void Retry(byte[] samples) { }
                radio.Bus.Connect(lease,Receiver,visitor);
                radio.Bus.Connect(lease,Retry);
                using var guestMeter=player.Rewards.Open(visitor,tab);
                guestMeter.Sent(true);
                player.ShowAudience();
                if (!player.AudienceNames.Children.OfType<DockPanel>().Select(row=>row.Children.OfType<TextBlock>().Last().Text)
                        .SequenceEqual(new[]{"DJ Booth","Night Owl"}))
                    throw new Exception("Listener tooltip missed an active stream");
                var grant=player.AudienceNames.Children.OfType<DockPanel>().SelectMany(row=>row.Children.OfType<Button>()).Single();
                grant.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(player.Rewards.Status(visitor,tab).Balance!=10) throw new Exception("Desktop reward was not credited");
                player.AudienceCard.Measure(new Size(330,360));
                player.AudienceCard.Arrange(new Rect(player.AudienceCard.DesiredSize));
                Capture(player.AudienceCard,Path.Combine(destination,"reward-desktop.png"));
                player.RefreshUI();
                if(player.TempoReading.Text!="120 BPM" || player.TempoReading.Focusable)
                    throw new Exception("Read-only tempo");
                player.SetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!player.TempoPopup.IsOpen || player.SetGenre.Text!="Neurofunk" || player.SetWish.Text!="")
                    throw new Exception("Opening text must not leak into the next booking");
                player.SetWish.Text="Start with rolling bass and a thunderstorm";
                player.TempoInput.Text="144";
                await Task.Delay(120);
                Capture((FrameworkElement)player.TempoPopup.Child,Path.Combine(destination,"tempo-desktop.png"));
                player.CancelSet.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(radio.Options.EffectiveBpm!=0 || one.Track.Bpm!=120 || player.TempoReading.Text!="120 BPM" || radio.Options.LiveSet)
                    throw new Exception("Cancelling must leave radio untouched");
                player.WordsWindow.Toggle();
                player.WordsWindow.UpdateLayout();
                await Task.Delay(150);
                if (player.LyricsTitle.Text!="Signal One" || player.LyricLines.Blocks.Count<10 ||
                    player.LyricsScroll.ExtentHeight<=player.LyricsScroll.ViewportHeight || player.Volume.ActualWidth<210 ||
                    player.LyricLines.Blocks.FirstBlock?.NextBlock is not System.Windows.Documents.Paragraph verse ||
                    verse.Inlines.LastInline?.FontWeight!=FontWeights.Bold)
                    throw new Exception($"Lyrics, formatting or volume range missing. Title {player.LyricsTitle.Text}, lines {player.LyricLines.Blocks.Count}, scroll {player.LyricsScroll.ExtentHeight}/{player.LyricsScroll.ViewportHeight}, volume {player.Volume.ActualWidth}");
                player.LyricsScroll.SelectAll();
                if (!player.LyricsScroll.IsReadOnly || !player.LyricsScroll.Selection.Text.Contains("names in the rain") ||
                    !player.LyricsScroll.Selection.Text.Contains("光が見える") ||
                    !ApplicationCommands.Copy.CanExecute(null,player.LyricsScroll)) throw new Exception("Cannot select and copy lyrics");
                player.LyricsScroll.Selection.Select(verse.ContentStart,verse.ContentStart);
                player.LyricsScroll.ScrollToHome();
                Capture(player.WordsWindow.Frame,Path.Combine(destination,"lyrics.png"));
                player.WordsWindow.Toggle();
                player.RefreshRotation();
                var genres=radio.Options.Genres.Order(StringComparer.OrdinalIgnoreCase).ToArray();
                if (!player.RotationNames.Items.Cast<string>().SequenceEqual(genres))
                    throw new Exception("Rotation must contain the active genres in order");
                player.RotationCard.Measure(new Size(252,340));
                player.RotationCard.Arrange(new Rect(player.RotationCard.DesiredSize));
                Capture(player.RotationCard,Path.Combine(destination,"rotation.png"));
                var beforeRotation=radio.Options;
                radio.Options=beforeRotation with { Genres=Genre.All.Select(g=>g.Name).ToArray() };
                player.RefreshUI();
                player.RefreshRotation();
                player.RotationCard.UpdateLayout();
                if (player.RotationNames.Items.Count!=radio.Options.Genres.Length || player.RotationCard.ActualHeight>320)
                    throw new Exception("Large rotation did not stay scrollable");
                radio.Options=beforeRotation;
                player.RefreshUI();
                player.RefreshRotation();
                radio.Bus.Disconnect(Retry);
                radio.Bus.Disconnect(Receiver);
                radio.Names.Release("fixture");
                radio.Names.Release(StudioChat.Desktop);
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
                void KeyPress(Key key,bool handled=true)
                {
                    // These are unmodified shortcuts. WPF reads modifier state from
                    // the physical keyboard even for a synthetic routed event.
                    for (int retry = 0; retry < 80 && Keyboard.Modifiers != ModifierKeys.None; retry++) Thread.Sleep(25);
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(player), 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    player.RaiseEvent(args);
                    if (args.Handled!=handled) throw new Exception($"Unexpected key handling for {key}, modifiers {Keyboard.Modifiers}, focus {Keyboard.FocusedElement}");
                }
                if (!player.DownloadButton.IsEnabled || player.DownloadButton.Tag is not Guid id || id != one.Download.Id)
                    throw new Exception("Missing current track download");
                KeyPress(Key.L);
                var playlist = player.Playlist;
                await Task.Delay(80);
                if (playlist.Rows.Items.Count != 2 || playlist.Empty.IsVisible) throw new Exception("Playlist rows");
                static IEnumerable<DependencyObject> Children(DependencyObject element)
                {
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                    {
                        var child=VisualTreeHelper.GetChild(element,i);
                        yield return child;
                        foreach(var item in Children(child)) yield return item;
                    }
                }
                var prompts=Children(playlist.Rows).OfType<DockPanel>().Where(x=>x.ToolTip is ToolTip).ToArray();
                if(prompts.Length!=2 || prompts[0].DataContext is not PlaylistLine {HasPrompt:true} ||
                    prompts[1].DataContext is not PlaylistLine {HasPrompt:false}) throw new Exception("Missing desktop prompt");
                var tip=(ToolTip)prompts[0].ToolTip;
                tip.PlacementTarget=prompts[0];
                tip.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
                tip.IsOpen=true;
                await Task.Delay(80);
                if(!Children(tip).OfType<TextBlock>().Any(b=>b.Text==one.Track.Prompt && b.TextWrapping==TextWrapping.Wrap))
                    throw new Exception("Prompt tooltip did not bind the full music description");
                Capture(tip,Path.Combine(destination,"prompt.png"));
                tip.IsOpen=false;
                if(playlistOnly)
                {
                    Capture(player.ListWindow.Frame,Path.Combine(destination,"list.png"));
                    File.WriteAllText(Path.Combine(destination,"review.log"),"OK");
                    Application.Current.Shutdown(0);
                    return;
                }
                VerifySize(285, 193);
                if (Math.Abs(player.ListWindow.ActualWidth - 272) > 1 || Math.Abs(player.ListWindow.Left - player.Left - 285) > 1)
                    throw new Exception($"Right dock {player.ListWindow.ActualWidth}/{player.ListWindow.Width} left {player.ListWindow.Left}, PC {player.Left}, width {player.Width}");
                KeyPress(Key.L);
                await Task.Delay(65);
                VerifySize(285, 193);
                var beforeVisuals=radio.Options;
                radio.Options=beforeVisuals with {Visual=47,VisualSeconds=0};
                KeyPress(Key.V);
                var screen=player.OwnedWindows.OfType<SideWindow>().SingleOrDefault(w=>w.Heading.Text=="Visuals");
                if (screen==null || !screen.Docked) throw new Exception("Visuals must use the magnetic panel frame");
                var visual=player.Visuals!;
                screen.UpdateLayout();
                double x0=screen.Left, y0=screen.Top;
                player.MoveForReview(player,23,9);
                if(Math.Abs(screen.Left-x0-23)>1 || Math.Abs(screen.Top-y0-9)>1)
                    throw new Exception("Visualizer must follow the player");
                player.MoveForReview(screen,100,-100);
                if(!screen.Floating) throw new Exception("Pull visualizer away");
                KeyPress(Key.L);
                var right=player.ListWindow;
                player.MoveForReview(screen,right.Left+right.Width-screen.Left-4,right.Top-screen.Top);
                if(screen.Link?.Parent(4)!=2 || Math.Abs(screen.Left-right.Left-right.Width)>1)
                    throw new Exception("Snap visuals to playlist");
                double previous=screen.Left;
                player.MoveForReview(right,60,30);
                if(Math.Abs(screen.Left-previous-60)>1) throw new Exception("Drag linked visualizer with playlist");
                player.MoveForReview(screen,-130,-420,alone:true);
                if(!screen.Floating) throw new Exception("Shift-drag separates the visualizer");
                right.Attach(right.Home);
                KeyPress(Key.L);
                player.MoveForReview(screen,player.Left-screen.Left,player.Top-screen.Top-screen.Height+4);
                if(!screen.Docked || screen.Link?.Edge!=DockEdge.Top) throw new Exception("Snap visualizer back");
                screen.Width=552;
                screen.Height=350;
                screen.RememberSize();
                var layout=screen.Placement;
                if(layout.Width!=552 || layout.Height!=350) throw new Exception("Resized magnetic visualizer");
                Capture(screen.Frame,Path.Combine(destination,"visual-frame.png"));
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
                    view[2]!.GetValue<double>() <= 0 || !view[3]!.GetValue<bool>() || !view[5]!.GetValue<bool>())
                    throw new Exception("Native visual " + view.ToJsonString());
                using (var target = File.Create(Path.Combine(destination, "native-visual.png"))) await visual.Capture(target);
                // Exercise the full physical drawing buffer without moving the window onto the user's screen.
                var scale=VisualTreeHelper.GetDpi(screen);
                visual.ToggleFull(maximize:false);
                screen.Width=3840/scale.DpiScaleX;
                screen.Height=1600/scale.DpiScaleY;
                screen.UpdateLayout();
                player.MoveForReview(player,13,8);
                if (screen.Width<3800/scale.DpiScaleX) throw new Exception("Dock layout resized fullscreen visuals");
                await Task.Delay(650);
                var dimensions=JsonNode.Parse(await visual.InspectSize())!.AsArray().Select(n=>n!.GetValue<int>()).ToArray();
                if (dimensions[0]<3836 || dimensions[1]<1596 || dimensions[0]!=dimensions[2] || dimensions[1]!=dimensions[3] ||
                    dimensions[0]!=dimensions[4] || dimensions[1]!=dimensions[5])
                    throw new Exception("Native WebGL size "+string.Join(",",dimensions));
                File.WriteAllText(Path.Combine(destination,"render-size.txt"),string.Join(" x ",dimensions.Take(2)));
                visual.ToggleFull(maximize:false);
                if (screen.Placement!=layout || screen.Width!=552 || screen.Height!=350 || !screen.Docked ||
                    Math.Abs(screen.Top+screen.Height-player.Top)>1) throw new Exception("Fullscreen must restore the dock");
                KeyPress(Key.V);
                radio.Options=beforeVisuals;
                if (screen.IsVisible || player.Visuals!=null) throw new Exception("Closing visuals must release the web view");
                KeyPress(Key.Home);
                if (radio.Bus.State.Frame != 0) throw new Exception("Restart");
                KeyPress(Key.M);
                if (player.Volume.Value != 0) throw new Exception("Mute");
                KeyPress(Key.M);
                if (player.Volume.Value <= 0) throw new Exception("Unmute");
                player.Volume.Value = 21;
                player.Volume.Value = 0;
                player.PrepareOutput(phoneOnly: true);
                if (!radio.Bus.Muted || radio.Listeners != 0) throw new Exception("Phone unmuted PC");
                player.PrepareOutput(phoneOnly: false);
                if (player.Volume.Value != 21 || radio.Bus.Muted || radio.Listeners != 1)
                    throw new Exception("PC Play did not restore volume");
                player.Volume.Value = 45;
                player.SetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                player.SetGenre.Text="";
                player.SaveTempo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                KeyPress(Key.N,handled:false);
                if (!radio.Options.LiveSet || player.Skip.IsEnabled || radio.Bus.State.Skip)
                    throw new Exception("Set mode must disable Next and the N key");
                player.SetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (radio.Options.LiveSet || !player.Skip.IsEnabled)
                    throw new Exception("Radio mode should restore Next");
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
                if (radio.Names.Claim("friend","lena") != "lena2") throw new Exception("Desktop name reservation");
                player.ListenerName.Text = "Alex";
                player.Note.Text = "Anyone else listening on the night bus?";
                player.SendNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (radio.Inbox.Count != 0 || radio.Inbox.Chat.Recent().Json == null) throw new Exception("Room conversation");
                radio.Inbox.Chat.React(new(2,"🔥",true),"Mara");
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
                VerifySize(285, 193);
                if (player.Messages.Items.Count != 3 || player.Messages.Items[2] is not ChatLine { Name: "Mara", Quote.Name: "Lena" } ||
                    !player.ChatPanel.IsVisible || !list.IsVisible) throw new Exception("Side panels");
                if (player.Messages.Items[1] is not ChatLine { Reactions: [{ Hosts: "Mara", Count: 1 }] } item) throw new Exception("Host chip");
                var buttons = player.ReactionChoices(item);
                if (buttons.Children.Count != 14) throw new Exception("Emoji choices");
                ((Button)buttons.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (player.Messages.Items[1] is not ChatLine { Reactions: [{ Mine: true, Count: 2 }] }) throw new Exception("Tap host chip");
                DockedSnapshot(player, 829, 193, Path.Combine(destination,"panels-compact.png"));
                player.SwitchSize();
                await Task.Delay(80);
                VerifySize(570, 386);
                DockedSnapshot(player, 1242, 386, Path.Combine(destination,"panels.png"));
                Capture(player.ListWindow.Frame, Path.Combine(destination,"playlist.png"));
                radio.Bus.Narrate(new(two.Track.Seed, three.Track.Seed, "Mara", new float[Song.Hz],
                    Script: "Night bus crew, watch those city lights blur. Here's After Hours."));
                for (int step = 0; step < 11; step++)
                {
                    for (int part = 0; part < 220; part++) radio.Bus.Read(pcm, 0, pcm.Length);
                    radio.Bus.Load(new Song(two.Track with { Title = "New take " + step },tone,""));
                    radio.Bus.Skip();
                }
                player.RefreshUI();
                list.Refresh(radio);
                await Task.Delay(80);
                if (player.Messages.Items.Count != 4 || player.Messages.Items[3] is not ChatLine
                    { Transition: true, Name: "Mara", Song: "After Hours", Reply: null })
                    throw new Exception("Unprompted transition in chat");
                radio.Inbox.Chat.FinishTyping(radio.Inbox.Chat.Recent(forTyping:true),"Mara","Save me a window seat!");
                player.RefreshUI();
                await Task.Delay(50);
                if (player.Messages.Items[4] is not ChatLine { ChatTo: "Alex", Name: "Mara", Reply: null, Quote.Name: "Alex" })
                    throw new Exception("Text-only host reply");
                Capture(player.ChatWindow.Frame, Path.Combine(destination, "chat-transitions.png"));
                list.Scroll.ScrollToEnd();
                await Task.Delay(80);
                if (list.Scroll.VerticalOffset < 1 || list.Rows.Items.Count < 11) throw new Exception("Long playlist");
                Capture(player.ListWindow.Frame, Path.Combine(destination,"playlist-long.png"));
                var chatWindow = player.ChatWindow;
                var listWindow = player.ListWindow;
                var playback = radio.Bus.State;
                var firstLeft = player.Left;
                chatWindow.Width = 418;
                chatWindow.Height = 486;
                chatWindow.RememberSize();
                listWindow.Width = 405;
                listWindow.Height = 525;
                listWindow.RememberSize();
                await Task.Delay(60);
                if (player.Left != firstLeft || Math.Abs(chatWindow.Left + 418 - firstLeft) > 1 || Math.Abs(listWindow.Left - firstLeft - 570) > 1 ||
                    Math.Abs(chatWindow.ActualHeight - 486) > 1 || Math.Abs(listWindow.ActualHeight - 525) > 1) throw new Exception("Resize docked");
                VerifySize(570,386);
                player.ListenerName.Text = "Lena";
                player.Note.Text = "The night bus is still here";
                chatWindow.DockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                player.MoveForReview(listWindow, 72, 0);
                await Task.Delay(65);
                if (!listWindow.Floating || !chatWindow.Floating || !player.FloatingInput.IsVisible ||
                    player.FloatName.Text != "Lena" || player.FloatNote.Text != player.Note.Text)
                    throw new Exception("Floating composer");
                var savedX = chatWindow.Left;
                var savedRight = listWindow.Left;
                player.Left += 45;
                chatWindow.Height = 445;
                chatWindow.RememberSize();
                await Task.Delay(60);
                if (chatWindow.Left != savedX || listWindow.Left != savedRight || Math.Abs(listWindow.ActualHeight - 525) > 1)
                    throw new Exception("Windows did not float independently");
                Capture(chatWindow.Frame, Path.Combine(destination,"chat-window.png"));
                Capture(listWindow.Frame, Path.Combine(destination,"playlist-window.png"));
                var longDraft="Play techno\nLyrics:\n[Verse]\n"+string.Concat(Enumerable.Repeat("Long song line\n",150))+"[Chorus]\nFinal line";
                player.FloatNote.Text=longDraft;
                player.UpdateLayout();
                chatWindow.UpdateLayout();
                if(player.Note.Text.ReplaceLineEndings("\n")!=longDraft || player.Note.Height<=38 ||
                    player.FloatNote.ExtentHeight<=player.FloatNote.ViewportHeight ||
                    player.Note.ExtentHeight<=player.Note.ViewportHeight) throw new Exception("Multiline lyrics editor");
                player.FloatNote.Text = "Updated draft";
                if (player.Note.Text != "Updated draft" || !player.FloatSend.IsEnabled) throw new Exception("Two-way draft");
                player.FloatSend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (player.Note.Text.Length != 0 || player.FloatNote.Text.Length != 0 ||
                    radio.Inbox.Chat.Read(false).Last().Text != "Updated draft") throw new Exception("Send from popup");
                player.FloatNote.Text = "Unsent text";
                chatWindow.Close();
                if (chatWindow.IsVisible) throw new Exception("Panel close");
                chatWindow.Toggle();
                await Task.Delay(50);
                if (!chatWindow.Floating || player.FloatNote.Text != "Unsent text" || Math.Abs(chatWindow.ActualHeight - 445) > 1)
                    throw new Exception("Panel reopen");
                player.MoveForReview(chatWindow, player.Left - chatWindow.Width + 6 - chatWindow.Left,
                    player.Top + 8 - chatWindow.Top);
                listWindow.DockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                player.Top -= 24;
                await Task.Delay(55);
                if (!listWindow.Docked || !chatWindow.Docked || chatWindow.Top != player.Top || listWindow.Top != player.Top ||
                    Math.Abs(chatWindow.Left + chatWindow.ActualWidth - player.Left) > 1 || player.FloatingInput.IsVisible ||
                    player.Note.Text != "Unsent text" || radio.Bus.State != playback)
                    throw new Exception("Reattach altered draft, position or playback");
                void MoveTo(Window window, double x, double y, bool alone = false) =>
                    player.MoveForReview(window, x - window.Left, y - window.Top, alone);
                void CheckFlush(Window upper, Window lower, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
                {
                    if (Math.Abs(upper.Top + upper.Height - lower.Top) > 1 || Math.Abs(upper.Left - lower.Left) > 1)
                        throw new Exception($"Stack at {line} {upper.Left}, {upper.Top} + {upper.Height} vs {lower.Left}, {lower.Top}");
                }
                MoveTo(listWindow, chatWindow.Left + 9, chatWindow.Top + chatWindow.Height - 10);
                if (Math.Abs(chatWindow.Left + chatWindow.Width - listWindow.Left - listWindow.Width) > 1)
                    throw new Exception("Far edge alignment");
                MoveTo(listWindow, chatWindow.Left + 2, chatWindow.Top + chatWindow.Height - 8);
                CheckFlush(chatWindow,listWindow);
                if (listWindow.Link is not { Other: true, Edge: DockEdge.Bottom }) throw new Exception("Panel snap");
                player.MoveForReview(player,80,60);
                CheckFlush(chatWindow,listWindow);
                if (Math.Abs(chatWindow.Left + chatWindow.Width - player.Left) > 1) throw new Exception("Group movement");
                player.MoveForReview(player,110,10,true);
                if (!chatWindow.Floating || listWindow.Floating || !player.FloatingInput.IsVisible)
                    throw new Exception("Free pair and composer");
                player.MoveForReview(chatWindow,-70,-50);
                CheckFlush(chatWindow,listWindow);
                MoveTo(player,chatWindow.Left - player.Width + 8,chatWindow.Top + 6);
                if (chatWindow.Link is not { Edge: DockEdge.Right } || player.FloatingInput.IsVisible)
                    throw new Exception("Reverse magnet");
                player.SwitchSize();
                await Task.Delay(60);
                CheckFlush(chatWindow,listWindow);
                if (Math.Abs(player.Left + player.Width - chatWindow.Left) > 1) throw new Exception("Compact chain");
                player.SwitchSize();
                MoveTo(chatWindow,player.Left+7,player.Top+player.Height+4);
                CheckFlush(player,chatWindow);
                CheckFlush(chatWindow,listWindow);
                chatWindow.Height += 40;
                chatWindow.RememberSize();
                CheckFlush(chatWindow,listWindow);
                MoveTo(listWindow,player.Left+6,player.Top-listWindow.Height-9);
                CheckFlush(listWindow,player);
                var lyrics=player.WordsWindow;
                lyrics.Toggle();
                lyrics.SetFloating(true);
                lyrics.Width=345;
                lyrics.Height=470;
                lyrics.RememberSize();
                MoveTo(lyrics,listWindow.Left+3,listWindow.Top-lyrics.Height+5);
                CheckFlush(lyrics,listWindow);
                player.MoveForReview(player,35,15);
                CheckFlush(lyrics,listWindow);
                if (lyrics.Link?.Parent(3)!=2 || lyrics.Height!=470) throw new Exception("Lyrics magnetic chain");
                lyrics.Toggle();
                if (player.Note.Text != "Unsent text" || radio.Bus.State != playback)
                    throw new Exception("Snapping changed draft or playback");
                Keyboard.ClearFocus();
                player.Note.Clear();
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
                double shortHeight = player.Height;
                try
                {
                    radio.Inbox.TryAdd("@Mara any new tips?","Kay");
                    radio.Inbox.TryAdd("Play a chunky acid beat","Eve");
                    radio.Bus.Load(new Song(two.Track with { Listener = message with { Name = "Sam", Context = message.Context! with { Text = "A slow trip through space, please" } } }, one.Pcm, ""));
                    player.RefreshUI();
                    await Task.Delay(70);
                    if (player.QueueRows.Items.Count != 3 || ((QueueRow)player.QueueRows.Items[0]).Name != "Sam" ||
                        player.OnAirName.Text != "Alex") throw new Exception("Waiting and ready messages");
                    if (player.Height < 270 || player.QueueScroll.ActualHeight < 90)
                        throw new Exception($"Queued messages clipped {player.Height} queue {player.QueueScroll.ActualHeight} rows {player.QueueRows.DesiredSize}");
                    Capture(player.Case, Path.Combine(destination, "requests.png"),144);
                    var request = (ContentPresenter)player.QueueRows.ItemContainerGenerator.ContainerFromIndex(2);
                    if (player.QueueRows.ItemTemplate.FindName("ShortlistButton",request) is not Button { IsVisible:true } promote)
                        throw new Exception("Missing private shortlist control");
                    promote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (radio.Inbox.Peek()?.Name != "Eve" || player.QueueRows.Items[1] is not QueueRow { Shortlisted:true })
                        throw new Exception("Owner shortlist did not preserve the ready song");
                    await Task.Delay(70);
                    Capture(player.Case,Path.Combine(destination,"shortlisted.png"),144);
                }
                finally { while (radio.Inbox.Peek() is { } queuedPost) radio.Inbox.Delivered(queuedPost); }
                var longMessage = string.Concat(Enumerable.Repeat("WOW! Which wave was my favourite? MIDNIGHT WAVE, hands down! ", 5))[..236] + "END!";
                var longNote = message with { Context = message.Context! with { Text = longMessage } };
                radio.Bus.Clear();
                radio.Bus.Load(new Song(one.Track with { Listener = longNote },one.Pcm,""));
                player.RefreshUI();
                await Task.Delay(80);
                Capture(player.Case, Path.Combine(destination,"onair-long.png"),144);
                if (player.Height <= shortHeight || player.OnAirScroll.ScrollableHeight < 1 ||
                    player.OnAirScroll.ActualHeight < 139 || player.OnAirScroll.VerticalOffset != 0)
                    throw new Exception($"Long on-air note {shortHeight} vs {player.Height} scroll {player.OnAirScroll.ScrollableHeight} x {player.OnAirScroll.ActualHeight} at {player.OnAirScroll.VerticalOffset}, text {player.OnAirText.ActualHeight}");
                player.OnAirScroll.ScrollToBottom();
                await Task.Delay(50);
                if (Math.Abs(player.OnAirScroll.ScrollableHeight - player.OnAirScroll.VerticalOffset) > 1)
                    throw new Exception("End of on-air message not reachable");
                Capture(player.Case, Path.Combine(destination,"onair-end.png"),144);
                player.SwitchSize();
                await Task.Delay(60);
                Capture(player.Case, Path.Combine(destination,"onair-full.png"));
                player.SwitchSize();
                radio.Bus.Clear();
                player.RefreshUI();
                await Task.Delay(70);
                VerifySize(285, 193);
            }
            var dialog = new OptionsWindow(radio.Options);
            Open(dialog);
            await Task.Delay(100);
            Capture(dialog.ShellBoard, Path.Combine(destination, "settings.png"));
            if (dialog.LengthRange.IsVisible) throw new Exception("Fixed length shows random limits");
            dialog.RandomLength.IsChecked = true;
            dialog.UpdateLayout();
            if (!dialog.LengthRange.IsVisible || dialog.MinTime.Text != "2:00" || dialog.MaxTime.Text != "10:00")
                throw new Exception("Random length defaults");
            dialog.MaxTrack.Value = 75;
            if (dialog.MinTrack.Value != 60) throw new Exception("Lower track limit follows the maximum");
            dialog.MinTrack.Value = 585;
            if (dialog.MaxTrack.Value != 600) throw new Exception("Upper track limit follows the minimum");
            dialog.MinTrack.Value = 180;
            dialog.MaxTrack.Value = 300;
            dialog.Short.IsChecked = true;
            if (dialog.LengthRange.IsVisible) throw new Exception("Fixed length hides limits");
            dialog.RandomLength.IsChecked = true;
            await Task.Delay(70);
            if (dialog.MinTime.Text != "3:00" || dialog.MaxTime.Text != "5:00")
                throw new Exception("Random length lost after switching preset");
            Capture(dialog.ShellBoard, Path.Combine(destination, "settings-range.png"));
            if(dialog.SetPreset.SelectedItem as string!=SetStyles.Auto || !dialog.SetPreset.IsVisible)
                throw new Exception("Missing set preset before starting a set");
            dialog.SetPreset.SelectedItem="Drum & Bass";
            dialog.LiveSet.IsChecked=true;
            Click(dialog.LiveSet);
            dialog.UpdateLayout();
            if(dialog.TrackLength.IsVisible || dialog.LengthRange.IsVisible) throw new Exception("Set shows fixed duration");
            if(dialog.SetPreset.SelectedItem as string!="Drum & Bass") throw new Exception("Set lost its preset");
            Capture(dialog.ShellBoard,Path.Combine(destination,"settings-set.png"));
            dialog.LiveSet.IsChecked=false;
            Click(dialog.LiveSet);
            dialog.UpdateLayout();
            if(!dialog.LengthRange.IsVisible || dialog.MinTime.Text!="3:00") throw new Exception("Set lost duration preferences");
            if (dialog.ActualWidth < 670) throw new Exception("Settings scaled with player");
            dialog.Scroll.ScrollToEnd();
            await Task.Delay(60);
            if (dialog.Scroll.VerticalOffset < 1) throw new Exception("Scroll");
            Capture(dialog.ShellBoard, Path.Combine(destination, "bottom.png"));
            CheckBox[] Boxes() => dialog.Groups.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>()
                .SelectMany(x => x.Children.OfType<CheckBox>()).ToArray();
            void Click(System.Windows.Controls.Primitives.ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            bool missingChoiceRejected = false;
            saveTest.ContentRendered += (_, _) =>
            {
                saveTest.Male.IsChecked = true;
                saveTest.Instrumental.IsChecked = true;
                ((RadioButton)saveTest.Presets.Children[47]).IsChecked = true;
                saveTest.Shuffle.IsChecked = false;
                saveTest.KeepMusic.SelectedIndex = -1;
                saveTest.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!saveTest.IsVisible) return;
                missingChoiceRejected = saveTest.Feedback.Text.Length != 0;
                saveTest.KeepMusic.SelectedIndex = 1;
                saveTest.KeepNarrator.SelectedIndex = 0;
                saveTest.Banter.IsChecked = false;
                saveTest.EnableHost.IsChecked = false;
                saveTest.RandomLength.IsChecked = true;
                saveTest.MinTrack.Value = 180;
                saveTest.MaxTrack.Value = 300;
                saveTest.EnablePhone.IsChecked = true;
                saveTest.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            if (saveTest.ShowDialog() != true || !missingChoiceRejected || Settings.Load() is not { MusicFiles: Retention.Limited, NarratorFiles: Retention.None, Visual: 47, VisualSeconds: 0, Mixed: false, Male: true, Narrator: false, ExplicitBanter: false, Seconds: 0, RandomRange: { Min:180, Max:300 }, Compact: true, PhoneEnabled: true })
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
