import Foundation

/// Each listener owns one set of sessions. Only the socket queue touches the sessions.
public final class PeerProvider: @unchecked Sendable {
    private let socket = PeerSocketServer()
    private var peers: PeerConnections
    private let timer: DispatchSourceTimer

    public init(identity: PeerIdentity) {
        peers = PeerConnections(identity: identity)
        timer = DispatchSource.makeTimerSource(queue: socket.queue)
        socket.onClient = { [weak self] id in
            guard let self else { return }
            if peers.ids.isEmpty {
                timer.schedule(deadline: .now() + .milliseconds(250), repeating: .milliseconds(250))
            }
            peers.opened(id, nowMs: Clock.milliseconds(Date()))
        }
        socket.onClientClosed = { [weak self] id, _ in
            guard let self else { return }
            peers.closed(id)
            if peers.ids.isEmpty { timer.schedule(deadline: .distantFuture) }
        }
        socket.onLine = { [weak self] id, line in
            guard let self else { return }
            if let data = peers.line(id, line, nowMs: Clock.milliseconds(Date())) { socket.send(data, to: id) }
            if !peers.ids.contains(id) { socket.close(id) }
        }
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            let before = peers.ids
            send(peers.tick(nowMs: Clock.milliseconds(Date())))
            for id in before.subtracting(peers.ids) { socket.close(id) }
        }
        timer.resume()
    }

    public func start(at path: String, status: @escaping @Sendable (PeerSocketStatus) -> Void) {
        socket.onStatus = status
        socket.start(at: path)
    }

    public func stop() {
        socket.stop()
        timer.cancel()
    }

    public func note(_ frame: PeerLiveFrame) {
        socket.queue.async { [weak self] in
            guard let self else { return }
            send(peers.note(frame, nowMs: Clock.milliseconds(Date())))
        }
    }

    public func noteHistory(_ history: PeerLocalHistory) {
        socket.queue.async { [weak self] in self?.peers.noteHistory(history) }
    }

    public func noteQuota(_ readings: [PeerQuotaReading]) {
        socket.queue.async { [weak self] in
            guard let self else { return }
            send(peers.noteQuota(readings))
        }
    }

    private func send(_ replies: [PeerSocketClientID: Data]) {
        for (id, data) in replies { socket.send(data, to: id) }
    }
}
