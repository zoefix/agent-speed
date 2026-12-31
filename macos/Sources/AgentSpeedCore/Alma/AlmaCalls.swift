import Foundation

/// The providers of one Alma database by id: their types, and which of them are other agents (METRICS 4.25).
struct AlmaProviders: Equatable, Sendable {
    private static let agentProtocol = "acp"

    var types: [String: String] = [:]

    /// Turns that another agent runs over the Agent Client Protocol: its own source reads its transcripts.
    func isOtherAgent(_ id: String?) -> Bool {
        guard let id else { return false }
        return id == Self.agentProtocol || id.hasSuffix("-" + Self.agentProtocol) || types[id] == Self.agentProtocol
    }

    func kind(of id: String?) -> String? { id.flatMap { MinimaxPaths.trimmed(types[$0]) } }
}

/// The rules of METRICS 4.25 *Calls* that need no database.
enum AlmaCalls {
    static let keyPrefix = "alma:"
    /// Stands for the thread in the agent id of a call without one. No agent has this id.
    static let background = "background"
    /// The project of a chat without one; never the thread's title.
    static let noProject = "Alma"

    /// False for a call without a thread, which counts in totals but in no agent count.
    static func hasAgent(_ record: ResponseRecord) -> Bool { !record.agentId.hasSuffix("#" + background) }

    /// `<provider id>:<model id>`, where a plugin's provider id has three parts of its own; any other value is the model.
    static func split(_ raw: String?) -> (model: String?, providerId: String?) {
        guard let value = MinimaxPaths.trimmed(raw) else { return (nil, nil) }
        let parts = value.unicodeScalars.split(separator: ":", omittingEmptySubsequences: false).map { String($0) }
        let cut = parts[0] == "plugin" && parts.count > 1 ? 3 : 1
        guard parts.count > cut else { return (value, nil) }
        let provider = parts[..<cut].joined(separator: ":")
        let model = parts[cut...].joined(separator: ":")
        guard !provider.isEmpty, !model.isEmpty else { return (value, nil) }
        return (model, provider)
    }

    /// An op's model and provider: a sub-agent's are the bare model id and the AI SDK's name of the provider.
    static func model(of op: AlmaDatabase.Op, providers: AlmaProviders) -> (model: String?, provider: String?) {
        let kind = providers.kind(of: op.providerId)
        guard op.isSubagent else { return (split(op.model).model, kind) }
        return (MinimaxPaths.trimmed(op.model), kind ?? MinimaxPaths.trimmed(op.providerId))
    }

    /// The input includes both caches, except in rows of old versions, where they are added.
    static func usage(_ counts: AlmaDatabase.Counts) -> TokenUsage {
        let caches = TokenCount.sum(counts.cached, counts.cacheWrite)
        let input = caches > counts.input ? TokenCount.sum(counts.input, counts.cached, counts.cacheWrite) : counts.input
        let cached = min(counts.cached, input)
        return TokenUsage(input: input, cachedInput: cached, cacheWriteInput: min(counts.cacheWrite, input - cached),
                          output: counts.output, reasoning: min(counts.reasoning, counts.output))
    }

    /// A finished request; nil without a valid time or without tokens. Only a request that called no tool has a start:
    /// the interval of the others includes the run time of their tools.
    static func record(of step: AlmaDatabase.Step, op: AlmaDatabase.Op, path: String,
                       providers: AlmaProviders) -> ResponseRecord? {
        guard let end = step.createdMs else { return nil }
        var start: Int64?
        if step.type == "call_llm", let duration = step.durationMs, duration > 0 {
            let (value, overflow) = end.subtractingReportingOverflow(duration)
            start = overflow ? .min : value
        }
        let (model, provider) = Self.model(of: op, providers: providers)
        return record(id: step.id, agentId: path + "#" + op.agent, counts: step.counts, start: start, end: end, model: model,
                      provider: provider)
    }

    /// The call of an aux or usage row.
    static func record(of row: AlmaDatabase.UsageRow, path: String, providers: AlmaProviders) -> ResponseRecord? {
        guard let end = row.timeMs else { return nil }
        let (model, providerId) = split(row.model)
        return record(id: row.id, agentId: path + "#" + (row.thread ?? background), counts: row.counts, start: nil, end: end,
                      model: model, provider: providers.kind(of: providerId))
    }

    /// What an op's totals have beyond its step rows, whose others Alma has deleted (METRICS 4.25 *History*).
    static func deletedSteps(of op: AlmaDatabase.Op, steps: [AlmaDatabase.Step], path: String,
                             providers: AlmaProviders) -> ResponseRecord? {
        guard op.stepCount > steps.count, let end = op.endedMs else { return nil }
        var held = AlmaDatabase.Counts()
        for step in steps { held.add(step.counts) }
        let (model, provider) = Self.model(of: op, providers: providers)
        return record(id: op.id, agentId: path + "#" + op.agent, counts: op.counts.remainder(after: held), start: nil, end: end,
                      model: model, provider: provider, requests: op.stepCount - steps.count)
    }

    private static func record(id: String, agentId: String, counts: AlmaDatabase.Counts, start: Int64?, end: Int64,
                               model: String?, provider: String?, requests: Int = 1) -> ResponseRecord? {
        let usage = Self.usage(counts)
        guard usage.total > 0 else { return nil }
        return ResponseRecord(key: keyPrefix + id, source: .alma, agentId: agentId, model: model, startMs: start, endMs: end,
                              usage: usage, provider: provider, requestCount: requests)
    }
}
