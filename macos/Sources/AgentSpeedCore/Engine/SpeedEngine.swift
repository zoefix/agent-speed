import Foundation

/// Pure, deterministic speed computation (METRICS 6). Every time-dependent call takes an explicit `nowMs`.
struct SpeedEngine: Sendable {
    static let liveWindowMs: Int64 = 3000
    static let recentWindowMs: Int64 = 10 * 60_000
    static let recentCount = 3
    static let fallbackWindowMs: Int64 = 30 * 60_000
    static let fallbackCount = 10
    /// Long enough for the 30-minute fallback windows; history and live only need 15 minutes.
    static let retentionMs: Int64 = fallbackWindowMs
    static let staleMs: Int64 = 300_000
    static let agentListWindowMs: Int64 = 600_000
    static let recentFallbackPerBucket = 5
    static let historySeconds = 300
    static let newPeakMinimum = 20.0
    static let newPeakMargin = 1.0
    static let newPeakCooldownMs: Int64 = 60_000
    /// Only responses that ended this recently announce their completion (METRICS 6.4).
    static let completionEventMaxAgeMs: Int64 = 120_000

    private(set) var agents: [String: EngineAgent] = [:]
    private var responses: [String: ResponseRecord] = [:]
    private var projects: [String: String] = [:]
    private var ledger: DayLedger?
    private var lastResponse: ResponseSummary?
    private var observedPeak = Rate.zero
    private var observedPeakAtMs: Int64?
    private var previousPeakOutput = 0.0
    private var lastNewPeakMs: Int64?
    /// Prices responses as they arrive (METRICS 9.3, 9.7); without it, records keep the cost they carry.
    private var pricing: PriceBook?
    /// The current table (`PriceTable.identity`) the stored responses were last priced with.
    private var pricedTable: String?
    private var dayLabeler = DayLabeler(timeZone: .current)
    /// What live reporting counts (METRICS 11.4); fed whatever reporting does, so nothing depends on its settings.
    private var reportLedger = ReportLedger()
    /// The provider of each agent's latest response, for the model id of a generating agent (METRICS 11.2).
    private var agentProviders: [String: String] = [:]
    /// Completions counted for live reporting while its watch is on (METRICS 11.10 *Counting*).
    private var perfCompletions = ReportPerfCompletionLog()
    /// Live reporting's watch epoch; nil while the watch is off.
    private var perfWatchEpoch: Int?
    /// Counted keys that have become measured, each counted at most once (FIFO, like the report ledger's keys).
    private var perfMeasuredKeys = Set<String>()
    private var perfMeasuredOrder: [String] = []
    /// The stored performance history and the baselines computed from it for one day (METRICS 6.11 *Baseline*).
    private var perfHistory: [PerfDayRecord] = []
    private var perfBaselines = PerfBaselineCache()
    /// Computes the per-cell values of `EngineOutput.cells` (set while remote hosts are configured).
    var tracksCells = false
    /// Responses held per remote host (REMOTE 5.6); a host above `remoteResponseLimit` loses its oldest first.
    private var remoteResponseCounts: [String: Int] = [:]
    var remoteResponseLimit = RemoteLimits.responses
    /// The quota estimate's ledger follows every priced response (QUOTAS 10.3).
    var spendSink: (any QuotaSpendSink)?
    /// Per `(host, source)` top-N fallback root agent ids, maintained incrementally on `setAgent`.
    private var recentBuckets: [HostSource: [String]] = [:]
    private var recentSelectedIds: Set<String> = []
    /// Reference counts of `parentId` targets referenced by non-subagent agents, to detect parent arrival/removal.
    private var recentReferencedParents: [String: Int] = [:]
    private var recentBucketsNeedRebuild = true
    /// Cached idle fallback root statuses, invalidated only when selected entries, perf history, or expiry changes.
    private var cachedRecentAgents: [EngineAgentStatus] = []
    private var recentSnapshotDirty = true
    /// Earliest timestamp at which a cached perf sample leaves `PerfEvaluation.windowMs`, or nil when none has samples.
    private var recentPerfExpiryMs: Int64?

    init(pricing: PriceBook? = nil) {
        self.pricing = pricing
        pricedTable = pricing?.current.identity
    }

    // MARK: - Inputs

