using AgentSpeed.Core.History;
using AgentSpeed.Core.Intelligence;
using AgentSpeed.Core.Parsing;
using AgentSpeed.Core.Perf;
using AgentSpeed.Core.Pricing;
using AgentSpeed.Core.Work;
using AgentSpeed.Core.Reporting;

namespace AgentSpeed.Core.Engine;

/// <summary>
/// Pure, deterministic speed engine (METRICS 6). Every computation takes an explicit <c>nowMs</c> and
/// <c>todayStartMs</c>. Not thread-safe: the monitor owns it on a single thread.
/// </summary>
internal sealed class SpeedEngine
{
    public const long WindowMs = 3000;
    public const long RetentionMs = 30 * 60_000;
    public const long RecentWindowMs = 10 * 60_000;
    public const long FallbackWindowMs = 30 * 60_000;
    public const long StaleMs = 300_000;
    public const long AgentListWindowMs = 600_000;
    public const int HistorySeconds = 300;
    public const int RecentCount = 3;
    public const int FallbackCount = 10;
    public const double PeakMinimum = 20;
    public const double PeakMargin = 1;
    public const long PeakCooldownMs = 60_000;
    public const int MaxEventsPerFrame = 50;

    /// <summary>Older responses that appear while running update totals silently (METRICS 6.4).</summary>
    public const long CompletionEventWindowMs = 120_000;

    // The longest span a TimeSpan holds, for the duration of a response that never counts as speed.
    private const long MaxDurationMs = long.MaxValue / TimeSpan.TicksPerMillisecond;

    private static readonly int SourceCount = Enum.GetValues<SourceKind>().Length;

    private readonly Dictionary<string, Stored> _responses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentInfo> _agents = new(StringComparer.Ordinal);
    private readonly List<ParsedResponse> _completions = [];
    private readonly RestingAgents _resting = new();
    private readonly TodayLedger _today;

    /// <summary>Prices responses as they arrive (METRICS 9.3, 9.7); without it, responses keep the cost they carry.</summary>
    private readonly PriceBook? _pricing;
    private readonly DayLabeler _dayLabeler;

    /// <summary>The current table the stored responses were last priced with.</summary>
    private PriceTable? _pricedTable;
    private ParsedResponse? _last;
    private double _liveMaxOutput;
    private double _liveMaxTotal;
    private long? _liveMaxOutputAtMs;
    private double? _previousPeakOutput;
    private long? _lastPeakEventMs;
    private static long _epochs;

    /// <summary>What live reporting counts (METRICS 11.4); fed whatever reporting does, so nothing depends on its settings.</summary>
    private readonly ReportLedger _reportLedger = new();

    /// <summary>The engine side of the performance statistics ledger (METRICS 11.10).</summary>
    private readonly ReportPerfLedger _perfLedger;

    /// <summary>The provider of each agent's latest response, for the model id of a generating agent (METRICS 11.2).</summary>
    private readonly Dictionary<string, string> _agentProviders = new(StringComparer.Ordinal);
    private ReportCounters _reportCounters = ReportCounters.Zero;
    private long _reportCountersVersion = -1;

    /// <summary>Responses held per remote host (REMOTE 5.6); a host above <see cref="RemoteResponseLimit"/> loses its oldest first.</summary>
    private readonly Dictionary<string, int> _remoteResponseCounts = new(StringComparer.Ordinal);

    public SpeedEngine(long todayStartMs, PriceBook? pricing = null, TimeZoneInfo? zone = null)
    {
        _today = new TodayLedger(todayStartMs);
        _pricing = pricing;
        _pricedTable = pricing?.Current;
        _dayLabeler = new DayLabeler(zone ?? TimeZoneInfo.Local);
        _perfLedger = new ReportPerfLedger(_reportLedger.Counters) { Epoch = ReportEpoch };
    }

    /// <summary>The 14-day baselines of the score card (METRICS 6.11), from the history store; null without a history.</summary>
    public IPerfBaselines? PerfBaselines
    {
        get => _perfBaselines;
        set
        {
            if (!ReferenceEquals(value, _perfBaselines))
            {
                _perfBaselines = value;
                _resting.Reset();
            }
        }
    }

    private IPerfBaselines? _perfBaselines;

    public long TodayStartMs => _today.StartMs;

    /// <summary>This engine's identity for live reporting's differences: a new session counts from zero.</summary>
    public long ReportEpoch { get; } = Interlocked.Increment(ref _epochs);

    /// <summary>Sources with measured output today.</summary>
    public SourceSet MeasuredSourcesToday => _today.MeasuredSources;

    /// <summary>Computes the per-cell values of <see cref="EngineFrame.Cells"/> (set while remote hosts are configured).</summary>
    public bool TracksCells { get; set; }

    public int RemoteResponseLimit { get; set; } = Remote.RemoteLimits.Responses;

    /// <summary>Every response the engine holds, as priced, local or a host's (the quota estimate's ledger, QUOTAS 10.3).</summary>
    public Action<ParsedResponse>? Spent { get; set; }

    public IReadOnlyDictionary<string, AgentInfo> Agents => _agents;

    public void UpdateAgent(in AgentInfo agent)
    {
        if (_agents.TryGetValue(agent.Id, out var old))
        {
            _resting.Changed(old);
            _resting.Changed(agent);
        }
        else
        {
            _resting.CameOrWent(agent);
        }

        _agents[agent.Id] = agent;
    }

    public void RemoveAgent(string id)
    {
        if (_agents.Remove(id, out var removed))
        {
            _resting.CameOrWent(removed);
        }
    }

    public void SetParent(string id, string? parentId)
    {
        if (_agents.TryGetValue(id, out var agent) && !string.Equals(agent.ParentId, parentId, StringComparison.Ordinal))
        {
            _agents[id] = agent with { ParentId = parentId };
            _resting.Changed(agent);
        }
    }

