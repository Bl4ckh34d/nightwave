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

    // IDs 1..4 match the persisted links and the drag array below.
    SideWindow[] Panels => [ChatWindow, ListWindow, WordsWindow, Screen];
    void ValidatePanelLinks()
    {
        var panels = Panels;
        for (int i=1; i<=panels.Length; i++)
        {
            int parent=i;
            for (int steps=0; parent>0; steps++)
            {
                if (parent>panels.Length || steps>=panels.Length)
                {
                    panels[i-1].Attach(panels[i-1].Home);
                    break;
                }
                parent=panels[parent-1].Link?.Parent(parent) ?? 0;
            }
        }
    }

    // Lay out parent windows before their children. Closing the parent only
    // suspends a magnetic link until the same panel is shown again.
    internal void ArrangePanels(SideWindow? opening = null, bool fit = true)
    {
        if (positioning || dragging || !IsLoaded || WindowState != WindowState.Normal || closing) return;
        var panels = Panels;
        bool Shown(int i) => i==0 || (!panels[i-1].Fullscreen && (panels[i-1].IsVisible || panels[i-1]==opening));
        positioning = true;
        try
        {
            var order = new List<int>();
            var links = new DockLink?[panels.Length+1];
            var anchored = new bool[links.Length];
            var boxes = new Box[links.Length];
            anchored[0]=true;
            boxes[0]=Bounds(this);
            void Visit(int i)
            {
                if (i==0 || !Shown(i) || order.Contains(i)) return;
                var p=panels[i-1];
                var link=p.Link;
                if (link!=null && !Shown(link.Parent(i))) link=p.Home;
                if (link!=null)
                {
                    int parent=link.Parent(i);
                    Visit(parent);
                    anchored[i]=anchored[parent];
                }
                links[i]=link;
                order.Add(i);
            }
            for (int i=1; i<=panels.Length; i++) Visit(i);
            bool separateChat = Shown(1) && !anchored[1];
            FloatingInput.Visibility = separateChat ? Visibility.Visible : Visibility.Collapsed;
            ChatWindow.MinHeight = separateChat ? 208 : 164;
            foreach (int i in order)
            {
                var p=panels[i-1];
                boxes[i]=links[i]==null ? Bounds(p) : new Box(0,0,p.PreferredWidth,Math.Max(p.MinHeight,p.PreferredHeight));
            }

            Rect Align()
            {
                Rect group=new(boxes[0].Left,boxes[0].Top,Width,Height);
                foreach (int i in order)
                {
                    if (links[i] is not { } link) continue;
                    int parent=link.Parent(i);
                    var box=link.Place(boxes[i],boxes[parent]);
                    // A resized or temporarily rehomed panel can now occupy an
                    // existing sibling's position. Continue past that sibling.
                    for (int n=0; n<order.Count; n++)
                    {
                        int hit=-1;
                        if (anchored[i] && box.Overlaps(boxes[0])) hit=0;
                        foreach (int j in order)
                        {
                            if (j==i) break;
                            if (anchored[j]==anchored[i] && box.Overlaps(boxes[j])) hit=j;
                        }
                        if (hit<0) break;
                        box=new DockLink(link.Edge).Place(box,boxes[hit]);
                    }
                    boxes[i]=box;
                    if (anchored[i]) group.Union(new Rect(box.Left,box.Top,box.Width,box.Height));
                }
                return group;
            }
            var group=Align();
            var work=fit ? SideWindow.WorkArea(this,Left+Width/2,Top+15) : Rect.Empty;
            if (!work.IsEmpty && order.Any(i=>anchored[i]))
            {
                // Fit the group without overwriting preferred sizes.
                for (int n=order.Count-1; n>=0 && (group.Width>work.Width || group.Height>work.Height); n--)
                {
                    int i=order[n];
                    if (!anchored[i]) continue;
                    var p=panels[i-1];
                    boxes[i]=boxes[i] with {
                        Width=Math.Max(p.MinWidth,boxes[i].Width-Math.Max(0,group.Width-work.Width)),
                        Height=Math.Max(p.MinHeight,boxes[i].Height-Math.Max(0,group.Height-work.Height))
                    };
                    group=Align();
                }
                double dx=Math.Clamp(group.Left,work.Left,Math.Max(work.Left,work.Right-group.Width))-group.Left;
                double dy=Math.Clamp(group.Top,work.Top,Math.Max(work.Top,work.Bottom-group.Height))-group.Top;
                boxes[0]=boxes[0].Move(dx,dy);
                Left=boxes[0].Left;
                Top=boxes[0].Top;
                Align();
            }
            foreach (int i in order)
                if (links[i]!=null) panels[i-1].Place(boxes[i]);
        }
        finally { positioning=false; }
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
        readonly Box?[] start, current;
        readonly bool[] moving;
        readonly bool alone;
        Snap? snap;
        bool moved;
        int highlight = -1;

        internal WindowMove(Player owner, Window source, bool alone)
        {
            player = owner;
            this.alone = alone;
            windows = [owner, ..owner.Panels];
            links = [null, ..owner.Panels.Select(panel=>panel.Link)];
            current = new Box?[windows.Length];
            moving = new bool[windows.Length];
            start = windows.Select(w => w.IsVisible && w is not SideWindow {Fullscreen:true} ? Bounds(w) : (Box?)null).ToArray();
            moving[Array.IndexOf(windows,source)] = true;
            if (alone) return;
            for (int pass = 0; pass < windows.Length; pass++)
                for (int i = 1; i < windows.Length; i++)
                    if (links[i] is { } link && moving[start[link.Parent(i)] != null ? link.Parent(i) : 0])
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
                for (int i = 1; i < windows.Length; i++)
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
            player.ValidatePanelLinks();
            player.dragging = false;
            player.ArrangePanels();
        }
    }
}
