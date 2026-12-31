using System.Text.Json;
using AgentSpeed.Core.Alma;
using AgentSpeed.Core.History;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>The shared Alma ledger, then a real uncheckpointed WAL on a private fixture copy (METRICS 4.25).</summary>
public sealed class AlmaFixtureTests : IDisposable
{
    private const long Day = 1_798_675_200_000;
    private readonly TempDirectory _temp = new();

    private static string Root => FixtureLocator.PathOf("alma");

    public void Dispose() => _temp.Dispose();

    private static void Check(IEnumerable<AlmaRow> rows, JsonElement expected)
    {
        var records = rows.Select(row => row.Response).OfType<ParsedResponse>().ToList();
        Assert.Equal(expected.EnumerateArray().Select(r => r.GetProperty("key").GetString()), records.Select(r => r.Key));
        foreach (var (record, want) in records.Zip(expected.EnumerateArray()))
        {
            Assert.Equal(SourceKind.Alma, record.Source);
            Assert.Equal(want.GetProperty("model").GetString(), record.Model);
            Assert.Equal(ParserFixtureTests.NullableLong(want.GetProperty("startMs")), record.StartMs);
            Assert.Equal(want.GetProperty("endMs").GetInt64(), record.EndMs);
            Assert.Null(record.FirstMs);
            Assert.Equal(new TokenCounts(want.GetProperty("input").GetInt64(), want.GetProperty("cachedInput").GetInt64(),
                want.GetProperty("cacheWriteInput").GetInt64(), want.GetProperty("output").GetInt64(),
                want.GetProperty("reasoning").GetInt64()), record.Tokens);
        }
    }

    [Fact]
    public void IndependentAppendCursorsAndRestart()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FixtureLocator.PathOf("alma-expected.json")));
        var expected = document.RootElement;
        var since = expected.GetProperty("sinceMs").GetInt64();
        var cursor = new AlmaCursor();
        var index = 0;
        foreach (var state in expected.GetProperty("live").EnumerateArray())
        {
            using var reader = AlmaDatabase.Open(Path.Combine(Root, $"state-{index}.db"));
            var batch = reader.Read(since, cursor);
            cursor = batch.Cursor;
            Check(batch.Rows, state);
            Assert.Equal(index < 2, batch.Rows[^1].Running);
            index++;
        }

        using var database = AlmaDatabase.Open(AlmaDatabase.DatabasePath(Root));
        Check(database.Read().Rows, expected.GetProperty("history"));
        Check(database.Read(since).Rows, expected.GetProperty("restart"));
    }

    [Fact]
    public void LiveSourceReadsExistingWalAndOnlyEmitsNewCalls()
    {
        var path = _temp.Combine("chat_threads.db");
        File.Copy(Path.Combine(Root, "state-0.db"), path);
        var source = new AlmaSource(path, new Deduper());
        var seed = source.Seed(Day);
        Assert.Equal(7, seed.Responses.Count);
        var agent = Assert.Single(seed.Agents, a => a.SessionId == "main");
        Assert.Equal("Atlas", agent.Project);
        Assert.Equal(AgentPhase.Generating, agent.Phase);
        Assert.Equal(1, source.ActiveSessionCount(Day));
        Assert.False(File.Exists(path + "-shm"));

        using var writer = SqliteConnection.Open(path, SqliteOpenMode.ReadWriteCreate);
        writer.Execute("PRAGMA wal_autocheckpoint=0");
        writer.Execute("INSERT INTO agent_op_trace_steps VALUES ('answer','multi','call_llm',0,2900,'2026-12-31T00:00:04.900Z',100,40,50,10,2)");
        writer.Execute("UPDATE agent_op_traces SET status='completed', ended_at='2026-12-31T00:00:04.901Z' WHERE id='multi'");
        var update = source.Refresh(force: true);
        Assert.Equal("alma:step:answer", Assert.Single(update.Responses).Response.Key);
        Assert.Equal(AgentPhase.Idle, Assert.Single(update.Agents).Phase);
        Assert.Empty(source.Refresh(force: true).Responses);
    }

    [Fact]
    public void MonitorResolvesWorkspaceAndParent()
    {
        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.Alma }, AlmaRoot: Root);
        using var core = new MonitorCore(configuration, SourceLocations.Resolve(configuration), Day);
        core.Seed(Day + 6000, Day, CancellationToken.None);
        var snapshot = core.BuildSnapshot(Day + 6000, Day, MonitorState.Running, observeLive: false).Snapshot;
        var status = Assert.Single(snapshot.Sources, s => s.Kind == SourceKind.Alma);
        Assert.True(status.Available);
        Assert.Equal(1, status.SessionCount);
        Assert.Equal((10L, 680L, 260L), (snapshot.Today.Requests, snapshot.Today.Input, snapshot.Today.Output));
        var agents = snapshot.Agents.Where(a => a.Source == SourceKind.Alma).ToDictionary(a => a.Id);
        var path = AlmaDatabase.DatabasePath(Root);
        Assert.Equal("Atlas", agents[path + "#main"].Project);
        Assert.Equal("gpt-6.3-astra", agents[path + "#main"].Model);
        Assert.Equal(path + "#main", agents[path + "#child"].ParentId);
        Assert.Contains(core.WatchRoots, root => root.Family == RootFamily.Alma && root.Path == Root);
    }

    [Fact]
    public void HistoryKeepsMidnightAndReusesUnchangedThreads()
    {
        var locations = new SourceLocations(string.Empty, string.Empty, string.Empty, string.Empty, [], AlmaRoot: Root);
        var enabled = new HashSet<SourceKind> { SourceKind.Alma };
        using var store = HistoryStore.Open(_temp.Combine("history", "history.sqlite"));
        var analyzer = new HistoryAnalyzer(store);
        Assert.Equal(3, analyzer.Run(locations, enabled, TimeZoneInfo.Utc, CancellationToken.None).SessionsAnalyzed);
        var days = analyzer.Days(enabled);
        Assert.Equal([2L, 10L], days.Select(d => d.Totals.Requests));
        Assert.Equal(260, days.Last().Totals.Output);
        Assert.Equal(0, analyzer.Run(locations, enabled, TimeZoneInfo.Utc, CancellationToken.None).SessionsAnalyzed);
    }
}
