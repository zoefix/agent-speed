using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AgentSpeed.Dashboard;

/// <summary>
/// The capsule of a hovered System usage chart (DESIGN 15, Dashboard): the second's time (<c>HH:mm:ss</c>) in the secondary
/// color and the column's percent at that second, semibold in the percent's color (red from 90 %, tertiary <c>–</c>), in 10 DIP
/// medium tabular text on a subtle capsule, centred over the crosshair and kept inside the column. It takes the place of the
/// column's line, so nothing is covered.
/// </summary>
internal sealed class SystemUsageReadout : FrameworkElement
{
    private const double TextSize = 10;
    private const double PadX = 6;
    private const double PadY = 2;
    private const double Spacing = 6;

    private static readonly FontFamily Family = new("Segoe UI Variable Text, Segoe UI");
    private static readonly Typeface Regular = new(Family, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface Strong = new(Family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static readonly DependencyProperty TimeProperty = Register<string>(nameof(Time), string.Empty);
    public static readonly DependencyProperty TextProperty = Register<string>(nameof(Text), string.Empty);
    public static readonly DependencyProperty PlaceProperty = Register<double>(nameof(Place), 1.0);
    public static readonly DependencyProperty CriticalProperty = Register<bool>(nameof(Critical), false);
    public static readonly DependencyProperty UnknownProperty = Register<bool>(nameof(Unknown), false);
    public static readonly DependencyProperty ForegroundProperty = Register<Brush>(nameof(Foreground), Brushes.Black);
    public static readonly DependencyProperty SecondaryBrushProperty = Register<Brush>(nameof(SecondaryBrush), Brushes.Gray);
    public static readonly DependencyProperty TertiaryBrushProperty = Register<Brush>(nameof(TertiaryBrush), Brushes.Gray);
    public static readonly DependencyProperty CriticalBrushProperty = Register<Brush>(nameof(CriticalBrush), Brushes.Red);
    public static readonly DependencyProperty FillProperty = Register<Brush>(nameof(Fill), Brushes.Transparent);

    public string Time { get => (string)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>Where the crosshair stands across the column (0–1).</summary>
    public double Place { get => (double)GetValue(PlaceProperty); set => SetValue(PlaceProperty, value); }

    public bool Critical { get => (bool)GetValue(CriticalProperty); set => SetValue(CriticalProperty, value); }

    public bool Unknown { get => (bool)GetValue(UnknownProperty); set => SetValue(UnknownProperty, value); }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }

    public Brush TertiaryBrush { get => (Brush)GetValue(TertiaryBrushProperty); set => SetValue(TertiaryBrushProperty, value); }

    public Brush CriticalBrush { get => (Brush)GetValue(CriticalBrushProperty); set => SetValue(CriticalBrushProperty, value); }

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Time) || ActualWidth <= 0)
        {
            return;
        }

        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var percentBrush = Unknown ? TertiaryBrush : Critical ? CriticalBrush : Foreground;
        var time = Tabular(Time, Regular, SecondaryBrush, ppd);
        var percent = Tabular(Text, Strong, percentBrush, ppd);
        var sample = Glyph('0', Regular, SecondaryBrush, ppd);
        var width = PadX + time.Width + Spacing + percent.Width + PadX;
        var height = sample.Height + PadY * 2;
        var left = Snap(Math.Clamp(Place * ActualWidth - width / 2, 0, Math.Max(0, ActualWidth - width)), ppd);
        var top = Snap((ActualHeight - height) / 2, ppd);
        dc.DrawRoundedRectangle(Fill, null, new Rect(left, top, width, height), height / 2, height / 2);
        var baseline = Snap(top + PadY + sample.Baseline, ppd);
        Draw(dc, time, left + PadX, baseline, ppd);
        Draw(dc, percent, left + PadX + time.Width + Spacing, baseline, ppd);
    }

    /// <summary>A text's glyphs, digits in cells as wide as the widest digit so the capsule keeps its width while it moves.</summary>
    private static (FormattedText[] Glyphs, double Digit, double Width) Tabular(string text, Typeface face, Brush brush, double ppd)
    {
        var digit = 0.0;
        for (var c = '0'; c <= '9'; c++)
        {
            digit = Math.Max(digit, Glyph(c, face, brush, ppd).WidthIncludingTrailingWhitespace);
        }

        var glyphs = new FormattedText[text.Length];
        var width = 0.0;
        for (var i = 0; i < text.Length; i++)
        {
            glyphs[i] = Glyph(text[i], face, brush, ppd);
            width += char.IsDigit(text[i]) ? digit : glyphs[i].WidthIncludingTrailingWhitespace;
        }

        return (glyphs, digit, width);
    }

    private static void Draw(DrawingContext dc, (FormattedText[] Glyphs, double Digit, double Width) text, double x, double baseline, double ppd)
    {
        foreach (var glyph in text.Glyphs)
        {
            var digit = glyph.Text.Length == 1 && char.IsDigit(glyph.Text[0]);
            var cell = digit ? text.Digit : glyph.WidthIncludingTrailingWhitespace;
            dc.DrawText(glyph, new Point(Snap(x + (cell - glyph.WidthIncludingTrailingWhitespace) / 2, ppd), baseline - glyph.Baseline));
            x += cell;
        }
    }

    private static FormattedText Glyph(char c, Typeface face, Brush brush, double ppd) =>
        new(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, TextSize, brush, ppd);

    private static double Snap(double value, double ppd) => Math.Round(value * ppd) / ppd;

    private static DependencyProperty Register<T>(string name, T fallback) => DependencyProperty.Register(name, typeof(T), typeof(SystemUsageReadout),
        new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));
}
