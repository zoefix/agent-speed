import Foundation

/// The Codex homes Orca keeps (METRICS 4.2 *Orca's Codex homes*), one per account, each read like `~/.codex`. Resolving
/// lists folders and nothing below them, so it is repeated at every rediscovery; without Orca it is three look-ups.
public struct OrcaCodexHomes: Equatable, Sendable {
    static let accountLimit = 256

    /// Every account's home; its `auth.json` names the account (QUOTAS 6, 10.1).
    public private(set) var accounts: [String] = []
    /// The `codex-accounts` folders that hold an account home.
    public private(set) var accountFolders: [String] = []
    /// Where Orca keeps all these homes, found or not: the rollouts of a home that is gone were there too.
    private(set) var folders: [String] = []
    /// The `sessions` folders to read, after the default root and OpenClaw's.
    private(set) var roots: [String] = []
    /// The `sessions` folder of an account is a link: its rollouts lie under `~/.codex` with the others'.
    private(set) var sharesHistory = false

    static let none = OrcaCodexHomes()

    /// This computer's.
    public static var current: OrcaCodexHomes {
        resolve(home: FileManager.default.homeDirectoryForCurrentUser, defaultRoot: TranscriptLocations.defaultCodexRoot.path)
    }

    /// The desktop app's accounts in `<data>/orca`, then the headless runtime's, then the shared home of older versions.
    static func resolve(home: URL, defaultRoot: String) -> OrcaCodexHomes {
        let data = home.appendingPathComponent("Library/Application Support/orca", isDirectory: true)
        let headless = home.appendingPathComponent(".local/share/orca", isDirectory: true)
        let accountFolders = [data, headless].map { $0.appendingPathComponent("codex-accounts", isDirectory: true).path }
        let shared = data.appendingPathComponent("codex-runtime-home", isDirectory: true).path
        var homes = OrcaCodexHomes()
        homes.folders = accountFolders + [shared]
        for folder in accountFolders {
            let accounts = accountHomes(in: folder)
            guard !accounts.isEmpty else { continue }
            homes.accounts += accounts
            homes.accountFolders.append(folder)
        }
        for account in homes.accounts {
            let sessions = account + "/sessions"
            if isRealFolder(sessions) {
                homes.roots.append(sessions)
            } else if FileStat.stat(sessions)?.isDirectory == true {
                homes.sharesHistory = true
            }
        }
        let runtime = shared + "/home"
        let hasRuntime = isRealFolder(runtime)
        if hasRuntime, isRealFolder(runtime + "/sessions") { homes.roots.append(runtime + "/sessions") }
        // Orca shares history through `~/.codex`, whatever `$CODEX_HOME` says.
        let store = home.appendingPathComponent(".codex/sessions", isDirectory: true).path
        if !homes.accounts.isEmpty || hasRuntime, TranscriptDiscovery.normalizedRoot(defaultRoot) != store {
            homes.roots.insert(store, at: 0)
        }
        return homes
    }

    /// `<id>/home` of the first 256 folders, in ordinal order. Neither `<id>` nor `home` may be a link.
    private static func accountHomes(in folder: String) -> [String] {
        guard FileStat.stat(folder)?.isDirectory == true,
              let names = try? FileManager.default.contentsOfDirectory(atPath: folder) else { return [] }
        var homes: [String] = []
        var accounts = 0
        for name in names.sorted(by: { $0.unicodeScalars.lexicographicallyPrecedes($1.unicodeScalars) })
        where !name.hasPrefix(".") && accounts < accountLimit && isRealFolder(folder + "/" + name) {
            accounts += 1
            let home = folder + "/" + name + "/home"
            if isRealFolder(home) { homes.append(home) }
        }
        return homes
    }

    private static func isRealFolder(_ path: String) -> Bool {
        FileStat.lstat(path)?.isDirectory == true
    }
}
