using AgentSpeed.Core;
using AgentSpeed.Core.Locations;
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

/// <summary>
/// MiniMax Code in the app (DESIGN 1, 5, 9; METRICS 4.24): its color, its settings group and location list, its ids and its strings.
/// </summary>
public sealed class MinimaxCodeSettingsTests
{
    private static readonly StringTable Embedded = Localizer.LoadEmbeddedTable();

    [Fact]
    public void SettingsSavedBeforeMinimaxCodeTurnItOnWithItsAutomaticEntry()
    {
        var settings = SettingsSerializer.Deserialize("""
            { "version": 1, "sources": { "codex": true, "commandCode": true, "qianwenGo": false } }
            """);

        Assert.True(settings.IsSourceEnabled(SourceKind.MinimaxCode));
        Assert.True(settings.MinimaxCodeEnabled);
        Assert.False(settings.IsSourceEnabled(SourceKind.QianwenGo));
        Assert.Equal(LocationLists.AutomaticOnly, settings.Locations[LocationFolder.MinimaxCode]);
        Assert.Contains(SourceKind.MinimaxCode, settings.ToMonitorConfiguration().EnabledSources);
        Assert.Equal(LocationFolder.MinimaxCode, LocationFolders.All[^1]);
        Assert.Equal(SourceKind.MinimaxCode, Enum.GetValues<SourceKind>()[^1]);
        Assert.Equal([SourceKind.MinimaxCode], LocationFolder.MinimaxCode.Sources());
        Assert.Equal("minimaxCode", LocationFolder.MinimaxCode.Key());

        var off = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings.WithSourceEnabled(SourceKind.MinimaxCode, false)));
        Assert.False(off.IsSourceEnabled(SourceKind.MinimaxCode));
        Assert.False(off.MinimaxCodeEnabled);
        Assert.DoesNotContain(SourceKind.MinimaxCode, off.ToMonitorConfiguration().EnabledSources);
        Assert.Contains("\"minimaxCode\": false", SettingsSerializer.Serialize(off), StringComparison.Ordinal);
        Assert.Contains("\"minimaxCode\": true", SettingsSerializer.Serialize(settings), StringComparison.Ordinal);
    }

    /// <summary>The automatic entry names the runtime's data folder although its profile folders are read too (DESIGN 5).</summary>
    [Fact]
    public void TheAutomaticEntryNamesTheDataFolder()
    {
        var entry = LocationEntries.Entry(LocationFolder.MinimaxCode, DataLocation.Automatic);
        var line = Assert.Single(entry.Lines);
        Assert.Equal(AutomaticLocations.All(LocationFolder.MinimaxCode)[0], line.Path);
        Assert.Equal("settings.sources.minimaxCodeHint", LocationEntries.FootnoteKey(LocationFolder.MinimaxCode));
        Assert.False(AutomaticLocations.AcceptsFile(LocationFolder.MinimaxCode));
        Assert.True(LocationFolder.MinimaxCode.AutomaticIsWiderThanDefault());
    }

    /// <summary>Add Folder takes a data folder, its <c>v2</c> folder or its <c>v2/sqlite</c> folder: all three are one location.</summary>
    [Fact]
    public void ADataFolderItsV2AndItsSqliteFolderAreOneLocation()
    {
        using var temp = new TempDirectory();
        var data = Directory.CreateDirectory(temp.Combine("custom-minimax")).FullName;
        var lists = LocationLists.Automatic;
        (lists, var outcome) = lists.Add(data, LocationFolder.MinimaxCode, []);
        Assert.Equal(LocationAddOutcome.Added, outcome);
        Assert.False(LocationEntries.Entry(LocationFolder.MinimaxCode, DataLocation.At(data)).Exists);

        var sqlite = Directory.CreateDirectory(Path.Combine(data, "v2", "sqlite")).FullName;
        File.WriteAllBytes(Path.Combine(sqlite, "runtime-state.sqlite"), []);
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(sqlite, LocationFolder.MinimaxCode, []).Outcome);
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(Path.Combine(data, "v2"), LocationFolder.MinimaxCode, []).Outcome);
        Assert.True(LocationEntries.Entry(LocationFolder.MinimaxCode, DataLocation.At(data)).Exists);
        Assert.Equal([DataLocation.Automatic, DataLocation.At(data)], lists[LocationFolder.MinimaxCode]);

        var back = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(AppSettings.Default.WithLocations(lists)));
        Assert.Equal(lists[LocationFolder.MinimaxCode], back.Locations[LocationFolder.MinimaxCode]);
        Assert.Equal(lists[LocationFolder.MinimaxCode], back.ToMonitorConfiguration().ListOf(LocationFolder.MinimaxCode));
    }

    [Fact]
    public void ColorsIdsAndStrings()
    {
        Assert.Equal("#D10065", HeatPalette.SourceColor(SourceKind.MinimaxCode).ToHex());
        Assert.Equal("minimax-code", HistoryCsv.SourceId(SourceKind.MinimaxCode));
        Assert.Equal("minimaxCode", ReportBody.SourceId(SourceKind.MinimaxCode));
        Assert.Equal("minimaxCode", OrbSources.KeyOf(SourceKind.MinimaxCode));
        Assert.Equal(SourceSet.Of(SourceKind.MinimaxCode), OrbSources.FromKeys(["minimaxCode"]).Known);
        Assert.Equal("source.minimaxCode", DisplayText.SourceKey(SourceKind.MinimaxCode));
        Assert.Equal("minimax", CharacterVendors.Fallback(SourceKind.MinimaxCode));
        foreach (var language in LanguageCodes.All)
        {
            Assert.True(Embedded.TryGet("source.minimaxCode", language, out var name), language);
            Assert.Equal("MiniMax Code", name);
            Assert.True(Embedded.TryGet("settings.sources.minimaxCodeHint", language, out var hint), language);
            Assert.Contains("~/.minimax", hint, StringComparison.Ordinal);
            Assert.Contains("v2/sqlite", hint, StringComparison.Ordinal);
        }
    }

    /// <summary>MiniMax Code has no quota reader: the source never enters the quota switches or the spend ledger.</summary>
    [Fact]
    public void MinimaxCodeHasNoQuota()
    {
        Assert.DoesNotContain(SourceKind.MinimaxCode, QuotaSettings.Sources);
        Assert.False(QuotaSettings.Default.IsOn(SourceKind.MinimaxCode));
    }
}
