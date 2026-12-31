import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Peer session")
struct PeerSessionTests {
    let now: Int64 = 1_780_000_000_000
    let host = "8C0D6B0A-1111-4222-8333-944455556666"

    func session() -> PeerSession {
        PeerSession(identity: PeerIdentity(version: "1.2.3", arch: "aarch64"))
    }

    func startLine(sources: String = "\"codex\"", protocolVersion: Int = 1, quota: String? = nil) -> Data {
        let quotaText = quota.map { ",\"quota\":\($0)" } ?? ""
        let text = "{\"t\":\"start\",\"protocol\":\(protocolVersion),\"todayStartMs\":\(now - 3_600_000),"
            + "\"sources\":[\(sources)],\"zone\":{\"id\":\"UTC\",\"tzif\":\"\"},\"prices\":{}\(quotaText)}\n"
        return Data(text.utf8)
    }

    func messages(_ turn: PeerTurn) -> [RelayMessage] {
        turn.lines.compactMap { data in
            var line = data
            if line.last == 0x0A { line.removeLast() }
            guard case .message(let message) = RelayLineDecoder(hostId: host).decode(line) else { return nil }
            return message
        }
    }

    func decodedCount(_ turn: PeerTurn) -> Int {
        turn.lines.filter { data in
            var line = data
            if line.last == 0x0A { line.removeLast() }
            if case .message = RelayLineDecoder(hostId: host).decode(line) { return true }
            return false
        }.count
    }

    func agent(id: String = "/Users/test-user/.codex/sessions/a.jsonl", host: String = RemoteHost.localId,
               phase: AgentPhase = .idle, source: SourceKind = .codex) -> PeerAgent {
        var agent = PeerAgent(id: id, host: host, source: source, project: "proj", cwdPath: "/Users/test-user/proj",
                               model: "gpt-5", phase: phase, lastLineMs: now)
        if let fact = ExecutionModeFact(kind: .serviceTier, rawValue: "priority", evidence: .recorded,
                                         provider: "openai", scope: .request) {
            agent.modes = ExecutionModes([fact])
        }
        agent.actions = [PeerToolAction(tool: "shell", digestHex: "0123456789abcdef", callMs: now - 1_000,
                                         resultMs: now - 500, failed: false, seeded: true)]
        return agent
    }

    func response(key: String = "resp_1", host: String = RemoteHost.localId, endMs: Int64? = nil) -> PeerResponse {
        PeerResponse(record: ResponseRecord(key: key, source: .codex, agentId: "/Users/test-user/.codex/sessions/a.jsonl",
                                             model: "gpt-5", startMs: (endMs ?? now) - 2_000, endMs: endMs ?? now,
                                             usage: TokenUsage(input: 10, output: 4), host: host), project: "proj")
    }

    func frame(_ agents: [PeerAgent], responses: [PeerResponse] = [], parents: [String: String] = [:]) -> PeerLiveFrame {
        PeerLiveFrame(nowMs: now, agents: agents, parents: parents, responses: responses,
                      sources: [PeerSourceState(source: .codex, enabled: true, available: true, sessions: 2,
                                                unsupported: false)])
    }

    @Test func pingBeforeStartIsOnlyAClock() {
        var peer = session()
        let turn = peer.receive(Data("{\"t\":\"ping\",\"id\":7}\n".utf8), nowMs: now)
        #expect(messages(turn) == [.clock(id: 7, nowMs: now)])
        #expect(!turn.closed)
    }

    @Test func emptySourcesStillHelloImmediately() {
        var peer = session()
        let turn = peer.receive(startLine(sources: ""), nowMs: now)
        #expect(messages(turn).first == .hello(RelayHello(protocolVersion: 1, version: "1.2.3", arch: "aarch64", nowMs: now)))
        #expect(!turn.closed)
    }

    @Test func otherProtocolIsHelloThenBadStart() {
        var peer = session()
        let turn = peer.receive(startLine(protocolVersion: 2), nowMs: now)
        let decoded = messages(turn)
        #expect(decoded.first == .hello(RelayHello(protocolVersion: 1, version: "1.2.3", arch: "aarch64", nowMs: now)))
        #expect(decoded.contains(.error(RelayError(code: .badStart, detail: "unsupported protocol"))))
        #expect(turn.reason == .badStart && turn.closed)
    }

