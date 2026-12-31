using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Theme;

namespace AgentSpeed.Taskbar;

/// <summary>
/// Draws the taskbar system usage block (DESIGN 15, Menu bar and taskbar): <c>CPU 14%</c> over <c>記憶體 52%</c> in the traffic
/// block's 10 px medium tabular text, pitch and centring, the labels left-aligned in a cell as wide as the wider label, 3 px,
/// and the percents right-aligned in a cell as wide as <c>100%</c>, so the width depends on the language only. Labels and
/// <c>–</c> in the secondary color; a number in the label color at 85 %, from 90 % in the quota block's red; high contrast
/// as the quota block. Glyphs are cached per scale, colors and language. Runs on the taskbar thread.
/// </summary>
internal sealed class TaskbarSystemUsageText
{
    public const double TextSize = TaskbarTrafficText.TextSize;

    public const double Pitch = TaskbarTrafficText.Pitch;

    /// <summary>Before the block.</summary>
    public const double Gap = TaskbarTrafficText.Gap;

    public const double LabelGap = 3;

    private readonly Dictionary<(char, BarQuotaInk), FormattedText> _glyphs = new();
    private readonly Dictionary<string, FormattedText> _texts = new(StringComparer.Ordinal);
    private Typeface _face = Face(Presentation.Localization.LanguageCodes.ZhHant);
    private string _language = Presentation.Localization.LanguageCodes.ZhHant;
    private double _scale = -1;
    private Color _primary;
    private Color _secondary;
    private bool _highContrast;
    private bool _dark;
    private double _digitWidth;
    private double _numberCell;

    /// <summary>The block's height (vertical taskbars stack it under the value).</summary>
    public static double Height => Pitch * 2 + 2;

    /// <summary>The block's width with its gap; it depends on the language only.</summary>
    public double Width(BarSystemBlock block, double scale, Color primary, Color secondary, bool highContrast, bool dark)
    {
        Ensure(block.LanguageCode, scale, primary, secondary, highContrast, dark);
        return Gap + LabelCell(block) + LabelGap + _numberCell;
    }

    /// <summary>Draws the block starting at <paramref name="x"/> (its gap included), the two lines centred on <paramref name="centerY"/>.</summary>
    public void Draw(DrawingContext dc, BarSystemBlock block, double x, double centerY, double scale, Color primary, Color secondary,
        bool highContrast, bool dark)
    {
        Ensure(block.LanguageCode, scale, primary, secondary, highContrast, dark);
        var left = x + Gap;
        var numberRight = left + LabelCell(block) + LabelGap + _numberCell;
        var capHeight = (_face.CapsHeight > 0 ? _face.CapsHeight : 0.7) * TextSize;
        var first = Snap(centerY - Pitch / 2 + capHeight / 2, scale);
        DrawLine(dc, block.CpuLabel, block.Cpu, block.CpuUnknown, block.CpuCritical, left, numberRight, first, scale);
        DrawLine(dc, block.MemoryLabel, block.Memory, block.MemoryUnknown, block.MemoryCritical, left, numberRight, Snap(first + Pitch, scale), scale);
    }

    private void DrawLine(DrawingContext dc, string label, string number, bool unknown, bool critical, double left, double numberRight,
        double baseline, double scale)
    {
        var labelText = Text(label);
        dc.DrawText(labelText, new Point(Snap(left, scale), baseline - labelText.Baseline));
        var ink = BarSystemBlock.InkOf(number: true, unknown, critical, _highContrast);
        var x = numberRight - Tabular(number);
        foreach (var c in number)
        {
            var glyph = Glyph(c, ink);
            var width = char.IsDigit(c) ? _digitWidth : glyph.WidthIncludingTrailingWhitespace;
            dc.DrawText(glyph, new Point(Snap(x + (width - glyph.WidthIncludingTrailingWhitespace) / 2, scale), baseline - glyph.Baseline));
            x += width;
        }
    }

    private double LabelCell(BarSystemBlock block) =>
        Math.Max(Text(block.CpuLabel).WidthIncludingTrailingWhitespace, Text(block.MemoryLabel).WidthIncludingTrailingWhitespace);

    private double Tabular(string text)
    {
        var width = 0.0;
        foreach (var c in text)
        {
            width += char.IsDigit(c) ? _digitWidth : Glyph(c, BarQuotaInk.Number).WidthIncludingTrailingWhitespace;
        }

        return width;
    }

    /// <summary>A label in the secondary color (high contrast: the gray-text color).</summary>
    private FormattedText Text(string text)
    {
        if (!_texts.TryGetValue(text, out var formatted))
        {
            formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, TextSize,
                Brush(InkColor(BarSystemBlock.InkOf(number: false, unknown: false, critical: false, _highContrast))), null,
                TextFormattingMode.Ideal, _scale);
            if (_texts.Count > 32)
            {
                _texts.Clear();
            }

            _texts[text] = formatted;
        }

        return formatted;
    }

    private FormattedText Glyph(char c, BarQuotaInk ink)
    {
        if (!_glyphs.TryGetValue((c, ink), out var text))
        {
            text = new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, TextSize,
                Brush(InkColor(ink)), null, TextFormattingMode.Ideal, _scale);
            _glyphs[(c, ink)] = text;
        }

        return text;
    }

    /// <summary>The palette's color of an ink; in high contrast the palette's secondary is the text color, so gray text is the system's.</summary>
    private Color InkColor(BarQuotaInk ink) => ink switch
    {
        BarQuotaInk.Text => _primary,
        BarQuotaInk.Number => Color.FromArgb((byte)Math.Round(_primary.A * BarIntelligenceBlock.LiveOpacity), _primary.R, _primary.G, _primary.B),
        BarQuotaInk.Critical => _dark ? TaskbarQuotaText.CriticalDark : TaskbarQuotaText.CriticalLight,
        BarQuotaInk.GrayText => SystemColors.GrayTextColor,
        _ => _secondary,
    };

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void Ensure(string language, double scale, Color primary, Color secondary, bool highContrast, bool dark)
    {
        if (Math.Abs(scale - _scale) < 0.001 && primary == _primary && secondary == _secondary && language == _language
            && highContrast == _highContrast && dark == _dark)
        {
            return;
        }

        if (language != _language)
        {
            _language = language;
            _face = Face(language);
        }

        _scale = scale;
        _primary = primary;
        _secondary = secondary;
        _highContrast = highContrast;
        _dark = dark;
        _glyphs.Clear();
        _texts.Clear();
        _digitWidth = 0;
        for (var c = '0'; c <= '9'; c++)
        {
            _digitWidth = Math.Max(_digitWidth, Glyph(c, BarQuotaInk.Number).WidthIncludingTrailingWhitespace);
        }

        _numberCell = Tabular(BarSystemBlock.WidestNumber);
    }

    /// <summary>The UI face with the language's CJK fallback, so 記憶體 / 内存 / メモリ take the right glyph forms.</summary>
    private static Typeface Face(string language) => new(AppFonts.Ui(language), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private static double Snap(double value, double scale) => Math.Round(value * scale) / scale;
}
