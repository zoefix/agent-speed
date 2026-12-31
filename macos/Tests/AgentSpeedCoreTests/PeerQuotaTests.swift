import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Peer quota export")
struct PeerQuotaTests {
    static let observed: Int64 = 1_780_000_000_000
    let decoder = RelayLineDecoder(hostId: "8C0D6B0A-1111-4222-8333-944455556666")

    func message(_ line: Data, sourceLocation: SourceLocation = #_sourceLocation) -> RelayMessage? {
        guard case .message(let message) = decoder.decode(line) else {
            Issue.record("not a message: \(decoder.decode(line))", sourceLocation: sourceLocation)
            return nil
        }
        return message
    }

    func snapshot(_ source: SourceKind, observed: Int64 = PeerQuotaTests.observed, windows: [QuotaWindow]? = nil,
                  percent: Double = 23.5) -> QuotaSnapshot {
        QuotaSnapshot(source: source, observedMs: observed, windows: windows ?? [
            QuotaWindow(kind: .fiveHour, name: "Fable", usedPercent: percent, resetsAtMs: observed + 3_600_000,
                        observedMs: observed - 1000),
            QuotaWindow(kind: .other, minutes: nil, usedPercent: 1, resetsAtMs: nil),
            QuotaWindow(kind: .sevenDay, usedPercent: .nan, resetsAtMs: nil),
            QuotaWindow(kind: .month, usedPercent: 1500, resetsAtMs: 0),
        ])
    }

    @Test func aSnapshotRoundTripsWithoutAskingAnyone() throws {
        let reading = PeerQuotaReading(
            snapshot: snapshot(.kimi), running: true, signedIn: true, status: .noBrowser,
            account: "0123456789abcdef", plan: "Pro Plan", tier: "plus")
        let batch = PeerQuota.lines(readings: [reading])
        #expect(batch.lines.count == 1)
        guard case .quota(let report) = message(batch.lines[0]) else { return }
        #expect(report.source == .kimi && report.running && report.signedIn)
        #expect(report.status == .noCredential)
        #expect(report.account == "0123456789abcdef")
        #expect(report.plan == nil && report.tier == "plus")
        #expect(report.snapshot.observedMs == Self.observed)
        #expect(report.snapshot.windows.count == 2)
        #expect(report.snapshot.windows[0].kind == .month && report.snapshot.windows[0].usedPercent == 1000)
        #expect(report.snapshot.windows[0].resetsAtMs == nil)
        #expect(report.snapshot.windows[1].kind == .fiveHour && report.snapshot.windows[1].name == "Fable")
        #expect(report.snapshot.windows[1].usedPercent == 23.5)
        #expect(report.snapshot.windows[1].observedMs == Self.observed - 1000)
        let text = String(decoding: batch.lines[0], as: UTF8.self)
        #expect(!text.contains("salt") && !text.contains("cookie") && !text.contains("Pro Plan"))
    }

    @Test func anUnchangedReadingIsOmittedAndAGoneSourceIsRemoved() throws {
        let reading = PeerQuotaReading(snapshot: snapshot(.codex), running: false, signedIn: false,
                                       account: "not-a-key")
        let first = PeerQuota.lines(readings: [reading])
        guard case .quota(let report) = message(first.lines[0]) else { return }
        #expect(report.account == nil)
        let again = PeerQuota.lines(readings: [reading], previous: first.sent)
        #expect(again.lines.isEmpty)
        #expect(again.sent[.codex] == first.sent[.codex])
        let gone = PeerQuota.lines(readings: [], previous: first.sent)
        #expect(gone.sent.isEmpty)
        #expect(message(gone.lines[0]) == .quotaRemoved(hostId: decoder.hostId, source: .codex))
    }

    @Test func desktopQuotaIsValidAndTheCurrentClientIgnoresIt() {
        let batch = PeerQuota.lines(readings: [
            PeerQuotaReading(snapshot: snapshot(.claudeDesktop), running: true, signedIn: true),
        ])
        guard let line = batch.lines.first else {
            Issue.record("missing line")
            return
        }
        let outcome = decoder.decode(line)
        switch outcome {
        case .invalid(let error):
            Issue.record("desktop quota must stay valid: \(error)")
        case .ignored:
            break
        case .message(.quota(let report)):
            #expect(report.source == .claudeDesktop)
        default:
            Issue.record("unexpected \(outcome)")
        }
        #expect(String(decoding: line, as: UTF8.self).contains("\"source\":\"claudeDesktop\""))
    }

    @Test func readingsReuseTheNewestSnapshotAlreadyInHand() {
        let older = QuotaSnapshot(source: .grokBuild, observedMs: Self.observed, windows: [])
        let newer = QuotaSnapshot(source: .grokBuild, observedMs: Self.observed + 60_000, windows: [])
        let codex = QuotaSnapshot(source: .codex, observedMs: Self.observed, windows: [
            QuotaWindow(kind: .fiveHour, usedPercent: 10, resetsAtMs: nil),
        ])
        let vendor = QuotaVendorReadings(routes: [
            .grokBuild: QuotaRouteReading(snapshot: older, status: .failed, signedIn: false),
            .grokBuildLive: QuotaRouteReading(snapshot: newer, status: .ok(newer.observedMs), signedIn: true),
        ], antigravityRuns: false)
        let readings = PeerQuota.readings(
            codex: codex, vendor: vendor, apps: QuotaApps(codex: true, agents: [.grokBuild]),
            signedIn: [.codex])
        #expect(readings.map(\.source) == [.codex, .grokBuild])
        #expect(readings[0].running && readings[0].signedIn && readings[0].status == .ok(Self.observed))
        #expect(readings[1].snapshot.observedMs == newer.observedMs)
        #expect(readings[1].signedIn && readings[1].running)
        #expect(readings[1].status == .ok(newer.observedMs))
    }

    @Test func aBadObservationIsNotSent() {
        let reading = PeerQuotaReading(snapshot: snapshot(.droid, observed: 0), running: false, signedIn: false)
        let batch = PeerQuota.lines(readings: [reading], previous: [.droid: "{\"t\":\"quota\"}"])
        #expect(batch.sent[.droid] == nil)
        #expect(message(batch.lines[0]) == .quotaRemoved(hostId: decoder.hostId, source: .droid))
    }

    @Test func bridgeKeepsOnlyADisplayPath() throws {
        let bridge = PeerQuotaBridge(state: .ok, settingsPath: "~/.claude/settings.json")
        let batch = PeerQuota.lines(readings: [], bridge: bridge)
        guard case .quotaBridge(let decoded) = message(batch.lines[0]) else { return }
        #expect(decoded.state == .ok && decoded.settingsPath == "~/.claude/settings.json")
        let dirty = PeerQuota.lines(readings: [], bridge: PeerQuotaBridge(state: .failed, settingsPath: "a\nb"))
        guard case .quotaBridge(let failed) = message(dirty.lines[0]) else { return }
        #expect(failed.settingsPath.isEmpty)
        let again = PeerQuota.lines(readings: [], bridge: bridge, previousBridge: batch.bridge)
        #expect(again.lines.isEmpty && again.bridge == batch.bridge)
    }
}