    @Test func seedIsLocalOnlyAndDecodes() throws {
        var peer = session()
        let local = agent()
        let remote = agent(id: "ssh://OTHER/a.jsonl", host: "OTHER")
        let parented = frame([local, remote], responses: [response(), response(key: "remote", host: "OTHER"),
                                                           response(key: "old", endMs: now - 2 * 3_600_000)],
                              parents: [local.id: "/Users/test-user/.codex/sessions/p.jsonl", remote.id: "ssh://OTHER/p"])
        _ = peer.note(parented, nowMs: now)
        let turn = peer.receive(startLine(), nowMs: now)
        #expect(decodedCount(turn) == turn.lines.count)
        let decoded = messages(turn)
        #expect(decoded.first == .hello(RelayHello(protocolVersion: 1, version: "1.2.3", arch: "aarch64", nowMs: now)))
        let agents = decoded.compactMap { if case .agent(let agent) = $0 { return agent } else { return nil } }
        #expect(agents.count == 1)
        #expect(agents[0].relayId == local.id)
        #expect(agents[0].project == "proj")
        #expect(agents[0].modes.facts.first?.value == "fast")
        let responses = decoded.compactMap { if case .response(let response) = $0 { return response } else { return nil } }
        #expect(responses.map(\.record.key) == ["resp_1"])
        #expect(responses[0].isCompletion)
        #expect(responses[0].record.costMicroUsd == nil)
        #expect(decoded.contains(.ready))
        guard case .parents(let links) = decoded.first(where: { if case .parents = $0 { return true }; return false }) else {
            Issue.record("missing parents")
            return
        }
        #expect(links["ssh://\(host)/" + local.id] == "ssh://\(host)/" + "/Users/test-user/.codex/sessions/p.jsonl")
        guard case .status(let status) = decoded.last else {
            Issue.record("missing status")
            return
        }
        #expect(status.sources == [RemoteSourceState(source: .codex, available: true, sessions: 2, unsupported: false,
                                                     configuredModes: .empty)])
        let again = peer.note(parented, nowMs: now + 1_000)
        #expect(again.lines.isEmpty)
    }

    @Test func agentChangesAreThrottledAndTheLastStateIsSent() {
        var peer = session()
        _ = peer.receive(startLine(), nowMs: now)
        let first = peer.note(frame([agent(phase: .idle)]), nowMs: now)
        #expect(messages(first).contains { if case .agent = $0 { return true }; return false })
        let soon = peer.note(frame([agent(phase: .generating)]), nowMs: now + 100)
        #expect(!messages(soon).contains { if case .agent = $0 { return true }; return false })
        let later = peer.tick(nowMs: now + 250)
        let agents = messages(later).compactMap { if case .agent(let agent) = $0 { return agent } else { return nil } }
        #expect(agents.first?.phase == .generating)
    }

    @Test func toolsWaitForWatchAndAreNotBackfilled() {
        var peer = session()
        var live = agent()
        live.actions = [PeerToolAction(tool: "shell", digestHex: "0123456789abcdef", callMs: now, resultMs: now + 10,
                                        failed: false, seeded: false)]
        _ = peer.receive(startLine(), nowMs: now)
        let seeded = peer.note(frame([live]), nowMs: now)
        #expect(!messages(seeded).contains { if case .tool = $0 { return true }; return false })
        _ = peer.receive(Data("{\"t\":\"watch\",\"on\":true}\n".utf8), nowMs: now + 1)
        let quiet = peer.note(frame([live]), nowMs: now + 2)
        #expect(quiet.lines.isEmpty)
        live.actions.append(PeerToolAction(tool: "read", digestHex: "abcdef0123456789", callMs: now + 20,
                                            resultMs: now + 30, failed: nil, seeded: false))
        let turned = peer.note(frame([live]), nowMs: now + 40)
        let tools = messages(turned).compactMap { if case .tool(let tool) = $0 { return tool } else { return nil } }
        #expect(tools.count == 1)
        #expect(tools[0].completion.callMs == now + 20)
    }

    @Test func removedAgentAndSplitStart() {
        var peer = session()
        let line = startLine()
        let split = line.prefix(12)
        #expect(peer.receive(Data(split), nowMs: now).lines.isEmpty)
        let hello = peer.receive(Data(line.dropFirst(12)), nowMs: now)
        #expect(messages(hello).first?.isHello == true)
        let gone = peer.note(frame([agent()]), nowMs: now)
        #expect(messages(gone).contains { if case .ready = $0 { return true }; return false })
        let removed = peer.note(frame([]), nowMs: now + 1_000)
        #expect(messages(removed).contains(.agentRemoved(id: "ssh://\(host)/" + "/Users/test-user/.codex/sessions/a.jsonl")))
    }

    @Test func startTimeoutAndSilence() {
        var peer = session()
        #expect(peer.tick(nowMs: now).lines.isEmpty)
        let timed = peer.tick(nowMs: now + PeerLimits.startTimeoutMs)
        #expect(timed.reason == .badStart)
        var live = session()
        _ = live.receive(startLine(), nowMs: now)
        let quiet = live.tick(nowMs: now + PeerLimits.inputSilenceMs)
        #expect(messages(quiet).contains(.error(RelayError(code: .other("silence"), detail: "no line from the app in time"))))
    }

    @Test func historyUsesTheLocalEncoderAndDropsSalt() throws {
        var peer = session()
        let day = DailyUsage(day: "2026-11-03", source: .codex, totals: TokenTotals(requests: 1, output: 4),
                              measuredOutput: 4, measuredMs: 1_000, unfinalized: 0, agents: 1, peak: nil,
                              models: [ModelUsage(model: "gpt-5", requests: 1, output: 4, measuredOutput: 4, measuredMs: 1_000)])
        let remote = DailyUsage(day: "2026-11-03", source: .codex, totals: TokenTotals(requests: 9, output: 9),
                                 measuredOutput: 0, measuredMs: 0, unfinalized: 0, agents: 1, peak: nil, models: [],
                                 host: "OTHER")
        peer.noteHistory(PeerLocalHistory(days: [day, remote], perf: [], analyzed: 3))
        let salt = String(repeating: "ab", count: 32)
        let quota = "{\"sources\":[\"codex\"],\"network\":true,\"grokLive\":false,\"claudeBridge\":false,\"salt\":\"\(salt)\"}"
        var bytes = startLine(quota: quota)
        bytes.append(Data("{\"t\":\"history\",\"digests\":{}}\n".utf8))
        let turn = peer.receive(bytes, nowMs: now)
        let decoded = messages(turn)
        #expect(decoded.contains(.historyDone(days: 1, analyzed: 3)))
        let days = decoded.compactMap { if case .historyDay(let day) = $0 { return day } else { return nil } }
        #expect(days.count == 1 && days[0].day == "2026-11-03")
        let poisoned = Data("{\"t\":\"historyDone\",\"days\":0,\"analyzed\":0,\"salt\":\"\(salt)\"}\n".utf8)
        let accepted = peer.acceptSupplementLines([poisoned, Data("{\"t\":\"historyDone\",\"days\":1,\"analyzed\":2}\n".utf8)])
        #expect(messages(accepted) == [.historyDone(days: 1, analyzed: 2)])
    }

    @Test func inputClosedAndSecondStart() {
        var peer = session()
        _ = peer.receive(startLine(), nowMs: now)
        let again = peer.receive(startLine(), nowMs: now + 1)
        #expect(again.lines.isEmpty)
        let closed = peer.inputClosed()
        #expect(closed.reason == .inputClosed && closed.lines.isEmpty)
    }

    @Test func receiveLineFeedsOneClient() {
        var hub = PeerConnections(identity: PeerIdentity(version: "1.2.3", arch: "aarch64"))
        let id = PeerSocketClientID(rawValue: 1)
        hub.opened(id, nowMs: now)
        let bytes = hub.line(id, Data(startLine(sources: "").dropLast()), nowMs: now)
        let text = bytes.map { String(decoding: $0, as: UTF8.self) } ?? ""
        #expect(text.contains("\"t\":\"hello\""))
        #expect(PeerSocketServer.shouldListen(networkEnabled: false, sharingEnabled: true) == false)
        #expect(PeerSocketServer.shouldListen(networkEnabled: true, sharingEnabled: true))
    }
}

extension RelayMessage {
    var isHello: Bool {
        if case .hello = self { return true }
        return false
    }
}
