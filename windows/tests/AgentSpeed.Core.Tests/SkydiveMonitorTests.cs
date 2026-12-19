using AgentSpeed.Core.History;
using AgentSpeed.Core.Quota;
using AgentSpeed.Core.Quota.Estimate;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests;

public sealed class SkydiveMonitorTests : IDisposable
{
    private const long Midnight = 1_800_000_000_000;
    private readonly TempDirectory _temp = new();
    private string Sessions => _temp.Combine("sessions");

    public void Dispose() => _temp.Dispose();

    private string Store(string account)
    {
        var directory = _temp.Combine("skydive", "tasks", "com.openai.skydive.test", account);
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "primary.sqlite3");
    }

    [Fact]
    public void OnlyCommandsCountAndTheWindowCanCrossMidnight()
    {
        var path = Store("a");
        using (var db = SqliteConnection.Open(path, SqliteOpenMode.ReadWriteCreate))
        {
            // No record column or task table: a read can only depend on plaintext metadata.
            db.Execute("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE history_items(kind TEXT, created REAL);
                INSERT INTO history_items VALUES
                ('command',1799999997), ('command',1799999997.1), ('command',1800000000),
                ('reasoning',1800000001), ('command_result',1800000001.5),
                ('command',1800000002), ('command',1800000002.1), ('unknown',1800000020);
                """);
        }

        var monitor = new SkydiveMonitor([Sessions, Sessions]);
        var first = monitor.Read(Midnight + 2000, Midnight);
        Assert.True(first is { CommandsToday: 2, RecentCommands: 3, Active: true });
        Assert.Equal(0.6, first!.CommandsPerSecond);
        Assert.True(first.Today is { Commands: 2, Results: 1, Reasoning: 1, ActiveSeconds: 3, PeakCommands: 2 });
        Assert.True(monitor.Read(Midnight + 8000, Midnight) is { CommandsToday: 3, RecentCommands: 0, Active: true });
        Assert.True(monitor.Read(Midnight + 20000, Midnight) is { CommandsToday: 3, RecentCommands: 0, Active: false });
        Assert.True(monitor.Read(Midnight + 86400000, Midnight + 86400000) is { CommandsToday: 0, RecentCommands: 0, Active: false });
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
    }

    [Fact]
    public void WeeklyEstimateUsesActiveMinutesOnceAndLeavesVendorReadingsAndReportsAlone()
    {
        using var db = SqliteConnection.Open(Store("test"), SqliteOpenMode.ReadWriteCreate);
        db.Execute("""
            CREATE TABLE history_items(kind TEXT, created REAL);
            INSERT INTO history_items VALUES('command',1799999939),('command',1799999940),
                ('command',1800000002),('command_result',1800000002.5),('reasoning',1800000005);
            """);
        var monitor = new SkydiveMonitor([Sessions]);
        var now = Midnight + 60000;
        var read = monitor.Read(now, Midnight)!;
        Assert.Equal(4, read.Today!.ActiveSeconds);
        Assert.Equal(6, read.Minutes.Sum(m => m.Seconds));
        var estimator = new QuotaEstimator(null, null, clock: () => now);
        estimator.SetEnabled([SourceKind.Codex]);
        var weekly = QuotaWindow.Of(QuotaWindowKind.SevenDay, 60, now + 86400000);
        var shortWindow = QuotaWindow.Of(QuotaWindowKind.FiveHour, 33, now + 3600000);
        estimator.CodexLine(new CodexTokenLine("file", now, [weekly, shortWindow], "prolite"));
        var rate = new SkydivePricing(false, 40);
        estimator.SetSkydive(read, rate);
        estimator.SetSkydive(read, rate);
        Assert.True(estimator.BuildIfDue());
        QuotaWindowEstimate Show(QuotaWindow w) => estimator.Display(SourceKind.Codex, null, EstimateNames.WindowId(w), now)!;
        var value = Show(weekly);
        Assert.Equal(200000, value.UsedMicroUsd);
        Assert.Equal(value.UsedMicroUsd, value.SkydiveMicroUsd);
        Assert.Equal(60, value.LivePercent);
        Assert.Equal(0, Show(shortWindow).UsedMicroUsd);
        Assert.All(estimator.Entries(now, "https://example.test", _ => true), r => Assert.Equal(0, r.UsedMicroUsd));

        now += 6000;
        estimator.SetSkydive(read, rate with { Fastest = true });
        Assert.True(estimator.BuildIfDue());
        Assert.Equal(2000000, Show(weekly).UsedMicroUsd);
        now += 6000;
        estimator.SetSkydive(null, rate);
        Assert.True(estimator.BuildIfDue());
        Assert.Equal(0, Show(weekly).UsedMicroUsd);
    }

    [Fact]
    public void DetectsANewStoreAndLiveWalAndKeepsOtherAccountsOnSchemaFailure()
    {
        var monitor = new SkydiveMonitor([Sessions]);
        Assert.Null(monitor.Read(Midnight, Midnight));
        using var writer = SqliteConnection.Open(Store("first"), SqliteOpenMode.ReadWriteCreate);
        writer.Execute("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE history_items(kind TEXT, created REAL);
            INSERT INTO history_items VALUES('reasoning',1800000010);
            """);
        using var second = SqliteConnection.Open(Store("second"), SqliteOpenMode.ReadWriteCreate);
        second.Execute("CREATE TABLE history_items(kind TEXT, created REAL); INSERT INTO history_items VALUES('command',1800000001)");
        using var unrelated = SqliteConnection.Open(Store("unknown"), SqliteOpenMode.ReadWriteCreate);
        unrelated.Execute("CREATE TABLE tasks(id INTEGER)");
        Assert.True(monitor.Read(Midnight + 10000, Midnight) is { CommandsToday: 1, RecentCommands: 0, Active: true });
        writer.Execute("INSERT INTO history_items VALUES('command',1800000010.5),('command_result',1800000010.6)");
        Assert.True(monitor.Read(Midnight + 11000, Midnight) is { CommandsToday: 2, RecentCommands: 1, Active: true });
        Assert.True(monitor.Read(Midnight + 22000, Midnight) is { CommandsToday: 2, RecentCommands: 0, Active: false });
    }

    [Fact]
    public void IntradayBucketsSplitAContinuousSessionAndKeepTheRollingPeakAcrossAnHour()
    {
        using var db = SqliteConnection.Open(Store("a"), SqliteOpenMode.ReadWriteCreate);
        db.Execute("""
            CREATE TABLE history_items(kind TEXT, created REAL);
            INSERT INTO history_items VALUES('command',1799974798.5), ('command',1799974802.1),
                ('reasoning',1799974802.4), ('command_result',1799974862.2);
            """);
        var locations = new SourceLocations(Sessions, "", "", "", []);
        var day = Assert.Single(SkydiveMonitor.History(locations, 1799974863000, TimeZoneInfo.Utc, default));
        Assert.Equal(6, day.ActiveSeconds);
        Assert.Equal(2, day.Hours![0].ActiveSeconds);
        Assert.Equal(4, day.Hours[1].ActiveSeconds);
        Assert.Equal(2, day.MinuteActivity![59].ActiveSeconds);
        Assert.Equal(3, day.MinuteActivity[60].ActiveSeconds);
        Assert.Equal(1, day.MinuteActivity[61].Results);
        Assert.Equal(2, day.MinuteActivity[60].PeakCommands);
        Assert.Equal(day.Commands, day.MinuteActivity.Values.Sum(m => m.Commands));
        Assert.Equal(day.ActiveSeconds, day.MinuteActivity.Values.Sum(m => m.ActiveSeconds));

        var shifted = TimeZoneInfo.CreateCustomTimeZone("half-hour", TimeSpan.FromHours(5.5), "", "");
        var local = Assert.Single(SkydiveMonitor.History(locations, 1799974863000, shifted, default));
        Assert.Equal(6, Assert.Single(local.Hours!).Value.ActiveSeconds);
        Assert.Equal(2, local.MinuteActivity![389].ActiveSeconds);
        Assert.Equal(3, local.MinuteActivity[390].ActiveSeconds);
    }

    [Fact]
    public void StoredDaysSurvivePruningAndOverlapsDoNotAddTime()
    {
        var path = _temp.Combine("history.sqlite");
        const long start = 1_799_971_200_000;
        using var writer = SqliteConnection.Open(Store("a"), SqliteOpenMode.ReadWriteCreate);
        writer.Execute("""
            CREATE TABLE history_items(kind TEXT, created REAL);
            INSERT INTO history_items VALUES('command',1799971199.5),('command',1799971200.1),
                ('reasoning',1799971202.0),('command',1799971204.8),('command_result',1799971220);
            """);
        using var another = SqliteConnection.Open(Store("b"), SqliteOpenMode.ReadWriteCreate);
        another.Execute("CREATE TABLE history_items(kind TEXT, created REAL); INSERT INTO history_items VALUES('command',1799971202.1)");
        var locations = new SourceLocations(Sessions, "", "", "", []);
        var days = SkydiveMonitor.History(locations, start + 21000, TimeZoneInfo.Utc, default);
        Assert.Equal(2, days.Count);
        Assert.Equal(1, days[0].Commands);
        Assert.True(days[1] is { Commands: 3, Results: 1, Reasoning: 1, ActiveSeconds: 6, PeakCommands: 3 });
        Assert.Equal(5m, new SkydivePricing(false, 40).Credits(days[1].ActiveSeconds));
        Assert.Equal(50m, new SkydivePricing(true, 40).Credits(days[1].ActiveSeconds));
        Assert.Equal(0.5, days[1].Average);
        using (var store = HistoryStore.Open(path))
        {
            Assert.Equal(days, store.MergeSkydive(days));
            Assert.Equal(days, store.MergeSkydive(days));
        }
        using var reopened = HistoryStore.Open(path);
        var saved = days.Select(d => d with { Hours = null, MinuteActivity = null }).ToArray();
        Assert.Equal(saved, reopened.MergeSkydive([days[1] with { Commands = 1, ActiveSeconds = 2 }]));
        Assert.Equal(saved, reopened.MergeSkydive([]));
    }

    [Fact]
    public void SkydiveCanRunIndependentlyOfCodex()
    {
        using var writer = SqliteConnection.Open(Store("one"), SqliteOpenMode.ReadWriteCreate);
        writer.Execute("CREATE TABLE history_items(kind TEXT, created REAL); INSERT INTO history_items VALUES('command',1800000000)");
        var off = new MonitorConfiguration(new HashSet<SourceKind>()) { SkydiveEnabled = false };
        var on = off with { SkydiveEnabled = true };
        Assert.NotEqual(off, on);
        using var core = new MonitorCore(on, Sessions, "", "", Midnight);
        var snapshot = core.BuildSnapshot(Midnight + 1000, Midnight, MonitorState.Running, observeLive: false).Snapshot;
        Assert.Equal(1, snapshot.Skydive!.CommandsToday);
        Assert.Equal(TokenTotals.Zero, snapshot.Today);
    }

    [Fact]
    public void RespectsTheCodexSwitchAndLeavesTokenMetricsAlone()
    {
        using var writer = SqliteConnection.Open(Store("one"), SqliteOpenMode.ReadWriteCreate);
        writer.Execute("CREATE TABLE history_items(kind TEXT, created REAL); INSERT INTO history_items VALUES('command',1800000000)");
        SpeedSnapshot Sample(bool enabled)
        {
            var configuration = new MonitorConfiguration(enabled ? new HashSet<SourceKind> { SourceKind.Codex } : new HashSet<SourceKind>());
            using var core = new MonitorCore(configuration, Sessions, string.Empty, string.Empty, Midnight);
            return core.BuildSnapshot(Midnight + 1000, Midnight, MonitorState.Running, observeLive: true).Snapshot;
        }

        Assert.Null(Sample(false).Skydive);
        var snapshot = Sample(true);
        Assert.True(snapshot.Skydive is { CommandsToday: 1, RecentCommands: 1, Active: true });
        Assert.Equal(TokenTotals.Zero, snapshot.Today);
        Assert.Equal(Rate.Zero, snapshot.Live);
        Assert.Empty(snapshot.Agents);
    }
}
