import Foundation
import Testing
@testable import AgentSpeedCore

struct PeerEndToEndTests {
    @Test func darwinPeerSharesOnlyLocalDataAndReconnects() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let clock = ManualScheduling(start: Date())
        let now = Clock.milliseconds(clock.now)
        let identity = PeerIdentity(version: "1.2.3", arch: PeerIdentity.machineArch)
        let server = PeerProvider(identity: identity)
        defer { server.stop() }

        let host = RemoteHost(id: RemoteConnectionHarness.hostId, destination: "peer-test", relayFolder: "~/fixture-relay")
        let transport = LocalPeerSSH(home: home.path, probe: try #require(RemoteCommand.probe(folder: host.effectiveRelayFolder)))
        let environment = RemoteEnvironment(transport: transport, relays: RemoteRelayBundle(directory: nil, version: "1.2.3"),
                                            scheduling: clock, timeZone: { TimeZone(secondsFromGMT: 0)! }, processEnvironment: [:])
        let quota = RemoteQuotaConfig(sources: [.claudeDesktop], network: true, grokLive: false, claudeBridge: false)
        let prices = try #require(RemotePriceTableJSON(Data(#"{"schema":3}"#.utf8)))
        let events = RemoteEventLog()
        let client = RemoteConnection(host: host, settings: RemoteSessionSettings(sources: [.codex], prices: prices, quota: quota),
                                      environment: environment, eventQueue: events.queue, onEvent: events.handler)
        defer { client.stop() }

        let local = PeerAgent(id: "/fixture/local.jsonl", host: RemoteHost.localId, source: .codex,
                              project: "test", phase: .idle, lastLineMs: now)
        let imported = PeerAgent(id: "ssh://other/fixture/remote.jsonl", host: "other", source: .codex,
                                 project: "test", phase: .idle, lastLineMs: now)
        let seeded = response("seed", agent: local, endMs: now)
        let foreign = response("foreign", agent: imported, endMs: now)
        let day = "2026-05-27"
        let historySample = PeerLocalHistory(days: [history(day, host: RemoteHost.localId), history("2026-05-26", host: "other")],
                                             perf: [], analyzed: 2)
        server.noteHistory(historySample)
        server.noteQuota([PeerQuotaReading(snapshot: QuotaSnapshot(source: .claudeDesktop, observedMs: now, windows: [
            QuotaWindow(kind: .fiveHour, usedPercent: 23.5, resetsAtMs: now + 3_600_000),
        ]), running: true, signedIn: true)])
        server.note(PeerLiveFrame(nowMs: now, agents: [local, imported], responses: [seeded, foreign]))
        try await start(server, at: home.socketPath)
        client.start()

        let first = try await waitForEvent(in: events, "first ready/historyDue") { if case .historyDue = $0.kind { true } else { false } }
        client.requestHistory(digests: [:])
        _ = try await waitForEvent(in: events, "first historyDone") {
            if case .message(.historyDone, _) = $0.kind { return $0.connection == first.connection }
            return false
        }
        let initial = events.messages
        if case .hello(let hello) = initial.first?.0 {
            #expect(hello.protocolVersion == RemoteProtocol.version && hello.version == identity.version && hello.arch == identity.arch)
        } else {
            Issue.record("Expected hello as the first peer message")
        }
        #expect(initial.contains { $0.0 == .ready && $0.1 })
        #expect(events.lastStatus?.status == .connected)
        #expect(initial.compactMap { if case .agent(let agent) = $0.0 { agent.id } else { nil } } == ["ssh://\(host.id)/\(local.id)"])
        let seededResponses = initial.compactMap { message, isSeeded in
            if case .response(let response) = message, isSeeded { return response }
            return nil
        }
        #expect(seededResponses.map(\.record.key) == ["seed"])
        let importedResponse = try #require(seededResponses.first)
        #expect(importedResponse.record.host == host.id)
        #expect(initial.contains { $0.0 == .historyDone(days: 1, analyzed: 2) })
        let days = initial.compactMap { if case .historyDay(let day) = $0.0 { day } else { nil } }
        #expect(days.map(\.day) == [day])
        let firstDay = try #require(days.first)
        #expect(firstDay.aggregate.output == 7)
        let quotas = initial.compactMap { if case .quota(let quota) = $0.0 { quota } else { nil } }
        #expect(quotas.count == 1)
        let reading = try #require(quotas.first)
        #expect(reading.hostId == host.id && reading.snapshot.source == .claudeDesktop && reading.running && reading.signedIn)
        #expect(reading.snapshot.windows.map(\.usedPercent) == [23.5])

        // The settings probe opens a second nc stream. It must finish without closing the live stream.
        let results = StateBox<RemoteTestOutcome>()
        let probe = RemoteConnectionTest.start(host, environment: environment, queue: events.queue) { results.set($0) }
        defer { probe.cancel() }
        let outcome = try await results.wait(until: { _ in true })
        guard case .supported(let system, _) = outcome else {
            Issue.record("Peer probe failed: \(outcome)")
            return
        }
        #expect(system.hasPrefix("Darwin "))

        // Feed an actual imported record back alongside a local live completion.
        let liveMs = Clock.milliseconds(Date())
        let live = response("live", agent: local, endMs: liveMs)
        let latest = PeerLiveFrame(nowMs: liveMs, agents: [local, imported], responses: [seeded, live,
            PeerResponse(record: importedResponse.record, project: "test"), foreign,
        ])
        server.note(latest)
        client.updateQuota(.off)
        _ = try await waitForEvent(in: events, "live quota removal") {
            if case .message(.quotaRemoved(hostId: host.id, source: .claudeDesktop), seeded: false) = $0.kind { return true }
            return false
        }
        let liveResponses = events.messages.dropFirst(initial.count).compactMap { message, isSeeded in
            if case .response(let response) = message, !isSeeded { return response }
            return nil
        }
        #expect(liveResponses.map(\.record.key) == ["live"])
        #expect(liveResponses.first?.record.usage.output == 7)
        #expect(liveResponses.first?.isCompletion == true)

        server.stop()
        _ = try await waitForEvent(in: events, "connected nc exits cleanly on socket close") {
            if case .status(let state) = $0.kind { return state.status == .exited(status: 0) }
            return false
        }
        client.retryNow()
        let missing = try await waitForEvent(in: events, "missing socket reports sharingOff") {
            if case .status(let state) = $0.kind { return state.status == .sharingOff }
            return false
        }
        #expect(missing.connection != first.connection)

        let restarted = PeerProvider(identity: identity)
        defer { restarted.stop() }
        restarted.noteHistory(historySample)
        restarted.note(latest)
        try await start(restarted, at: home.socketPath)
        client.retryNow()
        let reconnected = try await waitForEvent(in: events, "new ready/historyDue after restart") {
            if case .historyDue = $0.kind { return $0.connection > missing.connection }
            return false
        }
        client.requestHistory(digests: [firstDay.digestKey: firstDay.digest])
        _ = try await waitForEvent(in: events, "historyDone after reconnect") {
            if case .message(.historyDone, _) = $0.kind { return $0.connection == reconnected.connection }
            return false
        }
        let fresh = events.events.filter { $0.connection == reconnected.connection }.compactMap { event in
            if case .message(let message, let seeded) = event.kind { return (message, seeded) }
            return nil
        }
        #expect(fresh.first?.0.isHello == true)
        #expect(fresh.compactMap { if case .agent(let agent) = $0.0 { agent.relayId } else { nil } } == [local.id])
        let keys = fresh.compactMap { if case .response(let response) = $0.0, $0.1 { response.record.key } else { nil } }
        #expect(keys.sorted() == ["live", "seed"])
        #expect(fresh.contains { $0.0 == .historyDone(days: 0, analyzed: 2) })
        #expect(!fresh.contains { if case .historyDay = $0.0 { true } else { false } })
    }

