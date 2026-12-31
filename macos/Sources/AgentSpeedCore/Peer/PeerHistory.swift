import Foundation

/// One performance record as it will appear in a `historyPerf` line. `json` is the exact `record` text the digest covers.
public struct PeerHistoryPerf: Equatable, Sendable {
    public var model: String
    public var json: String

    public init(model: String, json: String) {
        self.model = model
        self.json = json
    }
}

/// This computer's latest daily history, without other hosts. `HistoryService.localPeerHistory()` publishes it
/// from the analysis it already ran.
public struct PeerLocalHistory: Equatable, Sendable {
    public var days: [DailyUsage]
    public var perf: [PerfDayRecord]
    /// Files of the last completed run; 0 before one finishes.
    public var analyzed: Int

    public init(days: [DailyUsage], perf: [PerfDayRecord], analyzed: Int) {
        self.days = days
        self.perf = perf
        self.analyzed = analyzed
    }

    public static let empty = PeerLocalHistory(days: [], perf: [], analyzed: 0)
}

/// One local day ready to send (REMOTE 5.2, 5.4). `aggregateJSON` is the exact `aggregate` text.
public struct PeerHistoryDay: Equatable, Sendable {
    public var day: String
    public var source: SourceKind
    public var aggregateJSON: String
    public var perf: [PeerHistoryPerf]
    public var digest: String

    public init(day: String, source: SourceKind, aggregateJSON: String, perf: [PeerHistoryPerf], digest: String) {
        self.day = day
        self.source = source
        self.aggregateJSON = aggregateJSON
        self.perf = perf
        self.digest = digest
    }

    /// `"<day>/<source>"`, the key of a `history` request's `digests`.
    public var key: String { RemoteHistoryDigest.key(day: day, source: source) }
}

/// This computer's daily history as relay lines (REMOTE 5.2 `historyDay` / `historyPerf` / `historyDone`, 8.2).
///
/// Encodes rows the history analyzer already produced. It does not read logs. Pass `HistoryService.localPeerHistory()`:
/// `HistoryStore.days` mixes in other hosts, and `HistoryStore.perfRecords` pools them. Rows of another host are
/// still dropped. Nothing here is a transcript, path, credential or raw session.
public enum PeerHistory {
    /// Local days, including a day that has performance records but no aggregate (an empty aggregate, REMOTE 5.2).
    /// Days outside 2000–2100, or a day whose line would exceed 1 MiB, are left out. Digests are REMOTE 5.4.
    public static func days(usage: [DailyUsage], perf: [PerfDayRecord]) -> [PeerHistoryDay] {
        var perfBy: [Key: [String: PerfRecord]] = [:]
        for item in perf {
            guard RemoteFields.isDay(item.day), let model = acceptedModel(item.model) else { continue }
            var models = perfBy[Key(day: item.day, source: item.source)] ?? [:]
            var record = models[model] ?? PerfRecord()
            record.add(item.record)
            models[model] = record
            perfBy[Key(day: item.day, source: item.source)] = models
        }

        var rows: [Key: DailyUsage] = [:]
        for row in usage where row.isLocal && RemoteFields.isDay(row.day) {
            rows[Key(day: row.day, source: row.source)] = row
        }

        var result: [PeerHistoryDay] = []
        for (key, usage) in rows {
            let models = perfBy.removeValue(forKey: key) ?? [:]
            if let day = make(usage: usage, perf: models) { result.append(day) }
        }
        for (key, models) in perfBy {
            let empty = DailyUsage(day: key.day, source: key.source, totals: TokenTotals(), measuredOutput: 0,
                                   measuredMs: 0, unfinalized: 0, agents: 0, peak: nil, models: [])
            if let day = make(usage: empty, perf: models) { result.append(day) }
        }
        result.sort { lhs, rhs in
            if lhs.day != rhs.day { return lhs.day.utf8.lexicographicallyPrecedes(rhs.day.utf8) }
            return lhs.source.rawValue.utf8.lexicographicallyPrecedes(rhs.source.rawValue.utf8)
        }
        return result
    }

    /// Newline-terminated lines for days whose digest is missing or different in `held`, then `historyDone`.
    /// `held` is `"<day>/<source>"` → digest. `analyzed` is the analyzer's file count (unknown is 0).
    public static func lines(usage: [DailyUsage], perf: [PerfDayRecord], held: [String: String] = [:],
                             analyzed: Int = 0) -> [Data] {
        var body: [Data] = []
        var sent = 0
        for day in days(usage: usage, perf: perf) where held[day.key] != day.digest {
            guard let head = PeerJSON.line(historyDayText(day)) else { continue }
            let tails = day.perf.compactMap { PeerJSON.line(historyPerfText(day, $0)) }
            guard tails.count == day.perf.count else { continue }
            body.append(head)
            body.append(contentsOf: tails)
            sent += 1
        }
        body.append(Data((historyDoneText(days: sent, analyzed: max(0, analyzed)) + "\n").utf8))
        return body
    }