    mutating func setAgent(_ agent: EngineAgent) {
        let old = agents.updateValue(agent, forKey: agent.id)
        updateRecentParentReference(old: old, new: agent)
        guard !recentBucketsNeedRebuild else { return }
        if recentReferencedParents[agent.id] != nil, old == nil || (old?.lastLineMs == nil) != (agent.lastLineMs == nil) {
            recentBucketsNeedRebuild = true
            recentSnapshotDirty = true
            return
        }
        if let old, recentSelectedIds.contains(old.id) {
            let bucketChanged = old.host != agent.host || old.source != agent.source
            let structureChanged = old.parentId != agent.parentId || old.isSubagent != agent.isSubagent
            let timestampRegressed = (agent.lastLineMs ?? .min) < (old.lastLineMs ?? .min)
            if bucketChanged || structureChanged || timestampRegressed || !isRecentFallbackCandidate(agent) {
                recentBucketsNeedRebuild = true
                recentSnapshotDirty = true
                return
            }
        }
        if let parentId = agent.parentId, agents[parentId] != nil {
            recentBucketsNeedRebuild = true
            recentSnapshotDirty = true
            return
        }
        guard isRecentFallbackCandidate(agent) else { return }
        updateRecentBucket(for: agent)
    }

    mutating func removeAgent(id: String) {
        guard let removed = agents.removeValue(forKey: id) else { return }
        updateRecentParentReference(old: removed, new: nil)
        if recentSelectedIds.contains(id) || recentReferencedParents[id] != nil {
            recentBucketsNeedRebuild = true
            recentSnapshotDirty = true
        }
    }

    /// Replaces the parent link of every agent (METRICS 6.7).
    mutating func setParents(_ parents: [String: String]) {
        var changed = false
        for (id, agent) in agents where agent.parentId != parents[id] {
            var updated = agent
            updated.parentId = parents[id]
            updateRecentParentReference(old: agent, new: updated)
            agents[id] = updated
            changed = true
        }
        if changed {
            recentBucketsNeedRebuild = true
            recentSnapshotDirty = true
        }
    }

    /// Stores (or replaces) a response. Returns a `responseCompleted` event for live completions that ended within
    /// `completionEventMaxAgeMs` of `nowMs`; older ones (a whole-file source read late) update totals silently.
    /// Without `nowMs` the age is not checked. For the report ledger, use the incoming agent's modes if present.
    /// Only the engine can read its stored agent while this mutating call holds exclusive access.
    @discardableResult
    mutating func upsert(
        _ record: ResponseRecord,
        project: String,
        isCompletion: Bool,
        emitsEvents: Bool,
        nowMs: Int64? = nil,
        currentModes: @autoclosure () -> EffortAndSpeed? = nil
    ) -> SpeedEvent? {
        // The first arrival of a key wins across hosts (REMOTE 7, METRICS 3.4).
        if let held = responses[record.key]?.host, held != record.host { return nil }
        var record = record
        if let pricing {
            record.costMicroUsd = DayLabeler.hasDay(record.endMs)
                ? pricing.cost(of: record, day: dayLabeler.label(forMs: record.endMs)) : nil
        }
        let old = responses.updateValue(record, forKey: record.key)
        if old == record, !isCompletion { return nil }
        if recentBucketsNeedRebuild || recentSelectedIds.contains(record.agentId) {
            recentSnapshotDirty = true
        }
        projects[record.key] = project
        ledger?.replace(old, with: record)
        spendSink?.spend(record)
        if old == nil, record.host != RemoteHost.localId { countRemote(record.host) }
        if let provider = record.provider { agentProviders[record.agentId] = provider }
        let isLiveCompletion = isCompletion && emitsEvents && nowMs.map { record.endMs >= $0 - Self.completionEventMaxAgeMs } ?? false
        if isLiveCompletion {
            var effort: ExecutionModeAttribution?
            if record.modes.attribution(for: .effort).isUnknown {
                let modes = currentModes() ?? agents[record.agentId].map {
                    EffortAndSpeed(facts: $0.modes, session: $0.sessionModes, configured: $0.configuredModes)
                }
                effort = modes?.effort
            }
            reportLedger.count(record, modelId: reportModelId(of: record), currentEffort: effort)
        } else if reportLedger.isCounted(record.key) {
            reportLedger.grow(record, modelId: reportModelId(of: record))
        }
        countMeasuredForReport(record)
        let summary = Self.summary(of: record, project: project)
        if lastResponse.map({ summary.endedAt >= $0.endedAt }) ?? true {
            lastResponse = summary
        }
        guard isCompletion, emitsEvents else { return nil }
        if let nowMs, record.endMs < nowMs - Self.completionEventMaxAgeMs { return nil }
        return .responseCompleted(summary)
    }

    /// Responses currently held (today's and the retention window), unordered.
    var storedResponses: [ResponseRecord] { Array(responses.values) }

    // MARK: - Computation

    /// `subsets` on every host.
    mutating func advance(nowMs: Int64, todayStartMs: Int64, emitsEvents: Bool, subsets: Set<SourceSet>) -> EngineOutput {
        advance(nowMs: nowMs, todayStartMs: todayStartMs, emitsEvents: emitsEvents, subsets: Set(subsets.map { SubsetKey($0) }))
    }

