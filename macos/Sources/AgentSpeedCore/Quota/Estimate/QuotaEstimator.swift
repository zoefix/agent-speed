import Foundation

/// Keeps the quota estimate (QUOTAS 10) up to date: it gathers the history's and the live engine's spend, Codex's
/// token counts, the sign-in keys and every snapshot, builds the estimate at most every 5 s on its own queue (less often
/// when a build takes long, so it never uses more than a twentieth of a core), hands each build to `onBuild` and keeps `estimate.json` (at most once a minute, and at quit). Ids become keys as
/// they arrive; neither ids, keys nor the install id are ever logged.
public final class QuotaEstimator: QuotaSpendSink, @unchecked Sendable {
    public static let buildIntervalMs: Int64 = 5_000
    public static let heartbeatMs: Int64 = 60_000
    public static let writeIntervalMs: Int64 = 60_000
    /// The next build waits this many times what the last one took.
    static let restFactor: Int64 = 20

    /// The account salt as hex for the remote hosts' quota config (REMOTE 11.1).
    public var saltHex: String { QuotaAccounts.saltHex }
    /// Where sign-in ids become keys.
    public var keys: QuotaAccountKeys { QuotaAccountKeys() }
    /// Called on the estimator's queue with every build.
    public var onBuild: (@Sendable (QuotaEstimateBuild) -> Void)?

    private let queue = DispatchQueue(label: "app.agentspeed.estimate", qos: .utility)
    /// The install id (QUOTAS 10.1), for the accounts without an id.
    let install: String
    private let data: URL?
    private let persists: Bool
    private let pricing: PriceBook?
    private let models: QuotaModelIds?
    private let clock: @Sendable () -> Int64

    private var history: QuotaEstimateHistory?
    /// Responses of the live engine by key: this computer's until the history covers them, hosts' for 8 days.
    private var live: [String: QuotaEstimateSpend] = [:]
    private var liveLines: [QuotaCodexLine.ID: QuotaCodexLine] = [:]
    /// The creators of the rollouts read live, with each one's newest line.
    private var liveCreators: [String: (creator: QuotaCodexCreator, lastMs: Int64)] = [:]
    private var codexKeys: [QuotaKeyEntry] = []
    private var knownHomes = QuotaCodexHomes()
    private var homeKeys: [String: String] = [:]
    private var claudeProfiles: [QuotaClaudeProfile] = []
    private var snapshots: [QuotaEstimateSnapshot] = []
    private var lastSnapshot: [QuotaEstimateSource: Int64] = [:]
    private var feeds: [QuotaEstimateSource: QuotaWindowFeed] = [:]
    private var stored = QuotaEstimateStore.empty
    private var enabled: Set<String> = []

    private var dirty = true
    private var scheduled = false
    private var lastBuildMs: Int64?
    private var lastBuildTookMs: Int64 = 0
    private var lastWriteMs: Int64?
    private var written: QuotaEstimateStore?
    private var heartbeat: DispatchSourceTimer?
    public private(set) var latest: QuotaEstimateBuild?

    /// `data` is the app's data folder (`<data>/quota/estimate-salt`, `estimate.json`); nil keeps everything in
    /// memory, as does an install id that cannot be written.
    public init(data: URL?, pricing: PriceBook?, clock: @escaping @Sendable () -> Int64 = { Int64((Date().timeIntervalSince1970 * 1000).rounded(.down)) }) {
        self.data = data
        self.pricing = pricing
        models = pricing.map(QuotaModelIds.init(pricing:))
        self.clock = clock
        if let data, let install = QuotaInstallId.loadOrCreate(data: data) {
            self.install = install
            persists = true
        } else {
            install = QuotaInstallId.ephemeral()
            persists = false
        }
        if persists, let data {
            queue.async { [self] in stored = QuotaEstimateStore.load(data: data) ?? .empty }
        }
    }

    deinit {
        heartbeat?.cancel()
    }

    /// Starts the minute heartbeat (weights decay and resets pass without new input).
    public func start() {
        queue.async { [self] in
            guard heartbeat == nil else { return }
            let timer = DispatchSource.makeTimerSource(queue: queue)
            timer.schedule(deadline: .now() + .milliseconds(Int(Self.heartbeatMs)),
                           repeating: .milliseconds(Int(Self.heartbeatMs)), leeway: .seconds(5))
            timer.setEventHandler { [weak self] in
                self?.dirty = true
                self?.buildNow()
            }
            timer.resume()
            heartbeat = timer
            needsBuild()
        }
    }

    public func stop() {
        queue.sync {
            heartbeat?.cancel()
            heartbeat = nil
        }
    }

    // MARK: Inputs

    /// The sources whose quota switch is on: only their values are observed.
    public func setEnabled(_ sources: Set<SourceKind>) {
        let names = Set(sources.map(\.rawValue))
        queue.async { [self] in
            guard enabled != names else { return }
            enabled = names
            needsBuild()
        }
    }

