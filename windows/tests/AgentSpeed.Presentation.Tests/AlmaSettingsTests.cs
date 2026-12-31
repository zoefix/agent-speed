using AgentSpeed.Core;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.Reporting;
using AgentSpeed.Presentation.Characters;
using AgentSpeed.Presentation.Colors;
using AgentSpeed.Presentation.Formatting;
using AgentSpeed.Presentation.History;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Settings.Locations;
using AgentSpeed.Presentation.Settings.Orbs;
using AgentSpeed.Presentation.Tests.TestSupport;

namespace AgentSpeed.Presentation.Tests;

/// <summary>Alma in the app (DESIGN 1, 5, 9; METRICS 4.25): its color, its settings group and location list, its ids and its strings.</summary>
public sealed class AlmaSettingsTests
{
    private static readonly StringTable Embedded = Localizer.LoadEmbeddedTable();

    [Fact]
    public void SettingsSavedBeforeAlmaTurnItOnWithItsAutomaticEntry()
    {
        var settings = SettingsSerializer.Deserialize("""
            { "version": 1, "sources": { "codex": true, "qianwenGo": true, "minimaxCode": false } }
            """);

        Assert.True(settings.IsSourceEnabled(SourceKind.Alma));
        Assert.True(settings.AlmaEnabled);
        Assert.False(settings.IsSourceEnabled(SourceKind.MinimaxCode));
        Assert.Equal(LocationLists.AutomaticOnly, settings.Locations[LocationFolder.Alma]);
        Assert.Contains(SourceKind.Alma, settings.ToMonitorConfiguration().EnabledSources);
        Assert.Equal(LocationFolder.Alma, LocationFolders.All[^1]);
        Assert.Equal(SourceKind.Alma, Enum.GetValues<SourceKind>()[^1]);
        Assert.Equal([SourceKind.Alma], LocationFolder.Alma.Sources());
        Assert.Equal("alma", LocationFolder.Alma.Key());

        var off = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings.WithSourceEnabled(SourceKind.Alma, false)));
        Assert.False(off.IsSourceEnabled(SourceKind.Alma));
        Assert.False(off.AlmaEnabled);
        Assert.DoesNotContain(SourceKind.Alma, off.ToMonitorConfiguration().EnabledSources);
        Assert.Contains("\"alma\": false", SettingsSerializer.Serialize(off), StringComparison.Ordinal);
        Assert.Contains("\"alma\": true", SettingsSerializer.Serialize(settings), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAutomaticEntryNamesTheDataFolder()
    {
        var entry = LocationEntries.Entry(LocationFolder.Alma, DataLocation.Automatic);
        Assert.Equal(AutomaticLocations.All(LocationFolder.Alma), entry.Lines.Select(l => l.Path));
        Assert.Equal("settings.sources.almaHint", LocationEntries.FootnoteKey(LocationFolder.Alma));
        Assert.False(AutomaticLocations.AcceptsFile(LocationFolder.Alma));
        Assert.False(LocationFolder.Alma.AutomaticIsWiderThanDefault());
    }

    /// <summary>A folder names a location once it holds the chat database.</summary>
    [Fact]
    public void ADataFolderExistsWhileItHoldsTheDatabase()
    {
        using var temp = new TempDirectory();
        var data = Directory.CreateDirectory(temp.Combine("custom-alma")).FullName;
        var (lists, outcome) = LocationLists.Automatic.Add(data, LocationFolder.Alma, []);
        Assert.Equal(LocationAddOutcome.Added, outcome);
        Assert.False(LocationEntries.Entry(LocationFolder.Alma, DataLocation.At(data)).Exists);

        File.WriteAllBytes(Path.Combine(data, "chat_threads.db"), []);
        Assert.True(LocationEntries.Entry(LocationFolder.Alma, DataLocation.At(data)).Exists);
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(data, LocationFolder.Alma, []).Outcome);

        var back = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(AppSettings.Default.WithLocations(lists)));
        Assert.Equal([DataLocation.Automatic, DataLocation.At(data)], back.Locations[LocationFolder.Alma]);
        Assert.Equal(back.Locations[LocationFolder.Alma], back.ToMonitorConfiguration().ListOf(LocationFolder.Alma));
    }

    [Fact]
    public void ColorsIdsAndStrings()
    {
        Assert.Equal("#00766A", HeatPalette.SourceColor(SourceKind.Alma).ToHex());
        Assert.Equal("alma", HistoryCsv.SourceId(SourceKind.Alma));
        Assert.Equal("alma", ReportBody.SourceId(SourceKind.Alma));
        Assert.Equal("alma", OrbSources.KeyOf(SourceKind.Alma));
        Assert.Equal(SourceSet.Of(SourceKind.Alma), OrbSources.FromKeys(["alma"]).Known);
        Assert.Equal("source.alma", DisplayText.SourceKey(SourceKind.Alma));
        foreach (var language in LanguageCodes.All)
        {
            Assert.True(Embedded.TryGet("source.alma", language, out var name), language);
            Assert.Equal("Alma", name);
            Assert.True(Embedded.TryGet("settings.sources.almaHint", language, out var hint), language);
            Assert.Contains("chat_threads.db", hint, StringComparison.Ordinal);
        }
    }

    /// <summary>Alma runs models of any vendor: the character is the model's, and an unknown model has none.</summary>
    [Fact]
    public void AlmaHasNoVendorAndNoQuota()
    {
        Assert.Null(CharacterVendors.Fallback(SourceKind.Alma));
        Assert.Equal("anthropic", CharacterVendors.Resolve("claude-opus-5-6", SourceKind.Alma, PriceBook.Bundled).Vendor);
        Assert.Null(CharacterVendors.Resolve("home-model", SourceKind.Alma, PriceBook.Bundled).Vendor);
        Assert.DoesNotContain(SourceKind.Alma, QuotaSettings.Sources);
        Assert.False(QuotaSettings.Default.IsOn(SourceKind.Alma));
    }
}
