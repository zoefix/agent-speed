using System.Diagnostics;
using System.Globalization;
using AgentSpeed.Core.IO;
using AgentSpeed.Core.IO.Sqlite;
using AgentSpeed.Core.Monitoring;
using AgentSpeed.Core.OpenCode;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Pricing;

namespace AgentSpeed.Core.History;

internal sealed record HistoryOptions
{
    /// <summary>Bumped whenever a parser change alters results; stored files of other versions are analysed again.</summary>
    public int Version { get; init; } = HistoryAnalyzer.AnalysisVersion;

    public int Workers { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>Analysed files are written in batches at least this often.</summary>
    public long SaveIntervalMs { get; init; } = 1500;

    /// <summary>Upper bound for files read ahead of the consumer (by estimated decoded size).</summary>
    public long MaxBufferedBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>
    /// The zone whose rules convert Hermes Agent's wall-clock times (METRICS 4.15): this computer's; null uses the zone the
    /// days are labeled in. Fixtures and <c>--utc</c> dumps label days in UTC but read wall times in a local zone.
    /// </summary>
    public TimeZoneInfo? HermesZone { get; init; }

    /// <summary>The bounds of each remote host's stored rows (REMOTE 8.3 <i>Bounds</i>).</summary>
    public RemoteHistoryLimits RemoteLimits { get; init; } = new();

    /// <summary>The clock of the quota estimate's 8 days (QUOTAS 10.3); tests fix it.</summary>
    public Func<long> NowMs { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Tells Codex rollouts with equal names apart (METRICS 4.2 <i>Same file</i>); null asks the file system.</summary>
    public Func<string, FileIdentity?>? CodexIdentity { get; init; }
}

internal readonly record struct HistoryProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal)
{
    public double Fraction => BytesTotal > 0
        ? Math.Min(1, (double)BytesDone / BytesTotal)
        : FilesTotal > 0 ? (double)FilesDone / FilesTotal : 1;
}

internal sealed record HistoryReport(
    int FilesDiscovered,
    int FilesPlanned,
    int FilesAnalyzed,
    long BytesAnalyzed,
    int SessionsAnalyzed,
    int FilesUnreadable,
    long ElapsedMs,
    bool Cancelled);

/// <summary>
/// Computes the daily history (METRICS 8): every transcript of the enabled sources (plus Codex
/// <c>archived_sessions</c>, every omp root and every Antigravity conversation database) and every OpenCode session,
/// parsed completely with the live rules in startup order, incrementally against a <see cref="HistoryStore"/>. One
/// owner thread.
/// </summary>
internal sealed partial class HistoryAnalyzer
{
    /// <summary>
    /// 2: measured output and time per model (METRICS 8). 3: cost (METRICS 9.7). 4: execution modes. 5: reasoning effort
    /// and speed breakdowns (EXECUTION-MODES). 6: the copied prefix of paginated Codex sub-agents (METRICS 3.5). 7: the
    /// unpriced facts of the side table <c>contribution_unpriced</c> (METRICS 9.10).
    /// 8: the task records of the retired task score. 9: the performance records of the side table <c>perf_records</c>, with
    /// each response's first-content time and each tool call's result time and model (METRICS 6.11). 10: the effort and speed
    /// of omp, OpenClaw, Kimi, ZCode, Antigravity and Droid responses (EXECUTION-MODES). 11: Grok Build reasoning counted
    /// apart from its output (METRICS 4.12). 12: the measured attempts of WorkBuddy calls, which change their duration and
    /// <c>firstMs</c> (METRICS 4.9). 13: PI-Desktop's transcripts (METRICS 4.13), stored without responses by earlier builds when a user
    /// location named their folder.
    /// </summary>
    public const int AnalysisVersion = 13;

    private const string OpenCodeFamily = "opencode";
    private const string ZoneMeta = "timeZone";

    /// <summary>
    /// The current price table (version and schema) of the last complete run; when it changes, files with unpriced
    /// responses are analysed again (METRICS 9.7).
    /// </summary>
    private const string PriceVersionMeta = "priceTableVersion";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly HistoryStore _store;
    private readonly HistoryOptions _options;
    private readonly Dictionary<string, StoredFile> _entries;
    private readonly Dictionary<string, double> _peaks;