    public func historyUpdated(_ next: QuotaEstimateHistory) {
        queue.async { [self] in
            history = next
            live = live.filter { $0.value.host != nil || $0.value.endMs >= next.cutMs }
            needsBuild()
        }
    }

    public func spend(_ record: ResponseRecord) {
        guard QuotaEstimateSpend.sources.contains(record.source), let models,
              record.endMs >= clock() - QuotaEstimateConstants.keepMs else { return }
        queue.async { [self] in
            guard let item = QuotaEstimateSpend(record, cost: record.costMicroUsd, models: models) else { return }
            if item.host == nil, let cut = history?.cutMs, item.endMs < cut { return }
            guard live[record.key] != item else { return }
            live[record.key] = item
            needsBuild()
        }
    }

    public func codexLines(_ lines: [QuotaCodexLine], creator: QuotaCodexCreator?) {
        queue.async { [self] in
            for line in lines { liveLines[line.id] = line }
            if let creator, let last = lines.last { liveCreators[last.file] = (creator, last.ts) }
            needsBuild()
        }
    }

    public func codexHomes(_ homes: QuotaCodexHomes) {
        queue.async { [self] in
            guard knownHomes != homes else { return }
            knownHomes = homes
            needsBuild()
        }
    }

    /// The keys that the `auth.json` of Orca's account homes name now, by home. A home belongs to one account for its whole
    /// life, so a key stays when the file or the home goes away.
    public func codexHomeSignIns(_ keys: [String: String]) {
        queue.async { [self] in
            let next = homeKeys.merging(keys) { $1 }
            guard next != homeKeys else { return }
            homeKeys = next
            if knownHomes.several { needsBuild() }
        }
    }

    /// The key of `auth.json`'s `tokens.account_id` as read at `at`; only a change is kept.
    public func codexSignIn(key: String, at: Int64) {
        queue.async { [self] in
            if let last = codexKeys.last {
                guard last.key != key else { return }
            } else if latestStored("codex")?.key == key {
                return
            }
            codexKeys.append(QuotaKeyEntry(at: at, key: key))
            needsBuild()
        }
    }

    /// `.claude.json`'s `oauthAccount` as keys; only a change is kept.
    public func claudeSignIn(_ profile: QuotaClaudeProfile) {
        queue.async { [self] in
            if let last = claudeProfiles.last, Self.same(last.entry, profile.entry), last.orgKey == profile.orgKey { return }
            if claudeProfiles.isEmpty, let stored = latestStored("claudeCode"), Self.same(stored, profile.entry),
               stored.orgKey == profile.orgKey { return }
            claudeProfiles.append(profile)
            needsBuild()
        }
    }

    /// A source's snapshot (Claude CLI, Desktop with its organization's key, phase 2, a host's with the relay's key).
    /// Claude Code's and Antigravity's arrive window by window (QUOTAS 5.6, 9.4 *Missing windows*).
    public func snapshot(_ snapshot: QuotaSnapshot, host: String? = nil, orgKey: String? = nil,
                         account: String? = nil, plan: String? = nil, tier: String? = nil) {
        queue.async { [self] in
            let source = QuotaEstimateSource(source: snapshot.source.rawValue, host: host)
            if snapshot.source == .claudeCode || snapshot.source == .antigravity {
                let groups = feeds[source, default: QuotaWindowFeed()].take(snapshot)
                guard !groups.isEmpty else { return }
                for group in groups {
                    snapshots.append(QuotaEstimateSnapshot(
                        source: source.source, host: host, observedMs: group.observedMs, windows: group.windows,
                        orgKey: orgKey, account: account, plan: plan, tier: tier))
                }
                needsBuild()
                return
            }
            guard snapshot.source != .codex || host != nil, lastSnapshot[source] != snapshot.observedMs else { return }
            lastSnapshot[source] = snapshot.observedMs
            // Of several accounts a relay shows one at a time, now and then with an earlier line again.
            if snapshot.source == .codex, snapshots.contains(where: {
                $0.source == source.source && $0.host == host && $0.observedMs == snapshot.observedMs && $0.account == account
            }) { return }
            snapshots.append(QuotaEstimateSnapshot(
                source: source.source, host: host, observedMs: snapshot.observedMs, windows: snapshot.windows,
                orgKey: orgKey, account: account, plan: plan, tier: tier))
            needsBuild()
        }
    }

    /// Builds now if anything changed and writes the file (quit).
    public func flush() {
        queue.sync {
            if dirty { buildNow() }
            write(force: true)
        }
    }

    // MARK: Building

    private func needsBuild() {
        dirty = true
        guard !scheduled else { return }
        let now = clock()
        let interval = max(Self.buildIntervalMs, Self.restFactor * lastBuildTookMs)
        let wait = lastBuildMs.map { max(0, $0 + interval - now) } ?? 0
        scheduled = true
        queue.asyncAfter(deadline: .now() + .milliseconds(Int(wait))) { [weak self] in
            guard let self else { return }
            scheduled = false
            if dirty { buildNow() }
        }
    }