    /// `subsets` are the subsets whose measured peak today is reported in `subsetPeaks` (METRICS 6.8).
    mutating func advance(nowMs: Int64, todayStartMs: Int64, emitsEvents: Bool, subsets: Set<SubsetKey> = []) -> EngineOutput {
        rollOverIfNeeded(todayStartMs: todayStartMs)
        prune(nowMs: nowMs, todayStartMs: todayStartMs)
        repriceIfNeeded()

        let timed = recentTimedResponses(nowMs: nowMs)
        let measured = timed.filter(\.record.isFinal)
        let unmeasured = timed.filter { !$0.record.isFinal }
        let references = SpeedReferences(timed: measured, nowMs: nowMs)
        let latestEnds = latestEndsByAgent()
        let window = LiveWindow(
            nowMs: nowMs, measured: measured, unmeasured: unmeasured, agents: agents,
            latestEnds: latestEnds, references: references, providers: agentProviders, cells: tracksCells
        )
        let history = Self.history(nowMs: nowMs, measured: measured, estimates: window.estimates)

        let live = window.total
        if live.output > observedPeak.output {
            observedPeak.output = live.output
            observedPeakAtMs = nowMs
        }
        observedPeak.total = max(observedPeak.total, live.total)

        let measuredPeak = ledger?.measuredPeak() ?? DayLedger.MeasuredPeak()
        let peak = Rate(
            output: max(measuredPeak.output, observedPeak.output),
            total: max(measuredPeak.total, observedPeak.total)
        )
        let peakAt = measuredPeak.output >= observedPeak.output ? measuredPeak.outputAtMs : observedPeakAtMs

        var events: [SpeedEvent] = []
        if emitsEvents,
           live.output >= Self.newPeakMinimum,
           live.output >= previousPeakOutput + Self.newPeakMargin,
           lastNewPeakMs.map({ nowMs - $0 >= Self.newPeakCooldownMs }) ?? true {
            events.append(.newPeak(live.output))
            lastNewPeakMs = nowMs
        }
        previousPeakOutput = peak.output

        let listing = agentList(nowMs: nowMs, todayStartMs: todayStartMs, window: window, references: references,
                                measured: measured, latestEnds: latestEnds)
        let recentFallback = recentFallbackAgents(nowMs: nowMs, todayStartMs: todayStartMs, measured: measured, latestEnds: latestEnds)
        var report = reportFacts(nowMs: nowMs)
        report.perf = perfFacts(listing.agents, window: window, all: listing.intelligence)

        var subsetPeaks = [SubsetKey: Double](minimumCapacity: subsets.count)
        for key in subsets {
            subsetPeaks[key] = ledger?.measuredPeakOutput(for: key) ?? 0
        }

        return EngineOutput(
            nowMs: nowMs,
            live: live,
            liveEstimatedShare: window.estimatedShare,
            sourceLive: window.bySource,
            sourceLiveEstimated: window.estimatedBySource,
            liveCost: window.cost,
            sourceLiveCost: window.costBySource,
            intelligence: listing.intelligence,
            sourceIntelligence: listing.sourceIntelligence,
            agents: listing.agents,
            recentAgents: recentFallback,
            history: history,
            today: ledger?.totals ?? TokenTotals(),
            todayBySource: ledger?.bySource ?? [:],
            averageToday: ledger?.average,
            unfinalizedToday: ledger?.unfinalized ?? 0,
            todayCost: ledger?.cost ?? .zero,
            todayCostBySource: ledger?.costBySource ?? [:],
            todayCostByModel: ledger?.costByModel ?? [:],
            todayUnpricedFacts: (ledger?.unpricedFacts ?? [:]).compactMapValues { tally in
                let facts = UnpricedFact.list(tally)
                return facts.isEmpty ? nil : facts
            },
            peakToday: peak,
            peakTodayAtMs: peak.output > 0 ? peakAt : nil,
            subsetPeaks: subsetPeaks,
            cells: tracksCells ? cells(window: listing.cellIntelligence) : [:],
            todayStartMs: todayStartMs,
            lastResponse: lastResponse,
            events: events,
            report: report
        )
    }

    /// The window's cells with the listed agents' scores merged in, and today's part from the ledger.
    private func cells(window: [HostSource: EngineCell]) -> [HostSource: EngineCell] {
        var cells = window
        for (cell, day) in ledger?.cells ?? [:] {
            cells[cell, default: EngineCell()].today = day.today
            cells[cell, default: EngineCell()].todayCost = day.cost
            cells[cell, default: EngineCell()].unpriced = day.unpriced
        }
        return cells
    }