    /// `lines` joined, for a session that writes one buffer.
    public static func payload(usage: [DailyUsage], perf: [PerfDayRecord], held: [String: String] = [:],
                               analyzed: Int = 0) -> Data {
        lines(usage: usage, perf: perf, held: held, analyzed: analyzed).reduce(into: Data()) { $0.append($1) }
    }

    // MARK: - Encoding

    private struct Key: Hashable {
        var day: String
        var source: SourceKind
    }

    /// The Linux core's `history::encode` field order (`history_store.cpp`), so the same numbers produce the same
    /// digest. Lists keep UTF-8 order and stop at the decoder's 4096 cap; totals are not trimmed.
    static func aggregateJSON(_ usage: DailyUsage) -> String {
        var out = "{"
        func field(_ name: String, _ value: Int) { out += "\"\(name)\":\(PeerJSON.count(value))," }
        func field64(_ name: String, _ value: Int64) { out += "\"\(name)\":\(PeerJSON.count(value))," }
        field("requests", usage.totals.requests)
        field("input", usage.totals.input)
        field("cachedInput", usage.totals.cachedInput)
        field("cacheWriteInput", usage.totals.cacheWriteInput)
        field("output", usage.totals.output)
        field("reasoning", usage.totals.reasoning)
        field("measuredOutput", usage.measuredOutput)
        field64("measuredMs", usage.measuredMs)
        field("unfinalized", usage.unfinalized)
        field("agents", usage.agents)
        out += "\"costMicroUsd\":\(PeerJSON.optionalSigned(usage.cost?.costMicroUsd))"
        out += ",\"unpricedRequests\":\(PeerJSON.optionalCount(usage.cost?.unpricedRequests))"
        out += ",\"models\":{"
        let models = usage.models.filter { acceptedModel($0.model) != nil }
            .sorted { $0.model.utf8.lexicographicallyPrecedes($1.model.utf8) }
            .prefix(RelayLineDecoder.historyListLimit)
        for (index, model) in models.enumerated() {
            if index > 0 { out += "," }
            out += PeerJSON.quoted(model.model)
            out += ":[\(PeerJSON.count(model.requests)),\(PeerJSON.count(model.output)),\(PeerJSON.count(model.measuredOutput)),\(PeerJSON.count(model.measuredMs)),\(PeerJSON.optionalSigned(model.cost?.costMicroUsd)),\(PeerJSON.optionalCount(model.cost?.unpricedRequests))]"
        }
        out += "},\"unpriced\":["
        let facts = usage.unpriced.facts.filter(acceptableFact)
            .sorted { UnpricedFactKey.precedes($0.key, $1.key) }
            .prefix(RelayLineDecoder.historyListLimit)
        for (index, fact) in facts.enumerated() {
            if index > 0 { out += "," }
            out += "[\(PeerJSON.quoted(fact.model)),"
            out += fact.provider.map(PeerJSON.quoted) ?? "null"
            out += ",\(fact.fast ? "true" : "false"),\(fact.noDate ? "true" : "false"),\(PeerJSON.count(fact.requests))]"
        }
        out += "],\"modes\":["
        let modes = usage.modeUsage.filter(acceptableMode)
            .sorted(by: modePrecedes)
            .prefix(RelayLineDecoder.historyListLimit)
        for (index, mode) in modes.enumerated() {
            if index > 0 { out += "," }
            let attribution = mode.attribution
            out += "[\(PeerJSON.quoted(mode.model)),\(PeerJSON.quoted(attribution.kind.rawValue)),\(PeerJSON.quoted(attribution.mode)),\(PeerJSON.quoted(attribution.evidence)),"
            out += attribution.provider.map(PeerJSON.quoted) ?? "null"
            out += ",\(PeerJSON.count(mode.requests)),\(PeerJSON.count(mode.output)),\(PeerJSON.count(mode.measuredOutput)),\(PeerJSON.count(mode.measuredMs))]"
        }
        out += "]}"
        return out
    }

    /// METRICS 6.11 as the relay's `encodeRecord` writes it.
    static func recordJSON(_ record: PerfRecord) -> String {
        var bins = record.latencyBins.map { PeerJSON.count($0) }
        if bins.count < PerfLatency.bucketCount {
            bins += Array(repeating: "0", count: PerfLatency.bucketCount - bins.count)
        } else if bins.count > PerfLatency.bucketCount {
            bins = Array(bins.prefix(PerfLatency.bucketCount))
        }
        let tool = record.toolLnSum.isFinite ? record.toolLnSum : 0
        return "{\"n\":\(PeerJSON.count(record.n)),\"outputSum\":\(PeerJSON.count(record.outputSum)),\"durationMsSum\":\(PeerJSON.count(record.durationMsSum)),\"latencyBins\":[\(bins.joined(separator: ","))],\"reasonN\":\(PeerJSON.count(record.reasonN)),\"reasonOutput\":\(PeerJSON.count(record.reasonOutput)),\"reasonDurationMsSum\":\(PeerJSON.count(record.reasonDurationMsSum)),\"cacheN\":\(PeerJSON.count(record.cacheN)),\"cacheInput\":\(PeerJSON.count(record.cacheInput)),\"cacheCached\":\(PeerJSON.count(record.cacheCached)),\"toolN\":\(PeerJSON.count(record.toolN)),\"toolLnSum\":\(PeerJSON.number(tool)),\"toolFailed\":\(PeerJSON.count(record.toolFailed)),\"activeMs\":\(PeerJSON.count(record.activeMs))}"
    }