    /// <param name="pricing">Shared with the live engine in the app, so today is priced alike (METRICS 9.6); null uses the bundled table.</param>
    public HistoryAnalyzer(HistoryStore store, HistoryOptions? options = null, PriceBook? pricing = null)
    {
        _store = store;
        _options = options ?? new HistoryOptions();
        Pricing = pricing ?? new PriceBook();
        _entries = store.LoadFiles(PathComparer);
        LoadEstimates();
        _peaks = store.Peaks();
        var repaired = Pricing.Restore(store.PriceBindings(), store.PriceTables());
        if (repaired.Count > 0)
        {
            Trace.TraceInformation("Price bindings without a valid table rebound to the current table: {0}", repaired.Count);
        }

        SaveBindings();
    }

    public IReadOnlyDictionary<string, StoredFile> Entries => _entries;

    public PriceBook Pricing { get; }

    /// <summary>Tests: called with a transcript's responses when it is stored, with null when it is skipped (METRICS 4.16).</summary>
    internal Action<string, IReadOnlyCollection<ParsedResponse>?>? FileAnalyzed { get; set; }

    /// <summary>Stores the dates bound since the last save, with a copy of each referenced table.</summary>
    public void SaveBindings()
    {
        var bindings = Pricing.TakeNewBindings();
        if (bindings.Count > 0)
        {
            _store.SavePriceBindings(bindings, version => Pricing.Table(version)?.Data);
        }
    }

    /// <summary>Daily totals: sums over files, for the given sources (all when null), sorted by day then source name.</summary>
    public List<DailyUsage> Days(IReadOnlySet<SourceKind>? sources = null, IReadOnlyDictionary<string, double>? livePeaks = null)
    {
        var totals = new Dictionary<DayKey, DayAggregate>();
        var distinctAgents = new Dictionary<DayKey, HashSet<string>>();
        foreach (var entry in _entries.Values)
        {
            // A Hermes session spans rotated files, an OpenBitFun session ledger dates and an Alma thread the dates of its database: their
            // days count it once (distinct agent ids, METRICS 8).
            var agent = entry.Family == HermesFamily ? HermesAgentOf(entry.Path)
                : entry.Family is OpenBitFunAgentFamily or AlmaAgentFamily ? DatedAgentOf(entry.Path) : null;
            foreach (var (key, day) in entry.Days)
            {
                if (sources is not null && !sources.Contains(key.Source))
                {
                    continue;
                }

                if (!totals.TryGetValue(key, out var total))
                {
                    totals[key] = total = new DayAggregate();
                }

                total.Merge(day);
                if (agent is not null)
                {
                    total.Agents -= day.Agents;

                    // Alma's calls without a thread have no agent (METRICS 4.25).
                    if (day.Requests > 0 && (entry.Family != AlmaAgentFamily || Alma.AlmaCalls.HasAgent(agent)))
                    {
                        (distinctAgents.TryGetValue(key, out var agents) ? agents : distinctAgents[key] = new HashSet<string>(StringComparer.Ordinal))
                            .Add(agent);
                    }
                }
            }
        }

        foreach (var (key, agents) in distinctAgents)
        {
            totals[key].Agents += agents.Count;
        }

        return [.. totals
            .OrderBy(t => t.Key.Day, StringComparer.Ordinal)
            .ThenBy(t => SourceNames.Of(t.Key.Source), StringComparer.Ordinal)
            .Select(t => t.Value.ToUsage(t.Key, Peak(t.Key.Day, livePeaks), Pricing.BoundVersion(t.Key.Day)))];
    }

    /// <summary>Stores day peaks observed live (all sources together) where they raise the stored value.</summary>
    public bool RecordPeaks(IReadOnlyDictionary<string, double> peaks)
    {
        var raised = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (day, peak) in peaks)
        {
            if (double.IsFinite(peak) && peak > 0 && peak > _peaks.GetValueOrDefault(day))
            {
                raised[day] = peak;
            }
        }

        if (raised.Count == 0)
        {
            return false;
        }

