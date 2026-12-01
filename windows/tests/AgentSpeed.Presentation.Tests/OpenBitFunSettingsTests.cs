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
/// OpenBitFun in the app (DESIGN 1, 5, 9; METRICS 4.21): its color, its settings group and location list, its ids and its strings.
/// </summary>
public sealed class OpenBitFunSettingsTests
{
    private static readonly StringTable Embedded = Localizer.LoadEmbeddedTable();

    [Fact]
    public void SettingsSavedBeforeOpenBitFunTurnItOnWithItsAutomaticEntry()
    {
        var settings = SettingsSerializer.Deserialize("""
            { "version": 1, "sources": { "codex": true, "qoderCli": true, "codebuddyCode": false } }
            """);

        Assert.True(settings.IsSourceEnabled(SourceKind.OpenBitFun));
        Assert.True(settings.OpenBitFunEnabled);
        Assert.False(settings.IsSourceEnabled(SourceKind.CodeBuddyCode));
        Assert.Equal(LocationLists.AutomaticOnly, settings.Locations[LocationFolder.OpenBitFun]);
        Assert.Contains(SourceKind.OpenBitFun, settings.ToMonitorConfiguration().EnabledSources);
        Assert.Equal(LocationFolder.OpenBitFun, LocationFolders.All[^2]);
        Assert.Equal(LocationFolder.Codely, LocationFolders.All[^1]);
        Assert.Equal(SourceKind.OpenBitFun, Enum.GetValues<SourceKind>()[^2]);
        Assert.Equal(SourceKind.Codely, Enum.GetValues<SourceKind>()[^1]);
        Assert.Equal([SourceKind.OpenBitFun], LocationFolder.OpenBitFun.Sources());

        var off = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings.WithSourceEnabled(SourceKind.OpenBitFun, false)));
        Assert.False(off.IsSourceEnabled(SourceKind.OpenBitFun));
        Assert.False(off.OpenBitFunEnabled);
        Assert.DoesNotContain(SourceKind.OpenBitFun, off.ToMonitorConfiguration().EnabledSources);
        Assert.Contains("\"openbitfun\": false", SettingsSerializer.Serialize(off), StringComparison.Ordinal);
        Assert.Contains("\"openbitfun\": true", SettingsSerializer.Serialize(settings), StringComparison.Ordinal);
    }

    /// <summary>The automatic entry stands for the user data folder and the home (DESIGN 5).</summary>
    [Fact]
    public void TheAutomaticEntryNamesTheUserDataFolderAndTheHome()
    {
        var entry = LocationEntries.Entry(LocationFolder.OpenBitFun, DataLocation.Automatic);
        Assert.Equal([Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(LiveMonitor.DefaultOpenBitFunLedger))),
            LiveMonitor.DefaultOpenBitFunHome], entry.Lines.Select(l => l.Path));
        Assert.Equal(LiveMonitor.DefaultOpenBitFunRoots, entry.Lines.Select(l => l.Path));
        if (Environment.GetEnvironmentVariable("OPENBITFUN_HOME") is not { Length: > 0 })
        {
            Assert.Equal(".openbitfun", Path.GetFileName(entry.Lines[1].Path));
        }

        if (Environment.GetEnvironmentVariable("OPENBITFUN_USER_ROOT") is not { Length: > 0 })
        {
            Assert.Equal("openbitfun", Path.GetFileName(entry.Lines[0].Path));
        }

        Assert.Equal("settings.sources.openbitfunHint", LocationEntries.FootnoteKey(LocationFolder.OpenBitFun));
        Assert.False(AutomaticLocations.AcceptsFile(LocationFolder.OpenBitFun));
        Assert.False(LocationFolder.OpenBitFun.AutomaticIsWiderThanDefault());
    }

    /// <summary>
    /// Add Folder takes a user data folder, its <c>data/token_usage</c> folder or a home: the first two are one location while
    /// neither is a home; a folder that is neither is not found until it becomes one.
    /// </summary>
    [Fact]
    public void AUserDataFolderAndItsTokenUsageFolderAreOneLocation()
    {
        using var temp = new TempDirectory();
        var user = Directory.CreateDirectory(temp.Combine("obf")).FullName;
        var lists = LocationLists.Automatic;
        (lists, var outcome) = lists.Add(user, LocationFolder.OpenBitFun, []);
        Assert.Equal(LocationAddOutcome.Added, outcome);
        Assert.False(LocationEntries.Entry(LocationFolder.OpenBitFun, DataLocation.At(user)).Exists);

        var usage = Directory.CreateDirectory(Path.Combine(user, "data", "token_usage", "records")).Parent!.FullName;
        Assert.Equal(LocationAddOutcome.AlreadyListed, lists.Add(usage, LocationFolder.OpenBitFun, []).Outcome);
        Assert.True(LocationEntries.Entry(LocationFolder.OpenBitFun, DataLocation.At(user)).Exists);
        Assert.True(LocationEntries.Entry(LocationFolder.OpenBitFun, DataLocation.At(usage)).Exists);

        var home = Directory.CreateDirectory(temp.Combine(".openbitfun", "projects")).Parent!.FullName;
        (lists, outcome) = lists.Add(home, LocationFolder.OpenBitFun, []);
        Assert.Equal(LocationAddOutcome.Added, outcome);
        Assert.True(LocationEntries.Entry(LocationFolder.OpenBitFun, DataLocation.At(home)).Exists);
        Assert.Equal([DataLocation.Automatic, DataLocation.At(user), DataLocation.At(home)], lists[LocationFolder.OpenBitFun]);

        var back = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(AppSettings.Default.WithLocations(lists)));
        Assert.Equal(lists[LocationFolder.OpenBitFun], back.Locations[LocationFolder.OpenBitFun]);
        Assert.Equal(lists[LocationFolder.OpenBitFun], back.ToMonitorConfiguration().ListOf(LocationFolder.OpenBitFun));
    }

    [Fact]
    public void ColorsIdsAndStrings()
    {
        Assert.Equal("#F637F6", HeatPalette.SourceColor(SourceKind.OpenBitFun).ToHex());
        Assert.Equal("openbitfun", HistoryCsv.SourceId(SourceKind.OpenBitFun));
        Assert.Equal("openbitfun", ReportBody.SourceId(SourceKind.OpenBitFun));
        Assert.Equal("openbitfun", OrbSources.KeyOf(SourceKind.OpenBitFun));
        Assert.Equal(SourceSet.Of(SourceKind.OpenBitFun), OrbSources.FromKeys(["openbitfun"]).Known);
        Assert.Equal("source.openbitfun", DisplayText.SourceKey(SourceKind.OpenBitFun));
        Assert.Null(CharacterVendors.Fallback(SourceKind.OpenBitFun));
        foreach (var language in LanguageCodes.All)
        {
            Assert.True(Embedded.TryGet("source.openbitfun", language, out var name), language);
            Assert.Equal("OpenBitFun", name);
            Assert.True(Embedded.TryGet("settings.sources.openbitfunHint", language, out var hint), language);
            Assert.Contains("data/token_usage/records", hint, StringComparison.Ordinal);
            Assert.Contains("~/.openbitfun", hint, StringComparison.Ordinal);
            Assert.Contains("%APPDATA%\\openbitfun", hint, StringComparison.Ordinal);
        }
    }

    /// <summary>OpenBitFun has no quota reader: the source never enters the quota switches or the spend ledger.</summary>
    [Fact]
    public void OpenBitFunHasNoQuota()
    {
        Assert.DoesNotContain(SourceKind.OpenBitFun, QuotaSettings.Sources);
        Assert.False(QuotaSettings.Default.IsOn(SourceKind.OpenBitFun));
    }
}
