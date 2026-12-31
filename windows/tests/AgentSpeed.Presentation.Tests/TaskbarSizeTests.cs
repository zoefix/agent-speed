using System.Text.Json;
using AgentSpeed.Presentation.Layout;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.Presentation.Tests;

/// <summary>DESIGN 3, Size: the taskbar widget's size setting, its factors and what a thin taskbar leaves of them.</summary>
public class TaskbarSizeTests
{
    /// <summary>What the widget's content takes across the taskbar at the standard size: a two-line block, or the value alone.</summary>
    private const double Block = 22;
    private const double Value = 15;

    public static TheoryData<TaskbarSize> Sizes => [TaskbarSize.Compact, TaskbarSize.Standard, TaskbarSize.Large];

    [Theory]
    [InlineData(TaskbarSize.Compact, 0.88)]
    [InlineData(TaskbarSize.Standard, 1)]
    [InlineData(TaskbarSize.Large, 1.2)]
    public void EverySizeIsFullOnAUsualTaskbar(TaskbarSize size, double factor)
    {
        Assert.Equal(factor, TaskbarSizes.Factor(size));
        foreach (var thickness in new[] { 40.0, 48, 72 })
        {
            Assert.Equal(factor, TaskbarSizes.Factor(size, thickness, Block));
            Assert.Equal(factor, TaskbarSizes.Factor(size, thickness, Value));
        }
    }

    [Fact]
    public void LargeMakesTheValue18AndTwoLineText12()
    {
        Assert.Equal(18, 15 * TaskbarSizes.Factor(TaskbarSize.Large, 48, Block), 9);
        Assert.Equal(12, 10 * TaskbarSizes.Factor(TaskbarSize.Large, 48, Block), 9);
    }

    /// <summary>The issue's taskbar: 84 px at 175 % is 48 DIP, so large is not held back.</summary>
    [Fact]
    public void TheReportersTaskbarTakesLargeInFull()
    {
        Assert.Equal(1.2, TaskbarSizes.Factor(TaskbarSize.Large, 84 / 1.75, Block));
    }

    [Theory]
    [InlineData(30, 24.0 / 22)]
    [InlineData(28, 1)]
    [InlineData(27, 21.0 / 22)]
    [InlineData(24, 18.0 / 22)]
    [InlineData(23, 0.8)]
    [InlineData(10, 0.8)]
    [InlineData(0, 0.8)]
    public void AThinTaskbarLowersTheFactorDownToItsFloor(double thickness, double limit)
    {
        Assert.Equal(limit, TaskbarSizes.Factor(TaskbarSize.Large, thickness, Block), 9);
        Assert.Equal(Math.Min(1, limit), TaskbarSizes.Factor(TaskbarSize.Standard, thickness, Block), 9);
        Assert.Equal(Math.Min(0.88, limit), TaskbarSizes.Factor(TaskbarSize.Compact, thickness, Block), 9);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void TheContentKeepsItsMarginUnlessTheFloorHoldsIt(TaskbarSize size)
    {
        foreach (var extent in new[] { Value, Block, 41.5, 61 })
        {
            for (var thickness = 20.0; thickness <= 100; thickness += 0.5)
            {
                var factor = TaskbarSizes.Factor(size, thickness, extent);
                Assert.InRange(factor, TaskbarSizes.MinFactor, TaskbarSizes.Factor(size));
                var margin = (thickness - extent * factor) / 2;
                Assert.True(factor == TaskbarSizes.MinFactor || margin >= TaskbarSizes.Margin - 1e-9, $"{thickness} DIP, content {extent}: {margin}");
            }
        }
    }

    [Fact]
    public void StandardNeverChangesWhereThereIsRoom()
    {
        for (var thickness = 28.0; thickness <= 100; thickness += 0.25)
        {
            Assert.Equal(1.0, TaskbarSizes.Factor(TaskbarSize.Standard, thickness, Block));
        }
    }

    [Theory]
    [InlineData(double.NaN, 22)]
    [InlineData(48, double.NaN)]
    [InlineData(48, 0)]
    [InlineData(double.PositiveInfinity, 22)]
    public void UnknownMeasuresLeaveTheSizeAlone(double thickness, double extent)
    {
        Assert.Equal(1.2, TaskbarSizes.Factor(TaskbarSize.Large, thickness, extent));
        Assert.Equal(0.88, TaskbarSizes.Factor(TaskbarSize.Compact, thickness, extent));
    }

    [Fact]
    public void TheStoredKeysReadBack()
    {
        Assert.Equal(["compact", "standard", "large"], Enum.GetValues<TaskbarSize>().Select(TaskbarSizes.Key));
        Assert.All(Enum.GetValues<TaskbarSize>(), size => Assert.Equal(size, TaskbarSizes.Parse(TaskbarSizes.Key(size))));
        Assert.Equal("standard", TaskbarSizes.Key((TaskbarSize)9));
        Assert.Equal(TaskbarSize.Standard, TaskbarSizes.Parse(null));
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void TheSettingRoundTrips(TaskbarSize size)
    {
        var json = SettingsSerializer.Serialize(AppSettings.Default with { TaskbarSize = size });
        using (var document = JsonDocument.Parse(json))
        {
            Assert.Equal(TaskbarSizes.Key(size), document.RootElement.GetProperty("taskbar").GetProperty("size").GetString());
        }

        Assert.Equal(size, SettingsSerializer.Deserialize(json).TaskbarSize);
    }

    [Theory]
    [InlineData("{}", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "offset": 12 } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "size": "large" } }""", TaskbarSize.Large)]
    [InlineData("""{ "taskbar": { "size": "compact" } }""", TaskbarSize.Compact)]
    [InlineData("""{ "taskbar": { "size": "huge" } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "size": "Large" } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "size": "" } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "size": 2 } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": { "size": null } }""", TaskbarSize.Standard)]
    [InlineData("""{ "taskbar": [] }""", TaskbarSize.Standard)]
    [InlineData("""{ "size": "large" }""", TaskbarSize.Standard)]
    public void TheSettingIsReadTolerantly(string json, TaskbarSize expected)
    {
        var settings = SettingsSerializer.Deserialize(json);
        Assert.Equal(expected, settings.TaskbarSize);
        Assert.True(settings.ShowOnTaskbar);
    }

    [Fact]
    public void StandardIsTheDefaultAndReplacesAnUndefinedSize()
    {
        Assert.Equal(TaskbarSize.Standard, AppSettings.Default.TaskbarSize);
        Assert.Equal(TaskbarSize.Standard, (AppSettings.Default with { TaskbarSize = (TaskbarSize)(-1) }).Validated().TaskbarSize);
        Assert.Equal(TaskbarSize.Standard, (AppSettings.Default with { TaskbarSize = (TaskbarSize)3 }).Validated().TaskbarSize);
    }

    [Fact]
    public void TheChoicesAreNamedInEveryLanguage()
    {
        var table = Localizer.LoadEmbeddedTable();
        string[] keys = ["settings.taskbar.size", "settings.taskbar.size.compact", "settings.taskbar.size.standard", "settings.taskbar.size.large"];
        IEnumerable<string> Names(string language) => keys.Select(key => new Localizer(table, language)[key]);
        Assert.Equal(["大小", "緊湊", "標準", "飽滿"], Names(LanguageCodes.ZhHant));
        Assert.Equal(["Size", "Compact", "Standard", "Large"], Names(LanguageCodes.En));
        Assert.All(LanguageCodes.All, language => Assert.Equal(4, Names(language).Distinct().Count()));
    }
}
