using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Nightwave;

// A local, optional canvas. The WebView never receives the music stream,
// listener messages, station URL, or a handle to the host application.
internal sealed class VisualWindow : Window
{
    readonly WebView2 view;
    readonly float[] wave = new float[96];
    bool closed, waiting, full;
    WindowState prior;
    int lastPreset = -1, lastInterval = -1;
    bool playing;
    internal bool Ready { get; private set; }

    public VisualWindow()
    {
        Title = "Nightwave Visuals";
        Width = 800; Height = 486; MinWidth = 320; MinHeight = 200;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)FindResource("Ink");
        view = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Black,
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Nightwave", "Visuals")
            }
        };
        Content = view;
        Loaded += Connect;
        Closed += (_, _) => { closed = true; Ready = false; view.Dispose(); };
    }

    async void Connect(object sender, RoutedEventArgs e)
    {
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
                    case "exit": if (full) ToggleFull(); else Close(); break;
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

    void ToggleFull()
    {
        if (!full) prior = WindowState;
        WindowState = WindowState.Normal;
        WindowStyle = full ? WindowStyle.SingleBorderWindow : WindowStyle.None;
        ResizeMode = full ? ResizeMode.CanResize : ResizeMode.NoResize;
        WindowState = full ? prior : WindowState.Maximized;
        full = !full;
    }

    void Fail()
    {
        if (closed) return;
        Ready = false;
        Content = new TextBlock { Text = "Visuals unavailable. Check Microsoft Edge WebView2 Runtime and reopen this window.",
            Foreground = (Brush)FindResource("Text"), Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
    }

    public void Push(Settings options, Spectrum meter, bool play, int tempo = 120, double position = 0, int songScene = 0)
    {
        if (!Ready || waiting || WindowState == WindowState.Minimized) return;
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
