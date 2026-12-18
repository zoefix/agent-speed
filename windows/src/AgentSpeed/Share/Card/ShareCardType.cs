using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using AgentSpeed.Theme;

namespace AgentSpeed.Share.Card;

/// <summary>
/// The card's type (SHARE 6, DESIGN 6): Segoe UI Variable (Display from 20 pt) with the language's CJK UI face, tabular
/// digits, and the tracking WPF text lacks. Text is laid out in runs of one script and drawn as outlines dilated by a
/// thin pen, the way macOS darkens its stems, so each weight carries the reference card's color: WPF passes no semibold
/// or heavy through a fallback list, the CJK UI faces have only regular and bold, and Segoe UI Variable has no medium.
/// Measures and draws in card points.
/// </summary>
internal sealed class ShareCardType : IShareTextMeasure
{
    private readonly record struct Face(FontFamily Family, FontWeight Weight, double Stroke);

    private readonly FontFamily _text;
    private readonly FontFamily _display;
    private readonly FontFamily _cjk;
    private readonly string _language;
    private readonly CultureInfo _culture;
    private readonly Dictionary<(ShareTextStyle Style, string Text, double Scale), double> _widths = new();

    public ShareCardType(string languageCode)
    {
        _language = languageCode;
        _text = new FontFamily("Segoe UI Variable Text, Segoe UI");
        _display = new FontFamily("Segoe UI Variable Display, Segoe UI");
        _cjk = new FontFamily(languageCode switch
        {
            LanguageCodes.ZhHans => "Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI",
            LanguageCodes.Ja => "Yu Gothic UI, Meiryo UI, Microsoft JhengHei UI",
            _ => "Microsoft JhengHei UI, Microsoft YaHei UI, Yu Gothic UI",
        });
        _culture = LanguageResolver.CultureFor(languageCode);
    }

    public double Width(ShareTextStyle style, string text, double scale = 1)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var key = (style, text, Math.Round(scale, 4));
        if (_widths.TryGetValue(key, out var width))
        {
            return width;
        }

        var spec = ShareTextStyles.Spec(style);
        if (spec.Tracking == 0)
        {
            width = Runs(text).Sum(run => Format(style, run.Text, run.Cjk, scale, Brushes.White).Text.WidthIncludingTrailingWhitespace);
        }
        else
        {
            var elements = Elements(text);
            width = elements.Sum(e => Format(style, e, IsCjk(e, 0), scale, Brushes.White).Text.WidthIncludingTrailingWhitespace)
                + spec.Tracking * scale * (elements.Count - 1);
        }

        if (_widths.Count > 4096)
        {
            _widths.Clear();
        }

