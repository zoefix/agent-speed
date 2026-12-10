using AgentSpeed.Core.CommandCode;
using AgentSpeed.Core.Locations;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.Perf;

namespace AgentSpeed.Core.Tests;

/// <summary>
/// Command Code in the monitor and the location lists (METRICS 2, 2.1, 4.22, 6.7): detection by the root, every session file a main
/// session without a parent, the recorded effort of each call, and a config folder that names its <c>projects</c> folder.
/// </summary>
public sealed class CommandCodeSourceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly long _now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly long _todayStart;

    public CommandCodeSourceTests()
    {
        _todayStart = _now - 3_600_000;
    }

    private string Config => _temp.Combine(".commandcode");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void SessionFilesOneFolderDownAreMainSessions()
    {
        var t = _now - 200_000;
        var first = Write("projects/users-me-projects-atlas/3c9a7e52-0b14-4d6f-b2e8-91a5c4d70f26.jsonl",
            CommandCodeLines.Header(t),
            CommandCodeLines.User(t + 9000, "a1", t + 1000),
            CommandCodeLines.Response(t + 9000, "a2", t + 8000, CommandCodeLines.Usage(5000, 70, cacheRead: 4000), effort: "high"));
        var fork = Write("projects/users-me-projects-atlas/e7d2b4a1-6c58-4a3e-9f07-2b1c8d5e3a94.jsonl",
            CommandCodeLines.Header(t + 60_000),
            CommandCodeLines.User(t + 9000, "a1", t + 1000),
            CommandCodeLines.Response(t + 9000, "a2", t + 8000, CommandCodeLines.Usage(5000, 70, cacheRead: 4000), effort: "high"),
            CommandCodeLines.User(t + 70_000, "b1", t + 61_000),
            CommandCodeLines.Response(t + 70_000, "b2", t + 69_000, CommandCodeLines.Usage(6000, 50), model: "gpt-5.5"));
        Write("projects/users-me-projects-atlas/3c9a7e52-0b14-4d6f-b2e8-91a5c4d70f26.checkpoints.jsonl", "{}");
        Write("projects/users-me-projects-atlas/3c9a7e52-0b14-4d6f-b2e8-91a5c4d70f26/nested.jsonl", CommandCodeLines.Header(t));
        Write("history.jsonl", CommandCodeLines.Header(t));

        using var core = Core();
        Assert.Equal(2, core.Seed(_now, _todayStart, CancellationToken.None).FilesDiscovered);
        var snapshot = Build(core);
        var agents = snapshot.Agents.ToDictionary(a => a.Id);

        Assert.Equal([first, fork], agents.Keys.Order(StringComparer.Ordinal));
        Assert.All(agents.Values, agent => Assert.Equal((SourceKind.CommandCode, false, (string?)null, "atlas"),
            (agent.Source, agent.IsSubagent, agent.ParentId, agent.Project)));
        Assert.Equal(("high", "recorded"), Effort(agents[first]));
        Assert.Equal(("gpt-5.5", false), (agents[fork].Model, agents[fork].Current(ExecutionModeKind.Effort).IsKnown));
        var status = snapshot.Sources.Single(s => s.Kind == SourceKind.CommandCode);
        Assert.Equal((true, 2, 120L, Path.Combine(Config, "projects")), (status.Available, status.SessionCount, status.Today.Output, status.RootPath));
    }

    /// <summary>A config folder that holds no <c>projects</c> folder yet (nothing is written before a session's first response) is not found.</summary>
    [Fact]
    public void AConfigFolderWithoutProjectsIsNotFound()
    {
        _temp.WriteFile(".commandcode/settings.json", "{}");
        using var core = Core();
        core.Seed(_now, _todayStart, CancellationToken.None);

        Assert.False(Build(core).Sources.Single(s => s.Kind == SourceKind.CommandCode).Available);
        Assert.False(core.AnyEnabledRootAvailable);
        Assert.False(AutomaticLocations.IsReadable(LocationFolder.CommandCode, Config));
        Assert.True(AutomaticLocations.Exists(LocationFolder.CommandCode, Config));

        Write("projects/root/s1.jsonl", CommandCodeLines.Header(_now - 9000), CommandCodeLines.User(_now - 2000, "a1", _now - 8000),
            CommandCodeLines.Response(_now - 2000, "a2", _now - 3000, CommandCodeLines.Usage(800, 64)));
        Assert.True(core.Rediscover(_now, _todayStart, CancellationToken.None));
        var after = Build(core).Sources.Single(s => s.Kind == SourceKind.CommandCode);
        Assert.Equal((true, 1, 64L), (after.Available, after.SessionCount, after.Today.Output));
        Assert.True(AutomaticLocations.IsReadable(LocationFolder.CommandCode, Config));
        Assert.True(AutomaticLocations.IsReadable(LocationFolder.CommandCode, Path.Combine(Config, "projects")));
    }

    [Fact]
    public void ADisabledSourceIsNotRead()
    {
        Write("projects/root/s1.jsonl", CommandCodeLines.Header(_now - 9000), CommandCodeLines.User(_now - 2000, "a1", _now - 8000),
            CommandCodeLines.Response(_now - 2000, "a2", _now - 3000, CommandCodeLines.Usage(800, 64)));
        using var core = new MonitorCore(new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.CodeBuddyCode }),
            new SourceLocations("", "", "", "", []) { CommandCodeRoots = [Path.Combine(Config, "projects")] }, _todayStart);
        core.Seed(_now, _todayStart, CancellationToken.None);

        var status = Build(core).Sources.Single(s => s.Kind == SourceKind.CommandCode);
        Assert.Equal((false, 0L, 0), (status.Enabled, status.Today.Output, core.TrackedFileCount));
    }

    [Fact]
    public void AConfigFolderAndItsProjectsFolderAreOneLocation()
    {
        string Key(string relative) => LocationLists.LocationKey(_temp.Combine(relative.Split('/')), LocationFolder.CommandCode);
        Assert.Equal(Key(".commandcode"), Key(".commandcode/projects"));
        Assert.Equal(Key(".commandcode"), Key(".commandcode/"));
        Assert.NotEqual(Key(".commandcode"), Key(".codebuddy"));
        Assert.Equal([SourceKind.CommandCode], LocationFolder.CommandCode.Sources());
        Assert.Equal((LocationFolder.CommandCode, "commandCode"), (LocationFolders.Of(SourceKind.CommandCode), LocationFolder.CommandCode.Key()));
        Assert.False(LocationFolder.CommandCode.AutomaticIsWiderThanDefault());
        Assert.False(AutomaticLocations.AcceptsFile(LocationFolder.CommandCode));

        var automatic = new[] { LocationLists.LocationKey(Config, LocationFolder.CommandCode) };
        var lists = LocationLists.Automatic;
        Assert.Equal(LocationAddOutcome.AlreadyAutomatic, lists.Add(Path.Combine(Config, "projects"), LocationFolder.CommandCode, automatic).Outcome);
        (lists, var added) = lists.Add(_temp.Combine("msys", "home", "me", ".commandcode"), LocationFolder.CommandCode, automatic);
        Assert.Equal(LocationAddOutcome.Added, added);
        Assert.Equal(LocationAddOutcome.AlreadyListed,
            lists.Add(_temp.Combine("msys", "home", "me", ".commandcode", "projects"), LocationFolder.CommandCode, automatic).Outcome);

        var configuration = new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.CommandCode })
        {
            Locations = LocationLists.Automatic.With(LocationFolder.CommandCode,
                [DataLocation.Automatic, DataLocation.At(_temp.Combine("msys", "home", "me", ".commandcode")), DataLocation.At(_temp.Combine("cc", "projects"))]),
        };
        var resolved = SourceLocations.Resolve(configuration);
        Assert.Equal([LiveMonitor.DefaultCommandCodeRoot, _temp.Combine("msys", "home", "me", ".commandcode", "projects"), _temp.Combine("cc", "projects")],
            resolved.CommandCodeRoots);
        Assert.Equal(resolved.CommandCodeRoots, resolved.FileRoots().Where(r => r.Family == RootFamily.CommandCode).Select(r => r.Path));
        Assert.Equal([Path.Combine(Config, "projects")],
            SourceLocations.Resolve(new MonitorConfiguration(new HashSet<SourceKind>(), CommandCodeRoot: Config)).CommandCodeRoots);
    }

    [Fact]
    public void TheAutomaticRootFollowsThisProcesssEnvironment()
    {
        Assert.Equal([LiveMonitor.DefaultCommandCodeRoot], AutomaticLocations.All(LocationFolder.CommandCode));
        Assert.Equal(Path.Combine(".commandcode", "projects"),
            Path.Combine(Path.GetFileName(Path.GetDirectoryName(LiveMonitor.DefaultCommandCodeRoot)!), Path.GetFileName(LiveMonitor.DefaultCommandCodeRoot)));
        var home = Environment.GetEnvironmentVariable(CommandCodePaths.HomeVariable) is { } value && !LocationPaths.IsBlank(value)
            ? value
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(LiveMonitor.DefaultCommandCodeRoot, "..", ".."))));
    }

    /// <summary>
    /// The performance score's absent components (METRICS 6.9): actions are recorded, first-token latency is not, and reasoning stays
    /// inside the output like DeepSeek Harness's, so it adds weight but no reasoning share (<i>Live thinking</i>, 6.11 records).
    /// </summary>
    [Fact]
    public void CommandCodeRecordsActionsButNoLatencyOrSeparateReasoning()
    {
        Assert.Equal((false, false, true), (PerfSources.NotRecorded(PerfComponentId.N, SourceKind.CommandCode),
            PerfSources.NotRecorded(PerfComponentId.H, SourceKind.CommandCode), PerfSources.NotRecorded(PerfComponentId.L, SourceKind.CommandCode)));
        Assert.True(PerfSources.NotRecorded(PerfComponentId.R, SourceKind.CommandCode));
        Assert.True(PerfSources.NotRecorded(PerfComponentId.R, SourceKind.DeepSeek));
        Assert.False(PerfSources.NotRecorded(PerfComponentId.R, SourceKind.CodeBuddyCode));

        var sums = Intelligence.IntelligenceSums.Zero.Add(SourceKind.CommandCode, 300, 120).Add(SourceKind.ClaudeCode, 100, 40);
        Assert.Equal((400d, 40d, 100d), (sums.Output, sums.Thinking, sums.ThinkingBasis));

        var record = new PerfSums();
        record.AddResponse(SourceKind.CommandCode, output: 300, reasoning: 120, input: 9000, cachedInput: 8000, durationMs: 10_000, latencyMs: null);
        Assert.Equal((1L, 0L, 0L, 1L), (record.N, record.ReasonN, record.ReasonOutput, record.CacheN));
    }

    private static (string, string) Effort(AgentStatus agent) => agent.Current(ExecutionModeKind.Effort) is var value ? (value.Mode, value.Evidence) : default;

    private MonitorCore Core() => new(
        new MonitorConfiguration(new HashSet<SourceKind> { SourceKind.CommandCode }),
        new SourceLocations("", "", "", "", []) { CommandCodeRoots = [SourceLocations.Normalize(CommandCodePaths.RootOf(Config))] },
        _todayStart);

    private SpeedSnapshot Build(MonitorCore core) => core.BuildSnapshot(_now, _todayStart, MonitorState.Running, observeLive: false).Snapshot;

    private string Write(string relative, params string[] lines)
    {
        var path = Path.Combine(Config, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(lines.Select(l => l + "\n")));
        return Path.GetFullPath(path);
    }
}