    private func start(_ provider: PeerProvider, at path: String) async throws {
        let statuses = StateBox<PeerSocketStatus>()
        provider.start(at: path) { statuses.set($0) }
        let status = try await statuses.wait(until: { $0.state != .stopped })
        try #require(status.state == .listening, "\(status)")
    }

    private func response(_ key: String, agent: PeerAgent, endMs: Int64) -> PeerResponse {
        PeerResponse(record: ResponseRecord(key: key, source: agent.source, agentId: agent.id, model: "gpt-5",
                                             startMs: endMs - 500, endMs: endMs,
                                             usage: TokenUsage(input: 10, output: 7), host: agent.host), project: agent.project ?? "")
    }

    private func history(_ day: String, host: String) -> DailyUsage {
        DailyUsage(day: day, source: .codex, totals: TokenTotals(requests: 1, output: 7), measuredOutput: 7,
                   measuredMs: 500, unfinalized: 0, agents: 1, peak: nil, models: [], host: host)
    }

    private func waitForEvent(in log: RemoteEventLog, _ label: String, sourceLocation: SourceLocation = #_sourceLocation,
                              matching: (RemoteHostEvent) -> Bool) async throws -> RemoteHostEvent {
        let deadline = ContinuousClock.now + .seconds(5)
        while ContinuousClock.now < deadline {
            if let event = log.events.first(where: matching) { return event }
            try await Task.sleep(for: .milliseconds(15))
        }
        let event = log.events.first(where: matching)
        return try #require(event, "Waiting for \(label); statuses: \(log.statuses())", sourceLocation: sourceLocation)
    }
}

/// Replace the SSH hop with the local login shell. Both production commands, subprocess pipes and nc are real.
private struct LocalPeerSSH: RemoteTransport {
    let home: String
    let probe: String

    func isAvailable(_ executable: String) -> Bool { executable == "/usr/bin/ssh" }

    func launch(_ request: RemoteProcessRequest, handlers: RemoteProcessHandlers) throws -> any RemoteProcess {
        guard request.executable == "/usr/bin/ssh", let command = request.arguments.last,
              command == probe || command == RemoteCommand.peer() else { throw CocoaError(.featureUnsupported) }
        return try ProcessRemoteTransport().launch(
            RemoteProcessRequest(executable: "/bin/sh", arguments: ["-c", "exec " + command],
                                 environment: ["HOME": home, "PATH": "/usr/bin:/bin"]), handlers: handlers)
    }
}