    /// <summary>
    /// Adds or replaces a response (METRICS 4.3). Seeded responses never produce events. A key the engine already holds
    /// for another host is ignored (REMOTE 7: the first arrival wins across hosts); returns false then.
    /// </summary>
    /// <param name="liveNowMs">The live clock at the upsert; null (seeding, tests) never counts the response for reporting.</param>
    public bool Upsert(ParsedResponse response, bool isCompletion, bool seeded, long? liveNowMs = null)
    {
        var heldHost = _responses.TryGetValue(response.Key, out var current) ? current.Response.Host : _today.HostOf(response.Key);
        if (heldHost is not null && !string.Equals(heldHost, response.Host, StringComparison.Ordinal))
        {
            return false;
        }

        var isNew = current is null;
        if (_pricing is not null)
        {
            response = response with { CostMicroUsd = Price(response) };
        }

        if (_responses.TryGetValue(response.Key, out var held) && held.Response.FirstMs is { } heldFirst
            && (response.FirstMs is not { } first || heldFirst < first))
        {
            // firstMs only ever moves earlier (METRICS 4.1 step 4).
            response = response with { FirstMs = heldFirst };
        }

        _responses[response.Key] = new Stored(response);
        Spent?.Invoke(response);
        if (_agents.TryGetValue(response.AgentId, out var owner))
        {
            _resting.Changed(owner);
        }

        if (response.Provider is { } provider)
        {
            _agentProviders[response.AgentId] = provider;
        }

        if (isCompletion && !seeded && liveNowMs is { } now && response.EndMs >= now - CompletionEventWindowMs)
        {
            _reportLedger.Count(response, ReportModelId(response.Model, response.Provider),
                _agents.TryGetValue(response.AgentId, out var agent) ? agent.CurrentEffort : null);
        }
        else if (_reportLedger.IsCounted(response.Key))
        {
            _reportLedger.Grow(response, ReportModelId(response.Model, response.Provider));
        }

        _perfLedger.Response(response, ReportModelId(response.Model, response.Provider), _reportLedger.IsCounted(response.Key));
        _today.Upsert(response);
        if (isCompletion && !seeded)
        {
            if (_completions.Count >= MaxEventsPerFrame * 4)
            {
                _completions.RemoveRange(0, MaxEventsPerFrame * 2);
            }

            _completions.Add(response);
        }

        if (_last is null || response.EndMs >= _last.EndMs || string.Equals(_last.Key, response.Key, StringComparison.Ordinal))
        {
            _last = response;
        }

        if (isNew && response.Host != Remote.RemoteHost.LocalId)
        {
            CountRemote(response.Host);
        }

        return true;
    }

    /// <summary>A host that cannot be seen: its agents become idle without an in-flight start, so no estimate keeps running.</summary>
    public void SetIdle(string host)
    {
        foreach (var (id, agent) in _agents.Where(a => a.Value.Host == host && (a.Value.Phase != AgentPhase.Idle || a.Value.InFlightStartMs is not null)).ToList())
        {
            _agents[id] = agent with { Phase = AgentPhase.Idle, InFlightStartMs = null };
        }
    }

    /// <summary>A host removed from the settings: its agents and responses leave every live value.</summary>
    public void RemoveHost(string host)
    {
        foreach (var id in _agents.Where(a => a.Value.Host == host).Select(a => a.Key).ToList())
        {
            _agents.Remove(id);
        }

        _resting.Reset();

        foreach (var key in _responses.Where(r => r.Value.Response.Host == host).Select(r => r.Key).ToList())
        {
            RemoveResponse(key);
        }

        foreach (var key in _today.KeysOf(host))
        {
            _today.Remove(key);
        }

        _completions.RemoveAll(r => r.Host == host);
        if (_last?.Host == host)
        {
            _last = null;
        }

        _remoteResponseCounts.Remove(host);
    }

    private void RemoveResponse(string key)
    {
        if (_responses.Remove(key))
        {
            _today.Remove(key);
        }
    }

    /// <summary>Counts a new response of a remote host; above the limit the host's oldest responses go, one percent at a time.</summary>
    private void CountRemote(string host)
    {
        var count = _remoteResponseCounts.GetValueOrDefault(host) + 1;
        _remoteResponseCounts[host] = count;
        if (count <= RemoteResponseLimit)
        {
            return;
        }

        var excess = count - RemoteResponseLimit + Math.Max(1, RemoteResponseLimit / 100);
        var oldest = _responses.Values.Select(s => s.Response).Where(r => r.Host == host)
            .OrderBy(r => r.EndMs).ThenBy(r => r.Key, StringComparer.Ordinal).Take(excess).Select(r => r.Key).ToList();
        foreach (var key in oldest)
        {
            RemoveResponse(key);
        }

        _remoteResponseCounts[host] = count - oldest.Count;
    }

    private void RecountRemote()
    {
        if (_remoteResponseCounts.Count == 0)
        {
            return;
        }

        _remoteResponseCounts.Clear();
        foreach (var stored in _responses.Values)
        {
            if (stored.Response.Host != Remote.RemoteHost.LocalId)
            {
                _remoteResponseCounts[stored.Response.Host] = _remoteResponseCounts.GetValueOrDefault(stored.Response.Host) + 1;
            }
        }
    }

