using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Nightwave;

public partial class Player
{
    bool dragging;
    static Box Bounds(Window w) => new(w.Left, w.Top, w.Width, w.Height);
    void FollowPanels()
    {
        if (!positioning && !dragging && IsLoaded && WindowState == WindowState.Normal)
            ArrangePanels(fit: false);
    }

    // Place the parent first, then its child. Recompute from the stored edge on
    // each resize so switching compact mode or showing a dedication stays flush.
    internal void ArrangePanels(SideWindow? opening = null, bool fit = true)
    {
        if (positioning || dragging || !IsLoaded || WindowState != WindowState.Normal || closing) return;
        bool chat = ChatWindow.IsVisible || opening == ChatWindow;
        bool list = ListWindow.IsVisible || opening == ListWindow;
        if (!chat && !list) return;
        positioning = true;
        try
        {
            var first = chat ? ChatWindow : ListWindow;
            SideWindow? second = chat && list ? ListWindow : null;
            if (second != null && first.Link?.Other == true) (first, second) = (second, first);
            var a = first.Link?.Other == true ? first.Home : first.Link;
            var b = second?.Link;
            bool separateChat = ChatWindow.Floating || (list && ChatWindow.Link?.Other == true && ListWindow.Floating);
            FloatingInput.Visibility = separateChat ? Visibility.Visible : Visibility.Collapsed;
            ChatWindow.MinHeight = separateChat ? 208 : 164;
            var root = Bounds(this);
            var firstBox = Bounds(first);
            var secondBox = second == null ? default : Bounds(second);
            var work = fit ? SideWindow.WorkArea(this, root.Left + Width / 2, root.Top + 15) : Rect.Empty;
            if (a != null) firstBox = Preferred(first);
            if (b != null) secondBox = Preferred(second!);
            Box Preferred(SideWindow panel) => new(0, 0, panel.PreferredWidth, Math.Max(panel.MinHeight, panel.PreferredHeight));

            void Align()
            {
                if (a != null) firstBox = a.Place(firstBox, root);
                if (b != null)
                {
                    secondBox = b.Place(secondBox, b.Other ? firstBox : root);
                    // A large size change can consume space a staggered panel used.
                    if (a != null && (b.Other ? secondBox.Overlaps(root) : secondBox.Overlaps(firstBox)))
                        secondBox = new DockLink(a.Edge).Place(secondBox, firstBox);
                }
            }
            Align();
            bool joinsPlayer = b != null && (!b.Other || a != null);
            if (!work.IsEmpty && (a != null || joinsPlayer))
            {
                // Temporarily trim oversized panels without changing their saved sizes.
                Rect Group()
                {
                    Rect group = new(root.Left, root.Top, Width, Height);
                    if (a != null) group.Union(new Rect(firstBox.Left, firstBox.Top, firstBox.Width, firstBox.Height));
                    if (joinsPlayer) group.Union(new Rect(secondBox.Left, secondBox.Top, secondBox.Width, secondBox.Height));
                    return group;
                }
                Box Fit(Box box, SideWindow panel)
                {
                    var group = Group();
                    return box with
                    {
                        Width = Math.Max(panel.MinWidth, box.Width - Math.Max(0, group.Width - work.Width)),
                        Height = Math.Max(panel.MinHeight, box.Height - Math.Max(0, group.Height - work.Height))
                    };
                }
                if (joinsPlayer) { secondBox = Fit(secondBox, second!); Align(); }
                if (a != null) { firstBox = Fit(firstBox, first); Align(); }
                var group = Group();
                double dx = Math.Clamp(group.Left, work.Left, Math.Max(work.Left, work.Right - group.Width)) - group.Left;
                double dy = Math.Clamp(group.Top, work.Top, Math.Max(work.Top, work.Bottom - group.Height)) - group.Top;
                root = root.Move(dx, dy);
                Left = root.Left;
                Top = root.Top;
                Align();
            }
            if (a != null) first.Place(firstBox);
            if (b != null) second!.Place(secondBox);
        }
        finally { positioning = false; }
    }

