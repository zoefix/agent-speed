import AgentSpeedCore
import Foundation

/// `--dump-quota`: the account limits this computer holds, read-only (QUOTAS 3–6): Codex from today's rollouts,
/// Claude Desktop from its cache, the Claude CLI from the bridge's quota file joined with Claude Code's usage cache
/// (5.6), and the running and signed-in checks (booleans only; no credential or id is printed).
enum DumpQuota {
    static func run(configuration: MonitorConfiguration) {
        let nowMs = Int64(Date().timeIntervalSince1970 * 1000)
        var codexOnly = configuration
        codexOnly.enabledSources = [.codex]
        print(line("codex", TranscriptScan.today(configuration: codexOnly).codexQuota, nowMs: nowMs))

        let started = DispatchTime.now().uptimeNanoseconds
        let reader = DesktopQuotaReader()
        let desktop = reader.poll(nowMs: nowMs, desktopRunning: true)
        let ms = Double(DispatchTime.now().uptimeNanoseconds - started) / 1e6
        print(line("claudeDesktop", desktop, nowMs: nowMs)
            + String(format: " (search: %d headers, %.0f ms, candidates %@)", reader.lastSearchReads, ms,
                     reader.candidateNames.joined(separator: ",")))

        let data = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/AgentSpeed")
        var cli = ClaudeCliQuotaReader(file: ClaudeStatusLineBridge(data: data).quotaFile)
        cli.refresh()
        var cache = ClaudeCodeUsageCache()
        cache.refresh(nowMs: nowMs)
        print(line("claudeCode bridge", cli.snapshot, nowMs: nowMs))
        print(line("claudeCode cache", cache.snapshot, nowMs: nowMs))
        print(line("claudeCode", ClaudeCodeQuota.join(bridge: cli.snapshot, cache: cache.snapshot), nowMs: nowMs))

        var codexSignIn = QuotaSignIn(.codex, file: QuotaSignIn.codexFile)
        var claudeSignIn = QuotaSignIn(.claudeCode, file: QuotaSignIn.claudeFile)
        let apps = QuotaProcessScan().scan(nowMs: nowMs)
        print("signedIn codex=\(codexSignIn.refresh(nowMs: nowMs)) claudeCode=\(claudeSignIn.refresh(nowMs: nowMs))")
        // Counts only: an account home's folder name can be personal.
        let orca = OrcaCodexHomes.current.accounts
        let signedIn = orca.count { home in
            var signIn = QuotaSignIn(codexHome: home)
            return signIn.refresh(nowMs: nowMs)
        }
        if !orca.isEmpty { print("orca codex accounts=\(orca.count) signedIn=\(signedIn)") }
        print("runs codex=\(apps.codex) claudeCode=\(apps.claudeCode) claudeDesktop=\(apps.claudeDesktop)")
        // Desktop counts as signed in by its snapshot's age (QUOTAS 6).
        if let desktop { print("claudeDesktop snapshot \((nowMs - desktop.observedMs) / 60_000) min old") }
    }

    /// `--antigravity-report`: agy's usage report once (QUOTAS 9.4), the windows only.
    static func antigravityReport() {
        let report = AgyUsageReport(home: FileManager.default.homeDirectoryForCurrentUser,
                                    variables: ProcessInfo.processInfo.environment)
        guard report.available() else {
            print("antigravity: no agy binary")
            return
        }
        let started = Date()
        guard let result = report.report() else {
            print(String(format: "antigravity: no report (%.1f s)", Date().timeIntervalSince(started)))
            return
        }
        let snapshot = QuotaSnapshot(source: .antigravity, observedMs: result.observedMs, windows: result.windows)
        print(line("antigravity", snapshot, nowMs: result.observedMs)
            + String(format: " (%.1f s)", Date().timeIntervalSince(started)))
    }

    static func line(_ name: String, _ snapshot: QuotaSnapshot?, nowMs: Int64) -> String {
        guard let snapshot else { return "\(name): none" }
        let format = QuotaFormat(strings: QuotaStrings(resetIn: "resets in %@", resetAt: "resets %@", minutes: "%d min",
                                                       hours: "%d h", hoursMinutes: "%d h %d min", days: "%d d",
                                                       age: "updated %@ ago", pace: "%d%%"),
                                 locale: Locale(identifier: "en-US"))
        let windows = snapshot.shown(nowMs: nowMs).map { window in
            let reset = window.resetsAtMs.map { format.resetLong($0, nowMs: nowMs) } ?? "no reset"
            let own = window.window.observedMs.flatMap { format.age(observedMs: $0, nowMs: nowMs) }.map { ", \($0)" } ?? ""
            return "\(window.label) \(window.percentText) (\(reset)\(own))"
        }
        let shared = snapshot.windows.allSatisfy { $0.observedMs == nil }
        let age = shared ? format.age(observedMs: snapshot.observedMs, nowMs: nowMs).map { ", \($0)" } ?? "" : ""
        return "\(name): " + (windows.isEmpty ? "no windows" : windows.joined(separator: " · ")) + age
    }
}
