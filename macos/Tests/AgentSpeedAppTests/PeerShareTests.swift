import AgentSpeedCore
import AppKit
import Foundation
import Testing
@testable import AgentSpeed

@Suite("Peer share")
@MainActor
struct PeerShareTests {
    private static func settings() -> AppSettings {
        let name = "PeerShareTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defaults.removePersistentDomain(forName: name)
        return AppSettings(defaults: defaults)
    }

    @Test func sharingRequiresOptInAndRemembersTheChoice() {
        let settings = Self.settings()
        #expect(!settings.peerShareEnabled)
        #expect(settings.networkEnabled)
        settings.peerShareEnabled = true
        #expect(AppSettings(defaults: settings.storage).peerShareEnabled)
        settings.peerShareEnabled = false
        #expect(!AppSettings(defaults: settings.storage).peerShareEnabled)
    }

    private func waitFor(sourceLocation: SourceLocation = #_sourceLocation, _ condition: () -> Bool) async throws {
        for _ in 0..<300 {
            if condition() { return }
            try await Task.sleep(for: .milliseconds(10))
        }
        try #require(condition(), sourceLocation: sourceLocation)
    }

    @Test func realSocketFollowsSwitchesAndQuit() async throws {
        let settings = Self.settings()
        let store = SpeedStore()
        let monitor = LiveMonitor(store: store, configuration: MonitorConfiguration(enabledSources: []))
        monitor.start()
        defer { monitor.stop() }
        let fm = FileManager.default
        let temporary = fm.temporaryDirectory
        let workspace = temporary.appendingPathComponent("opencode", isDirectory: true)
        let base = fm.fileExists(atPath: workspace.path) ? workspace : temporary
        let root = base.appendingPathComponent("pa\(UUID().uuidString.prefix(6))", isDirectory: true)
        try fm.createDirectory(at: root, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: root) }
        let path = PeerSocketPath.socketPath(home: root.path)
        let snapshot = QuotaSnapshot(source: .claudeDesktop, observedMs: 1_780_000_000_000,
                                     windows: [QuotaWindow(kind: .fiveHour, usedPercent: 20, resetsAtMs: nil)])
        let controller = PeerShareController(settings: settings, store: store, quotas: {
            PeerQuota.readings(desktop: snapshot)
        }, path: path)
        defer { controller.shutdown() }
        func day(_ date: String, host: String) -> DailyUsage {
            DailyUsage(day: date, source: .codex, totals: TokenTotals(output: 2), measuredOutput: 2,
                       measuredMs: 1, unfinalized: 0, agents: 1, peak: nil, models: [], host: host)
        }
        controller.noteLocalHistory(PeerLocalHistory(days: [day("2026-12-18", host: RemoteHost.localId),
                                                             day("2026-12-17", host: "box")], perf: [], analyzed: 7))
        controller.activate(monitor: monitor)
        #expect(controller.phase == .stopped)
        #expect(!fm.fileExists(atPath: path))
        #expect(!controller.feedAttached)
        settings.peerShareEnabled = true
        try await waitFor { controller.phase == .listening }
        #expect(!controller.feedAttached)
        #expect(try fm.attributesOfItem(atPath: path)[.posixPermissions] as? Int == 0o600)
        #expect(try fm.attributesOfItem(atPath: (path as NSString).deletingLastPathComponent)[.posixPermissions] as? Int == 0o700)
        let nc = Process(), input = Pipe(), output = Pipe()
        nc.executableURL = URL(fileURLWithPath: PeerSocketPath.ncExecutable)
        nc.arguments = ["-U", path]
        nc.standardInput = input
        nc.standardOutput = output
        try nc.run()
        defer { if nc.isRunning { nc.terminate() } }
        let start = #"{"t":"start","protocol":1,"todayStartMs":1780000000000,"sources":["codex"],"zone":{"id":"UTC","tzif":""},"prices":{},"quota":{"sources":["claudeDesktop"],"network":true,"grokLive":false,"claudeBridge":false}}"#
        var request = Data((start + "\n").utf8)
        request.append(try #require(RelayLineEncoder.history(digests: [:])))
        request.append(try #require(RelayLineEncoder.quota(.off, peer: true)))
        try input.fileHandleForWriting.write(contentsOf: request)
        let fd = output.fileHandleForReading.fileDescriptor
        _ = fcntl(fd, F_SETFL, O_NONBLOCK)
        var response = Data()
        try await waitFor {
            var bytes = [UInt8](repeating: 0, count: 8192)
            let n = read(fd, &bytes, bytes.count)
            if n > 0 { response.append(contentsOf: bytes.prefix(n)) }
            let text = String(decoding: response, as: UTF8.self)
            return text.contains("quotaRemoved") && text.contains("ready")
        }
        let text = String(decoding: response, as: UTF8.self)
        #expect(text.contains("\"version\":\"\(UpdateConfiguration.bundleVersion)\""))
        #expect(text.contains(PeerIdentity.machineArch))
        #expect(text.contains("\"t\":\"quota\""))
        #expect(text.contains("claudeDesktop"))
        #expect(text.contains("2026-12-18"))
        #expect(!text.contains("2026-12-17"))
        #expect(text.contains("\"analyzed\":7"))
        #expect(controller.feedAttached)
        settings.peerShareEnabled = false
        try await waitFor { !fm.fileExists(atPath: path) && !nc.isRunning }
        #expect(controller.phase == .stopped)
        #expect(!controller.feedAttached)
        settings.peerShareEnabled = true
        try await waitFor { controller.phase == .listening }
        settings.networkEnabled = false
        try await waitFor { !fm.fileExists(atPath: path) }
        settings.networkEnabled = true
        try await waitFor { controller.phase == .listening }
        controller.shutdown()
        #expect(!fm.fileExists(atPath: path))
        settings.peerShareEnabled = false
        controller.activate(monitor: monitor)
        #expect(!fm.fileExists(atPath: path))
        #expect(controller.phase == .stopped)
        #expect(!controller.feedAttached)
    }

    @Test func anInactiveAppDoesNotOpenTheSocket() {
        _ = NSApplication.shared
        let suite = "PeerShareTests.model.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        let model = AppModel(settings: AppSettings(defaults: defaults))
        model.activate(live: false)
        #expect(!model.peer.isActive)
        model.shutdown()
        #expect(!model.peer.isActive)
    }

    @Test func everyStateHasItsOwnSentence() {
        let states: [PeerShareText.Display] = [
            .off, .networkOff, .opening, .listening,
            .failed(.directory), .failed(.socket), .failed(.permission), .failed(.unavailable),
        ]
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            let sentences = states.map { PeerShareText.sentence($0, l10n: l10n) }
            #expect(sentences.allSatisfy { !$0.isEmpty && !$0.hasPrefix("mac.remote.") }, "\(language)")
            #expect(Set(sentences).count == sentences.count, "\(language)")
        }
    }
}
