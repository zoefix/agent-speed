import AgentSpeedCore

/// What Settings → Remote Hosts says about sharing this Mac. One sentence, and the one thing to do next.
@MainActor
enum PeerShareText {
    enum Display: Equatable {
        case off
        case networkOff
        case opening
        case listening
        case failed(PeerShareFailure)
    }

    static func display(network: Bool, enabled: Bool, phase: PeerSharePhase, opening: Bool) -> Display {
        if !network { return .networkOff }
        if !enabled { return .off }
        if opening, phase == .stopped { return .opening }
        switch phase {
        case .stopped: return .opening
        case .listening: return .listening
        case .failed(let failure): return .failed(failure)
        }
    }

    static func sentence(_ display: Display, l10n: Localizer) -> String {
        switch display {
        case .off: l10n("mac.remote.share.status.off")
        case .networkOff: l10n("mac.remote.share.status.networkOff")
        case .opening: l10n("mac.remote.share.status.opening")
        case .listening: l10n("mac.remote.share.status.listening")
        case .failed(.directory): l10n("mac.remote.share.status.directory")
        case .failed(.socket): l10n("mac.remote.share.status.socket")
        case .failed(.permission): l10n("mac.remote.share.status.permission")
        case .failed(.unavailable): l10n("mac.remote.share.status.unavailable")
        }
    }

    static func dot(_ display: Display) -> RemoteDotKind {
        switch display {
        case .listening: .connected
        case .opening: .progress
        case .failed: .attention
        case .off, .networkOff: .idle
        }
    }
}
