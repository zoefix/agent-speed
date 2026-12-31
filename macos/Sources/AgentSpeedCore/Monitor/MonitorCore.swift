import Foundation
import os

struct PeerFrameFeed: Sendable {
    typealias Handler = @Sendable (PeerLiveFrame) -> Void
    // A bare Handler? as generic inout state can acquire another pair of Swift
    // reabstraction thunks on each withLock read, eventually overflowing the monitor stack.
    private struct State: Sendable { var handler: Handler? }
    private let state = OSAllocatedUnfairLock(initialState: State())

    func set(_ handler: Handler?) {
        state.withLock { $0.handler = handler }
    }

    func send(_ frame: @autoclosure () -> PeerLiveFrame) {
        let snapshot = state.withLock { $0 }
        snapshot.handler?(frame())
    }
}

/// Runs a `TranscriptSession` on a private serial queue: seeding, FSEvents, the fallback stat loop,
/// rediscovery and periodic publishing.
///
/// `@unchecked Sendable`: every mutable property is only touched on `queue`; the cancellation flag and the requested
/// source sets are locked.
final class MonitorCore: RemoteFeedSink, @unchecked Sendable {
    static let publishInterval: DispatchTimeInterval = .milliseconds(500)
    static let pollInterval: DispatchTimeInterval = .seconds(1)
    static let rediscoveryInterval: DispatchTimeInterval = .seconds(10)
    static let changeDebounce: DispatchTimeInterval = .milliseconds(80)
    static let watcherLatency: TimeInterval = 0.1

    private let configuration: MonitorConfiguration
    private let pricing: PriceBook?
    private let spendSink: (any QuotaSpendSink)?
    private let mailbox: SnapshotMailbox
    /// `rediscoveryInterval`, except in tests.
    private let rediscoveryEvery: DispatchTimeInterval
    private let queue = DispatchQueue(label: "app.agentspeed.monitor", qos: .utility)
    /// Whole-file reads (METRICS 5.3), one at a time, off the live loop.
    private let wholeFileQueue = DispatchQueue(label: "app.agentspeed.monitor.whole-file", qos: .utility)
    /// Runs before each whole-file read on its queue; tests use it to make a read slow.
    private let wholeFileReadHook: (@Sendable (String) -> Void)?
    private let cancelled = OSAllocatedUnfairLock(initialState: false)
    /// Subsets whose measured peak each snapshot reports (METRICS 6.8).
    private let subsets: OSAllocatedUnfairLock<Set<SubsetKey>>
    /// The remote hosts' received state (REMOTE 7), kept by the owner across restarts.
    private let remoteFeed: RemoteFeed?
    /// Local peer frames. Touched from the owner's queue and from `queue`.
    private let peerFeed = PeerFrameFeed()

    private var session: TranscriptSession?
    /// The stored performance history (METRICS 6.11), applied to every session this core creates.
    private var perfHistory: [PerfDayRecord] = []
    /// Live reporting's watch epoch (METRICS 11.10), applied to every session this core creates.
    private var reportWatch: Int?
    private var watcher: DirectoryWatcher?
    private var watchedPaths: [String] = []
    private var timers: [DispatchSourceTimer] = []
    private var isLive = false
    private var dirtyPaths: Set<String> = []
    private var needsRescan = false
    private var flushScheduled = false
    /// When the earliest read that changed the engine since the last snapshot began (METRICS 11.9, Observations).
    private var observedAtMs: Int64?
    private var remotePublishScheduled = false

    init(
        configuration: MonitorConfiguration,
        mailbox: SnapshotMailbox,
        subsets: Set<SubsetKey> = [],
        pricing: PriceBook? = nil,
        spendSink: (any QuotaSpendSink)? = nil,
        remoteFeed: RemoteFeed? = nil,
        rediscoveryInterval: DispatchTimeInterval = MonitorCore.rediscoveryInterval,
        wholeFileReadHook: (@Sendable (String) -> Void)? = nil
    ) {
        self.configuration = configuration
        self.pricing = pricing
        self.spendSink = spendSink
        self.mailbox = mailbox
        rediscoveryEvery = rediscoveryInterval
        self.subsets = OSAllocatedUnfairLock(initialState: subsets)
        self.remoteFeed = remoteFeed
        self.wholeFileReadHook = wholeFileReadHook
    }