    // MARK: - Live reporting

    /// The current table: it names models for live reporting (METRICS 11.3) and classes them (6.9).
    private var currentTable: PriceTable { pricing?.current ?? PriceBook.bundled }

    private func reportModelId(of record: ResponseRecord) -> String {
        currentTable.reportModelId(model: record.model, provider: record.provider)
    }

    /// Agents of the 6.7 base set per source, generating agents per model, and the report ledger (METRICS 11.2).
    private func reportFacts(nowMs: Int64) -> ReportLiveFacts {
        var facts = ReportLiveFacts(counters: reportLedger.counters)
        let table = currentTable
        for agent in agents.values {
            let isFresh = agent.lastLineMs.map { nowMs - $0 <= Self.staleMs } ?? false
            let phase = isFresh ? agent.phase : .idle
            let isRecent = agent.lastLineMs.map { $0 >= nowMs - Self.agentListWindowMs } ?? false
            guard isRecent || phase == .generating else { continue }
            var counts = facts.agents[agent.source] ?? .zero
            counts.active += 1
            switch phase {
            case .generating:
                counts.generating += 1
                let id = table.reportModelId(model: agent.model, provider: agentProviders[agent.id])
                facts.generatingModels[ReportModelKey(modelId: id, source: agent.source), default: 0] += 1
            case .tools:
                counts.tools += 1
            case .idle:
                break
            }
            facts.agents[agent.source] = counts
        }
        return facts
    }

    /// The model sums of the live window at `nowMs` (METRICS 6.9 *Model sums*), as `advance` computes them.
    func liveModelSums(nowMs: Int64) -> [LiveModelKey: IntelligenceSums] {
        let timed = recentTimedResponses(nowMs: nowMs)
        let measured = timed.filter(\.record.isFinal)
        return LiveWindow(
            nowMs: nowMs, measured: measured, unmeasured: timed.filter { !$0.record.isFinal }, agents: agents,
            latestEnds: latestEndsByAgent(), references: SpeedReferences(timed: measured, nowMs: nowMs),
            providers: agentProviders
        ).intelligenceByModel
    }

    // MARK: - Performance score reporting (METRICS 11.10)

    /// Live reporting's watch: completions count in `epoch` from now on; nil turns it off.
    mutating func setPerfWatch(_ epoch: Int?) {
        perfWatchEpoch = epoch
    }

    /// A response the report ledger counted counts once, when it first becomes measured, with its values then.
    private mutating func countMeasuredForReport(_ record: ResponseRecord) {
        guard record.isMeasured, reportLedger.isCounted(record.key), !perfMeasuredKeys.contains(record.key) else { return }
        perfMeasuredKeys.insert(record.key)
        perfMeasuredOrder.append(record.key)
        if perfMeasuredOrder.count > 2 * ReportLedger.maxCountedKeys {
            for key in perfMeasuredOrder.prefix(ReportLedger.maxCountedKeys) { perfMeasuredKeys.remove(key) }
            perfMeasuredOrder.removeFirst(ReportLedger.maxCountedKeys)
        }
        guard let epoch = perfWatchEpoch, let startMs = record.startMs else { return }
        perfCompletions.append(
            epoch: epoch, agentId: record.agentId, modelId: reportModelId(of: record), source: record.source,
            kind: .response(startMs: startMs, endMs: record.endMs, firstMs: record.firstMs, output: record.usage.output,
                            reasoning: record.usage.reasoning, input: record.usage.input,
                            cachedInput: record.usage.cachedInput))
    }

    /// A tool call whose first result was read live counts under the resolved id of the model that issued it and its
    /// agent's source.
    mutating func recordToolCompletion(_ completion: ToolCompletion, agentId: String, source: SourceKind, nowMs: Int64) {
        guard let epoch = perfWatchEpoch, ReportPerfScoreRule.countsCall(completion, nowMs: nowMs) else { return }
        let id = currentTable.reportModelId(model: completion.model, provider: agentProviders[agentId])
        perfCompletions.append(epoch: epoch, agentId: agentId, modelId: id, source: source,
                               kind: .call(callMs: completion.callMs, resultMs: completion.resultMs,
                                           failed: completion.failed))
    }

