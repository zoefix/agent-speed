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
/// Command Code in the app (DESIGN 1, 5, 9; METRICS 4.22): its color, its settings group and location list, its ids and its strings.
/// </summary>
public sealed class CommandCodeSettingsTests
{
    private static readonly StringTable Embedded = Localizer.LoadEmbeddedTable();

    [Fact]
    public void SettingsSavedBeforeCommandCodeTurnItOnWithItsAutomaticEntry()
    {
        var settings = SettingsSerializer.Deserialize("""
            { "version": 1, "sources": { "codex": true, "codebuddyCode": true, "openbitfun": false } }
            """);

        Assert.True(settings.IsSourceEnabled(SourceKind.CommandCode));
        Assert.True(settings.CommandCodeEnabled);
        Assert.False(settings.IsSourceEnabled(SourceKind.OpenBitFun));
        Assert.Equal(LocationLists.AutomaticOnly, settings.Locations[LocationFolder.CommandCode]);
        Assert.Contains(SourceKind.CommandCode, settings.ToMonitorConfiguration().EnabledSources);
        Assert.Equal(LocationFolder.CommandCode, LocationFolders.All[^1]);
        Assert.Equal(SourceKind.CommandCode, Enum.GetValues<SourceKind>()[^1]);
        Assert.Equal([SourceKind.CommandCode], LocationFolder.CommandCode.Sources());

        var off = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings.WithSourceEnabled(SourceKind.CommandCode, false)));
        Assert.False(off.IsSourceEnabled(SourceKind.CommandCode));
        Assert.False(off.CommandCodeEnabled);
        Assert.DoesNotContain(SourceKind.CommandCode, off.ToMonitorConfiguration().EnabledSources);
        Assert.Contains("\"commandCode\": false", SettingsSerializer.Serialize(off), StringComparison.Ordinal);
        Assert.Contains("\"commandCode\": true", SettingsSerializer.Serialize(settings), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAutomaticEntryNamesTheProjectsFolder()
    {
        var entry = LocationEntries.Entry(LocationFolder.CommandCode, DataLocation.Automatic);
        Assert.Equal([LiveMonitor.DefaultCommandCodeRoot], entry.Lines.Select(l => l.Path));
        Assert.Equal(Path.Combine(".commandcode", "projects"),
            Path.Combine(Path.GetFileName(Path.GetDirectoryName(entry.Lines[0].Path)!), Path.GetFileName(entry.Lines[0].Path)));

        Assert.Equal("settings.sources.commandCodeHint", LocationEntries.FootnoteKey(LocationFolder.CommandCode));
        Assert.False(AutomaticLocations.AcceptsFile(LocationFolder.CommandCode));
        Assert.False(LocationFolder.CommandCode.AutomaticIsWiderThanDefault());
    }

    /// <summary>Add Folder takes the config folder or its <c>projects</c> folder; a config folder without <c>projects</c> is not found.</summary>
    [Fact]
    public void AConfigFolderAndItsProjectsFolderAreOneLocationFoundByItsProjects()
    {
        using var temp = new TempDirectory();
        var config = Directory.CreateDirectory(temp.Combine(".commandcode")).FullName;
        File.WriteAllText(Path.Combine(config, "settings.json"), "{}");
        var lists = LocationLists.Automatic;
        (lists, var outcome) = lists.Add(config, LocationFolder.CommandCode, []);
        Assert.Equal(LocationAddOutcome.Added, outcome);
        var entry = LocationEntries.Entry(LocationFolder.CommandCode, DataLocation.At(config));
        Assert.False(entry.Exists);
        Assert.Equal(config, entry.RevealPath);

        var projects = Directory.CreateDirectory(Path.Combine(config, "projects")).FullName;
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(projects, LocationFolder.CommandCode, []).Outcome);
        Assert.True(LocationEntries.Entry(LocationFolder.CommandCode, DataLocation.At(config)).Exists);
        Assert.True(LocationEntries.Entry(LocationFolder.CommandCode, DataLocation.At(projects)).Exists);
        Assert.Equal([DataLocation.Automatic, DataLocation.At(config)], lists[LocationFolder.CommandCode]);

        var back = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(AppSettings.Default.WithLocations(lists)));
        Assert.Equal(lists[LocationFolder.CommandCode], back.Locations[LocationFolder.CommandCode]);
        Assert.Equal(lists[LocationFolder.CommandCode], back.ToMonitorConfiguration().ListOf(LocationFolder.CommandCode));
    }

    [Fact]
    public void ColorsIdsAndStrings()
    {
        Assert.Equal("#B675C6", HeatPalette.SourceColor(SourceKind.CommandCode).ToHex());
        Assert.Equal("command-code", HistoryCsv.SourceId(SourceKind.CommandCode));
        Assert.Equal("commandCode", ReportBody.SourceId(SourceKind.CommandCode));
        Assert.Equal("commandCode", OrbSources.KeyOf(SourceKind.CommandCode));
        Assert.Equal(SourceSet.Of(SourceKind.CommandCode), OrbSources.FromKeys(["commandCode"]).Known);
        Assert.Equal("source.commandCode", DisplayText.SourceKey(SourceKind.CommandCode));
        Assert.Null(CharacterVendors.Fallback(SourceKind.CommandCode));
        foreach (var language in LanguageCodes.All)
        {
            Assert.True(Embedded.TryGet("source.commandCode", language, out var name), language);
            Assert.Equal("Command Code", name);
            Assert.True(Embedded.TryGet("settings.sources.commandCodeHint", language, out var hint), language);
            Assert.Contains("~/.commandcode/projects", hint, StringComparison.Ordinal);
            Assert.Contains("VS Code", hint, StringComparison.Ordinal);
        }
    }

    /// <summary>Command Code has no quota reader: the source never enters the quota switches or the spend ledger.</summary>
    [Fact]
    public void CommandCodeHasNoQuota()
    {
        Assert.DoesNotContain(SourceKind.CommandCode, QuotaSettings.Sources);
        Assert.False(QuotaSettings.Default.IsOn(SourceKind.CommandCode));
    }
}