    public EngineFrame Compute(long nowMs, long todayStartMs, bool observeLive)
    {
        if (todayStartMs != _today.StartMs)
        {
            RollDay(todayStartMs);
        }

        Evict(nowMs - RetentionMs);
        RepriceIfNeeded();

        var windowStart = nowMs - WindowMs;
        var measured = new Accumulator(SourceCount);
        var sourceCosts = new LiveCost[SourceCount];
        var intelligence = new IntelligenceSums[SourceCount];
        var agentIntelligence = new Dictionary<string, IntelligenceSums>(StringComparer.Ordinal);
        var modelIntelligence = new Dictionary<ModelSumKey, IntelligenceSums>();
        var cells = TracksCells ? new LiveCells() : null;

        // Every contribution counts for its source, its own agent and its model (METRICS 6.9, Live thinking).
        void AddIntelligence(SourceKind source, string agentId, double weight, double reasoning, string? model, string? provider,
            bool estimatedReasoning)
        {
            ref var sums = ref intelligence[(int)source];
            sums = sums.Add(source, weight, reasoning, estimatedReasoning);
            if (weight > 0)
            {
                agentIntelligence[agentId] = agentIntelligence.GetValueOrDefault(agentId).Add(source, weight, reasoning, estimatedReasoning);
                var key = new ModelSumKey(model ?? string.Empty, provider);
                modelIntelligence[key] = modelIntelligence.GetValueOrDefault(key).Add(source, weight, reasoning, estimatedReasoning);
            }
        }

        var valid = new List<Stored>(_responses.Count);
        var unmeasured = new List<Stored>();
        var latestEnd = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var stored in _responses.Values)
        {
            var agentId = stored.Response.AgentId;
            if (!latestEnd.TryGetValue(agentId, out var end) || stored.Response.EndMs > end)
            {
                latestEnd[agentId] = stored.Response.EndMs;
            }

            if (!stored.Valid)
            {
                continue;
            }

            if (!stored.Response.Final)
            {
                unmeasured.Add(stored);
                continue;
            }

            valid.Add(stored);
            var overlap = SpeedMath.Overlap(windowStart, nowMs, stored.Interval.StartMs, stored.Interval.EndMs);
            if (overlap > 0)
            {
                var response = stored.Response;
                var fraction = (double)overlap / stored.Interval.DurationMs;
                var output = response.Tokens.Output * fraction;
                measured.Add(response.Source, response.AgentId, output, response.Tokens.Total * fraction);
                if (response.CostMicroUsd is { } cost)
                {
                    sourceCosts[(int)response.Source] += new LiveCost(cost * fraction, output);
                }

                var reasoning = ReasoningOf(response.Tokens) * fraction;
                AddIntelligence(response.Source, response.AgentId, output, reasoning, response.Model, response.Provider,
                    response.EstimatedReasoning);
                if (cells is not null)
                {
                    var cell = new HostSource(response.Host, response.Source);
                    cells.Add(cell, output, response.Tokens.Total * fraction, estimated: false);
                    cells.AddIntelligence(cell, output, reasoning, response.EstimatedReasoning);
                    if (response.CostMicroUsd is { } cellCost)
                    {
                        cells.AddCost(cell, new LiveCost(cellCost * fraction, output));
                    }
                }
            }
        }

        valid.Sort(static (a, b) => b.Response.EndMs != a.Response.EndMs
            ? b.Response.EndMs.CompareTo(a.Response.EndMs)
            : string.CompareOrdinal(a.Response.Key, b.Response.Key));

        var recent = RecentSpeeds(valid, nowMs);
        var estimated = new Accumulator(SourceCount);
        var estimates = new List<(long StartMs, long EndMs, SpeedPair Speed)>();

        void AddEstimate(SourceKind source, string host, string agentId, SpeedPair reference, long overlap, string? model, string? provider)
        {
            var output = reference.Output * overlap / 1000.0;
            estimated.Add(source, agentId, output, reference.Total * overlap / 1000.0);
            if (reference.CostRate is { } rate)
            {
                sourceCosts[(int)source] += new LiveCost(rate * overlap / 1000.0, output);
            }

            AddIntelligence(source, agentId, output, output * reference.ThinkingShare, model, provider, reference.EstimatedReasoning);
            if (cells is not null)
            {
                var cell = new HostSource(host, source);
                cells.Add(cell, output, reference.Total * overlap / 1000.0, estimated: true);
                cells.AddIntelligence(cell, output, output * reference.ThinkingShare, reference.EstimatedReasoning);
                if (reference.CostRate is { } cellRate)
                {
                    cells.AddCost(cell, new LiveCost(cellRate * overlap / 1000.0, output));
                }
            }
        }

        // Unfinalized usage: the time is real, the token count is not, so it is estimated (METRICS 6.3).
        foreach (var stored in unmeasured)
        {
            var response = stored.Response;
            var owner = _agents.TryGetValue(response.AgentId, out var known)
                ? known
                : new AgentInfo(response.AgentId, response.Source, null, response.Model, false, AgentPhase.Idle, null, null);
            SpeedPair? speed = recent.TryGetValue(owner.Id, out var ownSpeed) ? ownSpeed : Fallback(valid, nowMs, owner);
            if (speed is not { } reference)
            {
                continue;
            }

            estimates.Add((stored.Interval.StartMs, stored.Interval.EndMs, reference));
            var overlap = SpeedMath.Overlap(windowStart, nowMs, stored.Interval.StartMs, stored.Interval.EndMs);
            AddEstimate(response.Source, response.Host, response.AgentId, reference, overlap, response.Model, response.Provider);
        }

        foreach (var agent in _agents.Values)
        {
            if (agent.Phase != AgentPhase.Generating || agent.InFlightStartMs is not { } start
                || agent.LastLineMs is not { } last || nowMs - last > StaleMs)
            {
                continue;
            }

            SpeedPair? speed = recent.TryGetValue(agent.Id, out var own) ? own : Fallback(valid, nowMs, agent);
            if (speed is not { } estimate)
            {
                continue;
            }

            // Never estimate over the agent's own (possibly still streaming) responses.
            var estimateStart = latestEnd.TryGetValue(agent.Id, out var ownEnd) ? Math.Max(start, ownEnd) : start;
            estimates.Add((estimateStart, nowMs, estimate));
            var overlap = SpeedMath.Overlap(windowStart, nowMs, estimateStart, nowMs);
            AddEstimate(agent.Source, agent.Host, agent.Id, estimate, overlap, agent.Model, _agentProviders.GetValueOrDefault(agent.Id));
        }