    /// The performance score of all enabled sources and of each resolved model id: the set value of the listed agents
    /// whose current model resolves to it, and the model sums of the raw models that do (METRICS 11.10 *Body*).
    private func perfFacts(_ listed: [EngineAgentStatus], window: LiveWindow, all: IntelligenceSums) -> ReportPerfFacts {
        var facts = ReportPerfFacts(value: all.score, thinking: all.thinking, completions: perfCompletions)
        let table = currentTable
        var resolved: [LiveModelKey: String] = [:]
        func id(_ key: LiveModelKey) -> String {
            if let id = resolved[key] { return id }
            let id = table.reportModelId(model: key.model, provider: key.provider)
            resolved[key] = id
            return id
        }
        for (key, sums) in window.intelligenceByModel where sums.thinking != 0 {
            facts.models[id(key), default: ReportPerfModel()].thinking += sums.thinking
        }
        for row in listed where row.intelligence.score.form != .none {
            let modelId = id(LiveModelKey(model: row.agent.model, provider: agentProviders[row.agent.id]))
            facts.models[modelId, default: ReportPerfModel()].value.merge(row.intelligence.score)
            if row.intelligence.score.form == .live { facts.models[modelId]?.liveSources.insert(row.agent.source) }
        }
        return facts
    }

    // MARK: - Performance history (METRICS 6.11)

    /// The stored daily records, as the history store last saved them.
    mutating func setPerfHistory(_ records: [PerfDayRecord]) {
        perfHistory = records
        perfBaselines = PerfBaselineCache()
        recentSnapshotDirty = true
    }

    // MARK: - Hosts (REMOTE 7)

    /// A host that cannot be seen: its agents become idle without an in-flight start, so no estimate keeps running.
    mutating func setIdle(host: String) {
        for (id, agent) in agents where agent.host == host && (agent.phase != .idle || agent.inFlightStartMs != nil) {
            agents[id]?.phase = .idle
            agents[id]?.inFlightStartMs = nil
        }
    }

    /// A host removed from the settings: its agents and responses leave every live value.
    mutating func removeHost(_ host: String) {
        var removedAny = false
        for (id, agent) in agents where agent.host == host {
            updateRecentParentReference(old: agent, new: nil)
            agents[id] = nil
            removedAny = true
        }
        for (key, record) in responses where record.host == host {
            removeResponse(key)
            removedAny = true
        }
        remoteResponseCounts[host] = nil
        if removedAny {
            recentBucketsNeedRebuild = true
            recentSnapshotDirty = true
        }
    }

    private mutating func removeResponse(_ key: String) {
        guard let old = responses.removeValue(forKey: key) else { return }
        projects[key] = nil
        ledger?.replace(old, with: nil)
    }

    /// Counts a new response of a remote host; above the limit the host's oldest responses go, one percent at a time.
    private mutating func countRemote(_ host: String) {
        let count = (remoteResponseCounts[host] ?? 0) + 1
        remoteResponseCounts[host] = count
        guard count > remoteResponseLimit else { return }
        let excess = count - remoteResponseLimit + max(1, remoteResponseLimit / 100)
        let oldest = responses.values.filter { $0.host == host }
            .sorted { ($0.endMs, $0.key) < ($1.endMs, $1.key) }
            .prefix(excess)
        for record in oldest { removeResponse(record.key) }
        remoteResponseCounts[host] = count - oldest.count
    }

    private mutating func recountRemote() {
        guard !remoteResponseCounts.isEmpty else { return }
        var counts: [String: Int] = [:]
        for record in responses.values where record.host != RemoteHost.localId { counts[record.host, default: 0] += 1 }
        remoteResponseCounts = counts
    }

    // MARK: - Day and retention

    /// A new current price table prices the responses no table could price before (METRICS 9.7); a day's bound
    /// table, and so every known cost, stays as it was.
    private mutating func repriceIfNeeded() {
        guard let pricing, pricing.current.identity != pricedTable else { return }
        pricedTable = pricing.current.identity
        for (key, record) in responses where record.costMicroUsd == nil {
            guard DayLabeler.hasDay(record.endMs),
                  let cost = pricing.cost(of: record, day: dayLabeler.label(forMs: record.endMs)) else { continue }
            var priced = record
            priced.costMicroUsd = cost
            responses[key] = priced
            ledger?.replace(record, with: priced)
            spendSink?.spend(priced)
            if reportLedger.isCounted(key) { reportLedger.grow(priced, modelId: reportModelId(of: priced)) }
        }
    }

    private mutating func rollOverIfNeeded(todayStartMs: Int64) {
        guard ledger?.dayStartMs != todayStartMs else { return }
        dayLabeler = DayLabeler(timeZone: .current)
        let isNewDay = ledger != nil
        var fresh = DayLedger(dayStartMs: todayStartMs)
        for record in responses.values where fresh.contains(record) {
            fresh.replace(nil, with: record)
        }
        ledger = fresh
        recentSnapshotDirty = true
        if isNewDay {
            observedPeak = .zero
            observedPeakAtMs = nil
            previousPeakOutput = 0
        }
    }

