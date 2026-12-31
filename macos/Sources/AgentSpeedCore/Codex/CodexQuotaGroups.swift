import Foundation

/// What token count lines of one rollout with the same longest window say: their newest snapshot and the latest turn one
/// of them belongs to (nil for a sub-agent).
struct CodexQuotaNote: Equatable, Sendable {
    var snapshot: QuotaSnapshot
    var window: QuotaWindow
    var turnMs: Int64?
}

/// Codex's limits while it has several homes (QUOTAS 3 *Several accounts*): lines whose longest windows are one instance
/// are one account's. The account in which a turn began last is shown, with its own newest line.
struct CodexQuotaGroups: Sendable {
    private struct Group {
        /// The first line's longest window.
        let window: QuotaWindow
        var snapshot: QuotaSnapshot
        var activityMs: Int64?

        /// Its longest window has reset: by the clock, or before that, when one of the same length began after its newest
        /// line (a response under way still writes the old values).
        func hasStartedOver(among groups: [Group], nowMs: Int64) -> Bool {
            guard let resets = window.resetsAtMs else { return false }
            return nowMs >= resets || groups.contains { other in
                guard other.window.kind == window.kind, other.window.minutes == window.minutes,
                      let next = other.window.resetsAtMs, next != resets else { return false }
                let start = next &- Int64(window.minutes ?? 0) &* QuotaEstimateConstants.minuteMs
                return start &+ QuotaEstimateConstants.instanceJoinMs >= snapshot.observedMs
            }
        }
    }

    private var groups: [Group] = []

    private var newestMs: Int64 { groups.reduce(.min) { max($0, $1.snapshot.observedMs) } }

    /// One rollout's notes, the rollouts in reading order.
    mutating func add(_ notes: [CodexQuotaNote]) {
        for note in notes {
            guard let at = groups.firstIndex(where: { note.window.isInstance(of: $0.window) }) else {
                groups.append(Group(window: note.window, snapshot: note.snapshot, activityMs: note.turnMs))
                continue
            }
            if note.snapshot.observedMs > groups[at].snapshot.observedMs { groups[at].snapshot = note.snapshot }
            if let turn = note.turnMs { groups[at].activityMs = max(groups[at].activityMs ?? turn, turn) }
        }
        let keep = newestMs &- QuotaEstimateConstants.keepMs
        groups.removeAll { $0.snapshot.observedMs < keep }
    }

    /// The snapshot shown at `nowMs`: of a group that has not started over, with the latest turn, then the newest line.
    func shown(nowMs: Int64) -> QuotaSnapshot? {
        let keep = min(newestMs, nowMs - QuotaEstimateConstants.keepMs)
        let kept = groups.filter { $0.snapshot.observedMs >= keep }
        let ranked = kept.map { group in
            (rank: (group.hasStartedOver(among: kept, nowMs: nowMs) ? 1 : 0, group.activityMs == nil ? 1 : 0,
                    -(group.activityMs ?? 0), -group.snapshot.observedMs),
             snapshot: group.snapshot)
        }
        return ranked.min { $0.rank < $1.rank }?.snapshot
    }
}

extension QuotaWindow {
    /// The same window of one account (QUOTAS 3, 10.4): equal kind and length, and resets at most 2 minutes apart or both
    /// unknown.
    func isInstance(of other: QuotaWindow) -> Bool {
        guard kind == other.kind, minutes == other.minutes else { return false }
        guard let own = resetsAtMs, let others = other.resetsAtMs else { return resetsAtMs == other.resetsAtMs }
        let (apart, overflow) = own.subtractingReportingOverflow(others)
        return !overflow && apart.magnitude <= UInt64(QuotaEstimateConstants.instanceJoinMs)
    }
}

extension Array where Element == QuotaWindow {
    /// The window with the most minutes, the first of two equal ones: it stands for a Codex account (QUOTAS 3 *Several
    /// accounts*).
    var longest: QuotaWindow? { longestIndex.map { self[$0] } }

    var longestIndex: Int? {
        indices.max { (self[$0].minutes ?? 0, $1) < (self[$1].minutes ?? 0, $0) }
    }
}
