import Foundation

/// The accounts of token count lines while Codex has several homes (QUOTAS 10.1 *Codex history*). With one home
/// `QuotaCodexAccounts` links and names them itself, as it always did.
extension QuotaCodexAccounts {
    /// What names a chain's account besides its windows.
    struct Names {
        var homes = QuotaCodexHomes()
        /// The keys of Orca's account homes, by home.
        var homeKeys: [String: String] = [:]
        /// By rollout.
        var creators: [String: QuotaCodexCreator] = [:]
    }

    /// The newest line of one account in the instance of its longest window, on this computer (no host) or a host.
    struct Instance {
        var host: String?
        var window: QuotaWindow
        var ts: Int64
        var account: String
    }

    /// *Chains*: longest instances whose lines name the same shorter instance are one account, with that instance, unless
    /// two of them run at the same time: then two accounts began the short window together. `firstReset`: by instance.
    static func link(_ lines: [Line], firstReset: [String: Int64], into chains: inout QuotaChains) {
        var spans: [String: (start: Int64, end: Int64)] = [:]
        var owners: [String: [String]] = [:]
        for line in lines {
            if spans[line.own] == nil, let end = firstReset[line.own] {
                let minutes = Int64(line.line.windows.longest?.minutes ?? 0)
                spans[line.own] = (end &- minutes &* QuotaEstimateConstants.minuteMs, end)
            }
            for tag in line.tags where tag != line.own && owners[tag]?.contains(line.own) != true {
                owners[tag, default: []].append(line.own)
            }
        }
        func runTogether(_ first: String, _ second: String) -> Bool {
            guard let a = spans[first], let b = spans[second] else { return false }
            return min(a.end, b.end) &- max(a.start, b.start) > QuotaEstimateConstants.instanceJoinMs
        }
        for (tag, named) in owners {
            let hasTwoAccounts = named.indices.contains { at in named[(at + 1)...].contains { runTogether(named[at], $0) } }
            if !hasTwoAccounts { chains.link(spans[tag] == nil ? named : named + [tag]) }
        }
    }

    /// *Keys*: every line's account, by its index: the creator of a rollout whose first line lies in its chain, else the
    /// sign-in at the chain's newest line that has one, else the chain's own key. `byTime`: the lines' indices, oldest first.
    static func accounts(_ lines: [Line], byTime: [Int], chains: inout QuotaChains, keys: [QuotaKeyEntry], names: Names,
                         salt: Data) -> [String] {
        var roots: [String] = []
        roots.reserveCapacity(lines.count)
        for line in lines { roots.append(chains.find(line.own)) }
        var signIns = SignIns(names)
        var creators: [String: [String: Int64]] = [:]
        var signedIn: [String: String] = [:]
        var users: [String: Set<String>] = [:]
        for at in byTime {
            let line = lines[at].line, root = roots[at]
            if let creator = names.creators[line.file], creator.firstLineMs == line.ts {
                creators[root, default: [:]][creator.key] = line.ts
            }
            switch signIns.covering(line.file) {
            case .home(let key):
                signedIn[root] = key
            case .standard:
                if !names.homes.sharedHistory, let first = keys.first, line.ts >= first.at,
                   let entry = QuotaKeyEntry.inForce(keys, at: line.ts) {
                    signedIn[root] = entry.key
                }
            case .unknown:
                break
            }
            for tag in lines[at].tags { users[tag, default: []].insert(root) }
        }
        var tags: [String: [String]] = [:]
        for (tag, roots) in users {
            for root in roots { tags[root, default: []].append(tag) }
        }
        var ownKeys: [String: String] = [:]
        return lines.indices.map { at in
            let root = roots[at]
            if let made = creators[root] {
                if let key = names.creators[lines[at].line.file]?.key, made[key] != nil { return key }
                return made.min { ($1.value, $0.key) < ($0.value, $1.key) }!.key
            }
            if let key = signedIn[root] ?? ownKeys[root] { return key }
            let named = tags[root] ?? []
            let alone = named.filter { users[$0]?.count == 1 }
            let key = QuotaAccounts.key(salt: salt, vendor: "codex-chain", id: (alone.isEmpty ? named : alone).min() ?? root)
            ownKeys[root] = key
            return key
        }
    }

    /// Whose sign-in covers a rollout. Nobody's: in Orca's folders outside a home with a key, and with several names, since
    /// any of their accounts may have written it.
    private struct SignIns {
        enum Cover {
            /// One of Orca's account homes, whose key names the account.
            case home(key: String)
            case standard
            case unknown
        }

        private let homes: [(folder: String, key: String)]
        private let orcaFolders: [String]
        private let linked: Set<String>
        private var known: [String: Cover] = [:]

        init(_ names: Names) {
            homes = names.homeKeys.map { (folder: $0.key + "/", key: $0.value) }
            orcaFolders = names.homes.orcaFolders.map { $0 + "/" }
            linked = Set(names.homes.names.values)
        }

        mutating func covering(_ file: String) -> Cover {
            if let cover = known[file] { return cover }
            var cover = Cover.standard
            if linked.contains(file) {
                cover = .unknown
            } else if let home = homes.first(where: { file.hasPrefix($0.folder) }) {
                cover = .home(key: home.key)
            } else if orcaFolders.contains(where: { file.hasPrefix($0) }) {
                cover = .unknown
            }
            known[file] = cover
            return cover
        }
    }

    /// The newest line of each account in each longest window's instance, for `QuotaEstimateBuild.account(of:showing:)`.
    var instances: [Instance] {
        struct Key: Hashable {
            var own: String
            var account: String
        }
        var newest: [Key: Instance] = [:]
        for line in lines {
            let key = Key(own: line.own, account: line.account)
            guard newest[key]?.ts ?? .min < line.line.ts, let window = line.line.windows.longest else { continue }
            newest[key] = Instance(window: window, ts: line.line.ts, account: line.account)
        }
        return Array(newest.values)
    }

    /// Adds a host's line to `instances`, where only the newest of its account and instance stays.
    static func keep(_ line: Instance, in instances: inout [Instance]) {
        let known = instances.firstIndex {
            $0.host == line.host && $0.account == line.account && line.window.isInstance(of: $0.window)
        }
        guard let at = known else {
            instances.append(line)
            return
        }
        instances[at].ts = max(instances[at].ts, line.ts)
    }
}