    // The pointer delta always comes from the original screen position. Using
    // the snapped position as the next origin would trap the cursor at an edge.
    internal void BeginDrag(Window source, UIElement handle, MouseButtonEventArgs down)
    {
        if (dragging || down.LeftButton != MouseButtonState.Pressed || WindowState != WindowState.Normal) return;
        var start = handle.PointToScreen(down.GetPosition(handle));
        var dpi = VisualTreeHelper.GetDpi(handle);
        var move = new WindowMove(this, source, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (!handle.CaptureMouse()) return;
        dragging = true;
        down.Handled = true;
        handle.MouseMove += Move;
        handle.MouseLeftButtonUp += Release;
        handle.LostMouseCapture += Cancel;

        void Move(object sender, MouseEventArgs e)
        {
            Vector delta = handle.PointToScreen(e.GetPosition(handle)) - start;
            move.Preview(delta.X / dpi.DpiScaleX, delta.Y / dpi.DpiScaleY);
        }
        void Release(object sender, MouseButtonEventArgs e)
        {
            Move(sender, e);
            Finish(true);
            e.Handled = true;
        }
        void Cancel(object sender, MouseEventArgs e) => Finish(false);
        void Finish(bool commit)
        {
            handle.MouseMove -= Move;
            handle.MouseLeftButtonUp -= Release;
            handle.LostMouseCapture -= Cancel;
            if (handle.IsMouseCaptured) handle.ReleaseMouseCapture();
            move.Finish(commit);
        }
    }

#if DEBUG
    internal void MoveForReview(Window source, double dx, double dy, bool alone = false)
    {
        var move = new WindowMove(this, source, alone);
        dragging = true;
        move.Preview(dx, dy);
        move.Finish(true);
    }
#endif

    sealed class WindowMove
    {
        readonly Player player;
        readonly Window[] windows;
        readonly DockLink?[] links;
        readonly Box?[] start, current = new Box?[3];
        readonly bool[] moving = new bool[3];
        readonly bool alone;
        Snap? snap;
        bool moved;
        int highlight = -1;

        internal WindowMove(Player owner, Window source, bool alone)
        {
            player = owner;
            this.alone = alone;
            windows = [owner, owner.ChatWindow, owner.ListWindow];
            links = [null, owner.ChatWindow.Link, owner.ListWindow.Link];
            start = windows.Select(w => w.IsVisible ? Bounds(w) : (Box?)null).ToArray();
            moving[Array.IndexOf(windows,source)] = true;
            if (alone) return;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 1; i <= 2; i++)
                    if (links[i] is { } link && moving[link.Other && start[3-i] != null ? 3-i : 0])
                        moving[i] = true;
        }

        internal void Preview(double x, double y)
        {
            if (!moved && Math.Abs(x) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(y) < SystemParameters.MinimumVerticalDragDistance) return;
            moved = true;
            for (int i = 0; i < windows.Length; i++)
                current[i] = moving[i] ? start[i]?.Move(x, y) : start[i];
            snap = alone ? null : Magnets.Find(current, moving);
            Highlight(snap?.Target ?? -1);
            for (int i = 0; i < windows.Length; i++)
            {
                if (!moving[i] || current[i] is not Box box) continue;
                if (snap is { } hit) box = box.Move(hit.X, hit.Y);
                current[i] = box;
                windows[i].Left = box.Left;
                windows[i].Top = box.Top;
            }
        }

        void Highlight(int index)
        {
            if (index == highlight) return;
            if (highlight >= 0) Paint(highlight, highlight == 0 ? "Ink" : "Ridge");
            if (index >= 0) Paint(index, "Mint");
            highlight = index;
            void Paint(int i, string color)
            {
                var border = i == 0 ? player.Chassis : ((SideWindow)windows[i]).Frame;
                border.BorderBrush = (Brush)player.FindResource(color);
            }
        }

        internal void Finish(bool commit)
        {
            Highlight(-1);
            if (moved && commit)
            {
                var after = Magnets.Connect(current, links, moving, snap);
                for (int i = 1; i <= 2; i++)
                {
                    if (start[i] == null) continue;
                    var panel = (SideWindow)windows[i];
                    panel.Attach(after[i]);
                    if (panel.Floating && (moving[i] || links[i] != null)) panel.FitFloating();
                }
            }
            else if (moved)
                for (int i = 0; i < windows.Length; i++)
                    if (start[i] is Box box) { windows[i].Left = box.Left; windows[i].Top = box.Top; }
            player.dragging = false;
            player.ArrangePanels();
        }
    }
}
