using System.Windows;
using System.Windows.Media;

namespace AgentSpeed.Share.Card;

/// <summary>Shapes of the card that WPF does not have built in.</summary>
internal static class ShareCardShapes
{
    // Apple's continuous ("squircle") corner, as SwiftUI's RoundedRectangle(style: .continuous) draws it, in radii from
    // the corner: the curve leaves the edge 1.528665 r before the corner and runs through three cubic segments.
    private const double Reach = 1.528665;
    private const double C1 = 1.088490;
    private const double C2 = 0.868407;
    private const double P1Along = 0.631494;
    private const double P1Across = 0.074911;
    private const double Q1Along = 0.372824;
    private const double Q1Across = 0.169060;

    /// <summary>A rectangle with continuous corners of <paramref name="radius"/>.</summary>
    public static Geometry ContinuousRectangle(Rect rect, double radius)
    {
        var r = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2 / Reach));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            double l = rect.Left, t = rect.Top, rt = rect.Right, b = rect.Bottom;
            context.BeginFigure(new Point(l + Reach * r, t), isFilled: true, isClosed: true);
            context.LineTo(new Point(rt - Reach * r, t), true, false);
            Corner(context, new Point(rt, t), -1, 1, horizontalFirst: true, r);
            context.LineTo(new Point(rt, b - Reach * r), true, false);
            Corner(context, new Point(rt, b), -1, -1, horizontalFirst: false, r);
            context.LineTo(new Point(l + Reach * r, b), true, false);
            Corner(context, new Point(l, b), 1, -1, horizontalFirst: true, r);
            context.LineTo(new Point(l, t + Reach * r), true, false);
            Corner(context, new Point(l, t), 1, 1, horizontalFirst: false, r);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// One corner at <paramref name="corner"/>, entered along the horizontal edge (<paramref name="horizontalFirst"/>) or the
    /// vertical one; <paramref name="sx"/> and <paramref name="sy"/> point from the corner into the rectangle.
    /// </summary>
    private static void Corner(StreamGeometryContext context, Point corner, double sx, double sy, bool horizontalFirst, double r)
    {
        Point At(double along, double across) => horizontalFirst
            ? new Point(corner.X + sx * along * r, corner.Y + sy * across * r)
            : new Point(corner.X + sx * across * r, corner.Y + sy * along * r);

        context.BezierTo(At(C1, 0), At(C2, 0), At(P1Along, P1Across), true, false);
        context.BezierTo(At(Q1Along, Q1Across), At(Q1Across, Q1Along), At(P1Across, P1Along), true, false);
        context.BezierTo(At(0, C2), At(0, C1), At(0, Reach), true, false);
    }
}
