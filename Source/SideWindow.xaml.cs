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
    readonly bool left;
    readonly Button toggle;
    bool resizing;
    double customWidth, customHeight;
    internal bool Floating { get; private set; }
    internal bool Docked => IsVisible && !Floating;
    internal double PreferredWidth => customWidth > 0 ? customWidth : player.Station.Options.Compact ? 272 : 336;
    internal double PreferredHeight => customHeight > 0 ? customHeight : player.Height;
    internal PanelPosition Placement => new(Floating, Floating ? Left : 0, Floating ? Top : 0, customWidth, customHeight);

    internal SideWindow(Player player, FrameworkElement view, Button toggle, bool left, PanelPosition? saved)
    {
        this.player = player;
        this.left = left;
        this.toggle = toggle;
        InitializeComponent();
        player.Receiver.Children.Remove(view);
        Body.Content = view;
        Title = "Nightwave — " + (Heading.Text = left ? "Studio chat" : "Playlist");
        IconPath.Data = (Geometry)FindResource(left ? "ChatGlyph" : "PlaylistGlyph");
        AutomationProperties.SetName(Dismiss, "Close " + Heading.Text.ToLowerInvariant());
        Dismiss.ToolTip = AutomationProperties.GetName(Dismiss) + "  (Esc)";
        PreviewKeyDown += player.Shortcut;
        SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Sizing);
        if (saved != null)
        {
            if (saved.Width is >= 252 and <= 32768) customWidth = saved.Width;
            if (saved.Height is >= 164 and <= 32768) customHeight = saved.Height;
            if (saved.Floating && Math.Abs(saved.Left) < 100000 && Math.Abs(saved.Top) < 100000)
            {
                Left = saved.Left;
                Top = saved.Top;
                Floating = true;
            }
        }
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
        DockIcon.LayoutTransform = Floating && !left ? new ScaleTransform(-1,1) : null;
        var chrome = WindowChrome.GetWindowChrome(this);
        chrome.ResizeBorderThickness = Floating ? new Thickness(5) : new Thickness(left ? 5 : 0, 0, left ? 0 : 5, 6);
        Grip.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        GripLines.LayoutTransform = left ? new ScaleTransform(-1, 1) : null;
        WindowChrome.SetResizeGripDirection(Grip, left ? ResizeGripDirection.BottomLeft : ResizeGripDirection.BottomRight);
        if (left)
        {
            MinHeight = Floating ? 208 : 164;
            player.FloatingInput.Visibility = Floating ? Visibility.Visible : Visibility.Collapsed;
        }
        else Detail.Text = Width < 304 ? "320 kbps" : "MP3 / 320 kbps";
    }

    internal void Toggle()
    {
        if (IsVisible) { DismissPanel(); return; }
        Owner ??= player;
        if (Floating) FitFloating();
        else player.ArrangePanels(this);
        toggle.Background = (Brush)FindResource("Sun");
        Show();
        player.RefreshUI();
    }

    void DismissPanel()
    {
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

    internal void Place(double width, double height)
    {
        Width = width;
        Height = height;
        Follow();
    }
    internal void Follow()
    {
        if (Floating || player.WindowState != WindowState.Normal) return;
        Left = left ? player.Left - Width : player.Left + player.Width;
        Top = player.Top;
    }

    void FitFloating()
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
    internal void SetFloating(bool floating, bool dragged = false)
    {
        if (Floating == floating) return;
        Floating = floating;
        UpdateHeader();
        if (floating)
        {
            if (customWidth == 0) customWidth = dragged ? Width : Math.Max(Width, 340);
            if (customHeight == 0) customHeight = Math.Max(Height, left ? 360 : 300);
            if (!dragged)
            {
                Left = left ? player.Left - customWidth - 18 : player.Left + player.Width + 18;
                Top += 22;
            }
            FitFloating();
        }
        player.ArrangePanels(this);
    }

    void MovePanel(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject target || App.OnButton(target)) return;
        if (e.ClickCount == 2) { SetFloating(!Floating); return; }
        var start = new Point(Left, Top);
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        if (WindowState == WindowState.Normal && (start - new Point(Left, Top)).Length > 1)
            FinishMove();
    }

    internal void FinishMove()
    {
        double edge = left ? player.Left - Width : player.Left + player.Width;
        bool snap = Math.Abs(edge - Left) <= 16 && Math.Abs(player.Top - Top) <= 28;
        SetFloating(!snap, dragged: true);
        if (snap) Follow();
    }

    // Only native resize gestures set a custom size. Compact mode, changing
    // track captions and a temporary shortage of screen space must not do so.
    IntPtr Sizing(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SIZING = 0x214, WM_EXITSIZEMOVE = 0x232;
        if (msg == WM_SIZING) resizing = true;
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
        if (!Floating) player.ArrangePanels(this);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (!left && Detail != null) Detail.Text = ActualWidth < 304 ? "320 kbps" : "MP3 / 320 kbps";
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
