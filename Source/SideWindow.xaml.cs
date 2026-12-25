using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Nightwave;

// A docked panel is still a real window. It can extend below the player without
// stretching the player or putting an invisible click target over the desktop.
public partial class SideWindow : Window
{
    readonly Player player;
    readonly bool left, lyrics, visuals;
    internal bool Fullscreen { get; set; }
    readonly Button toggle;
    bool resizing;
    double customWidth, customHeight;
    internal DockLink? Link { get; private set; }
    internal DockLink Home => new(visuals ? DockEdge.Top : lyrics ? DockEdge.Bottom : left ? DockEdge.Left : DockEdge.Right);
    internal bool Floating => Link == null;
    internal bool Docked => IsVisible && !Floating;
    internal double PreferredWidth => customWidth > 0 ? customWidth : visuals ? 800 : lyrics ? player.Width : player.Station.Options.Compact ? 272 : 336;
    internal double PreferredHeight => customHeight > 0 ? customHeight : visuals ? 486 : lyrics ? 360 : player.Height;
    internal PanelPosition Placement => new(Floating, Floating ? Left : 0, Floating ? Top : 0, customWidth, customHeight, Link);

    internal SideWindow(Player player, FrameworkElement? view, Button toggle, bool left, PanelPosition? saved)
    {
        this.player = player;
        this.left = left;
        lyrics = view == player.LyricsPanel;
        visuals = view==null;
        this.toggle = toggle;
        Link = Home;
        InitializeComponent();
        if (visuals)
        {
            MinWidth=320;
            MinHeight=200;
            IconPath.Data=Geometry.Parse("M0 8H3V14H0Z M5 4H8V18H5Z M10 0H13V22H10Z M15 5H18V17H15Z M20 8H23V14H20Z");
            Detail.Text="F11";
            Detail.ToolTip="Double-click the visual or press F11 for fullscreen.";
        }
        else
        {
            player.Receiver.Children.Remove(view!);
            Body.Content = view;
            IconPath.Data = (Geometry)FindResource(lyrics ? "LyricsGlyph" : left ? "ChatGlyph" : "PlaylistGlyph");
        }
        Title = "Nightwave — " + (Heading.Text = visuals ? "Visuals" : lyrics ? "Lyrics" : left ? "Studio chat" : "Playlist");
        AutomationProperties.SetName(Dismiss, "Close " + Heading.Text.ToLowerInvariant());
        Dismiss.ToolTip = AutomationProperties.GetName(Dismiss) + "  (Esc)";
        PreviewKeyDown += player.Shortcut;
        if (left)
        {
            var clear = new MenuItem { Header = "Clear chat history…" };
            clear.Click += async (_, _) => await player.ClearHistory();
            Handle.ContextMenu = new ContextMenu { Items = { clear } };
            Handle.ToolTip += " Right-click to clear history.";
        }
        SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Sizing);
        if (saved != null)
        {
            if (saved.Width is >= 252 and <= 32768) customWidth = Math.Max(MinWidth,saved.Width);
            if (saved.Height is >= 164 and <= 32768) customHeight = Math.Max(MinHeight,saved.Height);
            if (saved.Floating && Math.Abs(saved.Left) < 100000 && Math.Abs(saved.Top) < 100000)
            {
                Left = saved.Left;
                Top = saved.Top;
                Link = null;
            }
            else if (saved.Link is { } link && Enum.IsDefined(link.Edge) && Math.Abs(link.Offset) < 100000)
                Link = link;
        }
        UpdateHeader();
    }

    internal void MatchHeader()
    {
        bool compact=player.Station.Options.Compact;
        if(!Fullscreen) HeaderRow.Height=new(compact?21:42);
        Heading.FontSize=compact?12.5:16;
        Detail.FontSize=compact?10.5:12;
        IconPath.Height=IconPath.Width=compact?14:20;
        IconPath.Margin=compact ? new(6,0,5,0) : new(10,0,7,0);
        Dismiss.MinWidth=DockButton.MinWidth=0;
        Dismiss.Height=DockButton.Height=HeaderRow.Height.Value;
        Dismiss.Width=DockButton.Width=compact?24:34;
        Dismiss.Padding=DockButton.Padding=new(0);
        double scale=compact?.74:1;
        DockIcon.LayoutTransform=new ScaleTransform(scale,scale);
        if(Dismiss.Content is FrameworkElement glyph) glyph.LayoutTransform=new ScaleTransform(scale,scale);
    }

    internal void Attach(DockLink? link)
    {
        if (Link == link) return;
        Link = link;
        UpdateHeader();
    }

    void UpdateHeader()
    {
        var name = (Floating ? "Dock " : "Detach ") + Heading.Text.ToLowerInvariant();
        DockButton.ToolTip = name;
        AutomationProperties.SetName(DockButton, name);
        DockIcon.Data = Geometry.Parse(Floating
            ? "M1,2 H18 V16 H1 Z M7,2 V16 M10,9 H16 M13,6 L10,9 L13,12"
            : "M8,3 H2 V17 H16 V11 M9,10 L18,1 M11,1 H18 V8");
        bool growLeft = Link?.Edge == DockEdge.Left || (left && Floating);
        bool growUp = Link?.Edge == DockEdge.Top;
        DockIcon.LayoutTransform = Floating && !left ? new ScaleTransform(-1,1) : null;
        var chrome = WindowChrome.GetWindowChrome(this);
        chrome.ResizeBorderThickness = Link?.Edge switch
        {
            DockEdge.Left => new Thickness(5,0,0,6), DockEdge.Right => new Thickness(0,0,5,6),
            DockEdge.Top => new Thickness(0,5,6,0), DockEdge.Bottom => new Thickness(0,0,5,6),
            _ => new Thickness(5)
        };
        // WebView2 is a native child. Keep the active resize edges
        // outside its HWND so mouse hits reach the WPF chrome.
        if(visuals) Body.Margin=chrome.ResizeBorderThickness;
        Grip.HorizontalAlignment = growLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Grip.VerticalAlignment = growUp ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        GripLines.LayoutTransform = new ScaleTransform(growLeft ? -1 : 1, growUp ? -1 : 1);
        WindowChrome.SetResizeGripDirection(Grip, growLeft ? ResizeGripDirection.BottomLeft :
            growUp ? ResizeGripDirection.TopRight : ResizeGripDirection.BottomRight);
        Grid.SetRow(Grip, growUp ? 0 : 1);
        if (left) MinHeight = Floating ? 208 : 164;
        else if (!lyrics && !visuals) Detail.Text = Width < 304 ? "320 kbps" : "MP3 / 320 kbps";
    }

    internal void Toggle()
    {
        if (IsVisible) { DismissPanel(); return; }
        Owner ??= player;
        if (Floating) FitFloating();
        player.ArrangePanels(this);
        toggle.Background = (Brush)FindResource("Sun");
        Show();
        player.RefreshUI();
    }

    void DismissPanel()
    {
        if (Fullscreen) player.Visuals?.ToggleFull();
        Hide();
        toggle.Background = (Brush)FindResource("Key");
        player.ArrangePanels();
        if (player.IsVisible) player.Activate();
    }

    void CloseClick(object sender, RoutedEventArgs e) => DismissPanel();
    void HidePanel(object? sender, CancelEventArgs e)
    {
        // Alt+F4 hides the view. The owning player closes its windows on exit.
        if (player.ClosingStation || Application.Current.Dispatcher.HasShutdownStarted) return;
        e.Cancel = true;
        DismissPanel();
    }

    internal void Place(Box bounds)
    {
        Width = bounds.Width;
        Height = bounds.Height;
        Left = bounds.Left;
        Top = bounds.Top;
    }

    internal void FitFloating()
    {
        var work = WorkArea(player, Left + 40, Top + 16);
        if (work.IsEmpty) work = WorkArea(player, player.Left + 24, player.Top + 12);
        Width = PreferredWidth;
        Height = Math.Max(PreferredHeight, MinHeight);
        if (work.IsEmpty) return;
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
        Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height));
    }

    void DockClick(object sender, RoutedEventArgs e) => SetFloating(!Floating);
    internal void SetFloating(bool floating)
    {
        if (Floating == floating) return;
        Attach(floating ? null : Home);
        if (floating)
        {
            if (customWidth == 0) customWidth = Math.Max(Width, 340);
            if (customHeight == 0) customHeight = Math.Max(Height, left ? 360 : 300);
            Left = lyrics || visuals ? player.Left + 24 : left ? player.Left - customWidth - 24 : player.Left + player.Width + 24;
            Top += 22;
            FitFloating();
        }
        player.ArrangePanels(this);
    }

    void MovePanel(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject target || App.OnButton(target)) return;
        if (e.ClickCount == 2) { SetFloating(!Floating); return; }
        player.BeginDrag(this, (UIElement)sender, e);
    }

    // Only native resize gestures set a custom size. Compact mode, changing
    // track captions and a temporary shortage of screen space must not do so.
    IntPtr Sizing(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SIZING = 0x214, WM_EXITSIZEMOVE = 0x232;
        if (msg == WM_SIZING && !Fullscreen) resizing = true;
        if (msg == WM_EXITSIZEMOVE && resizing)
        {
            resizing = false;
            RememberSize();
        }
        return IntPtr.Zero;
    }
    internal void RememberSize()
    {
        customWidth = Width;
        customHeight = Height;
        player.ArrangePanels(this);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (!left && !lyrics && !visuals && Detail != null) Detail.Text = ActualWidth < 304 ? "320 kbps" : "MP3 / 320 kbps";
    }

    // WPF coordinates are device independent. Query the monitor containing the
    // title bar, including a secondary display above or to the left of the PC.
    [StructLayout(LayoutKind.Sequential)]
    struct Area { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Area Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    internal static Rect WorkArea(Visual visual, double x, double y)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(visual);
        var point = new System.Drawing.Point((int)(x * dpi.DpiScaleX), (int)(y * dpi.DpiScaleY));
        var handle = MonitorFromPoint(point, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(handle, ref info)) return Rect.Empty;
        var r = info.Work;
        return new Rect(r.L / dpi.DpiScaleX, r.T / dpi.DpiScaleY, (r.R-r.L) / dpi.DpiScaleX, (r.B-r.T) / dpi.DpiScaleY);
    }
}
