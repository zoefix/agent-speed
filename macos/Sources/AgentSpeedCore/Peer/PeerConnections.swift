import Foundation

/// One `PeerSession` per accepted client. Lines differ per client (its `start`, clock and watch), so each
/// result is for `PeerSocketServer.send`, not `publish`.
public struct PeerConnections {
    public var identity: PeerIdentity

    private var sessions: [PeerSocketClientID: PeerSession] = [:]
    private var frame: PeerLiveFrame?
    private var seeding: PeerLiveFrame?
    private var history = PeerLocalHistory.empty
    private var readings: [PeerQuotaReading] = []
    private var bridge: PeerQuotaBridge?

    public init(identity: PeerIdentity = .current) {
        self.identity = identity
    }

    public mutating func noteHistory(_ history: PeerLocalHistory) {
        self.history = history
        for id in sessions.keys {
            sessions[id]?.noteHistory(history)
        }
    }

    public mutating func noteQuota(_ readings: [PeerQuotaReading], bridge: PeerQuotaBridge? = nil) -> [PeerSocketClientID: Data] {
        self.readings = readings
        self.bridge = bridge
        var out: [PeerSocketClientID: Data] = [:]
        for id in sessions.keys {
            guard var session = take(id) else { continue }
            let turn = session.noteQuota(readings, bridge: bridge)
            sessions[id] = session
            if let bytes = joined(turn.lines) { out[id] = bytes }
        }
        return out
    }

    /// A client connected. Nothing is written until its `start` line; the latest local frame is already staged.
    public mutating func opened(_ id: PeerSocketClientID, nowMs: Int64) {
        var session = PeerSession(identity: identity)
        _ = session.tick(nowMs: nowMs)
        session.noteHistory(history)
        if !readings.isEmpty || bridge != nil { _ = session.noteQuota(readings, bridge: bridge) }
        if let frame { _ = session.note(frame, nowMs: nowMs) }
        if let seeding { _ = session.note(seeding, nowMs: nowMs) }
        sessions[id] = session
    }

    public mutating func line(_ id: PeerSocketClientID, _ line: Data, nowMs: Int64) -> Data? {
        guard var session = take(id) else { return nil }
        let turn = session.receiveLine(line, nowMs: nowMs)
        if turn.closed {
            sessions[id] = nil
        } else {
            sessions[id] = session
        }
        return joined(turn.lines)
    }

    public mutating func note(_ frame: PeerLiveFrame, nowMs: Int64) -> [PeerSocketClientID: Data] {
        if frame.seeding {
            seeding = frame
        } else {
            self.frame = frame
            seeding = nil
        }
        var out: [PeerSocketClientID: Data] = [:]
        for id in sessions.keys {
            guard var session = take(id) else { continue }
            let turn = session.note(frame, nowMs: nowMs)
            sessions[id] = session
            if let bytes = joined(turn.lines) { out[id] = bytes }
        }
        return out
    }

    public mutating func tick(nowMs: Int64) -> [PeerSocketClientID: Data] {
        var out: [PeerSocketClientID: Data] = [:]
        for id in sessions.keys {
            guard var session = take(id) else { continue }
            let turn = session.tick(nowMs: nowMs)
            if turn.closed {
                sessions[id] = nil
            } else {
                sessions[id] = session
            }
            if let bytes = joined(turn.lines) { out[id] = bytes }
        }
        return out
    }

    var ids: Set<PeerSocketClientID> { Set(sessions.keys) }

    public mutating func closed(_ id: PeerSocketClientID) {
        sessions[id] = nil
        if sessions.isEmpty {
            frame = nil
            seeding = nil
        }
    }

    private mutating func take(_ id: PeerSocketClientID) -> PeerSession? {
        guard var session = sessions[id] else { return nil }
        session.identity = identity
        return session
    }

    private func joined(_ lines: [Data]) -> Data? {
        guard !lines.isEmpty else { return nil }
        var data = Data()
        for line in lines { data.append(line) }
        return data
    }
}