    private mutating func prune(nowMs: Int64, todayStartMs: Int64) {
        let cutoff = min(todayStartMs, nowMs - Self.retentionMs)
        guard responses.values.contains(where: { $0.endMs < cutoff }) else { return }
        var affectsRecent = false
        var kept: [String: ResponseRecord] = [:]
        kept.reserveCapacity(responses.count)
        for (key, record) in responses {
            if record.endMs >= cutoff {
                kept[key] = record
            } else if recentSelectedIds.contains(record.agentId) {
                affectsRecent = true
            }
        }
        responses = kept
        projects = projects.filter { responses[$0.key] != nil }
        recountRemote()
        reportLedger.prune(before: cutoff)
        agentProviders = agentProviders.filter { agents[$0.key] != nil }
        if affectsRecent { recentSnapshotDirty = true }
    }

    /// Latest end of any stored response (valid or not) per agent.
    private func latestEndsByAgent() -> [String: Int64] {
        var ends: [String: Int64] = [:]
        for record in responses.values {
            ends[record.agentId] = max(ends[record.agentId] ?? record.endMs, record.endMs)
        }
        return ends
    }

    /// Valid responses ending within the retention window, most recent first.
    private func recentTimedResponses(nowMs: Int64) -> [TimedResponse] {
        let cutoff = nowMs - Self.retentionMs
        var timed: [TimedResponse] = []
        for record in responses.values where record.endMs >= cutoff {
            if let response = TimedResponse(record) { timed.append(response) }
        }
        timed.sort { lhs, rhs in
            lhs.endMs != rhs.endMs ? lhs.endMs > rhs.endMs : lhs.record.key < rhs.record.key
        }
        return timed
    }

    // MARK: - History

    private static func history(nowMs: Int64, measured timed: [TimedResponse], estimates: [InFlightEstimate]) -> [HistoryPoint] {
        let lastSecond = ResponseTiming.second(of: nowMs)
        let firstSecond = lastSecond - Int64(historySeconds) + 1
        var measured = Array(repeating: Rate.zero, count: historySeconds)
        var estimated = Array(repeating: Rate.zero, count: historySeconds)
        for response in timed where response.endMs > firstSecond * 1000 {
            response.distribute(firstSecond: firstSecond, lastSecond: lastSecond) { second, output, total in
                let index = Int(second - firstSecond)
                measured[index].output += output
                measured[index].total += total
            }
        }
        for estimate in estimates {
            let end = min(estimate.endMs ?? nowMs, nowMs)
            let from = max(firstSecond, ResponseTiming.second(of: estimate.startMs))
            let to = min(lastSecond, ResponseTiming.second(of: end))
            guard from <= to else { continue }
            for second in from...to {
                let overlap = ResponseTiming.overlap(second * 1000, (second + 1) * 1000, estimate.startMs, end)
                guard overlap > 0 else { continue }
                let index = Int(second - firstSecond)
                estimated[index].output += estimate.speed.output * Double(overlap) / 1000
                estimated[index].total += estimate.speed.total * Double(overlap) / 1000
            }
        }
        return (0..<historySeconds).map { index in
            HistoryPoint(
                time: Date(timeIntervalSince1970: TimeInterval(firstSecond + Int64(index))),
                measured: measured[index],
                estimated: estimated[index]
            )
        }
    }

    // MARK: - Agents list