        _widths[key] = width;
        return width;
    }

    /// <summary>Draws one laid-out line with its left edge and baseline where the layout put them.</summary>
    public void Draw(DrawingContext context, ShareTextLine line, Brush brush)
    {
        if (string.IsNullOrEmpty(line.Text))
        {
            return;
        }

        // A translucent ink is drawn opaque inside one opacity layer, so the pen does not double it where it overlaps the fill.
        var opacity = 1.0;
        if (brush is SolidColorBrush { Color.A: < 255 } solid)
        {
            opacity = solid.Color.A / 255.0;
            brush = MediaColors.Frozen(Color.FromRgb(solid.Color.R, solid.Color.G, solid.Color.B));
            context.PushOpacity(opacity);
        }

        var spec = ShareTextStyles.Spec(line.Style);
        var x = line.X;
        var pieces = spec.Tracking == 0 ? Runs(line.Text) : Elements(line.Text).Select(e => (Text: e, Cjk: IsCjk(e, 0)));
        foreach (var (text, cjk) in pieces)
        {
            var (formatted, stroke) = Format(line.Style, text, cjk, line.Scale, brush);
            var geometry = formatted.BuildGeometry(new Point(x, line.Baseline - formatted.Baseline));
            var pen = stroke > 0 ? new Pen(brush, stroke * line.Scale) { LineJoin = PenLineJoin.Round } : null;
            context.DrawGeometry(brush, pen, geometry);
            x += formatted.WidthIncludingTrailingWhitespace + spec.Tracking * line.Scale;
        }

        if (opacity < 1)
        {
            context.Pop();
        }
    }

    private (FormattedText Text, double Stroke) Format(ShareTextStyle style, string text, bool cjk, double scale, Brush brush)
    {
        var spec = ShareTextStyles.Spec(style);
        var face = cjk ? CjkFace(spec.Weight) : LatinFace(spec);
        var typeface = new Typeface(face.Family, FontStyles.Normal, face.Weight, FontStretches.Normal);
        var formatted = new FormattedText(text, _culture, FlowDirection.LeftToRight, typeface, spec.Size * scale, brush, null,
            TextFormattingMode.Ideal, 2.0);
        return (formatted, face.Stroke);
    }

    // Weights and pen widths (points, at the 2× export) measured against the reference's ink at 10 and 24 pt.
    private Face LatinFace(ShareTextSpec spec)
    {
        var family = spec.Monospaced ? AppFonts.Monospace : spec.Display ? _display : _text;
        return spec.Weight switch
        {
            ShareFontWeight.Medium => new(family, FontWeights.SemiBold, 0.35),
            ShareFontWeight.SemiBold => new(family, FontWeights.SemiBold, 0.5),
            ShareFontWeight.Bold => new(family, FontWeights.Bold, 0.5),
            ShareFontWeight.Heavy => new(family, FontWeights.Bold, 0.8),
            _ => new(family, FontWeights.Normal, 0.5),
        };
    }

    private Face CjkFace(ShareFontWeight weight) => _language switch
    {
        LanguageCodes.ZhHans => weight switch
        {
            ShareFontWeight.Medium => new(_cjk, FontWeights.Normal, 0.5),
            ShareFontWeight.SemiBold or ShareFontWeight.Bold => new(_cjk, FontWeights.Bold, 0),
            ShareFontWeight.Heavy => new(_cjk, FontWeights.Bold, 0.2),
            _ => new(_cjk, FontWeights.Normal, 0.3),
        },
        LanguageCodes.Ja => weight switch
        {
            ShareFontWeight.Medium => new(_cjk, FontWeights.Bold, 0.35),
            ShareFontWeight.SemiBold or ShareFontWeight.Bold => new(_cjk, FontWeights.Bold, 0.45),
            ShareFontWeight.Heavy => new(_cjk, FontWeights.Bold, 0.8),
            _ => new(_cjk, FontWeights.Bold, 0.15),
        },
        _ => weight switch
        {
            ShareFontWeight.Medium => new(_cjk, FontWeights.Bold, 0.25),
            ShareFontWeight.SemiBold or ShareFontWeight.Bold => new(_cjk, FontWeights.Bold, 0.3),
            ShareFontWeight.Heavy => new(_cjk, FontWeights.Bold, 0.5),
            _ => new(_cjk, FontWeights.Normal, 0.4),
        },
    };

    /// <summary>The text split into runs of CJK and of everything else.</summary>
    private static List<(string Text, bool Cjk)> Runs(string text)
    {
        var runs = new List<(string, bool)>();
        var start = 0;
        for (var i = 0; i < text.Length;)
        {
            if (i > start && IsCjk(text, i) != IsCjk(text, start))
            {
                runs.Add((text[start..i], IsCjk(text, start)));
                start = i;
            }

            i += char.IsSurrogatePair(text, i) ? 2 : 1;
        }

        runs.Add((text[start..], IsCjk(text, start)));
        return runs;
    }

    private static bool IsCjk(string text, int index)
    {
        var rune = char.IsSurrogatePair(text, index) ? char.ConvertToUtf32(text, index) : text[index];
        return rune is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF
            or >= 0x20000 and <= 0x3FFFF;
    }

    private static List<string> Elements(string text)
    {
        var list = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            list.Add(enumerator.GetTextElement());
        }

        return list;
    }
}
