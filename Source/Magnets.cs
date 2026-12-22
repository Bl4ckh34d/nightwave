namespace Nightwave;

// Work in device-independent pixels. The origin can be negative on a second monitor.
internal readonly record struct Box(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public Box Move(double x, double y) => this with { Left = Left + x, Top = Top + y };
    public bool Overlaps(Box other) => Left < other.Right - 1 && Right > other.Left + 1 &&
        Top < other.Bottom - 1 && Bottom > other.Top + 1;
}

internal enum DockEdge { Left, Right, Top, Bottom }

// A panel follows the player or the other panel. Keep a deliberately staggered
// layout when resizing, and preserve a flush far edge when it was aligned.
internal sealed record DockLink(DockEdge Edge, bool Other = false, double Offset = 0, bool End = false)
{
    public Box Place(Box panel, Box anchor)
    {
        bool side = Edge is DockEdge.Left or DockEdge.Right;
        double length = side ? panel.Height : panel.Width;
        double span = side ? anchor.Height : anchor.Width;
        double offset = End ? span - length : Math.Clamp(Offset, 42 - length, span - 42);
        return side
            ? panel with { Left = Edge == DockEdge.Left ? anchor.Left - panel.Width : anchor.Right, Top = anchor.Top + offset }
            : panel with { Top = Edge == DockEdge.Top ? anchor.Top - panel.Height : anchor.Bottom, Left = anchor.Left + offset };
    }
    internal static DockLink Between(Box panel, Box anchor, bool other)
    {
        var edge = Math.Abs(panel.Right - anchor.Left) < 1.5 ? DockEdge.Left :
            Math.Abs(panel.Left - anchor.Right) < 1.5 ? DockEdge.Right :
            Math.Abs(panel.Bottom - anchor.Top) < 1.5 ? DockEdge.Top : DockEdge.Bottom;
        bool side = edge is DockEdge.Left or DockEdge.Right;
        double start = side ? panel.Top - anchor.Top : panel.Left - anchor.Left;
        double end = side ? panel.Bottom - anchor.Bottom : panel.Right - anchor.Right;
        return new(edge, other, start, Math.Abs(start) > 1 && Math.Abs(end) < 1);
    }
}

internal readonly record struct Snap(int Moving, int Target, double X, double Y)
{
    public bool Joins(int a, int b) => (Moving == a && Target == b) || (Moving == b && Target == a);
}

internal static class Magnets
{
    // Indices 0, 1 and 2 are the player, chat and playlist. A null box is hidden.
    internal const int Reach = 18;
    internal static Snap? Find(Box?[] boxes, bool[] moving)
    {
        double best = double.PositiveInfinity;
        Snap? chosen = null;
        for (int i = 0; i < boxes.Length; i++)
        {
            if (!moving[i] || boxes[i] is not Box panel) continue;
            for (int j = 0; j < boxes.Length; j++)
            {
                if (moving[j] || boxes[j] is not Box anchor) continue;
                Try(true, anchor.Left - panel.Right);
                Try(true, anchor.Right - panel.Left);
                Try(false, anchor.Top - panel.Bottom);
                Try(false, anchor.Bottom - panel.Top);

                void Try(bool side, double gap)
                {
                    if (Math.Abs(gap) > Reach) return;
                    double start = side ? anchor.Top - panel.Top : anchor.Left - panel.Left;
                    double end = side ? anchor.Bottom - panel.Bottom : anchor.Right - panel.Right;
                    double shift = Math.Abs(start) <= Math.Abs(end) ? start : end;
                    if (Math.Abs(shift) > Reach) shift = 0;
                    double x = side ? gap : shift, y = side ? shift : gap;
                    var aligned = panel.Move(x, y);
                    double overlap = side ? Math.Min(aligned.Bottom, anchor.Bottom) - Math.Max(aligned.Top, anchor.Top)
                        : Math.Min(aligned.Right, anchor.Right) - Math.Max(aligned.Left, anchor.Left);
                    if (overlap < 42) return;
                    double score = Math.Abs(gap) + Math.Abs(shift) * .15;
                    if (score >= best) return;
                    for (int a = 0; a < boxes.Length; a++)
                        if (moving[a] && boxes[a] is Box part)
                            for (int b = 0; b < boxes.Length; b++)
                                if (!moving[b] && boxes[b] is Box fixedPart && part.Move(x, y).Overlaps(fixedPart)) return;
                    best = score;
                    chosen = new(i, j, x, y);
                }
            }
        }
        return chosen;
    }

    // Keep links inside each group. Root the joined tree at the player, even
    // when it was dragged up to the outer end of a detached pair.
    internal static DockLink?[] Connect(Box?[] boxes, DockLink?[] before, bool[] moving, Snap? snap)
    {
        var links = (DockLink?[])before.Clone();
        bool pair = boxes[1] != null && boxes[2] != null &&
            ((moving[1] == moving[2] && (before[1]?.Other == true || before[2]?.Other == true)) || snap?.Joins(1, 2) == true);
        for (int i = 1; i <= 2; i++)
        {
            if (boxes[i] is not Box panel) continue;
            if (snap?.Joins(0, i) == true) links[i] = DockLink.Between(panel, boxes[0]!.Value, false);
            else if (moving[0] != moving[i] || before[i]?.Other == true) links[i] = null;
        }
        if (pair)
        {
            int parent = links[1] != null ? 1 : links[2] != null ? 2 :
                snap?.Joins(1, 2) == true ? snap.Value.Target : before[1]?.Other == true ? 2 : 1;
            int child = 3 - parent;
            links[child] = DockLink.Between(boxes[child]!.Value, boxes[parent]!.Value, true);
        }
        return links;
    }
}