    /// The agents list (METRICS 6.7) with each agent's performance score, and the window's thinking sums with the
    /// highest value of the listed agents, in total and per source (6.9 *Sets and groups*).
    private mutating func agentList(nowMs: Int64, todayStartMs: Int64, window: LiveWindow, references: SpeedReferences,
                                    measured: [TimedResponse], latestEnds ends: [String: Int64])
        -> (agents: [EngineAgentStatus], intelligence: IntelligenceSums, sourceIntelligence: [SourceKind: IntelligenceSums],
            cellIntelligence: [HostSource: EngineCell]) {
        var samples: [String: [ResponseRecord]] = [:]
        for response in measured where response.endMs <= nowMs { samples[response.record.agentId, default: []].append(response.record) }
        let today = dayLabeler.label(forMs: todayStartMs)
        var baselines = perfBaselines
        defer { perfBaselines = baselines }
        let history = perfHistory
        func status(of agent: EngineAgent) -> EngineAgentStatus {
            let isFresh = agent.lastLineMs.map { nowMs - $0 <= Self.staleMs } ?? false
            let phase = isFresh ? agent.phase : .idle
            var intelligence = window.intelligenceByAgent[agent.id] ?? .zero
            var perf = PerfEvaluation.evaluate(source: agent.source, responses: samples[agent.id] ?? [],
                                               actions: agent.actions, nowMs: nowMs)
            if perf.score != nil {
                perf.baseline = baselines.baseline(history, source: agent.source, model: perf.model ?? "", today: today)
            }
            intelligence.score = perf.value(agentId: agent.id, lastLineMs: agent.lastLineMs, idle: phase == .idle)
            let lastEnd = ends[agent.id]
            return EngineAgentStatus(
                agent: agent,
                phase: phase,
                live: window.byAgent[agent.id] ?? .zero,
                recentSpeed: references.recent(for: agent.id)?.output,
                intelligence: intelligence,
                perf: perf,
                signals: WorkSignals(agent.actions, nowMs: nowMs),
                outputSinceInFlight: agent.inFlightStartMs.map { start in lastEnd.map { $0 >= start } ?? false } ?? false,
                lastEndMs: lastEnd,
                repeatFailureMs: Self.repeatFailure(agent.actions)
            )
        }
        var listed: [String: EngineAgentStatus] = [:]
        let recentCutoff = nowMs - Self.agentListWindowMs
        for agent in agents.values {
            let lastLine = agent.lastLineMs
            let isRecent = lastLine.map { $0 >= recentCutoff } ?? false
            let isGenerating = agent.phase == .generating && (lastLine.map { nowMs - $0 <= Self.staleMs } ?? false)
            guard isRecent || isGenerating else { continue }
            listed[agent.id] = status(of: agent)
        }
        // Ancestors of a listed agent are listed too, even when inactive.
        for id in Array(listed.keys) {
            var next = agents[id]?.parentId
            while let parentId = next, listed[parentId] == nil, let parent = agents[parentId] {
                listed[parentId] = status(of: parent)
                next = parent.parentId
            }
        }
        var bySource = window.intelligenceBySource
        var all = window.intelligence
        var byCell = window.byCell
        for row in listed.values where row.intelligence.score.form != .none {
            bySource[row.agent.source, default: .zero].score.merge(row.intelligence.score)
            all.score.merge(row.intelligence.score)
            if tracksCells {
                byCell[HostSource(host: row.agent.host, source: row.agent.source), default: EngineCell()]
                    .intelligence.score.merge(row.intelligence.score)
            }
        }
        return (AgentListOrder.arrange(listed), all, bySource, byCell)
    }

    private mutating func updateRecentParentReference(old: EngineAgent?, new: EngineAgent?) {
        let oldParent = (old?.isSubagent == false) ? old?.parentId : nil
        let newParent = (new?.isSubagent == false) ? new?.parentId : nil
        guard oldParent != newParent else { return }
        if let oldParent, let count = recentReferencedParents[oldParent] {
            recentReferencedParents[oldParent] = count > 1 ? count - 1 : nil
        }
        if let newParent {
            recentReferencedParents[newParent, default: 0] += 1
        }
    }

    private func isRecentFallbackCandidate(_ agent: EngineAgent) -> Bool {
        guard agent.lastLineMs != nil, !agent.isSubagent else { return false }
        guard var current = agent.parentId else { return true }
        var visited: Set<String> = [agent.id]
        var hasActiveParent = false
        while let parent = agents[current] {
            guard visited.insert(parent.id).inserted else { return true }
            if parent.lastLineMs != nil { hasActiveParent = true }
            guard let next = parent.parentId else { break }
            current = next
        }
        return !hasActiveParent
    }

    private func recentOrder(_ lhs: EngineAgent, _ rhs: EngineAgent) -> Bool {
        let a = lhs.lastLineMs ?? .min
        let b = rhs.lastLineMs ?? .min
        if a != b { return a > b }
        return lhs.id < rhs.id
    }

    private mutating func updateRecentBucket(for agent: EngineAgent) {
        let key = HostSource(host: agent.host, source: agent.source)
        var ids = recentBuckets[key] ?? []
        let existed = ids.contains(agent.id)
        if existed {
            ids.removeAll { $0 == agent.id }
        }
        var inserted = false
        for index in ids.indices {
            if let other = agents[ids[index]], recentOrder(agent, other) {
                ids.insert(agent.id, at: index)
                inserted = true
                break
            }
        }
        if !inserted { ids.append(agent.id) }
        var evicted: String?
        if ids.count > Self.recentFallbackPerBucket {
            evicted = ids.removeLast()
        }
        recentBuckets[key] = ids
        if let evicted { recentSelectedIds.remove(evicted) }
        if evicted != agent.id {
            recentSelectedIds.insert(agent.id)
            recentSnapshotDirty = true
        } else if existed {
            recentSelectedIds.remove(agent.id)
            recentSnapshotDirty = true
        }
    }

