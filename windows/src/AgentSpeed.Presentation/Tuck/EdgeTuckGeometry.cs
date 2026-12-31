using AgentSpeed.Presentation.Layout;

namespace AgentSpeed.Presentation.Tuck;

/// <summary>
/// Which work-area edge a floating window tucks into and where its handle goes (DESIGN 2, <i>Tuck into the edge</i>). A window
/// is its center and <c>half</c>, the disc's radius or half the square's side. Physical pixels with an explicit display
/// scale; the handle's lengths are DIPs and land on whole pixels inside the work area.
/// </summary>
public static class EdgeTuckGeometry
{
    /// <summary>How far the handle reaches in from the edge, at rest and under the pointer, and its length along the edge.</summary>
    public const double Depth = 10;
    public const double GrownDepth = 14;
    public const double Length = 56;

    /// <summary>The pointer finds the handle this deep from the edge and this far past each of its ends.</summary>
    public const double TargetDepth = 16;
    public const double TargetOverhang = 6;

    /// <summary>
    /// The edge a drag chose: of those the window was released at and came to rest docked to, the one nearest before it
    /// snapped. Null when it rests elsewhere.
    /// </summary>
    public static OrbEdge? ChosenEdge(PointD released, PointD resting, double half, RectD work, double scale)
    {
        OrbEdge? best = null;
        var nearest = double.PositiveInfinity;
        foreach (var edge in OrbEdges.All)
        {
            var distance = Distance(released, half, edge, work);
            if (distance < nearest && IsDocked(released, half, edge, work, scale) && IsDocked(resting, half, edge, work, scale))
            {
                best = edge;
                nearest = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// The edge a resting window tucks into: the chosen one while it is docked there, else left or right before top or
    /// bottom; null when it is not docked (within the snap threshold of an edge).
    /// </summary>
    public static OrbEdge? Edge(OrbEdge? chosen, PointD center, double half, RectD work, double scale)
    {
        if (work.IsEmpty)
        {
            return null;
        }

        if (chosen is { } edge && IsDocked(center, half, edge, work, scale))
        {
            return edge;
        }

        return Nearest(OrbEdge.Left, OrbEdge.Right) ?? Nearest(OrbEdge.Top, OrbEdge.Bottom);

        OrbEdge? Nearest(OrbEdge low, OrbEdge high)
        {
            var nearer = Distance(center, half, low, work) <= Distance(center, half, high, work) ? low : high;
            return IsDocked(center, half, nearer, work, scale) ? nearer : null;
        }
    }

    /// <summary>
    /// A strip flush with the edge, <paramref name="depth"/> × <paramref name="length"/> DIPs, level with the window's center
    /// but never past an end of the work area.
    /// </summary>
    internal static RectD Strip(OrbEdge edge, PointD center, RectD work, double scale, double depth, double length)
    {
        var s = OrbGeometry.ValidScale(scale);
        var vertical = OrbEdges.IsVertical(edge);
        var width = Math.Min(work.Width, Pixels((vertical ? depth : length) * s));
        var height = Math.Min(work.Height, Pixels((vertical ? length : depth) * s));
        var x = edge switch
        {
            OrbEdge.Left => work.X,
            OrbEdge.Right => work.Right - width,
            _ => Math.Max(work.X, Math.Min(Pixels(center.X - width / 2), work.Right - width)),
        };
        var y = edge switch
        {
            OrbEdge.Top => work.Y,
            OrbEdge.Bottom => work.Bottom - height,
            _ => Math.Max(work.Y, Math.Min(Pixels(center.Y - height / 2), work.Bottom - height)),
        };
        return new RectD(x, y, width, height);
    }

    private static double Pixels(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static bool IsDocked(PointD center, double half, OrbEdge edge, RectD work, double scale) =>
        Distance(center, half, edge, work) <= OrbGeometry.SnapThreshold * OrbGeometry.ValidScale(scale) + OrbGeometry.Tolerance;

    private static double Distance(PointD center, double half, OrbEdge edge, RectD work) => edge switch
    {
        OrbEdge.Left => center.X - half - work.X,
        OrbEdge.Right => work.Right - (center.X + half),
        OrbEdge.Top => center.Y - half - work.Y,
        _ => work.Bottom - (center.Y + half),
    };
}

/// <summary>Where a window tucks: the edge, its disc's box or its square at rest, and the work area and scale of its display.</summary>
public readonly record struct EdgeTuckPlace(OrbEdge Edge, RectD Body, RectD Work, double Scale)
{
    /// <summary>The place of a window at rest, or null when it is not docked at an edge.</summary>
    /// <param name="chosen">The edge the last drag chose, if any.</param>
    /// <param name="body">The box of the window's disc, or its square.</param>
    public static EdgeTuckPlace? For(OrbEdge? chosen, RectD body, RectD work, double scale) =>
        EdgeTuckGeometry.Edge(chosen, body.Center, body.Width / 2, work, scale) is { } edge
            ? new EdgeTuckPlace(edge, body, work, OrbGeometry.ValidScale(scale))
            : null;

    /// <summary>The handle at rest.</summary>
    public RectD Handle => Strip(EdgeTuckGeometry.Depth, EdgeTuckGeometry.Length);

    /// <summary>Where the pointer brings the window back; also the handle's window, so the handle takes no click outside it.</summary>
    public RectD Target => Strip(EdgeTuckGeometry.TargetDepth, EdgeTuckGeometry.Length + 2 * EdgeTuckGeometry.TargetOverhang);

    /// <summary>The way from the handle to the middle of the window: a pointer here keeps the window out.</summary>
    public RectD Corridor
    {
        get
        {
            var target = Target;
            var center = Body.Center;
            return RectD.FromEdges(Math.Min(target.X, center.X), Math.Min(target.Y, center.Y), Math.Max(target.Right, center.X),
                Math.Max(target.Bottom, center.Y));
        }
    }

    /// <summary>
    /// The handle in the pixels of its window (<see cref="Target"/>), from its depth at rest (<paramref name="growth"/> 0) to
    /// its depth under the pointer (1).
    /// </summary>
    public RectD Pill(double growth)
    {
        var target = Target;
        var handle = Handle;
        var rest = OrbEdges.IsVertical(Edge) ? handle.Width : handle.Height;
        var grown = Math.Round(EdgeTuckGeometry.GrownDepth * Scale, MidpointRounding.AwayFromZero);
        var depth = Math.Min(rest + (grown - rest) * Math.Clamp(growth, 0, 1), OrbEdges.IsVertical(Edge) ? target.Width : target.Height);
        return Edge switch
        {
            OrbEdge.Left => new RectD(0, handle.Y - target.Y, depth, handle.Height),
            OrbEdge.Right => new RectD(target.Width - depth, handle.Y - target.Y, depth, handle.Height),
            OrbEdge.Top => new RectD(handle.X - target.X, 0, handle.Width, depth),
            _ => new RectD(handle.X - target.X, target.Height - depth, handle.Width, depth),
        };
    }

    private RectD Strip(double depth, double length) => EdgeTuckGeometry.Strip(Edge, Body.Center, Work, Scale, depth, length);
}
