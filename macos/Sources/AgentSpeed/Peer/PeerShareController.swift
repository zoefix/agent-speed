import AgentSpeedCore
import Foundation

enum PeerShareFailure: Equatable { case directory, socket, permission, unavailable }
enum PeerSharePhase: Equatable { case stopped, listening, failed(PeerShareFailure) }

@MainActor
@Observable
final class PeerShareController {
    private(set) var phase: PeerSharePhase = .stopped
    private(set) var isActive = false
    var feedAttached: Bool { liveToken != nil }
    var opening: Bool { phase == .stopped && isActive }

    private let settings: AppSettings
    private let store: SpeedStore
    private let quotas: () -> [PeerQuotaReading]
    private let path: String
    @ObservationIgnored private weak var monitor: LiveMonitor?
    @ObservationIgnored private var server: PeerProvider?
    @ObservationIgnored private var loop: ObservationLoop?
    @ObservationIgnored private var liveToken: UUID?
    @ObservationIgnored private var history = PeerLocalHistory.empty
    @ObservationIgnored private var lastQuota: [PeerQuotaReading]?

    init(settings: AppSettings, store: SpeedStore, quotas: @escaping () -> [PeerQuotaReading],
         path: String = PeerSocketPath.defaultSocketPath()) {
        self.settings = settings
        self.store = store
        self.quotas = quotas
        self.path = path
    }

    func activate(monitor: LiveMonitor) {
        guard !isActive else { return }
        isActive = true
        self.monitor = monitor
        loop = ObservationLoop { [weak self] in self?.apply() }
    }

    func shutdown() {
        isActive = false
        loop?.cancel()
        loop = nil
        stopServer()
    }

    func noteLocalHistory(_ sample: PeerLocalHistory) {
        history = sample
        server?.noteHistory(sample)
    }

    func preview(_ phase: PeerSharePhase) {
        isActive = true
        self.phase = phase
    }

    private func apply() {
        guard PeerSocketServer.shouldListen(networkEnabled: settings.networkEnabled,
                                            sharingEnabled: settings.peerShareEnabled) else {
            stopServer()
            return
        }
        if server == nil {
            let provider = PeerProvider(identity: PeerIdentity(version: UpdateConfiguration.bundleVersion,
                                                               arch: PeerIdentity.machineArch))
            server = provider
            // Stage the existing values before accept: a client can send start and history in one write.
            provider.noteHistory(history)
            publishQuota()
            provider.start(at: path) { [weak self, weak provider] status in
                DispatchQueue.main.async {
                    guard let self, let provider, self.server === provider else { return }
                    self.updateFeed(provider, connected: status.state == .listening && status.clients > 0)
                    switch status.state {
                    case .stopped: self.phase = .stopped
                    case .listening: self.phase = .listening
                    case .failed:
                        switch status.failure {
                        case .directoryNotOwned, .directoryNotPrivate: self.phase = .failed(.directory)
                        case .symlinkRefused, .socketNotOwned: self.phase = .failed(.permission)
                        case .inUse: self.phase = .failed(.unavailable)
                        default: self.phase = .failed(.socket)
                        }
                    }
                }
            }
        } else { publishQuota() }
    }

    /// Listening is the default. Copy engine state only while a client is actually reading it.
    private func updateFeed(_ provider: PeerProvider, connected: Bool) {
        guard connected != feedAttached else { return }
        if connected {
            liveToken = store.addLiveListener { [weak self] _ in self?.publishQuota() }
            publishQuota()
            monitor?.setPeerFeed { [weak provider] frame in provider?.note(frame) }
        } else {
            detachFeed()
        }
    }

    private func publishQuota() {
        let readings = quotas()
        guard readings != lastQuota else { return }
        lastQuota = readings
        server?.noteQuota(readings)
    }

    private func detachFeed() {
        if let liveToken { store.removeLiveListener(liveToken) }
        liveToken = nil
        monitor?.setPeerFeed(nil)
    }

    private func stopServer() {
        detachFeed()
        server?.stop()
        server = nil
        lastQuota = nil
        phase = .stopped
    }
}
