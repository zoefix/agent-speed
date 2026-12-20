import Foundation

/// Relay → app lines (REMOTE 5.2) that `RelayLineDecoder` accepts. No cost, no transcript text, no salt.
enum PeerOutbound {
    static let outputLimit = RemoteLineFramer.maxLineBytes
    static let tokenCeiling: Int64 = 1_000_000_000_000
    static let parentsBudget = outputLimit - (64 << 10)

    static func hello(version: String, arch: String, nowMs: Int64) -> Data? {
        let version = model(version, max: 64) ?? "0.0.0"
        let arch = model(arch, max: 32) ?? "unknown"
        guard RemoteFields.isTime(nowMs) else { return nil }
        return PeerJSON.line("{\"t\":\"hello\",\"protocol\":\(RemoteProtocol.version),\"version\":\(PeerJSON.quoted(version)),"
            + "\"arch\":\(PeerJSON.quoted(arch)),\"now\":\(nowMs)}")
    }

    static func progress(_ value: Double) -> Data? {
        PeerJSON.line("{\"t\":\"progress\",\"value\":\(PeerJSON.number(min(1, max(0, value))))}")
    }

    static func ready() -> Data? { PeerJSON.line("{\"t\":\"ready\"}") }

    static func clock(id: Int64, nowMs: Int64) -> Data? {
        guard RemoteFields.isTime(nowMs) else { return nil }
        return PeerJSON.line("{\"t\":\"clock\",\"id\":\(id),\"now\":\(nowMs)}")
    }

    static func error(code: String, detail: String) -> Data? {
        let text = String(detail.prefix(RemoteLimits.errorDetailCharacters))
        return PeerJSON.line("{\"t\":\"error\",\"code\":\(PeerJSON.quoted(code)),\"detail\":\(PeerJSON.quoted(text))}")
    }

    static func agent(_ agent: PeerAgent) -> Data? {
        guard let id = identifier(agent.id, max: RemoteLimits.agentIdBytes) else { return nil }
        let actions = agent.actions.filter(sendable).suffix(RemoteLimits.actionsPerAgent)
        let body = "{\"id\":\(PeerJSON.quoted(id)),\"source\":\(PeerJSON.quoted(agent.source.rawValue)),"
            + "\"project\":\(PeerJSON.optionalQuoted(identifier(agent.project, max: RemoteLimits.projectBytes))),"
            + "\"cwd\":\(PeerJSON.optionalQuoted(identifier(agent.cwdPath, max: RemoteLimits.cwdBytes))),"
            + "\"model\":\(PeerJSON.optionalQuoted(model(agent.model, max: RemoteLimits.modelBytes))),"
            + "\"subagent\":\(agent.isSubagent),\"phase\":\(PeerJSON.quoted(agent.phase.rawValue)),"
            + "\"inFlightStartMs\":\(time(agent.inFlightStartMs)),\"lastLineMs\":\(time(agent.lastLineMs)),"
            + "\"modes\":\(modes(agent.modes)),\"sessionModes\":\(modes(agent.sessionModes)),"
            + "\"configuredModes\":\(modes(agent.configuredModes)),\"actions\":["
            + actions.map(action).joined(separator: ",") + "]}"
        return PeerJSON.line("{\"t\":\"agent\",\"a\":\(body)}")
    }

    static func agentRemoved(id: String) -> Data? {
        guard let id = identifier(id, max: RemoteLimits.agentIdBytes) else { return nil }
        return PeerJSON.line("{\"t\":\"agentRemoved\",\"id\":\(PeerJSON.quoted(id))}")
    }

    static func parents(_ links: [(String, String)]) -> Data? {
        var kept: [(String, String)] = []
        var bytes = 0
        for (child, parent) in links {
            guard let child = identifier(child, max: RemoteLimits.agentIdBytes),
                  let parent = identifier(parent, max: RemoteLimits.agentIdBytes) else { continue }
            let cost = child.utf8.count + parent.utf8.count + 8
            if bytes + cost > parentsBudget { continue }
            bytes += cost
            kept.append((child, parent))
        }
        let body = kept.map { PeerJSON.quoted($0.0) + ":" + PeerJSON.quoted($0.1) }.joined(separator: ",")
        return PeerJSON.line("{\"t\":\"parents\",\"links\":{\(body)}}")
    }

    static func response(_ response: PeerResponse, completion: Bool) -> Data? {
        let record = response.record
        guard let key = identifier(record.key, max: RemoteLimits.keyBytes),
              let agent = identifier(record.agentId, max: RemoteLimits.agentIdBytes),
              RemoteFields.isTime(record.endMs) else { return nil }
        let project = identifier(response.project, max: RemoteLimits.projectBytes) ?? ""
        let usage = record.usage
        let body = "{\"key\":\(PeerJSON.quoted(key)),\"source\":\(PeerJSON.quoted(record.source.rawValue)),"
            + "\"agent\":\(PeerJSON.quoted(agent)),"
            + "\"model\":\(PeerJSON.optionalQuoted(model(record.model, max: RemoteLimits.modelBytes))),"
            + "\"startMs\":\(time(record.startMs)),\"endMs\":\(record.endMs),\"firstMs\":\(time(record.firstMs)),"
            + "\"input\":\(tokens(usage.input)),\"cachedInput\":\(tokens(usage.cachedInput)),"
            + "\"cacheWriteInput\":\(tokens(usage.cacheWriteInput)),\"cacheWrite1hInput\":\(tokens(usage.cacheWrite1hInput)),"
            + "\"output\":\(tokens(usage.output)),\"reasoning\":\(tokens(usage.reasoning)),"
            + "\"requestCount\":\(min(100_000, max(1, record.requestCount))),\"modes\":\(modes(record.modes)),"
            + "\"final\":\(record.isFinal),"
            + "\"provider\":\(PeerJSON.optionalQuoted(model(record.provider, max: RemoteLimits.providerBytes))),"
            + "\"fast\":\(record.fast)}"
        return PeerJSON.line("{\"t\":\"response\",\"r\":\(body),\"completion\":\(completion),\"project\":\(PeerJSON.quoted(project))}")
    }