    /// An abandoned core (its owner released it without `stop()`) still releases its timers and stream.
    deinit {
        for timer in timers { timer.cancel() }
        watcher?.stop()
    }

    func start() {
        queue.async { [self] in bootstrap() }
    }

    /// Stops asynchronously; seeding in progress is abandoned at the next file boundary.
    func stop() {
        cancelled.withLock { $0 = true }
        queue.async { [self] in teardown() }
    }

    private var isCancelled: Bool { cancelled.withLock { $0 } }

    /// The stored performance history (METRICS 6.11): the score card's baselines follow it.
    func setPerfHistory(_ records: [PerfDayRecord]) {
        queue.async { [weak self] in
            guard let self else { return }
            perfHistory = records
            guard let session else { return }
            session.setPerfHistory(records)
            if isLive { publish() }
        }
    }

    /// Live reporting's watch (METRICS 11.10 *Watch*): the epoch completions count in, nil while it is off.
    func setReportWatch(_ epoch: Int?) {
        queue.async { [weak self] in
            guard let self else { return }
            reportWatch = epoch
            session?.setReportWatch(epoch)
        }
    }

    func setPeerFeed(_ feed: (@Sendable (PeerLiveFrame) -> Void)?) {
        peerFeed.set(feed)
        guard feed != nil else { return }
        // Seed a new reader immediately, even when no local roots are available and ticks are paused.
        queue.async { [weak self] in
            guard let self, let session, !isCancelled else { return }
            let now = Date()
            emitPeer(session: session, context: SnapshotContext(session: session, todayStartMs: Self.todayStartMs(for: now)), now: now)
        }
    }

    func setSubsets(_ sets: Set<SubsetKey>) {
        let changed = subsets.withLock { current in
            guard current != sets else { return false }
            current = sets
            return true
        }
        guard changed else { return }
        queue.async { [weak self] in self?.publish() }
    }

    // MARK: - Lifecycle

    private func bootstrap() {
        guard !isCancelled else { return }
        let session = TranscriptSession(configuration: configuration, pricing: pricing, spendSink: spendSink)
        session.wholeFileReads = { [weak self] job in self?.scheduleWholeFileRead(job) }
        session.setPerfHistory(perfHistory)
        session.setReportWatch(reportWatch)
        self.session = session
        guard session.hasAvailableRoot || remoteFeed?.hasHosts == true else {
            publishPlaceholder(.noSources, session: session)
            timers = [makeTimer(every: rediscoveryEvery) { [weak self] in self?.retryBootstrap() }]
            return
        }
        seedAndGoLive(session)
    }

    private func retryBootstrap() {
        guard let session, !isLive else { return }
        if session.piRootsChanged || session.openclawRootsChanged { return restart() }
        session.refreshAvailability()
        guard session.hasAvailableRoot || remoteFeed?.hasHosts == true else { return }
        cancelTimers()
        seedAndGoLive(session)
    }

