using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.SystemUsage;

namespace AgentSpeed.Presentation.Formatting;

/// <summary>
/// The taskbar system usage block (DESIGN 15, Menu bar and taskbar): right after the network block, <c>CPU 14%</c> over
/// <c>記憶體 52%</c> in the other blocks' plain text, the labels in a column as wide as the wider label and the percents
/// right-aligned in a cell as wide as <c>100%</c>, so the width depends on the language only. A number in the label color at
/// 85 %, from 90 % in the quota block's red, <c>–</c> while unknown; high contrast as the quota block. Each sample replaces
/// characters in place.
/// </summary>
/// <param name="Cpu">The CPU percent (<c>14%</c>) or <c>–</c>.</param>
/// <param name="Memory">The memory percent (<c>52%</c>) or <c>–</c>.</param>
/// <param name="Spoken"><c>a11y.bar.system</c>, read after the network words and in the tooltip's first line.</param>
public sealed record BarSystemBlock(string Cpu, string Memory, bool CpuCritical, bool MemoryCritical, string Spoken)
{
    public const string Dash = SystemUsageText.Dash;

    /// <summary>The number cell's width: no percent is wider.</summary>
    public const string WidestNumber = "100%";

    /// <summary><c>system.cpu</c>.</summary>
    public string CpuLabel { get; init; } = "CPU";

    /// <summary><c>system.memory.glyph</c> (記憶體 / 内存 / RAM / メモリ).</summary>
    public string MemoryLabel { get; init; } = string.Empty;

    /// <summary>The language whose UI face draws the labels.</summary>
    public string LanguageCode { get; init; } = LanguageCodes.ZhHant;

    public bool CpuUnknown => Cpu == Dash;

    public bool MemoryUnknown => Memory == Dash;

    /// <summary>The drawn content, for the widget's redraw check.</summary>
    public string DrawKey => $"{LanguageCode}|{CpuLabel}|{MemoryLabel}|{Cpu}|{CpuCritical}|{Memory}|{MemoryCritical}";

    /// <summary>
    /// The block shows (METRICS 12.1, the sampler's demand with the dashboard closed): its switch on, the display mode not glyph
    /// only, and the widget on the taskbar.
    /// </summary>
    public static bool Shown(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.BarSystemUsage && settings.ShowOnTaskbar && settings.BarMode != BarDisplayMode.GlyphOnly;
    }

    /// <summary>The block for the latest read (null before the first), or null while it does not show.</summary>
    public static BarSystemBlock? From(AppSettings settings, SystemUsageSample? latest, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(loc);
        if (!Shown(settings))
        {
            return null;
        }

        var cpu = latest?.Cpu;
        var memory = latest?.MemoryPercent;
        return new BarSystemBlock(SystemUsageText.Percent(cpu), SystemUsageText.Percent(memory), SystemUsageMath.Critical(cpu),
            SystemUsageMath.Critical(memory), SystemUsageText.Bar(cpu, memory, loc))
        {
            CpuLabel = loc["system.cpu"],
            MemoryLabel = loc["system.memory.glyph"],
            LanguageCode = loc.LanguageCode,
        };
    }

    /// <summary>
    /// The color of a part, the quota block's rule: labels and <c>–</c> in the secondary color, a number in the number color or,
    /// from 90 %, red; high contrast numbers in the text color (no red), the rest in gray text.
    /// </summary>
    public static BarQuotaInk InkOf(bool number, bool unknown, bool critical, bool highContrast) =>
        BarQuotaBlock.InkOf(number, unknown, critical, highContrast);
}