    static func tool(agentId: String, source: SourceKind, action: PeerToolAction) -> Data? {
        guard let agent = identifier(agentId, max: RemoteLimits.agentIdBytes), sendable(action),
              let result = action.resultMs, RemoteFields.isTime(result) else { return nil }
        return PeerJSON.line("{\"t\":\"tool\",\"agent\":\(PeerJSON.quoted(agent)),\"source\":\(PeerJSON.quoted(source.rawValue)),"
            + "\"callMs\":\(action.callMs),\"resultMs\":\(result),\"failed\":\(optionalBool(action.failed)),"
            + "\"model\":\(PeerJSON.optionalQuoted(model(action.model, max: RemoteLimits.modelBytes))),\"seeded\":\(action.seeded)}")
    }

    static func status(sources: [PeerSourceState], malformed: Int, unreadable: Int, partialHistory: Bool) -> Data? {
        let rows = sources.map { state in
            "{\"source\":\(PeerJSON.quoted(state.source.rawValue)),\"available\":\(state.available),"
                + "\"sessions\":\(PeerJSON.count(state.sessions)),\"unsupported\":\(state.unsupported),"
                + "\"configuredModes\":\(modes(state.configuredModes))}"
        }.joined(separator: ",")
        return PeerJSON.line("{\"t\":\"status\",\"sources\":[\(rows)],\"malformed\":\(PeerJSON.count(malformed)),"
            + "\"unreadable\":\(PeerJSON.count(unreadable)),\"partialHistory\":\(partialHistory)}")
    }

    static func links(from parents: [String: String], lastLine: [String: Int64]) -> [(String, String)] {
        var pairs = parents.map { ($0.key, $0.value) }
        let estimate = pairs.reduce(0) { $0 + $1.0.utf8.count + $1.1.utf8.count + 8 }
        if estimate > parentsBudget {
            pairs.sort { lastLine[$0.0] ?? 0 > lastLine[$1.0] ?? 0 }
        } else {
            pairs.sort { $0.0.utf8.lexicographicallyPrecedes($1.0.utf8) }
        }
        return pairs
    }

    private static func action(_ action: PeerToolAction) -> String {
        "{\"tool\":\(PeerJSON.quoted(truncated(action.tool, max: RemoteLimits.toolBytes))),"
            + "\"digest\":\(PeerJSON.quoted(action.digestHex)),\"callMs\":\(action.callMs),"
            + "\"resultMs\":\(time(action.resultMs)),\"failed\":\(optionalBool(action.failed)),"
            + "\"model\":\(PeerJSON.optionalQuoted(model(action.model, max: RemoteLimits.modelBytes))),"
            + "\"seeded\":\(action.seeded)}"
    }

    private static func modes(_ modes: ExecutionModes) -> String {
        let facts = modes.facts.prefix(RemoteLimits.factsPerModeList).map { fact in
            "{\"kind\":\(PeerJSON.quoted(fact.kind.rawValue)),\"value\":\(PeerJSON.quoted(fact.value)),"
                + "\"rawValue\":\(PeerJSON.quoted(fact.rawValue)),\"evidence\":\(PeerJSON.quoted(fact.evidence.rawValue)),"
                + "\"provider\":\(PeerJSON.optionalQuoted(fact.provider)),\"scope\":\(PeerJSON.quoted(fact.scope.rawValue))}"
        }
        return "[" + facts.joined(separator: ",") + "]"
    }

    private static func sendable(_ action: PeerToolAction) -> Bool {
        RemoteFields.isTime(action.callMs) && action.digestHex.utf8.count == 16
            && action.digestHex.utf8.allSatisfy { (0x30...0x39).contains($0) || (0x61...0x66).contains($0) }
            && !truncated(action.tool, max: RemoteLimits.toolBytes).isEmpty
    }

    private static func tokens(_ value: Int) -> String {
        String(min(max(Int64(value), 0), tokenCeiling))
    }

    private static func time(_ value: Int64?) -> String {
        guard let value, RemoteFields.isTime(value) else { return "null" }
        return String(value)
    }

    private static func optionalBool(_ value: Bool?) -> String {
        value.map { $0 ? "true" : "false" } ?? "null"
    }

    static func identifier(_ text: String?, max: Int) -> String? {
        guard let text, text.utf8.count <= max, RemoteText.identifier.allows(text) else { return nil }
        return text
    }

    private static func model(_ text: String?, max: Int) -> String? {
        guard let text, !text.isEmpty, text.utf8.count <= max, RemoteText.model.allows(text) else { return nil }
        return text
    }

    private static func truncated(_ text: String, max: Int) -> String {
        let bytes = Array(text.utf8)
        guard bytes.count > max else { return text }
        var end = max
        while end > 0, bytes[end] & 0xC0 == 0x80 { end -= 1 }
        return String(decoding: bytes.prefix(end), as: UTF8.self)
    }
}