    private func seedAndGoLive(_ session: TranscriptSession) {
        let now = Date()
        let todayStartMs = Self.todayStartMs(for: now)
        let context = SnapshotContext(session: session, todayStartMs: todayStartMs)
        let mailbox = self.mailbox
        let gate = ProgressGate()
        mailbox.post(SnapshotBuilder.placeholder(state: .starting(progress: 0), context: context, now: now))
        emitPeerProgress(0, now: now)

        let cancelled = self.cancelled
        _ = session.seed(
            todayStartMs: todayStartMs,
            progress: { [weak self] value in
                guard gate.admit(value) else { return }
                let now = Date()
                mailbox.post(SnapshotBuilder.placeholder(state: .starting(progress: value), context: context, now: now))
                self?.emitPeerProgress(value, now: now)
            },
            isCancelled: { cancelled.withLock { $0 } }
        )
        guard !isCancelled else { return }
        // Seeding decodes hundreds of megabytes in parallel; hand the freed pages back instead of keeping them dirty.
        malloc_zone_pressure_relief(nil, 0)
        // The hosts' received state joins as seeded, before the peak is established (REMOTE 7 *Monitor restart*).
        if let remoteFeed { session.applyRemote(remoteFeed.attach(self)) }

        // Establish today's peak from the backlog so the first live tick cannot announce a stale record.
        let seededNow = Date()
        _ = session.advance(
            nowMs: Clock.milliseconds(seededNow), todayStartMs: Self.todayStartMs(for: seededNow), emitsEvents: false,
            subsets: subsets.withLock { $0 }
        )
        isLive = true
        updateWatcher()
        timers = [
            makeTimer(every: Self.publishInterval, leeway: .milliseconds(50)) { [weak self] in self?.publish() },
            makeTimer(every: Self.pollInterval, leeway: .milliseconds(100)) { [weak self] in self?.poll() },
            makeTimer(every: rediscoveryEvery, leeway: .seconds(1)) { [weak self] in self?.rediscover() },
        ]
        publish()
    }

    private func restart() {
        teardown()
        dirtyPaths.removeAll()
        needsRescan = false
        bootstrap()
    }

    private func teardown() {
        remoteFeed?.detach(self)
        cancelTimers()
        watcher?.stop()
        watcher = nil
        watchedPaths = []
        session = nil
        isLive = false
    }

    // MARK: - Change handling

    private func handle(_ events: [DirectoryWatcher.Event]) {
        guard isLive else { return }
        for event in events {
            if event.needsRescan {
                needsRescan = true
            } else {
                dirtyPaths.insert(event.path)
            }
        }
        guard !flushScheduled else { return }
        flushScheduled = true
        queue.asyncAfter(deadline: .now() + Self.changeDebounce) { [weak self] in self?.flush() }
    }

    private func flush() {
        flushScheduled = false
        guard let session, isLive else { return }
        let began = Clock.monotonicMs()
        var changed = false
        if needsRescan {
            needsRescan = false
            changed = session.rediscover(todayStartMs: Self.todayStartMs(for: Date()))
            updateWatcher()
        }
        let paths = dirtyPaths
        dirtyPaths.removeAll()
        changed = session.handleChanges(atCanonicalPaths: paths) || changed
        if changed {
            observe(began)
            publish()
        }
    }

    private func scheduleWholeFileRead(_ job: WholeFileRead) {
        let hook = wholeFileReadHook
        wholeFileQueue.async { [weak self] in
            guard let self, !isCancelled else { return }
            hook?(job.path)
            let began = Clock.monotonicMs()
            let result = job.perform()
            queue.async { [weak self] in self?.finishWholeFileRead(result, began: began) }
        }
    }

    private func finishWholeFileRead(_ result: WholeFileResult, began: Int64) {
        guard let session, isLive else { return }
        if session.completeWholeFileRead(result) {
            observe(began)
            publish()
        }
    }

    private func poll() {
        guard let session, isLive else { return }
        let began = Clock.monotonicMs()
        if session.pollRecentFiles(nowMs: Clock.milliseconds(Date())) {
            observe(began)
            publish()
        }
    }

    private func rediscover() {
        guard let session, isLive else { return }
        // A new or removed Pi folder, OpenClaw state folder or agent-scoped Codex home is read like at startup: older
        // files from their end, with one dedupe set.
        if session.piRootsChanged || session.openclawRootsChanged { return restart() }
        let began = Clock.monotonicMs()
        let changed = session.rediscover(todayStartMs: Self.todayStartMs(for: Date()))
        updateWatcher()
        if changed {
            observe(began)
            publish()
        }
    }