    private func buildNow() {
        let now = clock()
        let started = DispatchTime.now().uptimeNanoseconds
        prune(nowMs: now)
        let build = QuotaEstimateBuild(inputs(nowMs: now), salt: QuotaAccounts.salt, install: install, nowMs: now)
        dirty = false
        lastBuildMs = now
        lastBuildTookMs = Int64((DispatchTime.now().uptimeNanoseconds - started) / 1_000_000)
        latest = build
        onBuild?(build)
        write(force: false)
    }

    /// Everything gathered, the history's spend before its cut and the live engine's after it.
    func inputs(nowMs: Int64) -> QuotaEstimateInputs {
        var inputs = QuotaEstimateInputs()
        let cut = history?.cutMs ?? .min
        let keep = nowMs - QuotaEstimateConstants.keepMs
        var lines: [QuotaCodexLine.ID: QuotaCodexLine] = [:]
        // A file left unchanged keeps the share it was analysed with: only its last 8 days count.
        let files = (history?.files ?? [:]).sorted { $0.key < $1.key }
        let shares = files.map(\.value)
        inputs.codexHomes = knownHomes
        if knownHomes.several {
            inputs.codexHomeKeys = homeKeys
            for (path, share) in files {
                if let creator = share.creator { inputs.codexCreators[knownHomes.names[path] ?? path] = creator }
            }
            for (path, entry) in liveCreators { inputs.codexCreators[knownHomes.names[path] ?? path] = entry.creator }
        }
        inputs.spend.reserveCapacity(shares.reduce(live.count) { $0 + $1.spend.count })
        for share in shares {
            for item in share.spend where item.endMs < cut && item.endMs >= keep { inputs.spend.append(item) }
            for line in share.lines where line.ts >= keep { lines[line.id] = line }
        }
        let names = knownHomes.names
        if !names.isEmpty { Self.rename(&inputs.spend, &lines, names) }
        for (_, item) in live.sorted(by: { ($0.value.endMs, $0.key) < ($1.value.endMs, $1.key) })
        where item.host != nil || item.endMs >= cut {
            inputs.spend.append(names.isEmpty ? item : Self.renamed(item, names))
        }
        for var line in liveLines.values {
            if let name = names[line.file] { line.file = name }
            if lines[line.id] == nil { lines[line.id] = line }
        }
        let observesCodex = enabled.contains("codex")
        inputs.codexLines = observesCodex ? lines.values.sorted { ($0.file, $0.ts) < ($1.file, $1.ts) } : []
        inputs.codexKeys = codexKeys
        inputs.claudeProfiles = claudeProfiles
        // New values only of the sources whose quota switch is on; stored ones stay until they age out.
        inputs.snapshots = snapshots.filter { enabled.contains($0.source) }
        inputs.stored = stored
        inputs.priceVersion = pricing?.currentVersion ?? 0
        return inputs
    }

    /// The history, and lines read before a restart, can hold a linked rollout under another of its names than the live
    /// reader: one name, so that no line counts twice.
    private static func rename(_ spend: inout [QuotaEstimateSpend], _ lines: inout [QuotaCodexLine.ID: QuotaCodexLine],
                               _ names: [String: String]) {
        for at in spend.indices { spend[at] = renamed(spend[at], names) }
        for id in lines.keys.filter({ names[$0.file] != nil }) {
            guard var line = lines.removeValue(forKey: id), let name = names[id.file] else { continue }
            line.file = name
            if lines[line.id]?.tLo == nil { lines[line.id] = line }
        }
    }

    private static func renamed(_ item: QuotaEstimateSpend, _ names: [String: String]) -> QuotaEstimateSpend {
        guard let file = item.file, let name = names[file] else { return item }
        var item = item
        item.file = name
        item.codexLine?.file = name
        return item
    }

    private func prune(nowMs: Int64) {
        let keep = nowMs - QuotaEstimateConstants.keepMs
        live = live.filter { $0.value.endMs >= keep }
        liveLines = liveLines.filter { $0.value.ts >= keep }
        liveCreators = liveCreators.filter { $0.value.lastMs >= keep }
        snapshots.removeAll { $0.observedMs < keep }
    }

    private func write(force: Bool) {
        guard persists, let data, let build = latest else { return }
        let now = clock()
        guard force || lastWriteMs.map({ now - $0 >= Self.writeIntervalMs }) ?? true else { return }
        let store = build.store()
        guard store != written else { return }
        do {
            try store.write(data: data)
            written = store
            lastWriteMs = now
        } catch {
            // Tried again at the next build.
        }
    }

    private func latestStored(_ source: String) -> QuotaEstimateStore.Key? {
        stored.keys.filter { $0.source == source }.max { $0.at < $1.at }
    }

    private static func same(_ a: QuotaKeyEntry, _ b: QuotaKeyEntry) -> Bool {
        a.key == b.key && a.plan == b.plan && a.tier == b.tier
    }

    private static func same(_ stored: QuotaEstimateStore.Key, _ entry: QuotaKeyEntry) -> Bool {
        stored.key == entry.key && stored.plan == entry.plan && stored.tier == entry.tier
    }
}
