using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AgentSpeed.Taskbar;

internal sealed record BarSystemUsage(string Cpu, string Memory, string MemoryLabel)
{
    public string Spoken => $"CPU {Cpu}, {MemoryLabel} {Memory}";
}

/// <summary>Two rows with a fixed percentage cell, so changing readings never resize the taskbar.</summary>
internal sealed class TaskbarSystemUsageText
{
    public const double Gap = 8;
    public const double Height = 26;
    private const double FontSize = 10;
    private readonly Typeface _face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    public double Width(BarSystemUsage block, double scale) => Gap + LabelWidth(block, scale) + 4 + Text("100%", scale, Colors.Black).Width;

    public void Draw(DrawingContext dc, BarSystemUsage block, double x, double centerY, double scale, Color primary, Color secondary)
    {
        var left = x + Gap;
        var right = x + Width(block, scale);
        var capHeight = (_face.CapsHeight > 0 ? _face.CapsHeight : 0.7) * FontSize;
        var baseline = Math.Round((centerY - 6 + capHeight / 2) * scale) / scale;
        DrawLine(dc, "CPU", block.Cpu, left, right, baseline, scale, primary, secondary);
        DrawLine(dc, block.MemoryLabel, block.Memory, left, right, baseline + 12, scale, primary, secondary);
    }

    private void DrawLine(DrawingContext dc, string label, string value, double left, double right, double baseline,
        double scale, Color primary, Color secondary)
    {
        var labelText = Text(label, scale, secondary);
        var valueText = Text(value, scale, value == "–" ? secondary : primary);
        dc.DrawText(labelText, new Point(Math.Round(left * scale) / scale, baseline - labelText.Baseline));
        dc.DrawText(valueText, new Point(Math.Round((right - valueText.Width) * scale) / scale, baseline - valueText.Baseline));
    }

    private double LabelWidth(BarSystemUsage block, double scale) =>
        Math.Max(Text("CPU", scale, Colors.Black).Width, Text(block.MemoryLabel, scale, Colors.Black).Width);

    private FormattedText Text(string text, double scale, Color color) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, FontSize,
            new SolidColorBrush(color), null, TextFormattingMode.Ideal, scale);
}