    private mutating func rebuildRecentBuckets() {
        var buckets: [HostSource: [EngineAgent]] = [:]
        for agent in agents.values where isRecentFallbackCandidate(agent) {
            let key = HostSource(host: agent.host, source: agent.source)
            buckets[key, default: []].append(agent)
        }
        recentBuckets = [:]
        recentSelectedIds = []
        for (key, var group) in buckets {
            group.sort(by: recentOrder)
            let ids = group.prefix(Self.recentFallbackPerBucket).map(\.id)
            recentBuckets[key] = ids
            recentSelectedIds.formUnion(ids)
        }
        recentBucketsNeedRebuild = false
        recentSnapshotDirty = true
    }

    /// Up to `recentFallbackPerBucket` most recently active root agents per `(host, source)` bucket, in resting state.
    /// Cached across idle ticks so deep-idle refreshes do not rescan `agents`, while expiring perf scores on schedule.
    private mutating func recentFallbackAgents(
        nowMs: Int64,
        todayStartMs: Int64,
        measured: [TimedResponse],
        latestEnds: [String: Int64]
    ) -> [EngineAgentStatus] {
        if recentBucketsNeedRebuild { rebuildRecentBuckets() }
        if let expiry = recentPerfExpiryMs, nowMs >= expiry {
            recentSnapshotDirty = true
        }
        guard recentSnapshotDirty else { return cachedRecentAgents }
        recentSnapshotDirty = false
        guard !recentSelectedIds.isEmpty else {
            cachedRecentAgents = []
            recentPerfExpiryMs = nil
            return []
        }
        let selected = recentSelectedIds.compactMap { agents[$0] }.sorted(by: recentOrder)
        var samples: [String: [ResponseRecord]] = [:]
        var earliestExpiry: Int64?
        let perfCutoff = nowMs - PerfEvaluation.windowMs
        for response in measured where response.endMs <= nowMs && response.endMs >= perfCutoff
            && recentSelectedIds.contains(response.record.agentId) {
            samples[response.record.agentId, default: []].append(response.record)
        }
        let today = dayLabeler.label(forMs: todayStartMs)
        var baselines = perfBaselines
        defer { perfBaselines = baselines }
        let history = perfHistory
        cachedRecentAgents = selected.map { agent in
            let agentSamples = samples[agent.id] ?? []
            var perf = PerfEvaluation.evaluate(source: agent.source, responses: agentSamples,
                                               actions: agent.actions, nowMs: nowMs)
            if perf.score != nil {
                perf.baseline = baselines.baseline(history, source: agent.source, model: perf.model ?? "", today: today)
            }
            if let minEnd = agentSamples.map(\.endMs).min() {
                let expiry = minEnd + PerfEvaluation.windowMs + 1
                earliestExpiry = earliestExpiry.map { min($0, expiry) } ?? expiry
            }
            var intelligence = IntelligenceSums.zero
            intelligence.score = perf.value(agentId: agent.id, lastLineMs: agent.lastLineMs, idle: true)
            return EngineAgentStatus(
                agent: agent,
                phase: .idle,
                live: .zero,
                recentSpeed: nil,
                intelligence: intelligence,
                perf: perf,
                signals: WorkSignals(),
                outputSinceInFlight: false,
                lastEndMs: latestEnds[agent.id],
                repeatFailureMs: nil
            )
        }
        recentPerfExpiryMs = earliestExpiry
        return cachedRecentAgents
    }

    /// The result time of the newest tool result when it was read live and failed right after the agent's previous
    /// result failed too (results in the order they were read; a later call wins a tie).
    static func repeatFailure(_ actions: [ToolAction]) -> Int64? {
        var newest: ToolAction?
        var previous: ToolAction?
        for action in actions {
            guard let at = action.resultMs else { continue }
            if let nAt = newest?.resultMs, at < nAt {
                if previous?.resultMs.map({ at >= $0 }) ?? true { previous = action }
            } else {
                previous = newest
                newest = action
            }
        }
        guard let newest, newest.failed == true, !newest.seeded, previous?.failed == true else { return nil }
        return newest.resultMs
    }

    // MARK: - Summaries

    static func summary(of record: ResponseRecord, project: String) -> ResponseSummary {
        let timed = TimedResponse(record)
        let duration = timed.map { Double($0.durationMs) / 1000 }
        return ResponseSummary(
            source: record.source,
            project: project,
            model: record.model,
            outputTokens: record.usage.output,
            totalTokens: record.usage.total,
            duration: duration,
            speed: duration.map { Double(record.usage.output) / $0 },
            endedAt: Date(timeIntervalSince1970: TimeInterval(record.endMs) / 1000),
            host: record.host
        )
    }
}