    // MARK: - Remote hosts

    func remoteFeed(_ changes: [RemoteFeedChange]) {
        queue.async { [weak self] in self?.applyRemote(changes) }
    }

    /// A host's lines are applied between reads of local files; snapshots follow after a short debounce, so a burst
    /// of lines costs one engine tick.
    private func applyRemote(_ changes: [RemoteFeedChange]) {
        guard let session, isLive else { return }
        let began = Clock.monotonicMs()
        guard session.applyRemote(changes) else { return }
        observe(began)
        guard !remotePublishScheduled else { return }
        remotePublishScheduled = true
        queue.asyncAfter(deadline: .now() + Self.changeDebounce) { [weak self] in
            guard let self else { return }
            remotePublishScheduled = false
            publish()
        }
    }

    private func observe(_ began: Int64) {
        observedAtMs = min(observedAtMs ?? began, began)
    }

    private func publish() {
        guard let session, isLive else { return }
        let began = Clock.monotonicMs()
        if session.readDirtyDatabases() { observe(began) }
        let now = Date()
        let todayStartMs = Self.todayStartMs(for: now)
        let requested = subsets.withLock { $0 }
        let (output, events) = session.advance(
            nowMs: Clock.milliseconds(now), todayStartMs: todayStartMs, emitsEvents: true, subsets: requested
        )
        let context = SnapshotContext(session: session, todayStartMs: todayStartMs)
        var snapshot = SnapshotBuilder.running(output, context: context)
        snapshot.observedAtMs = observedAtMs
        observedAtMs = nil
        mailbox.post(snapshot, events: events)
        emitPeer(session: session, context: context, now: now)
    }

    private func publishPlaceholder(_ state: MonitorState, session: TranscriptSession) {
        let now = Date()
        let context = SnapshotContext(session: session, todayStartMs: Self.todayStartMs(for: now))
        mailbox.post(SnapshotBuilder.placeholder(state: state, context: context, now: now))
        emitPeer(session: session, context: context, now: now)
    }

    /// Seeding frames carry only progress. A full frame is this computer's engine state, never a remote host's.
    private func emitPeer(session: TranscriptSession, context: SnapshotContext, now: Date) {
        peerFeed.send(PeerLiveCapture.frame(session: session, context: context, nowMs: Clock.milliseconds(now)))
    }

    private func emitPeerProgress(_ progress: Double, now: Date) {
        peerFeed.send(PeerLiveFrame.seeding(nowMs: Clock.milliseconds(now), progress: progress))
    }

    // MARK: - Helpers

    private func updateWatcher() {
        guard let session else { return }
        let paths = session.watchedPaths
        guard paths != watchedPaths || watcher == nil else { return }
        watcher?.stop()
        watcher = DirectoryWatcher(paths: paths, queue: queue, latency: Self.watcherLatency) { [weak self] events in
            self?.handle(events)
        }
        watchedPaths = watcher == nil ? [] : paths
    }

    private func makeTimer(
        every interval: DispatchTimeInterval,
        leeway: DispatchTimeInterval = .milliseconds(250),
        handler: @escaping @Sendable () -> Void
    ) -> DispatchSourceTimer {
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + interval, repeating: interval, leeway: leeway)
        timer.setEventHandler(handler: handler)
        timer.resume()
        return timer
    }

    private func cancelTimers() {
        for timer in timers { timer.cancel() }
        timers = []
    }

    /// Local midnight from the user's current calendar and time zone.
    static func todayStartMs(for date: Date) -> Int64 {
        Clock.milliseconds(Calendar.current.startOfDay(for: date))
    }
}

/// Lets seeding progress through in steps of at least 2 %.
private final class ProgressGate: Sendable {
    private let last = OSAllocatedUnfairLock(initialState: 0.0)

    func admit(_ value: Double) -> Bool {
        last.withLock { last in
            guard value >= 1 || value - last >= 0.02 else { return false }
            last = value
            return true
        }
    }
}
