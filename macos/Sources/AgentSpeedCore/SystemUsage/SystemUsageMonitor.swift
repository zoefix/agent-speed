import Foundation
import Observation

/// The observable system usage the UI reads (METRICS 12). Published by `SystemUsageMonitor`; previews publish samples.
@MainActor
@Observable
public final class SystemUsageStore {
    public private(set) var snapshot = SystemUsageSnapshot.empty
    /// The last published value, compared without observing `snapshot`, so a caller that publishes while being observed
    /// (the sampler started from an observation loop) does not come to depend on it.
    @ObservationIgnored private var published = SystemUsageSnapshot.empty

    public init() {}

    public func publish(_ snapshot: SystemUsageSnapshot) {
        guard snapshot != published else { return }
        published = snapshot
        self.snapshot = snapshot
    }
}

/// Runs the sampler once per second while something shows its values (METRICS 12.1): it reads at once on start, and
/// on stop drops everything and publishes the empty snapshot. Otherwise no timer runs and nothing is read. Each read is
/// a few kernel calls, cheap enough for the main thread.
@MainActor
public final class SystemUsageMonitor {
    private let store: SystemUsageStore
    private let reader: SystemUsageReading
    private let clock: () -> Date
    private let interval: TimeInterval
    private var sampler = SystemUsageSampler()
    private var timer: Timer?

    public init(store: SystemUsageStore, reader: SystemUsageReading = MachSystemUsageReader(),
                clock: @escaping () -> Date = Date.init, interval: TimeInterval = 1) {
        self.store = store
        self.reader = reader
        self.clock = clock
        self.interval = interval
    }

    public var isRunning: Bool { timer != nil }

    /// True while the bar block is shown or the dashboard is open.
    public func setDemand(_ shown: Bool) {
        if shown { start() } else { stop() }
    }

    public func stop() {
        guard timer != nil else { return }
        timer?.invalidate()
        timer = nil
        sampler.reset()
        store.publish(.empty)
    }

    private func start() {
        guard timer == nil else { return }
        let timer = Timer(timeInterval: interval, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        timer.tolerance = interval / 10
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
        tick()
    }

    func tick() {
        store.publish(sampler.read(from: reader, at: clock()))
    }
}
