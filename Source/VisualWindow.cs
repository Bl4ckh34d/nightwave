using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Nightwave;

// A local, optional canvas. The WebView never receives the music stream,
// listener messages, station URL, or a handle to the host application.
internal sealed class VisualWindow : IDisposable
{
    readonly SideWindow window;
    readonly Player player;
    readonly WindowChrome chrome;
    Box normal;
    PanelPosition? saved;
    internal PanelPosition Placement => saved ?? window.Placement;
    readonly WebView2 view;
    readonly float[] wave = new float[96];
    bool closed, waiting, full;

    int lastPreset = -1, lastInterval = -1;
    bool playing;
    internal bool Ready { get; private set; }

    internal VisualWindow(SideWindow window,Player player)
    {
        this.window=window;
        this.player=player;
        chrome=WindowChrome.GetWindowChrome(window);
        view = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Black,
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Nightwave", "Visuals")
            }
        };
        view.Loaded += Connect;
        window.Body.Content = view;
    }

    public void Dispose()
    {
        if(closed) return;
        closed=true;
        Ready=false;
        view.Loaded-=Connect;
        window.Body.Content=null;
        view.Dispose();
    }

    async void Connect(object sender, RoutedEventArgs e)
    {
        view.Loaded-=Connect;
        try
        {
            await view.EnsureCoreWebView2Async();
            if (closed) return;
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.ProcessFailed += (_, _) => Fail();
            core.WebMessageReceived += (_, args) =>
            {
                if (closed) return;
                switch (args.TryGetWebMessageAsString())
                {
                    case "ready": Ready = true; break;
                    case "drawn": waiting = false; break;
                    case "full": ToggleFull(); break;
                    case "exit": if (full) ToggleFull(); else window.Toggle(); break;
                }
            };
            var renderer = Encoding.UTF8.GetString(Local.Resource("Shaders.js")) + "\n" +
                Encoding.UTF8.GetString(Local.Resource("Visuals.js"));
            core.NavigateToString($$"""
                <!doctype html><html lang="en"><head>
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
                <style>:root { --screen: #03080f } html,body,canvas { width:100%; height:100%; margin:0; display:block; overflow:clip; background:var(--screen) }</style>
                </head><body><canvas></canvas><script>
                {{renderer}}
                const scene = new NightwaveVisuals(document.querySelector('canvas'));
                const send = msg => chrome.webview.postMessage(msg);
                chrome.webview.addEventListener('message', ({data}) => {
                    try {
                        scene.configure(data.index, data.interval);
                        if (data.play) scene.feed(data.bands,data.wave,data.tempo,data.position);
                        else scene.stop();
                    } finally { send('drawn'); }
                });
                addEventListener('dblclick', () => send('full'));
                addEventListener('keydown', e => {
                    if (e.key === 'F11' || e.key === 'Escape' || e.key.toLowerCase() === 'v') {
                        e.preventDefault(); send(e.key === 'F11' ? 'full' : 'exit');
                    }
                });
                send('ready');
                </script></body></html>
                """);
        }
        catch (Exception ex) { Paths.Log("Visualizer " + ex.Message); Fail(); }
    }

    internal void ToggleFull(bool maximize=true)
    {
        if(closed) return;
        var row=((Grid)window.Frame.Child).RowDefinitions[0];
        if(!full)
        {
            saved=window.Placement;
            normal=new(window.Left,window.Top,window.Width,window.Height);
            window.Fullscreen=full=true;
            window.Handle.Visibility=window.Grip.Visibility=Visibility.Collapsed;
            row.Height=new(0);
            window.Frame.BorderThickness=new(0);
            window.Body.Margin=new(0);
            WindowChrome.SetWindowChrome(window,null);
            window.ResizeMode=ResizeMode.NoResize;
            if(maximize) window.WindowState=WindowState.Maximized;
        }
        else
        {
            window.WindowState=WindowState.Normal;
            window.ResizeMode=ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(window,chrome);
            window.Frame.BorderThickness=new(1);
            window.Body.Margin=chrome.ResizeBorderThickness;
            window.Fullscreen=false;
            window.MatchHeader();
            window.Handle.Visibility=window.Grip.Visibility=Visibility.Visible;
            window.Place(normal);
            window.Fullscreen=full=false;
            saved=null;
            player.ArrangePanels();
        }
    }

    void Fail()
    {
        if (closed) return;
        Ready = false;
        window.Body.Content = new TextBlock { Text = "Visuals unavailable. Check Microsoft Edge WebView2 Runtime and reopen this window.",
            Foreground = (Brush)window.FindResource("Text"), Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
    }

    public void Push(Settings options, Spectrum meter, bool play, int tempo = 120, double position = 0, int songScene = 0)
    {
        if (!Ready || waiting || window.WindowState == WindowState.Minimized) return;
        bool perSong = options.VisualSeconds == VisualOptions.PerSong;
        int preset = perSong ? songScene : options.Visual, interval = perSong ? 0 : options.VisualSeconds;
        if (!play && !playing && lastPreset == preset && lastInterval == interval) return;
        playing = play;
        lastPreset = preset;
        lastInterval = interval;
        meter.SampleWave(wave);
        try
        {
            // At most one frame in flight even on slow GPUs.
            waiting = true;
            view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                index = lastPreset, interval = lastInterval, play, tempo, position, bands = meter.Levels, wave
            }));
        }
        catch (Exception ex) { Paths.Log("Visualizer frame " + ex.Message); Fail(); }
    }
#if DEBUG
    internal Task<string> Inspect() => view.CoreWebView2.ExecuteScriptAsync(
        "[scene.scene,scene.interval,scene.time,scene.bands.some(x=>x>0),scene.surface.width,scene.surface!==scene.canvas]");
    internal Task<string> InspectSize() => view.CoreWebView2.ExecuteScriptAsync(
        "[scene.surface.width,scene.surface.height,Math.round(innerWidth*devicePixelRatio),Math.round(innerHeight*devicePixelRatio),scene.gpu.gl.drawingBufferWidth,scene.gpu.gl.drawingBufferHeight]");
    internal Task Capture(Stream output) => view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
#endif
}