        _store.SavePeaks(raised);
        foreach (var (day, peak) in raised)
        {
            _peaks[day] = peak;
        }

        return true;
    }

    /// <summary>Analyses what changed since the last run and stores it.</summary>
    /// <param name="progress">Called after every file with the work done so far.</param>
    public HistoryReport Run(
        SourceLocations locations,
        IReadOnlySet<SourceKind> enabled,
        TimeZoneInfo zone,
        CancellationToken cancellationToken,
        Action<HistoryProgress>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedMs = _options.NowMs();
        var zoneId = zone.Id;
        var zoneChanged = _entries.Count > 0 && !string.Equals(_store.Meta(ZoneMeta), zoneId, StringComparison.Ordinal);
        var current = Pricing.Current;
        var priceVersion = string.Create(CultureInfo.InvariantCulture, $"{current.Version} schema {current.Schema}");
        var repricing = _entries.Count > 0 && !string.Equals(_store.Meta(PriceVersionMeta), priceVersion, StringComparison.Ordinal);
        var plan = BuildPlan(locations, enabled, zoneChanged, repricing, zoneId, startedMs, cancellationToken);
        PlanHermes(plan, locations, enabled, zoneChanged, repricing, zone);
        var state = new HistoryProgress(0, plan.Files.Count + plan.SessionCount + plan.ZCodeSessions.Count + plan.OpenClawDatabases.Count
            + plan.HermesLogs.Count + plan.DevinSessions.Count + plan.QoderSessions.Count + plan.OpenBitFunDates.Count
            + plan.MinimaxCodeSessions.Count + plan.AlmaDates.Count, 0,
            plan.Files.Sum(f => f.Size) + plan.HermesLogs.Sum(l => l.Size));
        progress?.Invoke(state);
        int analyzed = 0, sessions = 0, unreadable = plan.OpenCodeFailures + plan.ZCodeFailures + plan.DevinFailures + plan.QoderFailures
            + plan.OpenBitFunFailures + plan.MinimaxCodeFailures + plan.AlmaFailures;
        long bytes = 0;
        var cancelled = false;
        try
        {
            if (plan.Files.Count > 0 || plan.SessionCount > 0 || plan.ZCodeSessions.Count > 0 || plan.OpenClawDatabases.Count > 0
                || plan.HermesLogs.Count > 0 || plan.DevinSessions.Count > 0 || plan.QoderSessions.Count > 0 || plan.OpenBitFunDates.Count > 0
                || plan.MinimaxCodeSessions.Count > 0 || plan.AlmaDates.Count > 0)
            {
                var ledger = new KeyLedger();
                var replaced = plan.Files.Select(f => f.Previous?.Id ?? 0).Concat(plan.OpenCode.SelectMany(d => d.Sessions).Select(s => s.Previous?.Id ?? 0)).Concat(plan.ZCodeSessions.Select(s => s.Previous?.Id ?? 0))
                    .Concat(OpenClawReplacedIds(plan))
                    .Concat(HermesReplacedIds(plan))
                    .Concat(plan.DevinSessions.Select(s => s.Previous?.Id ?? 0))
                    .Concat(plan.QoderSessions.Select(s => s.Previous?.Id ?? 0))
                    .Concat(plan.MinimaxCodeSessions.Select(s => s.Previous?.Id ?? 0))
                    .Concat(plan.OpenBitFunDates.SelectMany(d => d.Entry.ReplacedIds))
                    .Concat(plan.AlmaDates.SelectMany(d => d.Entry.ReplacedIds))
                    .Where(id => id != 0).ToHashSet();
                _store.LoadKeys(ledger, replaced);
                var labeler = new DayLabeler(zone);
                var pending = new List<(StoredFile, ulong[])>();
                var lastSave = Stopwatch.GetTimestamp();
                void Flush(bool force)
                {
                    if (pending.Count > 0 && (force || Stopwatch.GetElapsedTime(lastSave).TotalMilliseconds >= _options.SaveIntervalMs))
                    {
                        _store.Save(pending);
                        SaveBindings();
                        pending.Clear();
                        lastSave = Stopwatch.GetTimestamp();
                    }
                }

                try
                {
                    cancelled = !AnalyzeFiles(plan.Files, ledger, labeler, pending, Flush, ref state, ref analyzed, ref bytes, ref unreadable,
                        progress, startedMs, cancellationToken);
                    if (!cancelled)
                    {
                        cancelled = !AnalyzeOpenClaw(plan.OpenClawDatabases, ledger, labeler, pending, Flush, ref state, ref analyzed, ref bytes,
                            ref unreadable, progress, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeHermes(plan, ledger, labeler, pending, Flush, ref state, ref analyzed, ref bytes, ref unreadable,
                            progress, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeZCodeSessions(plan.ZCodeSessions, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, startedMs, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeDevinSessions(plan.DevinSessions, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, startedMs, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeQoderSessions(plan.QoderSessions, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, startedMs, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeMinimaxCodeSessions(plan.MinimaxCodeSessions, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, startedMs, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeOpenBitFunDates(plan.OpenBitFunDates, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, cancellationToken);
                    }

                    if (!cancelled)
                    {
                        cancelled = !AnalyzeDates(plan.AlmaDates.Select(d => (d.Entry, (IEnumerable<ParsedResponse>)d.Responses)), SourceKind.Alma,
                            AlmaFamily, AlmaAgentFamily, ledger, labeler, pending, Flush, ref state, ref sessions, progress, cancellationToken);
                    }

                    foreach (var database in plan.OpenCode)
                    {
                        if (cancelled)
                        {
                            break;
                        }

                        cancelled = !AnalyzeSessions(database.Database, database.Sessions, ledger, labeler, pending, Flush, ref state, ref sessions,
                            progress, cancellationToken);
                    }
                }
                finally
                {
                    Flush(force: true);
                    SaveBindings();
                }
            }

            if (!cancelled)
            {
                _lastCompleteStartMs = startedMs;
                PruneEstimates(startedMs);
                _store.SetMeta(ZoneMeta, zoneId);
                _store.SetMeta(PriceVersionMeta, priceVersion);
                if (plan.HermesZone is { } hermesZone)
                {
                    _store.SetMeta(HermesZoneMeta, hermesZone.Id);
                }

                foreach (var database in plan.OpenCode)
                {
                    _store.SetMeta(database.MetaKey, database.Identity);
                }
            }
        }
        finally
        {
            foreach (var database in plan.OpenCode)
            {
                database.Database.Dispose();
            }
        }

        return new HistoryReport(plan.Discovered,
            plan.Files.Count + plan.SessionCount + plan.ZCodeSessions.Count + plan.OpenClawDatabases.Count + plan.HermesLogs.Count
            + plan.DevinSessions.Count + plan.QoderSessions.Count + plan.OpenBitFunDates.Count + plan.MinimaxCodeSessions.Count
            + plan.AlmaDates.Count,
            analyzed, bytes, sessions, unreadable,
            stopwatch.ElapsedMilliseconds, cancelled);
    }

    /// <summary>The day's live peak (all hosts and sources): the stored one, or the one observed live when it is higher.</summary>
    public double? Peak(string day, IReadOnlyDictionary<string, double>? livePeaks)
    {
        var stored = _peaks.TryGetValue(day, out var value) ? value : (double?)null;
        if (livePeaks is not null && livePeaks.TryGetValue(day, out var live) && live > (stored ?? 0))
        {
            return live;
        }

        return stored;
    }

    /// <param name="repricing">The current price table changed: files with unpriced responses are analysed again (METRICS 9.7).</param>
    private Plan BuildPlan(
        SourceLocations locations,
        IReadOnlySet<SourceKind> enabled,
        bool zoneChanged,
        bool repricing,
        string zoneId,
        long nowMs,
        CancellationToken cancellationToken)
    {
        var plan = new Plan();
        var seen = new HashSet<string>(PathComparer);
        var found = Roots(locations, enabled).Where(root => SafeDirectoryExists(root.Path))
            .Select(root => (root.Family, root.Path, Files: TranscriptDiscovery.Enumerate(root.Path, root.Naming, cancellationToken, int.MaxValue)))
            .ToList();

        // The name with stored contributions is the one in use. What is stored under a name that is gone stays and still owns its keys,
        // like a deleted file's (METRICS 4.2 Same file). An archive is no home of its own.
        var codexNames = new CodexFileNames(_options.CodexIdentity);
        if (locations.CodexRoots().Count(SafeDirectoryExists) > 1)
        {
            codexNames.Update([.. found.Where(root => root.Family == RootFamily.Codex).Select(root => root.Files)],
                (path, _) => _entries.ContainsKey(path));
        }

        foreach (var (family, root, files) in found)
        {
            var familyName = family.ToString();
            foreach (var file in family == RootFamily.Codex ? codexNames.Read(files) : files)
            {
                if (!seen.Add(file.Path))
                {
                    continue;
                }

                plan.Discovered++;
                // An Antigravity database's size and time already combine its -wal (METRICS 8); a Factory Droid
                // session's identity adds its sidecar and its parent's (4.16).
                var modified = family == RootFamily.Droid ? DroidIdentity(file) : file.LastWriteUtc.Ticks;
                var previous = _entries.GetValueOrDefault(file.Path);
                if (previous is not null && !zoneChanged && previous.Version == _options.Version
                    && string.Equals(previous.Family, familyName, StringComparison.Ordinal)
                    && previous.Size == file.Length && previous.Modified == modified
                    && !(repricing && previous.HasUnpriced) && !EstimateMissing(family, file.Path, ToMs(file.LastWriteUtc), nowMs))
                {
                    continue;
                }

                plan.Files.Add(new PlannedFile(file.Path, family, root, file.Length, file.LastWriteUtc, previous)
                {
                    Identity = family == RootFamily.Droid ? modified : null,
                });
            }
        }

        plan.Files.Sort(static (a, b) =>
        {
            var byTime = a.LastWriteUtc.CompareTo(b.LastWriteUtc);
            return byTime != 0 ? byTime : string.CompareOrdinal(a.Path, b.Path);
        });

        if (Families.IsEnabled(RootFamily.OpenCode, enabled))
        {
            PlanOpenCode(plan, locations.OpenCodeRoots, zoneChanged, repricing, zoneId);
        }

        PlanZCode(plan, locations, enabled, zoneChanged, repricing, nowMs, cancellationToken);
        PlanOpenClaw(plan, locations, enabled, zoneChanged, repricing);
        PlanDevin(plan, locations, enabled, zoneChanged, repricing);
        PlanQoder(plan, locations, enabled, zoneChanged, repricing);
        PlanOpenBitFun(plan, locations, enabled, zoneChanged, repricing);
        PlanMinimaxCode(plan, locations, enabled, zoneChanged, repricing);
        PlanAlma(plan, locations, enabled, zoneChanged, repricing);
        return plan;
    }

    /// <summary>Transcript roots of the enabled sources; Codex also contributes its <c>archived_sessions</c> sibling.</summary>
    internal static IEnumerable<(RootFamily Family, string Path, TranscriptNaming Naming)> Roots(
        SourceLocations locations, IReadOnlySet<SourceKind> enabled)
    {
        foreach (var (family, path, naming) in locations.FileRoots())
        {
            if (!Families.IsEnabled(family, enabled) || path.Length == 0)
            {
                continue;
            }

            yield return (family, path, naming);
            if (family == RootFamily.Codex && locations.ArchiveOf(path) is { Length: > 0 } archive)
            {
                yield return (family, archive, naming);
            }
        }
    }

    private bool AnalyzeFiles(
        List<PlannedFile> files,
        KeyLedger ledger,
        DayLabeler labeler,
        List<(StoredFile, ulong[])> pending,
        Action<bool> flush,
        ref HistoryProgress state,
        ref int analyzed,
        ref long bytes,
        ref int unreadable,
        Action<HistoryProgress>? progress,
        long nowMs,
        CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return true;
        }

        using var reader = new OrderedFileReader(
            [.. files.Select(f => new ReadJob(f.Path, f.Family, f.Root, f.Size))], ledger, _options.Workers, _options.MaxBufferedBytes,
            cancellationToken);
        foreach (var file in files)
        {
            if (cancellationToken.IsCancellationRequested || reader.Next() is not { } prepared)
            {
                return false;
            }

            state = state with { FilesDone = state.FilesDone + 1, BytesDone = state.BytesDone + file.Size };
            var sink = new LatestResponses(merge: file.Family == RootFamily.Claude, prepared.Parser.Completions);
            CollectEstimateLines(prepared.Parser);
            var applied = false;
            if (prepared is { Error: null, Batch: { } batch })
            {
                try
                {
                    if (prepared.Parser is Droid.DroidParser droid)
                    {
                        ApplyDroid(file.Path, droid, batch, sink);
                    }
                    else
                    {
                        batch.ApplyTo(sink);
                    }

                    applied = true;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    applied = false;
                }
            }

            if (!applied)
            {
                // Unreadable or vanished: keep what was stored, including its key ownership.
                ledger.AbandonFile();
                unreadable++;
                if (file.Previous is { Id: > 0 } previous)
                {
                    _store.LoadKeys(ledger, previous.Id);
                }

                progress?.Invoke(state);
                continue;
            }

            if (prepared.Parser is Droid.DroidParser { CountersUnknown: true })
            {
                SkipDroid(ledger, file.Previous);
                FileAnalyzed?.Invoke(file.Path, null);
                progress?.Invoke(state);
                continue;
            }

            var owned = ledger.FinishFile();
            var result = prepared.Result;
            var entry = new StoredFile
            {
                Id = file.Previous?.Id ?? 0,
                Path = file.Path,
                Family = file.Family.ToString(),
                Size = file.Identity is not null ? file.Size : result.Length,
                Modified = file.Identity ?? result.LastWriteUtc.Ticks,
                Version = _options.Version,
                Days = DayAggregate.Contributions(sink.Items.Values, prepared.Parser.Source, labeler, Pricing),
                PerfRecords = PerfRecordsOf(prepared.Parser.Completions, sink.Items, prepared.Parser.AgentId, prepared.Parser.Source, labeler),
            };
            NoteEstimate(entry, file.Family, sink.Items.Values, prepared.Parser.Source, labeler, nowMs, prepared.Parser);
            _entries[file.Path] = entry;
            pending.Add((entry, owned));
            FileAnalyzed?.Invoke(file.Path, sink.Items.Values);
            analyzed++;
            bytes += result.Length;
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }

    private bool AnalyzeSessions(
        OpenCodeDatabase database,
        List<PlannedSession> sessions,
        KeyLedger ledger,
        DayLabeler labeler,
        List<(StoredFile, ulong[])> pending,
        Action<bool> flush,
        ref HistoryProgress state,
        ref int analyzed,
        Action<HistoryProgress>? progress,
        CancellationToken cancellationToken)
    {
        foreach (var session in sessions)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            state = state with { FilesDone = state.FilesDone + 1 };
            var agentId = OpenCodeRules.AgentId(session.Info.Id);
            List<OpenCodeRow> rows;
            try
            {
                rows = database.SessionRows(session.Info.Id);
            }
            catch (SqliteException)
            {
                if (session.Previous is { Id: > 0 } previous)
                {
                    _store.LoadKeys(ledger, previous.Id);
                }

                progress?.Invoke(state);
                continue;
            }

            var latest = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
            var completions = new PerfCompletionLog();
            foreach (var row in rows)
            {
                if (OpenCodeRules.Response(row, session.Info) is not { } response)
                {
                    continue;
                }

                if (ledger.TryClaim(row.Id, agentId, out var owner) || string.Equals(owner, agentId, StringComparison.Ordinal))
                {
                    latest[row.Id] = response;
                    completions.Upsert(response);
                }
            }

            var entry = new StoredFile
            {
                Id = session.Previous?.Id ?? 0,
                Path = agentId,
                Family = OpenCodeFamily,
                Size = session.Rows,
                Modified = session.ModifiedMs,
                Version = _options.Version,
                Days = DayAggregate.Contributions(latest.Values, SourceKind.OpenCode, labeler, Pricing),
                PerfRecords = PerfRecordsOf(completions, latest, agentId, SourceKind.OpenCode, labeler),
            };
            _entries[agentId] = entry;
            pending.Add((entry, ledger.FinishFile()));
            analyzed++;
            flush(false);
            progress?.Invoke(state);
        }

        return true;
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return path.Length > 0 && Directory.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private sealed record PlannedFile(string Path, RootFamily Family, string Root, long Size, DateTime LastWriteUtc, StoredFile? Previous)
    {
        /// <summary>What is stored as the entry's modification time instead of the file's; set for Factory Droid sessions.</summary>
        public long? Identity { get; init; }
    }

    private sealed record PlannedSession(OpenCodeSessionInfo Info, long Rows, long ModifiedMs, StoredFile? Previous);

    /// <summary>A changed OpenCode database of the list: its changed sessions and the identity stored once they are read.</summary>
    private sealed record PlannedOpenCodeDatabase(OpenCodeDatabase Database, List<PlannedSession> Sessions, string MetaKey, string Identity);

    private sealed class Plan
    {
        public List<PlannedFile> Files { get; } = [];

        /// <summary>OpenCode's changed databases in list order (METRICS 2.1).</summary>
        public List<PlannedOpenCodeDatabase> OpenCode { get; } = [];

        public int SessionCount => OpenCode.Sum(d => d.Sessions.Count);

        public List<PlannedZCodeSession> ZCodeSessions { get; } = [];

        public List<PlannedOpenClawDatabase> OpenClawDatabases { get; } = [];

        public List<PlannedHermesLog> HermesLogs { get; } = [];

        /// <summary>Devin's changed CLI sessions, the databases in list order (METRICS 4.17).</summary>
        public List<PlannedDevinSession> DevinSessions { get; } = [];

        /// <summary>Qoder IDE's changed chat sessions, the databases in list order (METRICS 4.18).</summary>
        public List<PlannedQoderSession> QoderSessions { get; } = [];

        /// <summary>MiniMax Code's changed sessions, the databases in list order (METRICS 4.24).</summary>
        public List<PlannedMinimaxCodeSession> MinimaxCodeSessions { get; } = [];

        /// <summary>OpenBitFun's changed ledger dates, the ledgers in list order (METRICS 4.21).</summary>
        public List<PlannedOpenBitFunDate> OpenBitFunDates { get; } = [];

        /// <summary>Alma's changed dates with their calls, the databases in list order (METRICS 4.25).</summary>
        public List<PlannedAlmaDate> AlmaDates { get; } = [];

        /// <summary>The zone Hermes's wall times were read in; null when Hermes is not read.</summary>
        public TimeZoneInfo? HermesZone { get; set; }

        public int ZCodeFailures { get; set; }

        public int DevinFailures { get; set; }

        public int QoderFailures { get; set; }

        public int OpenBitFunFailures { get; set; }

        public int MinimaxCodeFailures { get; set; }

        public int AlmaFailures { get; set; }

        public int Discovered { get; set; }

        public int OpenCodeFailures { get; set; }
    }

    /// <summary>
    /// The latest version of every response of one file; Claude repeats merge like the parser does (4.1). Each upsert is
    /// noted in <paramref name="completions"/>, which logs when a response first becomes measured (METRICS 6.11).
    /// </summary>
    private sealed class LatestResponses(bool merge, PerfCompletionLog? completions = null) : IResponseSink
    {
        public Dictionary<string, ParsedResponse> Items { get; } = new(StringComparer.Ordinal);

        public void OnResponse(ParsedResponse response, bool isCompletion)
        {
            if (merge && !isCompletion && Items.TryGetValue(response.Key, out var previous))
            {
                response = previous with
                {
                    EndMs = Math.Max(previous.EndMs, response.EndMs),
                    Tokens = TokenCounts.Max(previous.Tokens, response.Tokens),
                    Model = response.Model ?? previous.Model,
                    FirstMs = previous.FirstMs is { } first && response.FirstMs is { } next ? Math.Min(first, next) : previous.FirstMs ?? response.FirstMs,
                    Final = previous.Final || response.Final,
                    Fast = previous.Fast || response.Fast,
                    Modes = previous.Modes.Merge(response.Modes),
                };
            }

            Items[response.Key] = response;
            completions?.Upsert(response);
        }
    }
}