    private static func make(usage: DailyUsage, perf: [String: PerfRecord]) -> PeerHistoryDay? {
        var records = perf.keys.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }.map {
            PeerHistoryPerf(model: $0, json: recordJSON(perf[$0] ?? PerfRecord()))
        }
        let aggregate = aggregateJSON(usage)
        func built(_ records: [PeerHistoryPerf]) -> PeerHistoryDay {
            let digest = RemoteHistoryDigest.digest(
                aggregateJSON: aggregate, perf: records.map { (model: $0.model, json: $0.json) })
            return PeerHistoryDay(day: usage.day, source: usage.source, aggregateJSON: aggregate, perf: records,
                                  digest: digest)
        }
        var day = built(records)
        while !fits(day) {
            guard !records.isEmpty else { return nil }
            records.removeLast()
            day = built(records)
        }
        return day
    }

    private static func fits(_ day: PeerHistoryDay) -> Bool {
        guard historyDayText(day).utf8.count <= RemoteLineFramer.maxLineBytes else { return false }
        return day.perf.allSatisfy { historyPerfText(day, $0).utf8.count <= RemoteLineFramer.maxLineBytes }
    }

    private static func historyDayText(_ day: PeerHistoryDay) -> String {
        "{\"t\":\"historyDay\",\"day\":\(PeerJSON.quoted(day.day)),\"source\":\(PeerJSON.quoted(day.source.rawValue)),\"aggregate\":\(day.aggregateJSON),\"digest\":\(PeerJSON.quoted(day.digest))}"
    }

    private static func historyPerfText(_ day: PeerHistoryDay, _ perf: PeerHistoryPerf) -> String {
        "{\"t\":\"historyPerf\",\"day\":\(PeerJSON.quoted(day.day)),\"source\":\(PeerJSON.quoted(day.source.rawValue)),\"model\":\(PeerJSON.quoted(perf.model)),\"record\":\(perf.json)}"
    }

    private static func historyDoneText(days: Int, analyzed: Int) -> String {
        "{\"t\":\"historyDone\",\"days\":\(PeerJSON.count(days)),\"analyzed\":\(PeerJSON.count(analyzed))}"
    }

    private static func acceptedModel(_ text: String) -> String? {
        guard text.utf8.count <= RemoteLimits.modelBytes, RemoteText.model.allows(text) else { return nil }
        return text
    }

    private static func acceptableFact(_ fact: UnpricedFact) -> Bool {
        guard fact.requests > 0, acceptedModel(fact.model) != nil else { return false }
        guard let provider = fact.provider else { return true }
        return provider.utf8.count <= RemoteLimits.providerBytes && RemoteText.model.allows(provider)
    }

    private static func acceptableMode(_ mode: ExecutionModeUsage) -> Bool {
        guard acceptedModel(mode.model) != nil else { return false }
        let attribution = mode.attribution
        guard ExecutionModeFact.isIdentifier(attribution.mode, limit: 64),
              ExecutionModeFact.isIdentifier(attribution.evidence, limit: 64) else { return false }
        if let provider = attribution.provider, !ExecutionModeFact.isIdentifier(provider, limit: 32) { return false }
        return true
    }

    /// `ModeKey` order: model, kind, mode, evidence, then provider (none first), all as UTF-8 bytes.
    private static func modePrecedes(_ lhs: ExecutionModeUsage, _ rhs: ExecutionModeUsage) -> Bool {
        if lhs.model != rhs.model { return lhs.model.utf8.lexicographicallyPrecedes(rhs.model.utf8) }
        let leftKind = ExecutionModeKind.allCases.firstIndex(of: lhs.attribution.kind) ?? 0
        let rightKind = ExecutionModeKind.allCases.firstIndex(of: rhs.attribution.kind) ?? 0
        if leftKind != rightKind { return leftKind < rightKind }
        if lhs.attribution.mode != rhs.attribution.mode {
            return lhs.attribution.mode.utf8.lexicographicallyPrecedes(rhs.attribution.mode.utf8)
        }
        if lhs.attribution.evidence != rhs.attribution.evidence {
            return lhs.attribution.evidence.utf8.lexicographicallyPrecedes(rhs.attribution.evidence.utf8)
        }
        switch (lhs.attribution.provider, rhs.attribution.provider) {
        case (nil, nil): return false
        case (nil, _?): return true
        case (_?, nil): return false
        case (let left?, let right?):
            return left != right && left.utf8.lexicographicallyPrecedes(right.utf8)
        }
    }
}
