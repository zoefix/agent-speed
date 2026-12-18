using System.Windows;
using System.Windows.Media;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Theme;

namespace AgentSpeed.Share.Card;

/// <summary>
/// Draws a share card (SHARE 6) into one frozen 540 × 675 drawing: the window shows it scaled, the export renders it at 2×,
/// so both are the same picture.
/// </summary>
internal static class ShareCardPainter
{
    private static readonly Rgba Ink = new(0.965, 0.965, 0.965);

    public static Drawing Paint(ShareCardContent content, ShareCharacterArt? character, ImageSource? icon, string languageCode)
    {
        ArgumentNullException.ThrowIfNull(content);
        var type = new ShareCardType(languageCode);
        var geometry = ShareCardLayout.Compute(content, character?.Name, type);
        var accent = character?.Accent ?? content.Tint;
        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
        using (var context = group.Open())
        {
            context.PushClip(new RectangleGeometry(new Rect(0, 0, ShareCardLayout.Width, ShareCardLayout.Height)));
            ShareCardBackdrop.Draw(context, accent, content.Champion?.Tint ?? accent, character is not null);
            if (character is not null)
            {
                Figure(context, character);
            }

            Header(context, geometry, type, accent);
            if (content.IsEmpty)
            {
                Text(context, type, geometry.Empty, Ink);
            }
            else
            {
                Hero(context, geometry, type, accent);
                Champion(context, geometry, type, accent, content.Champion);
                Rows(context, geometry, type);
                Stats(context, geometry, type);
            }

            Footer(context, geometry, type, icon);
            context.Pop();
        }

        group.Freeze();
        return group;
    }

    private static void Figure(DrawingContext context, ShareCharacterArt art)
    {
        var rect = ShareFigureImage.Box(art.Image.PixelWidth, art.Image.PixelHeight);
        if (art.Shadow is { } shadow)
        {
            context.DrawImage(shadow, ShareFigureShadow.Bounds(rect));
        }

        context.DrawImage(art.Figure, rect);
    }

    private static void Header(DrawingContext context, ShareCardGeometry g, ShareCardType type, Rgba accent)
    {
        var pill = Rect(g.Pill);
        var radius = pill.Height / 2;
        context.DrawRoundedRectangle(Solid(accent, 0.17), null, pill, radius, radius);
        var border = pill;
        border.Inflate(-0.375, -0.375);
        context.DrawRoundedRectangle(null, new Pen(Solid(accent, 0.4), 0.75), border, radius - 0.375, radius - 0.375);
        type.Draw(context, g.Kind, Solid(OkLab.Mix(accent, Rgba.White, 0.55)));
        type.Draw(context, g.Range, Solid(Ink, 0.66));
    }

    private static void Hero(DrawingContext context, ShareCardGeometry g, ShareCardType type, Rgba accent)
    {
        Text(context, type, g.HeroEyebrow, Ink, 0.5);
        if (g.Number is { } number)
        {
            var box = Rect(g.NumberBox);
            var figure = new LinearGradientBrush(Colors.White, Color.FromRgb(204, 204, 204), new Point(0, box.Top), new Point(0, box.Bottom))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
            figure.Freeze();
            type.Draw(context, number, figure);
        }

        Text(context, type, g.Unit, Ink, 0.66);
        Text(context, type, g.Exact, Ink, 0.5);
        Text(context, type, g.Cost, OkLab.Mix(accent, Rgba.White, 0.6));
    }

