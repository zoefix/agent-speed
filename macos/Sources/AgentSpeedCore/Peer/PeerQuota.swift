import Foundation

/// One source's quota as the app already holds it (REMOTE 11.1). Built from a snapshot that was fetched earlier:
/// encoding never asks a vendor, reads a credential, or includes a salt, cookie, token or raw session.
public struct PeerQuotaReading: Equatable, Sendable {
    public var snapshot: QuotaSnapshot
    public var running: Bool
    public var signedIn: Bool
    public var status: QuotaRouteStatus
    /// 16 lowercase hex digits (QUOTAS 10.1), or anything else, which is sent as null.
    public var account: String?
    public var plan: String?
    public var tier: String?

    public init(snapshot: QuotaSnapshot, running: Bool, signedIn: Bool, status: QuotaRouteStatus? = nil,
                account: String? = nil, plan: String? = nil, tier: String? = nil) {
        self.snapshot = snapshot
        self.running = running
        self.signedIn = signedIn
        self.status = status ?? .ok(snapshot.observedMs)
        self.account = account
        self.plan = plan
        self.tier = tier
    }

    public var source: SourceKind { snapshot.source }
}

/// The local Claude Code status-line bridge, when the app already knows it (REMOTE 11.1). `settingsPath` is a
/// display path only; the settings file is never read here.
public struct PeerQuotaBridge: Equatable, Sendable {
    public var state: RemoteQuotaBridge.State
    public var settingsPath: String

    public init(state: RemoteQuotaBridge.State, settingsPath: String) {
        self.state = state
        self.settingsPath = settingsPath
    }
}

/// Quota lines to write, plus the texts to keep for the next incremental call.
public struct PeerQuotaBatch: Equatable, Sendable {
    public var lines: [Data]
    /// Source → last `quota` line without its newline, including sources that did not change.
    public var sent: [SourceKind: String]
    /// The bridge line without its newline, when one was requested.
    public var bridge: String?

    public var payload: Data {
        lines.reduce(into: Data()) { $0.append($1) }
    }
}

/// This computer's quotas as relay lines (REMOTE 11.1).
///
/// Pass snapshots the quota card already shows (`codex` from the monitor, desktop, the CLI file, `vendor`).
/// The session filters local readings by the connecting Mac's quota switches.
public enum PeerQuota {
    /// Readings from snapshots already in hand, one per source (the newest observation wins). No I/O.
    public static func readings(
        codex: QuotaSnapshot? = nil,
        desktop: QuotaSnapshot? = nil,
        cli: QuotaSnapshot? = nil,
        vendor: QuotaVendorReadings = QuotaVendorReadings(),
        apps: QuotaApps = .none,
        signedIn: Set<SourceKind> = [],
        account: [SourceKind: String] = [:],
        plan: [SourceKind: String] = [:],
        tier: [SourceKind: String] = [:]
    ) -> [PeerQuotaReading] {
        var chosen: [SourceKind: PeerQuotaReading] = [:]
        func take(_ snapshot: QuotaSnapshot, status: QuotaRouteStatus?, routeSignedIn: Bool) {
            let source = snapshot.source
            if let existing = chosen[source], existing.snapshot.observedMs > snapshot.observedMs { return }
            chosen[source] = PeerQuotaReading(
                snapshot: snapshot,
                running: apps.runs(source) || (source == .antigravity && vendor.antigravityRuns),
                signedIn: routeSignedIn || signedIn.contains(source),
                status: status,
                account: account[source],
                plan: plan[source],
                tier: tier[source]
            )
        }
        for snapshot in [codex, desktop, cli].compactMap({ $0 }) {
            take(snapshot, status: nil, routeSignedIn: false)
        }
        for route in QuotaRoute.allCases {
            guard let reading = vendor.routes[route], let snapshot = reading.snapshot else { continue }
            take(snapshot, status: reading.status, routeSignedIn: reading.signedIn)
        }
        return SourceKind.allCases.compactMap { chosen[$0] }
    }

    /// Lines for readings that differ from `previous` (the last `sent`), then `quotaRemoved` for a source that
    /// disappeared. An unchanged reading is omitted and stays in `sent`. A snapshot whose time is outside
    /// 2000–2100 is not sent.
    public static func lines(
        readings: [PeerQuotaReading],
        previous: [SourceKind: String] = [:],
        bridge: PeerQuotaBridge? = nil,
        previousBridge: String? = nil
    ) -> PeerQuotaBatch {
        var chosen: [SourceKind: PeerQuotaReading] = [:]
        for reading in readings {
            let source = reading.source
            if let existing = chosen[source], existing.snapshot.observedMs > reading.snapshot.observedMs { continue }
            chosen[source] = reading
        }
        var sent: [SourceKind: String] = [:]
        var body: [Data] = []
        for source in SourceKind.allCases {
            guard let reading = chosen[source], let text = quotaText(reading) else { continue }
            sent[source] = text
            if previous[source] != text, let line = PeerJSON.line(text) { body.append(line) }
        }
        for source in SourceKind.allCases where previous[source] != nil && sent[source] == nil {
            body.append(Data((removedText(source) + "\n").utf8))
        }
        var bridgeText: String?
        if let bridge {
            let text = self.bridgeText(bridge)
            bridgeText = text
            if previousBridge != text, let line = PeerJSON.line(text) { body.append(line) }
        }
        return PeerQuotaBatch(lines: body, sent: sent, bridge: bridgeText)
    }

    // MARK: - Encoding