        var seconds = WindowMs / 1000.0;
        var live = new Rate((measured.Output + estimated.Output) / seconds, (measured.Total + estimated.Total) / seconds);
        var liveSum = measured.Output + estimated.Output;
        var share = liveSum > 0 ? estimated.Output / liveSum : 0;
        var sourceLive = new Rate[SourceCount];
        var sourceEstimated = new Rate[SourceCount];
        for (var i = 0; i < SourceCount; i++)
        {
            sourceLive[i] = new Rate(
                (measured.SourceOutput[i] + estimated.SourceOutput[i]) / seconds,
                (measured.SourceTotal[i] + estimated.SourceTotal[i]) / seconds);
            sourceEstimated[i] = new Rate(estimated.SourceOutput[i] / seconds, estimated.SourceTotal[i] / seconds);
        }

        var sourceLiveCost = new LiveCost[SourceCount];
        var liveCost = LiveCost.Zero;
        for (var i = 0; i < SourceCount; i++)
        {
            sourceLiveCost[i] = PerSecond(sourceCosts[i], seconds);
            liveCost += sourceCosts[i];
        }

        liveCost = PerSecond(liveCost, seconds);
        var samples = Samples(valid, nowMs);
        var agents = BuildAgents(nowMs, measured, estimated, agentIntelligence, recent, samples, latestEnd, seconds, out var generating, out var tools);
        var resting = _resting.Update(_agents, agents, todayStartMs, nowMs, agent => RestingFrame(agent, samples, latestEnd, nowMs));
        AddPerfScores(intelligence, agents, cells);
        var history = BuildHistory(nowMs, valid, estimates);
        var events = DrainCompletions(nowMs);
        var peak = UpdatePeak(nowMs, live, observeLive, events);

        var sourceToday = new TokenTotals[SourceCount];
        var sourceTodayCost = new CostTally[SourceCount];
        var sourceUnpriced = new IReadOnlyList<string>[SourceCount];
        var sourceUnpricedFacts = new IReadOnlyList<Unpriced.UnpricedCount>[SourceCount];
        for (var i = 0; i < SourceCount; i++)
        {
            sourceToday[i] = _today.ForSource((SourceKind)i);
            sourceTodayCost[i] = _today.CostForSource((SourceKind)i);
            sourceUnpriced[i] = sourceTodayCost[i].UnpricedRequests > 0 ? _today.UnpricedModels((SourceKind)i) : [];
            sourceUnpricedFacts[i] = sourceTodayCost[i].UnpricedRequests > 0 ? _today.UnpricedFacts((SourceKind)i) : [];
        }