    private static void Champion(DrawingContext context, ShareCardGeometry g, ShareCardType type, Rgba accent,
        ShareCardContent.ChampionBlock? champion)
    {
        if (champion is null || g.Champion.Height <= 0)
        {
            return;
        }

        var bar = new Rect(g.Champion.X, g.Champion.Y, 2.5, g.Champion.Height);
        var fill = new LinearGradientBrush(accent.ToColor(), accent.ToColor(0.05), 90);
        fill.Freeze();
        context.DrawRoundedRectangle(fill, null, bar, 1.25, 1.25);
        Text(context, type, g.ChampionEyebrow, Ink, 0.5);

        // The source dot with its soft glow (the reference's shadow of radius 4 at α 0.8).
        var dot = new Point(g.ChampionDot.X, g.ChampionDot.Y);
        var glow = new RadialGradientBrush(new GradientStopCollection
        {
            new(champion.Tint.ToColor(0.62), 0),
            new(champion.Tint.ToColor(0.5), 0.3),
            new(champion.Tint.ToColor(0.16), 0.62),
            new(champion.Tint.ToColor(0), 1),
        });
        glow.Freeze();
        context.DrawEllipse(glow, null, dot, 9.5, 9.5);
        context.DrawEllipse(Solid(champion.Tint), null, dot, 3.5, 3.5);
        Text(context, type, g.ChampionName, Ink);

        if (g.TitleLines.Count > 0)
        {
            var box = Rect(g.TitleBox);
            var title = new LinearGradientBrush(OkLab.Mix(accent, Rgba.White, 0.35).ToColor(), Colors.White,
                new Point(box.Left, 0), new Point(Math.Max(box.Right, box.Left + 1), 0))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
            title.Freeze();
            foreach (var line in g.TitleLines)
            {
                type.Draw(context, line, title);
            }
        }

        foreach (var line in g.MottoLines)
        {
            Text(context, type, line, Ink, 0.66);
        }
    }

    private static void Rows(DrawingContext context, ShareCardGeometry g, ShareCardType type)
    {
        Text(context, type, g.RowsEyebrow, Ink, 0.5);
        var track = MediaColors.Frozen(Color.FromArgb(18, 255, 255, 255));
        foreach (var row in g.Rows)
        {
            var tint = row.Tint;
            context.DrawEllipse(Solid(tint), null, new Point(row.Dot.X, row.Dot.Y), 3, 3);
            Text(context, type, row.Name, Ink);
            Text(context, type, row.Value, Ink);
            var bar = Rect(row.Track);
            context.DrawRoundedRectangle(track, null, bar, 1.5, 1.5);
            var filled = new Rect(bar.X, bar.Y, row.Fill, bar.Height);
            var gradient = new LinearGradientBrush(tint.ToColor(), tint.ToColor(0.55), new Point(filled.Left, 0), new Point(filled.Right, 0))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
            gradient.Freeze();
            context.DrawRoundedRectangle(gradient, null, filled, 1.5, 1.5);
            Text(context, type, row.Amount, Ink, 0.5);
        }
    }

    private static void Stats(DrawingContext context, ShareCardGeometry g, ShareCardType type)
    {
        var hairline = Solid(Rgba.White, 0.09);
        foreach (var divider in g.Dividers)
        {
            context.DrawRectangle(hairline, null, Rect(divider));
        }

        foreach (var stat in g.Stats)
        {
            Text(context, type, stat.Value, Ink);
            Text(context, type, stat.Label, Ink, 0.5);
        }
    }

    private static void Footer(DrawingContext context, ShareCardGeometry g, ShareCardType type, ImageSource? icon)
    {
        Text(context, type, g.Caption, Ink, 0.5 * 0.85);
        context.DrawRectangle(Solid(Rgba.White, 0.09), null, Rect(g.Hairline));
        if (icon is not null)
        {
            context.DrawImage(icon, Rect(g.Icon));
        }

        Text(context, type, g.Footer, Ink, 0.66);
        Text(context, type, g.Address, Ink, 0.66);
    }

    private static void Text(DrawingContext context, ShareCardType type, ShareTextLine? line, Rgba color, double alpha = 1)
    {
        if (line is { } text)
        {
            type.Draw(context, text, Solid(color, alpha));
        }
    }

    private static SolidColorBrush Solid(Rgba color, double alpha = 1) => MediaColors.Frozen(color.ToColor(alpha));

    private static Rect Rect(RectD rect) => new(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));
}
