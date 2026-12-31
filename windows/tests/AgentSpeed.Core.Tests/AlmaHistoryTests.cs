using AgentSpeed.Core.History;
using AgentSpeed.Core.Monitoring;

namespace AgentSpeed.Core.Tests;

/// <summary>Alma in the daily history (METRICS 4.25 <i>History</i>, 8): contributions per UTC date, kept when Alma deletes their rows.</summary>
public sealed class AlmaHistoryTests : IDisposable
{
    private const long T0 = 1_798_506_000_000;

    private static readonly HashSet<SourceKind> Enabled = [SourceKind.Alma];

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder => _temp.Combine("alma");

    private static HistoryReport Run(HistoryAnalyzer analyzer, TimeZoneInfo zone, params string[] folders) => analyzer.Run(
        new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, []) { AlmaRoots = folders }, Enabled, zone, CancellationToken.None);

    private static void AssertDays(HistoryAnalyzer analyzer, params (string Day, long Requests, long Output, int Agents)[] wanted) =>
        Assert.Equal(wanted, analyzer.Days(Enabled).Select(d => (d.Day, d.Totals.Requests, d.Totals.Output, d.Agents)));

    /// <summary>Puts a state of <c>alma/history-states</c> in the data folder, with its own write time.</summary>
    private void Use(int state)
    {
        var path = Path.Combine(Directory.CreateDirectory(Folder).FullName, "chat_threads.db");
        File.WriteAllBytes(path, File.ReadAllBytes(FixtureLocator.PathOf($"alma/history-states/state-{state}.db")));
        File.SetLastWriteTimeUtc(path, new DateTime(2027, 1, 15, 8, state, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ADateThatLostRowsKeepsWhatItHad()
    {
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Use(1);
        Assert.Equal(3, Run(analyzer, TimeZoneInfo.Utc, Folder).SessionsAnalyzed);

        // One of November's five calls has no thread, so no agent.
        AssertDays(analyzer, ("2026-11-20", 5, 174, 2), ("2026-12-28", 1, 40, 1), ("2026-12-29", 1, 41, 1));
        Assert.Equal(0, Run(analyzer, TimeZoneInfo.Utc, Folder).SessionsAnalyzed);

        // Alma deleted rows of November; only today has new ones.
        Use(2);
        Assert.Equal(1, Run(analyzer, TimeZoneInfo.Utc, Folder).SessionsAnalyzed);
        AssertDays(analyzer, ("2026-11-20", 5, 174, 2), ("2026-12-28", 1, 40, 1), ("2026-12-29", 2, 101, 2));

        // Another zone and another version read every date again but November's. A day counts a thread of two UTC dates once.
        var taipei = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");
        Assert.Equal(2, Run(analyzer, taipei, Folder).SessionsAnalyzed);
        AssertDays(analyzer, ("2026-11-20", 5, 174, 2), ("2026-12-29", 3, 141, 2));
        var later = new HistoryAnalyzer(store, new HistoryOptions { Version = HistoryAnalyzer.AnalysisVersion + 1 });
        Assert.Equal(2, Run(later, taipei, Folder).SessionsAnalyzed);
        AssertDays(later, ("2026-11-20", 5, 174, 2), ("2026-12-29", 3, 141, 2));
    }

    [Fact]
    public void AnAnalysisThatStartsLaterHasTheTotalsOfTheDeletedSteps()
    {
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Use(2);
        Run(analyzer, TimeZoneInfo.Utc, Folder);
        AssertDays(analyzer, ("2026-11-20", 3, 120, 1), ("2026-12-28", 1, 40, 1), ("2026-12-29", 2, 101, 2));
    }

    /// <summary>In the history a call's key alone decides which database has it (METRICS 3.4), not its thread.</summary>
    [Fact]
    public void ACopyThatWentOnAddsTheCallsTheFirstDatabaseLacks()
    {
        var copied = _temp.Combine("copy");
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        using (var database = new AlmaChatDatabase(Folder))
        using (var copy = new AlmaChatDatabase(copied))
        {
            foreach (var one in new[] { database, copy })
            {
                one.Op("m1", "th", T0);
                one.Step("m1", 1, T0 + 2_000, output: 40);
            }

            copy.Step("m1", 2, T0 + 5_000, output: 7);
            Assert.Equal(2, Run(analyzer, TimeZoneInfo.Utc, Folder, copied).SessionsAnalyzed);
        }

        AssertDays(analyzer, ("2026-12-29", 2, 47, 2));

        // A database that is gone keeps its days, like a deleted transcript.
        Directory.Delete(copied, recursive: true);
        Assert.Equal(0, Run(analyzer, TimeZoneInfo.Utc, copied).SessionsAnalyzed);
        AssertDays(analyzer, ("2026-12-29", 2, 47, 2));
    }
}