        return new EngineFrame(
            nowMs,
            live,
            share,
            sourceLive,
            sourceEstimated,
            peak.Rate,
            peak.AtMs,
            _today.AverageOutputSpeed,
            _today.Totals,
            sourceToday,
            agents,
            generating,
            tools,
            history,
            _last is null ? null : Summarize(_last),
            events,
            _today.UnfinalizedCount)
        {
            LiveCost = liveCost,
            SourceLiveCost = sourceLiveCost,
            TodayCost = _today.Cost,
            TodayModes = _today.Modes,
            SourceTodayCost = sourceTodayCost,
            SourceUnpricedModels = sourceUnpriced,
            SourceUnpricedFacts = sourceUnpricedFacts,
            SourceIntelligence = intelligence,
            ModelIntelligence = modelIntelligence,
            RestingAgents = resting,
            Report = ReportFacts(nowMs, agents, intelligence, modelIntelligence),
            Cells = cells?.Cells(seconds, _today.Cells) ?? EmptyCells,
        };
    }

    /// <summary>The table that names models for live reporting: the current one (METRICS 11.3).</summary>
    private PriceTable CurrentTable => _pricing?.Current ?? PriceBook.Bundled;

    private string ReportModelId(string? model, string? provider) => CurrentTable.ReportModelId(model, provider);

    /// <summary>
    /// Each source's performance value (METRICS 6.9 <i>Sets and groups</i>): the highest value among its agents in the agents
    /// list (6.7), which sets of sources merge by the same rule.
    /// </summary>
    private static void AddPerfScores(IntelligenceSums[] sources, List<AgentFrame> agents, LiveCells? cells)
    {
        foreach (var agent in agents)
        {
            ref var sums = ref sources[(int)agent.Info.Source];
            sums = sums with { Score = PerfSetValue.Merge(sums.Score, agent.Intelligence.Score) };
            if (cells is not null && agent.Intelligence.Score.Form != PerfForm.None)
            {
                cells.AddScore(new HostSource(agent.Info.Host, agent.Info.Source), agent.Intelligence.Score);
            }
        }
    }

    private static readonly IReadOnlyDictionary<HostSource, EngineCell> EmptyCells = new Dictionary<HostSource, EngineCell>();

    /// <summary>The reasoning part of a response's output (METRICS 6.9): never more than the output.</summary>
    private static long ReasoningOf(in TokenCounts tokens) => Math.Min(tokens.Reasoning, tokens.Output);

    /// <summary>The statistics ledger follows the watch the controller published (METRICS 11.10, Watch and Break).</summary>
    public void FollowPerfWatch(ReportPerfWatch watch) => _perfLedger.Follow(watch);

    /// <summary>
    /// Counts a tool call of <paramref name="agentId"/> whose first result was read live (METRICS 11.10, Counting), under
    /// the report id of the call's model and the agent's source.
    /// </summary>
    public void CountCall(string agentId, SourceKind source, Work.WorkAction call, long nowMs) =>
        _perfLedger.Call(agentId, source, call, ReportModelId(call.Model, _agentProviders.GetValueOrDefault(agentId)), nowMs);

    /// <summary>
    /// Every known agent's evaluation at <paramref name="nowMs"/> (METRICS 6.9 <i>Dumps</i>), listed or not, with its phase as
    /// read and its parent link; call before <see cref="Compute"/> evicts what the instant still needs.
    /// </summary>
    public List<PerfAgentView> PerfViews(long nowMs)
    {
        var byAgent = _responses.Values.Select(s => s.Response).ToLookup(r => r.AgentId, StringComparer.Ordinal);
        var views = new List<PerfAgentView>(_agents.Count);
        foreach (var agent in _agents.Values)
        {
            var idle = PerfSetView.EffectivePhase(agent.Phase, agent.LastLineMs, nowMs) == AgentPhase.Idle;
            var evaluation = PerfEvaluator.Evaluate(agent.Source, idle, PerfEvaluator.Sample(byAgent[agent.Id], nowMs), agent.Work, nowMs,
                PerfBaselines);
            views.Add(new PerfAgentView(agent.Id, agent.Source, agent.Phase, agent.LastLineMs, agent.ParentId, evaluation));
        }

        return views;
    }

    /// <summary>
    /// The performance score's live facts (METRICS 11.10): every agent of the agents list with a score, under its current
    /// model's report id; the all-sources thinking; each report id's thinking, its raw models' model sums added.
    /// </summary>
    private ReportPerfFacts PerfFacts(List<AgentFrame> agents, IntelligenceSums[] sources, Dictionary<ModelSumKey, IntelligenceSums> models)
    {
        List<ReportPerfAgent>? scored = null;
        foreach (var agent in agents)
        {
            if (agent.Intelligence.Score is { Score: { } score, Form: PerfForm.Live or PerfForm.Resting } value)
            {
                var id = ReportModelId(agent.Info.Model, _agentProviders.GetValueOrDefault(agent.Info.Id));
                (scored ??= []).Add(new ReportPerfAgent(agent.Info.Source, id, value.Form, score));
            }
        }

        var total = IntelligenceSums.Zero;
        foreach (var sums in sources)
        {
            total += sums;
        }

        if (scored is null && models.Count == 0 && total.Thinking == 0)
        {
            return ReportPerfFacts.Empty;
        }

        var byId = new Dictionary<string, IntelligenceSums>(StringComparer.Ordinal);
        foreach (var (key, sums) in models)
        {
            var id = ReportModelId(key.Model.Length == 0 ? null : key.Model, key.Provider);
            byId[id] = byId.GetValueOrDefault(id) + sums;
        }

        var thinking = new Dictionary<string, double>(byId.Count, StringComparer.Ordinal);
        foreach (var (id, sums) in byId)
        {
            thinking[id] = sums.LiveThinking;
        }

        return new ReportPerfFacts(scored ?? [], total.LiveThinking, thinking);
    }

    /// <summary>Agents of the 6.7 base set per source, generating agents per model, and the report ledger (METRICS 11.2).</summary>
    private ReportLiveFacts ReportFacts(long nowMs, List<AgentFrame> list, IntelligenceSums[] sources, Dictionary<ModelSumKey, IntelligenceSums> models)
    {
        var agents = new Dictionary<SourceKind, ReportAgentCounts>();
        var generating = new Dictionary<ReportModelKey, int>();
        foreach (var agent in _agents.Values)
        {
            var phase = AgentList.PhaseAt(agent, nowMs);
            var recent = agent.LastLineMs is { } last && nowMs - last <= AgentListWindowMs;
            if (!recent && phase != AgentPhase.Generating)
            {
                continue;
            }

            var counts = agents.GetValueOrDefault(agent.Source);
            counts = counts with { Active = counts.Active + 1 };
            if (phase == AgentPhase.Generating)
            {
                counts = counts with { Generating = counts.Generating + 1 };
                var key = new ReportModelKey(ReportModelId(agent.Model, _agentProviders.GetValueOrDefault(agent.Id)), agent.Source);
                generating[key] = generating.GetValueOrDefault(key) + 1;
            }
            else if (phase == AgentPhase.Tools)
            {
                counts = counts with { Tools = counts.Tools + 1 };
            }

            agents[agent.Source] = counts;
        }

        if (_reportLedger.Counters.Version != _reportCountersVersion)
        {
            _reportCounters = _reportLedger.Counters.Copy();
            _reportCountersVersion = _reportLedger.Counters.Version;
        }

        return new ReportLiveFacts(agents, generating, _reportCounters, ReportEpoch) { Perf = PerfFacts(list, sources, models) };
    }

    /// <summary>
    /// Today's measured output peak of a source set as of the last <see cref="Compute"/> (METRICS 6.8): the maximum
    /// 3-bucket trailing average of the members' summed measured buckets, without the observed live part. Cached per
    /// set; recomputed only where a member's buckets changed.
    /// </summary>
    public double MeasuredPeakOutput(SourceSet sources) => _today.MeasuredPeakOutput(sources);

    /// <summary>The same over the (host, source) cells of <paramref name="key"/> (DESIGN 13).</summary>
    public double MeasuredPeakOutput(SubsetKey key) => _today.MeasuredPeakOutput(key);

    private long? Price(ParsedResponse response) =>
        _dayLabeler.Label(response.EndMs) is { } day ? _pricing!.Cost(response, day) : null;

    /// <summary>
    /// A new current price table prices the responses no table could price before (METRICS 9.7); a day's bound table,
    /// and so every known cost, stays as it was.
    /// </summary>
    private void RepriceIfNeeded()
    {
        if (_pricing?.Current is not { } current || ReferenceEquals(current, _pricedTable))
        {
            return;
        }

        _pricedTable = current;
        var pending = new Dictionary<string, ParsedResponse>(StringComparer.Ordinal);
        foreach (var response in _today.UnpricedResponses)
        {
            pending[response.Key] = response;
        }

        foreach (var (key, stored) in _responses)
        {
            if (stored.Response.CostMicroUsd is null)
            {
                pending[key] = stored.Response;
            }
        }

        foreach (var response in pending.Values)
        {
            if (Price(response) is not { } cost)
            {
                continue;
            }

            var priced = response with { CostMicroUsd = cost };
            if (_responses.ContainsKey(priced.Key))
            {
                _responses[priced.Key] = new Stored(priced);
            }

            Spent?.Invoke(priced);

            if (_reportLedger.IsCounted(priced.Key))
            {
                _reportLedger.Grow(priced, ReportModelId(priced.Model, priced.Provider));
            }

            _today.Upsert(priced);
            if (_last is not null && string.Equals(_last.Key, priced.Key, StringComparison.Ordinal))
            {
                _last = priced;
            }
        }
    }

    private static LiveCost PerSecond(LiveCost value, double seconds) =>
        new(value.MicroUsdPerSecond / seconds, value.KnownOutput / seconds);

    private void RollDay(long todayStartMs)
    {
        _today.Reset(todayStartMs);
        _resting.Reset();
        foreach (var stored in _responses.Values)
        {
            if (stored.Response.EndMs >= todayStartMs)
            {
                _today.Upsert(stored.Response);
            }
        }

        _liveMaxOutput = 0;
        _liveMaxTotal = 0;
        _liveMaxOutputAtMs = null;
        _previousPeakOutput = null;
    }

    private void Evict(long cutoffMs)
    {
        List<string>? expired = null;
        foreach (var (key, stored) in _responses)
        {
            if (stored.Response.EndMs < cutoffMs)
            {
                (expired ??= []).Add(key);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (var key in expired)
        {
            _responses.Remove(key);
        }

        RecountRemote();

        _reportLedger.Prune(cutoffMs);
        foreach (var agentId in _agentProviders.Keys.Where(id => !_agents.ContainsKey(id)).ToArray())
        {
            _agentProviders.Remove(agentId);
        }
    }

    private static Dictionary<string, SpeedPair> RecentSpeeds(List<Stored> validNewestFirst, long nowMs)
    {
        var sums = new Dictionary<string, ReferenceSums>(StringComparer.Ordinal);
        var cutoff = nowMs - RecentWindowMs;
        foreach (var stored in validNewestFirst)
        {
            if (stored.Response.EndMs < cutoff)
            {
                break;
            }

            sums.TryGetValue(stored.Response.AgentId, out var sum);
            if (sum.Count >= RecentCount)
            {
                continue;
            }

            sums[stored.Response.AgentId] = sum.Add(stored);
        }

        var result = new Dictionary<string, SpeedPair>(sums.Count, StringComparer.Ordinal);
        foreach (var (agentId, sum) in sums)
        {
            if (sum.Estimate() is { } estimate)
            {
                result[agentId] = estimate;
            }
        }

        return result;
    }

    private static SpeedPair? Fallback(List<Stored> validNewestFirst, long nowMs, in AgentInfo agent)
    {
        var cutoff = nowMs - FallbackWindowMs;
        if (agent.Model is { } model)
        {
            var byModel = Sum(validNewestFirst, cutoff, r => string.Equals(r.Model, model, StringComparison.Ordinal));
            if (byModel is not null)
            {
                return byModel;
            }
        }

        var source = agent.Source;
        return Sum(validNewestFirst, cutoff, r => r.Source == source);

        static SpeedPair? Sum(List<Stored> responses, long cutoffMs, Func<ParsedResponse, bool> match)
        {
            var sum = default(ReferenceSums);
            foreach (var stored in responses)
            {
                if (stored.Response.EndMs < cutoffMs)
                {
                    break;
                }

                if (!match(stored.Response))
                {
                    continue;
                }

                sum = sum.Add(stored);
                if (sum.Count >= FallbackCount)
                {
                    break;
                }
            }

            return sum.Count > 0 ? sum.Estimate() : null;
        }
    }

    private List<AgentFrame> BuildAgents(
        long nowMs,
        Accumulator measured,
        Accumulator estimated,
        Dictionary<string, IntelligenceSums> intelligence,
        Dictionary<string, SpeedPair> recent,
        Dictionary<string, List<ParsedResponse>> samples,
        Dictionary<string, long> latestEnd,
        double seconds,
        out int generating,
        out int tools)
    {
        var list = AgentList.Build(_agents, nowMs, (agent, phase) =>
        {
            measured.AgentTotals.TryGetValue(agent.Id, out var m);
            estimated.AgentTotals.TryGetValue(agent.Id, out var e);
            var live = new Rate((m.Output + e.Output) / seconds, (m.Total + e.Total) / seconds);
            double? recentSpeed = recent.TryGetValue(agent.Id, out var own) ? own.Output : null;
            var perf = PerfEvaluator.Evaluate(agent.Source, phase == AgentPhase.Idle,
                samples.TryGetValue(agent.Id, out var sample) ? sample : [], agent.Work, nowMs, PerfBaselines);
            var score = PerfSetValue.Of(agent.Id, agent.LastLineMs ?? 0, perf);
            long? lastEnd = latestEnd.TryGetValue(agent.Id, out var end) ? end : null;
            return new AgentFrame(agent, phase, live, recentSpeed)
            {
                Intelligence = new AgentIntelligence(intelligence.GetValueOrDefault(agent.Id) with { Score = score }, score),
                Perf = perf,
                Work = WorkSignals.Of(agent.Work, nowMs),
                OutputSinceInFlight = agent.InFlightStartMs is { } start && lastEnd >= start,
                LastEndMs = lastEnd,
                RepeatFailureMs = RepeatFailure(agent.Work),
            };
        });

        generating = list.Count(a => a.Phase == AgentPhase.Generating);
        tools = list.Count(a => a.Phase == AgentPhase.Tools);
        return list;
    }

    /// <summary>
    /// A resting row's agent (DESIGN 2c, <i>Resting rows</i>): idle, without live values, with its own resting score; and when
    /// that score next changes, as the oldest response of its sample leaves the 30 minutes (METRICS 6.9).
    /// </summary>
    private (AgentFrame Frame, long ChangesAtMs) RestingFrame(
        in AgentInfo agent, Dictionary<string, List<ParsedResponse>> samples, Dictionary<string, long> latestEnd, long nowMs)
    {
        var sample = samples.TryGetValue(agent.Id, out var own) ? own : [];
        var perf = PerfEvaluator.Evaluate(agent.Source, idle: true, sample, agent.Work, nowMs, PerfBaselines);
        var score = PerfSetValue.Of(agent.Id, agent.LastLineMs ?? 0, perf);
        var frame = new AgentFrame(agent, AgentPhase.Idle, Rate.Zero, null)
        {
            Intelligence = new AgentIntelligence(IntelligenceSums.Zero with { Score = score }, score),
            Perf = perf,
            LastEndMs = latestEnd.TryGetValue(agent.Id, out var end) ? end : null,
            RepeatFailureMs = RepeatFailure(agent.Work),
        };
        return (frame, sample.Count > 0 ? sample[^1].EndMs + PerfFormula.WindowMs + 1 : long.MaxValue);
    }

    /// <summary>
    /// The result time of the newest tool result when it was read live and failed right after the agent's previous
    /// result failed too (CHARACTERS 5, <i>Behavior</i>, <c>trouble</c>): results in the order they were read, a later
    /// call winning a tie.
    /// </summary>
    internal static long? RepeatFailure(IReadOnlyList<WorkAction> actions)
    {
        WorkAction? newest = null;
        WorkAction? previous = null;
        foreach (var action in actions)
        {
            if (action.ResultMs is not { } at)
            {
                continue;
            }

            if (newest?.ResultMs is { } newestAt && at < newestAt)
            {
                if (previous?.ResultMs is not { } previousAt || at >= previousAt)
                {
                    previous = action;
                }
            }
            else
            {
                previous = newest;
                newest = action;
            }
        }

        return newest is { Failed: true, Seeded: false } failed && previous is { Failed: true } ? failed.ResultMs : null;
    }

    /// <summary>
    /// Each agent's sample (METRICS 6.9 <i>Sample</i>): its newest 20 measured responses with <c>endMs ≤ nowMs</c> (the
    /// retention keeps the last 30 minutes), newest first.
    /// </summary>
    private static Dictionary<string, List<ParsedResponse>> Samples(List<Stored> validNewestFirst, long nowMs)
    {
        var samples = new Dictionary<string, List<ParsedResponse>>(StringComparer.Ordinal);
        foreach (var stored in validNewestFirst)
        {
            var response = stored.Response;
            if (response.EndMs > nowMs || response.EndMs < nowMs - PerfFormula.WindowMs)
            {
                continue;
            }

            if (!samples.TryGetValue(response.AgentId, out var sample))
            {
                samples[response.AgentId] = sample = new List<ParsedResponse>(PerfFormula.SampleSize);
            }

            if (sample.Count < PerfFormula.SampleSize)
            {
                sample.Add(response);
            }
        }

        return samples;
    }

    private static List<HistoryPoint> BuildHistory(
        long nowMs, List<Stored> measured, List<(long StartMs, long EndMs, SpeedPair Speed)> estimates)
    {
        var lastSecond = SpeedMath.FloorDiv(nowMs, 1000);
        var firstSecond = lastSecond - HistorySeconds + 1;
        var measuredOutput = new double[HistorySeconds];
        var measuredTotal = new double[HistorySeconds];
        var estimatedOutput = new double[HistorySeconds];
        var estimatedTotal = new double[HistorySeconds];

        foreach (var stored in measured)
        {
            var interval = stored.Interval;
            var duration = (double)interval.DurationMs;
            var from = Math.Max(firstSecond, SpeedMath.FloorDiv(interval.StartMs, 1000));
            var to = Math.Min(lastSecond, SpeedMath.FloorDiv(interval.EndMs, 1000));
            for (var second = from; second <= to; second++)
            {
                var overlap = SpeedMath.Overlap(interval.StartMs, interval.EndMs, second * 1000, second * 1000 + 1000);
                if (overlap <= 0)
                {
                    continue;
                }

                var index = (int)(second - firstSecond);
                measuredOutput[index] += stored.Response.Tokens.Output * overlap / duration;
                measuredTotal[index] += stored.Response.Tokens.Total * overlap / duration;
            }
        }

        foreach (var (start, end, speed) in estimates)
        {
            var from = Math.Max(firstSecond, SpeedMath.FloorDiv(start, 1000));
            var to = Math.Min(lastSecond, SpeedMath.FloorDiv(end, 1000));
            for (var second = from; second <= to; second++)
            {
                var overlap = SpeedMath.Overlap(start, end, second * 1000, second * 1000 + 1000);
                if (overlap <= 0)
                {
                    continue;
                }

                var index = (int)(second - firstSecond);
                estimatedOutput[index] += speed.Output * overlap / 1000.0;
                estimatedTotal[index] += speed.Total * overlap / 1000.0;
            }
        }

        var points = new List<HistoryPoint>(HistorySeconds);
        for (var i = 0; i < HistorySeconds; i++)
        {
            points.Add(new HistoryPoint(
                DateTimeOffset.FromUnixTimeMilliseconds((firstSecond + i) * 1000),
                new Rate(measuredOutput[i], measuredTotal[i]),
                new Rate(estimatedOutput[i], estimatedTotal[i])));
        }

        return points;
    }

    private List<SpeedEvent> DrainCompletions(long nowMs)
    {
        var events = new List<SpeedEvent>();
        _completions.RemoveAll(r => r.EndMs < nowMs - CompletionEventWindowMs);
        var skip = Math.Max(0, _completions.Count - MaxEventsPerFrame);
        for (var i = skip; i < _completions.Count; i++)
        {
            events.Add(new SpeedEvent.ResponseCompleted(Summarize(_completions[i])));
        }

        _completions.Clear();
        return events;
    }

    private (Rate Rate, long? AtMs) UpdatePeak(long nowMs, Rate live, bool observeLive, List<SpeedEvent> events)
    {
        var (bucketOutput, bucketAt, bucketTotal) = _today.Peak();
        _previousPeakOutput ??= Math.Max(bucketOutput, _liveMaxOutput);
        if (observeLive)
        {
            if (live.Output >= PeakMinimum
                && live.Output - _previousPeakOutput.Value >= PeakMargin
                && (_lastPeakEventMs is not { } lastEvent || nowMs - lastEvent >= PeakCooldownMs))
            {
                events.Add(new SpeedEvent.NewPeak(live.Output));
                _lastPeakEventMs = nowMs;
            }

            if (live.Output > _liveMaxOutput)
            {
                _liveMaxOutput = live.Output;
                _liveMaxOutputAtMs = nowMs;
            }

            _liveMaxTotal = Math.Max(_liveMaxTotal, live.Total);
        }

        var output = Math.Max(bucketOutput, _liveMaxOutput);
        long? at = output <= 0 ? null : _liveMaxOutput > bucketOutput ? _liveMaxOutputAtMs : bucketAt;
        _previousPeakOutput = output;
        return (new Rate(output, Math.Max(bucketTotal, _liveMaxTotal)), at);
    }

    private ResponseSummary Summarize(ParsedResponse response)
    {
        var project = _agents.TryGetValue(response.AgentId, out var agent) ? agent.Project ?? string.Empty : string.Empty;
        TimeSpan? duration = null;
        double? speed = null;
        if (SpeedMath.TryGetSpeedInterval(response, out var interval))
        {
            duration = TimeSpan.FromMilliseconds(interval.DurationMs);
            speed = response.Final ? response.Tokens.Output / (interval.DurationMs / 1000.0) : null;
        }
        else if (response.StartMs is { } start && SpeedMath.TrySpan(start, response.EndMs, out var span) && span <= MaxDurationMs)
        {
            duration = TimeSpan.FromMilliseconds(span);
        }

        return new ResponseSummary(
            response.Source,
            project,
            response.Model,
            response.Tokens.Output,
            response.Tokens.Total,
            duration,
            speed,
            UnixTime.FromMs(response.EndMs)) { Host = response.Host };
    }

    /// <param name="CostRate">micro-USD per second of the same reference responses (METRICS 9.5); null when none has a known cost.</param>
    /// <param name="ThinkingShare">The reasoning share of the same reference responses' output (METRICS 6.9 <c>share_ref</c>).</param>
    private readonly record struct SpeedPair(double Output, double Total, double? CostRate = null, double ThinkingShare = 0,
        bool EstimatedReasoning = false);

    /// <summary>Sums over a reference set (METRICS 6.2), the cost of its priced members (9.5) and its reasoning (6.9).</summary>
    private readonly record struct ReferenceSums(
        int Count, double Output, double Total, double Seconds, long CostMicroUsd, double CostSeconds, bool HasCost, double Reasoning,
        bool EstimatedReasoning)
    {
        public ReferenceSums Add(Stored stored)
        {
            var seconds = stored.Interval.DurationMs / 1000.0;
            var cost = stored.Response.CostMicroUsd;
            return new ReferenceSums(
                Count + 1,
                Output + stored.Response.Tokens.Output,
                Total + stored.Response.Tokens.Total,
                Seconds + seconds,
                CostMicroUsd + (cost ?? 0),
                CostSeconds + (cost is null ? 0 : seconds),
                HasCost || cost is not null,
                Reasoning + ReasoningOf(stored.Response.Tokens),
                EstimatedReasoning || stored.Response.EstimatedReasoning);
        }

        public SpeedPair? Estimate() => Seconds > 0
            ? new SpeedPair(
                Output / Seconds,
                Total / Seconds,
                HasCost && CostSeconds > 0 ? CostMicroUsd / CostSeconds : null,
                Output > 0 ? Reasoning / Output : 0, EstimatedReasoning)
            : null;
    }

    private sealed class Stored
    {
        public Stored(ParsedResponse response)
        {
            Response = response;
            Valid = SpeedMath.TryGetSpeedInterval(response, out var interval);
            Interval = interval;
        }

        public ParsedResponse Response { get; }

        public bool Valid { get; }

        public Interval Interval { get; }
    }

    private sealed class Accumulator(int sourceCount)
    {
        public double Output { get; private set; }

        public double Total { get; private set; }

        public double[] SourceOutput { get; } = new double[sourceCount];

        public double[] SourceTotal { get; } = new double[sourceCount];

        public Dictionary<string, (double Output, double Total)> AgentTotals { get; } = new(StringComparer.Ordinal);

        public void Add(SourceKind source, string agentId, double output, double total)
        {
            if (output == 0 && total == 0)
            {
                return;
            }

            Output += output;
            Total += total;
            SourceOutput[(int)source] += output;
            SourceTotal[(int)source] += total;
            AgentTotals.TryGetValue(agentId, out var sum);
            AgentTotals[agentId] = (sum.Output + output, sum.Total + total);
        }
    }
}