    /// `noBrowser` is this computer's own status (QUOTAS 6). The relay vocabulary has no such code; `noCredential`
    /// is the status a peer already understands for a source that cannot be read.
    static func statusID(_ status: QuotaRouteStatus) -> String {
        switch status {
        case .ok: "ok"
        case .noCredential, .noBrowser: "noCredential"
        case .expired: "expired"
        case .denied: "denied"
        case .failed: "failed"
        case .networkOff: "networkOff"
        case .notRunning: "notRunning"
        case .noCertificates: "noCertificates"
        }
    }

    private static func quotaText(_ reading: PeerQuotaReading) -> String? {
        let snapshot = reading.snapshot
        guard RemoteFields.isTime(snapshot.observedMs) else { return nil }
        let windows = sendable(snapshot.windows)
        var out = "{\"t\":\"quota\",\"q\":{"
        out += "\"source\":\(PeerJSON.quoted(snapshot.source.rawValue))"
        out += ",\"observedMs\":\(snapshot.observedMs)"
        out += ",\"windows\":["
        for (index, window) in windows.enumerated() {
            if index > 0 { out += "," }
            out += windowJSON(window)
        }
        out += "],\"running\":\(reading.running ? "true" : "false")"
        out += ",\"signedIn\":\(reading.signedIn ? "true" : "false")"
        out += ",\"status\":\(PeerJSON.quoted(statusID(reading.status)))"
        out += ",\"account\":\(PeerJSON.optionalQuoted(accountKey(reading.account)))"
        out += ",\"plan\":\(PeerJSON.optionalQuoted(QuotaAccounts.cleanPlan(reading.plan)))"
        out += ",\"tier\":\(PeerJSON.optionalQuoted(QuotaAccounts.cleanPlan(reading.tier)))"
        out += "}}"
        guard out.utf8.count <= RemoteLineFramer.maxLineBytes else { return nil }
        return out
    }

    private static func windowJSON(_ window: QuotaWindow) -> String {
        var out = "{\"kind\":\(PeerJSON.quoted(window.kind.rawValue))"
        out += ",\"name\":\(PeerJSON.optionalQuoted(window.name))"
        out += ",\"minutes\":\(window.minutes.map(String.init) ?? "null")"
        out += ",\"usedPercent\":\(PeerJSON.number(window.usedPercent))"
        out += ",\"resetsAtMs\":\(window.resetsAtMs.map(String.init) ?? "null")"
        if let observed = window.observedMs { out += ",\"observedMs\":\(observed)" }
        out += "}"
        return out
    }

    /// Drops a window the decoder would reject and clamps the rest (REMOTE 11.1). More than 16 keeps the first 16
    /// in the quota card's order.
    private static func sendable(_ windows: [QuotaWindow]) -> [QuotaWindow] {
        var out: [QuotaWindow] = []
        for window in windows {
            guard let cleaned = clean(window) else { continue }
            out.append(cleaned)
        }
        if out.count > RemoteQuotaReport.maxWindows {
            out = Array(QuotaSnapshot.ordered(out).prefix(RemoteQuotaReport.maxWindows))
        }
        return out
    }

    private static func clean(_ window: QuotaWindow) -> QuotaWindow? {
        guard window.usedPercent.isFinite else { return nil }
        var copy = window
        copy.usedPercent = min(RemoteQuotaReport.maxUsedPercent, max(0, window.usedPercent))
        if let minutes = copy.minutes, !(1...RemoteQuotaReport.maxMinutes).contains(minutes) {
            copy.minutes = nil
        }
        if copy.kind == .other, copy.minutes == nil { return nil }
        if let resets = copy.resetsAtMs, !RemoteFields.isTime(resets) { copy.resetsAtMs = nil }
        if let observed = copy.observedMs, !RemoteFields.isTime(observed) { copy.observedMs = nil }
        copy.name = displayName(copy.name)
        return copy
    }

    /// At most 64 code points of display text (REMOTE 5.6). Controls and bidi marks are removed, not rejected.
    private static func displayName(_ name: String?) -> String? {
        guard let name else { return nil }
        var out = ""
        var count = 0
        for scalar in name.unicodeScalars {
            let value = scalar.value
            let hidden = value < 0x20 || (0x7F...0x9F).contains(value) || value == 0x2028 || value == 0x2029
                || value == 0x061C || value == 0x200E || value == 0x200F || (0x202A...0x202E).contains(value)
                || (0x2066...0x2069).contains(value)
            if hidden { continue }
            if count >= RemoteQuotaReport.maxNameCharacters { break }
            let next = out + String(scalar)
            if next.utf8.count > RemoteQuotaReport.maxNameCharacters * 4 { break }
            out = next
            count += 1
        }
        return out.isEmpty ? nil : out
    }

    private static func accountKey(_ text: String?) -> String? {
        guard let text, text.utf8.count == 16,
              text.utf8.allSatisfy({ (0x30...0x39).contains($0) || (0x61...0x66).contains($0) }) else { return nil }
        return text
    }

    private static func removedText(_ source: SourceKind) -> String {
        "{\"t\":\"quotaRemoved\",\"source\":\(PeerJSON.quoted(source.rawValue))}"
    }

    private static func bridgeText(_ bridge: PeerQuotaBridge) -> String {
        let path = acceptablePath(bridge.settingsPath)
        return "{\"t\":\"quotaBridge\",\"state\":\(PeerJSON.quoted(bridge.state.rawValue)),\"settingsPath\":\(PeerJSON.quoted(path))}"
    }

    private static func acceptablePath(_ path: String) -> String {
        guard path.utf8.count <= RemoteLimits.cwdBytes, RemoteText.model.allows(path) else { return "" }
        return path
    }
}
