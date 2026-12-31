import Foundation

/// What a live session knows of Codex's homes: those Orca keeps now, the one name each linked rollout is read under
/// (METRICS 4.2), and the limits of the accounts that run in them (QUOTAS 3).
struct CodexHomeState {
    private(set) var orca: OrcaCodexHomes
    /// Codex roots that exist.
    var rootCount = 0
    var names = RolloutNames()
    /// The `codex-accounts` folders, and as FSEvents names them.
    private var folders: [(path: String, canonical: String)]
    private var newest: QuotaSnapshot?
    private var groups = CodexQuotaGroups()

    init(_ orca: OrcaCodexHomes) {
        self.orca = orca
        folders = Self.canonical(orca)
    }

    private static func canonical(_ orca: OrcaCodexHomes) -> [(path: String, canonical: String)] {
        orca.accountFolders.map { ($0, LocationPaths.resolved($0)) }
    }

    /// Several accounts may be at work (QUOTAS 3 *Several accounts*). With one home everything stays as it is without
    /// Orca: no name is compared, and the newest line's limits are shown.
    var hasSeveralHomes: Bool { !orca.accounts.isEmpty || rootCount > 1 }

    /// Takes the homes Orca keeps now; true when they are others.
    mutating func follow(_ next: OrcaCodexHomes) -> Bool {
        guard next != orca else { return false }
        orca = next
        folders = Self.canonical(next)
        return true
    }

    // MARK: - Watching (METRICS 4.2 *While running*)

    /// The folder whose watch covers a root: the `codex-accounts` folder of an account's home; nil for every other root.
    func watchedFolder(ofRoot root: String) -> String? {
        folders.first { root.hasPrefix($0.path + "/") }?.canonical
    }

    /// Whether a change can be a rollout's: Codex's logs and databases in Orca's homes share the watch.
    func concerns(_ path: String) -> Bool {
        path.contains("/home/sessions/") || !folders.contains { path.hasPrefix($0.canonical + "/") }
    }

    // MARK: - Limits (QUOTAS 3)

    /// The newest limits of a rollout just read, and what its new token counts say about each account.
    mutating func note(_ quota: QuotaSnapshot?, _ notes: [CodexQuotaNote]) {
        if let quota, quota.observedMs > newest?.observedMs ?? .min { newest = quota }
        if !notes.isEmpty { groups.add(notes) }
    }

    func quota(nowMs: Int64) -> QuotaSnapshot? {
        hasSeveralHomes ? groups.shown(nowMs: nowMs) ?? newest : newest
    }

    /// What the quota estimate needs to know (QUOTAS 10.1): nothing with one home.
    var estimate: QuotaCodexHomes {
        guard hasSeveralHomes else { return QuotaCodexHomes() }
        return QuotaCodexHomes(several: true, orcaFolders: orca.folders, sharedHistory: orca.sharesHistory, names: names.aliases)
    }
}
