using AgentSpeed.Core.OpenBitFun;
using AgentSpeed.Core.Parsing;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// How OpenBitFun is read while running (METRICS 4.21 <i>Settled</i>, <i>Folders</i>, <i>Reading</i>): settled records keep only their
/// key, links below a root are not followed, a session folder is found by its id, and the fallback polls only recent sessions.
/// </summary>
public sealed class OpenBitFunReadingTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly long _todayStart;
    private readonly OpenBitFunWorkspace _w;

    public OpenBitFunReadingTests()
    {
        _todayStart = _now - 3_600_000;
        _w = new OpenBitFunWorkspace(_temp.Path, _now);
    }

    public void Dispose() => _temp.Dispose();

    private long Window => _todayStart - OpenBitFunTimings.WindowMs;

    private OpenBitFunReader Reader() => new([OpenBitFunRoot.Location(_w.User), OpenBitFunRoot.Location(_w.Home)], new Deduper());

    private static string Usage(string turn, int input, int output, long at) =>
        $$"""{"turnId":"{{turn}}","inputTokens":{{input}},"outputTokens":{{output}},"timestamp":{{at}},"source":"model_request"}""";

    [Fact]
    public void ARecordSettlesOnceExactOrOnceItsTurnIsOverOrWithoutAFolderOrAContext()
    {
        var t = _now - 300_000;
        _w.Session("s1", t + 5_000, ("t1", "completed", t + 5_000));
        _w.Turn("s1", 0, "t1", t, ("r1", 1, 600, 590, 3_000));
        _w.Session("s2", _now - 60_000, ("t2", "inprogress", null), usage: Usage("t2", 800, 200, _now - 100_000));
        _w.Session("s5", _now - 60_000, ("t5", "inprogress", null), usage: Usage("t5", 700, 70, _now - 90_000));
        var noContext = $$"""{"session_id":"s1","timestamp":"{{Ts.Iso(t + 1_000)}}","input_tokens":10,"output_tokens":1}""";
        _w.WriteLedger([
            OpenBitFunWorkspace.Record("s1", "r1", "t1", t, 1_000, 100),
            OpenBitFunWorkspace.Record("s2", "r2", "t2", _now - 110_000, 800, 200),
            OpenBitFunWorkspace.Record("s2", "r3", "t2", _now - 80_000, 900, 300),
            OpenBitFunWorkspace.Record("s4", "r4", "t4", _now - 70_000, 500, 50),
            OpenBitFunWorkspace.Record("s5", "r6", "t5", _now - 95_000, 700, 70),
            noContext,
        ], _now - 50_000);

        var reader = Reader();
        var seeded = reader.Startup(Window, _now);
        Assert.Equal(5, seeded.Responses.Count);
        Assert.Equal(["openbitfun:r3:attempt:1"], reader.WaitingKeys);
        Assert.Equal(3, reader.OpenRecords);

        // s2's turn ends with its rounds timed: both records become exact and settle.
        OpenBitFunWorkspace.Write(Path.Combine(_w.SessionFolder("s2"), "turns", "turn-0000.json"),
            $$"""{"turnId":"t2","modelRounds":[{"id":"r2","attemptCount":1,"ttftMs":400,"firstVisibleOutputMs":390,"streamDurationMs":1000},{"id":"r3","attemptCount":1,"ttftMs":500,"firstVisibleOutputMs":480,"streamDurationMs":2000}]}""",
            _now - 1_000);
        _w.Session("s2", _now - 1_000, ("t2", "completed", _now - 1_000));

        // s5's turn is cancelled without timing: its usage-timed record stays as it is and settles.
        _w.Session("s5", _now - 1_000, ("t5", "cancelled", _now - 1_000));
        var update = reader.Cycle(_now, OpenBitFunScope.Named, [_w.SessionFolder("s2"), _w.SessionFolder("s5")], ledgers: false);
        Assert.Equal([("openbitfun:r2:attempt:1", false), ("openbitfun:r3:attempt:1", true)],
            update.Responses.Select(r => (r.Response.Key, r.Completion)));
        Assert.Equal(0, reader.OpenRecords);
        Assert.Empty(reader.WaitingKeys);
        Assert.Equal(_now - 110_000 + 400 - 390 + 1_000, update.Responses[0].Response.EndMs);
    }

    /// <summary>A record emitted untimed while its turn runs settles once it ends before the window of the current day.</summary>
    [Fact]
    public void AnOpenRecordSettlesOnceItEndsBeforeTheWindowOfTheDay()
    {
        var start = _now - 30 * 60_000;
        _w.Session("s1", _now - 60_000, ("t1", "inprogress", null));
        _w.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", start, 800, 80)], _now - 60_000);
        var reader = Reader();
        Assert.Equal(((long?)null, start), reader.Startup(Window, _now).Responses.Select(r => (r.Response.StartMs, r.Response.EndMs)).Single());
        Assert.Equal(1, reader.OpenRecords);

        reader.WindowStartMs = _todayStart + 86_400_000 - OpenBitFunTimings.WindowMs;
        reader.Cycle(_now + 86_400_000, OpenBitFunScope.All);
        Assert.Equal(0, reader.OpenRecords);
        Assert.Equal(1, reader.ActiveSessionCount(_todayStart));
    }

    [Fact]
    public void LinksBelowALedgerOrAHomeAreNotFollowed()
    {
        var outside = _temp.Combine("outside");
        OpenBitFunWorkspace.Write(Path.Combine(outside, "attempts", "2026-11-20.json"),
            "{\"records\":[" + OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 60_000, 10, 1) + "]}", _now);
        OpenBitFunWorkspace.Write(Path.Combine(outside, "projects", "sessions", "s7", "metadata.json"), """{"sessionId":"s7"}""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(outside, "session", "metadata.json"), """{"sessionId":"s8"}""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(outside, "turns", "turn-0000.json"), """{"turnId":"t1","modelRounds":[]}""", _now);
        OpenBitFunWorkspace.Write(Path.Combine(_w.Ledger, "2026-11-21.json"), """{"records":[]}""", _now);
        _w.Session("s1", _now, ("t1", "completed", _now));
        if (!OpenBitFunWorkspace.TryLinkFolder(Path.Combine(_w.Ledger, OpenBitFunPaths.RecordFolder), Path.Combine(outside, "attempts"))
            || !OpenBitFunWorkspace.TryLinkFolder(Path.Combine(_w.Home, "projects", "k2"), Path.Combine(outside, "projects"))
            || !OpenBitFunWorkspace.TryLinkFolder(Path.Combine(_w.Home, "projects", "k1", "sessions", "s8"), Path.Combine(outside, "session"))
            || !OpenBitFunWorkspace.TryLinkFolder(Path.Combine(_w.SessionFolder("s1"), "turns"), Path.Combine(outside, "turns"))
            || !OpenBitFunWorkspace.TryLinkFolder(_temp.Combine("linked"), _w.User))
        {
            return;
        }

        Assert.Equal([Path.Combine(_w.Ledger, "2026-11-21.json")], OpenBitFunLedger.Files(_w.Ledger).Select(f => f.Path));
        var index = new OpenBitFunIndex();
        index.Refresh([_w.Home]);
        Assert.Equal(["s1"], index.Sessions.Keys);
        Assert.Null(index.Lookup("s8", [_w.Home]));
        Assert.Empty(index.Sessions["s1"].TurnFiles());

        // The location itself may be a link.
        var linked = OpenBitFunRoot.Location(_temp.Combine("linked"));
        Assert.Equal(Path.Combine(_temp.Combine("linked"), "data", "token_usage", "records"), linked.LedgerNow);
        Assert.Single(OpenBitFunLedger.Files(linked.LedgerNow!));
    }

    /// <summary>A record of a session not in the index yet finds its folder by its id, never <c>&lt;ledger&gt;#&lt;id&gt;</c>.</summary>
    [Fact]
    public void ARecordOfANewSessionFindsItsFolderByItsId()
    {
        _w.Session("s1", _now - 60_000, ("t1", "completed", _now - 60_000));
        _w.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 70_000, 100, 10)], _now - 60_000);
        var reader = Reader();
        reader.Startup(Window, _now);

        _w.Session("s9", _now - 5_000, ("t9", "completed", _now - 5_000));
        _w.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 70_000, 100, 10), OpenBitFunWorkspace.Record("s9", "r9", "t9", _now - 8_000, 200, 20)],
            _now - 4_000);
        var update = reader.Cycle(_now, OpenBitFunScope.Named, [], ledgers: true);
        Assert.Equal(_w.SessionFolder("s9"), update.Responses.Single().Response.AgentId);
        Assert.DoesNotContain(reader.AgentIds, id => id.Contains('#', StringComparison.Ordinal));
    }

    /// <summary>A turn OpenBitFun left behind (killed) stays in progress: the 1-second fallback stops looking at it after 15 minutes.</summary>
    [Fact]
    public void TheFallbackPollsOnlySessionsWithRecentActivity()
    {
        var old = _now - 20 * 60_000;
        _w.Session("s1", old, ("t1", "inprogress", null));
        var reader = Reader();
        reader.Startup(Window, _now);
        Assert.Equal(AgentPhase.Generating, reader.Agents.Single().Phase);

        _w.Session("s1", old, ("t1", "cancelled", old + 1));
        Assert.False(reader.Cycle(_now, OpenBitFunScope.Recent).Changed);
        Assert.Equal(AgentPhase.Generating, reader.Agents.Single().Phase);
        Assert.True(reader.Cycle(_now, OpenBitFunScope.All).Changed);
        Assert.Equal(AgentPhase.Idle, reader.Agents.Single().Phase);
    }

    /// <summary>A changed file below a home that names no session (request traces, snapshots) reads nothing.</summary>
    [Fact]
    public void AChangeThatNamesNoSessionReadsNothing()
    {
        _w.Session("s1", _now - 60_000, ("t1", "completed", _now - 60_000));
        _w.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 70_000, 100, 10)], _now - 60_000);
        var source = new OpenBitFunSource([OpenBitFunRoot.Location(_w.User), OpenBitFunRoot.Location(_w.Home)], new Deduper());
        source.Seed(_todayStart, _now);

        _w.WriteLedger([OpenBitFunWorkspace.Record("s1", "r1", "t1", _now - 70_000, 100, 10), OpenBitFunWorkspace.Record("s1", "r2", "t1", _now - 9_000, 300, 30)],
            _now - 1_000);
        var trace = Path.Combine(_w.SessionFolder("s1"), "request-traces", "request-000001.json");
        Assert.True(source.IsWatchedPath(trace));
        Assert.Null(source.Refresh([trace, Path.Combine(_w.SessionFolder("s1"), "turn-catalog.json")], _now, _todayStart));
        var ledgerFile = Path.Combine(_w.Ledger, OpenBitFunPaths.RecordFolder, OpenBitFunWorkspace.LedgerName(_now - 9_000));
        Assert.Equal(["openbitfun:r2:attempt:1"], source.Refresh([ledgerFile], _now, _todayStart)!.Responses.Select(r => r.Response.Key));
    }
}
