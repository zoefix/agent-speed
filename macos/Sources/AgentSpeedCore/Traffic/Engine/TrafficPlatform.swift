import Foundation

/// How paths and file names compare on a platform (METRICS 10.5): `/` and `\` are equivalent, `~` is the home folder,
/// `%VAR%` expands, Windows paths compare case-insensitively; file names drop `.exe` on Windows and keep their case.
struct TrafficPlatform: Sendable {
    enum Kind: String, Sendable {
        case macos, windows
    }

    var kind: Kind
    var home: String {
        didSet { normalizedHome = Self.replaceBackslashes(home) }
    }
    var environment: [String: String] {
        didSet {
            normalizedEnvironment = environment.map { key, value in
                ("%\(key)%", Self.replaceBackslashes(value))
            }
        }
    }
    /// Agent Speed's own process: it and its descendants are never agent processes (METRICS 10.5).
    var appPid: Int32?
    private var normalizedHome: String
    private var normalizedEnvironment: [(token: String, value: String)]

    init(kind: Kind, home: String, environment: [String: String] = [:], appPid: Int32? = nil) {
        self.kind = kind
        self.home = home
        self.environment = environment
        self.appPid = appPid
        normalizedHome = Self.replaceBackslashes(home)
        normalizedEnvironment = environment.map { key, value in
            ("%\(key)%", Self.replaceBackslashes(value))
        }
    }

    /// This Mac: the current user's home folder and this process.
    static var current: TrafficPlatform {
        TrafficPlatform(kind: .macos, home: FileManager.default.homeDirectoryForCurrentUser.path, appPid: getpid())
    }

    var isWindows: Bool { kind == .windows }

    private static func replaceBackslashes(_ value: String) -> String {
        guard value.utf8.contains(UInt8(ascii: "\\")) else { return value }
        return value.replacingOccurrences(of: "\\", with: "/")
    }

    func normalize(_ path: String?) -> String {
        guard let path, !path.isEmpty else { return "" }
        var normalized = Self.replaceBackslashes(path)
        if normalized.hasPrefix("~/") {
            normalized = normalizedHome + normalized.dropFirst()
        }
        if !normalizedEnvironment.isEmpty, normalized.utf8.contains(UInt8(ascii: "%")) {
            for (token, value) in normalizedEnvironment where normalized.contains(token) {
                normalized = normalized.replacingOccurrences(of: token, with: value)
            }
        }
        while normalized.utf8.last == UInt8(ascii: "/") { normalized.removeLast() }
        return isWindows ? normalized.lowercased() : normalized
    }

    /// The executable's file name: as is on macOS; lower-case without `.exe` on Windows, where an image path has the case the
    /// process was launched with (METRICS 10.5).
    func name(_ executable: String?) -> String {
        guard let executable, !executable.isEmpty else { return "" }
        let path = Self.replaceBackslashes(executable)
        let base: String
        if let slash = path.utf8.lastIndex(of: UInt8(ascii: "/")) {
            base = String(path[path.index(after: slash)...])
        } else {
            base = path
        }
        guard isWindows else { return base }
        let folded = base.lowercased()
        return folded.hasSuffix(".exe") ? String(folded.dropLast(4)) : folded
    }

    /// `path` lies under (or is) one of `prefixes`.
    func isUnder(_ path: String, _ prefixes: [String]) -> Bool {
        let candidate = normalize(path)
        return prefixes.contains { Self.normalizedPath(candidate, isUnderNormalized: normalize($0)) }
    }

    /// Compares a pre-normalized path against pre-normalized prefixes using UTF-8 bytes without extra allocations.
    static func normalizedPath(_ candidate: String, isUnderNormalized prefix: String) -> Bool {
        let c = candidate.utf8
        let p = prefix.utf8
        if p.isEmpty { return true }
        guard c.count >= p.count else { return false }
        var ci = c.startIndex
        var pi = p.startIndex
        while pi < p.endIndex {
            if c[ci] != p[pi] { return false }
            c.formIndex(after: &ci)
            p.formIndex(after: &pi)
        }
        return ci == c.endIndex || c[ci] == UInt8(ascii: "/")
    }
}
