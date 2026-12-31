import Darwin
import Dispatch
import Foundation

/// `flock(2)` is hidden in Swift by the `flock` record-lock struct. Duplicate listeners take this exclusive lock.
@_silgen_name("flock")
private func peerFlock(_ fd: Int32, _ operation: Int32) -> Int32

/// Why a peer socket failed to listen. The server is not listening when `state` is `.failed`.
public enum PeerSocketFailure: String, Sendable, Equatable {
    case pathInvalid
    case pathTooLong
    case directoryNotOwned
    case directoryNotPrivate
    case symlinkRefused
    case notASocket
    case socketNotOwned
    case inUse
    case listenFailed
}

public enum PeerSocketState: String, Sendable, Equatable {
    case stopped
    case listening
    case failed
}

public struct PeerSocketStatus: Equatable, Sendable {
    public var state: PeerSocketState
    public var path: String
    public var clients: Int
    public var failure: PeerSocketFailure?

    public init(state: PeerSocketState, path: String, clients: Int, failure: PeerSocketFailure? = nil) {
        self.state = state
        self.path = path
        self.clients = clients
        self.failure = failure
    }

    public static let stopped = PeerSocketStatus(state: .stopped, path: "", clients: 0)
}

/// One accepted `nc -U` connection. Ids are unique for the life of the process, not reused.
public struct PeerSocketClientID: Hashable, Sendable {
    public let rawValue: UInt64
    public init(rawValue: UInt64) { self.rawValue = rawValue }
}

public enum PeerSocketCloseReason: String, Sendable, Equatable {
    /// The peer closed the connection, or the read failed.
    case peerClosed
    /// `stop`, a restart, or `close(_:)`.
    case localStop
    /// This client was not reading; other clients stay up.
    case backpressure
    /// An inbound line exceeded `maxLineBytes`. The line is not delivered.
    case lineTooLong
    case writeFailed
}

/// Caps for the listener. Values are clamped when the server starts.
public struct PeerSocketLimits: Equatable, Sendable {
    public static let defaultMaxClients = 8
    public static let hardMaxClients = 16
    /// App → relay lines are 4 MiB (`start` carries the price table). Relay → app lines are smaller and fit in this.
    /// Spec name for the app → relay ceiling (`start` with the price table).
    public static let maxLineBytes = RelayLineEncoder.maxLineBytes
    public static let defaultMaxLineBytes = maxLineBytes
    public static let hardMaxLineBytes = maxLineBytes
    /// Room for one full line plus the bytes already sitting in the per-client queue.
    public static let defaultHighWaterBytes = RelayLineEncoder.maxLineBytes * 2
    public static let hardHighWaterBytes = RelayLineEncoder.maxLineBytes * 2

    public var maxClients: Int
    public var maxLineBytes: Int
    public var outboundHighWaterBytes: Int

    public init(maxClients: Int = defaultMaxClients, maxLineBytes: Int = defaultMaxLineBytes,
                outboundHighWaterBytes: Int = defaultHighWaterBytes) {
        self.maxClients = maxClients
        self.maxLineBytes = maxLineBytes
        self.outboundHighWaterBytes = outboundHighWaterBytes
    }

    func sanitized() -> PeerSocketLimits {
        let line = min(max(1, maxLineBytes), Self.hardMaxLineBytes)
        let water = min(max(line, outboundHighWaterBytes), Self.hardHighWaterBytes)
        return PeerSocketLimits(maxClients: min(max(1, maxClients), Self.hardMaxClients), maxLineBytes: line,
                                 outboundHighWaterBytes: water)
    }
}

/// Where the remote Mac's `nc -U` connects, and the checks that decide whether a path may be bound.
public enum PeerSocketPath {
    /// `sockaddr_un.sun_path` holds 104 bytes including the terminating NUL.
    public static let maxBytes = 103
    public static let ncExecutable = "/usr/bin/nc"
    /// `$HOME/.cache/agent-speed/peer.sock`, relative to the home directory.
    public static let relativePath = ".cache/agent-speed/peer.sock"
    /// The remote login shell expands `$HOME`. Do not add `-u` (datagram), `-l` (listen) or `-d`. On this macOS,
    /// `/usr/bin/nc -U` is a stream connect. Keep stdin open for the session. A missing or stale socket makes `nc`
    /// exit 1 with empty stdout and stderr.
    public static let remoteCommand = #"/usr/bin/nc -U "$HOME/.cache/agent-speed/peer.sock""#

    public static func socketPath(home: String) -> String {
        let root = (home as NSString).expandingTildeInPath
        return (root as NSString).appendingPathComponent(relativePath)
    }

    public static func defaultSocketPath() -> String {
        socketPath(home: NSHomeDirectory())
    }

    /// Nil when `path` may be passed to `bind`. A too-long path is never truncated.
    public static func issue(_ path: String) -> PeerSocketFailure? {
        let bytes = Array(path.utf8)
        if bytes.isEmpty || bytes.first != UInt8(ascii: "/") || bytes.contains(0)
            || bytes.contains(UInt8(ascii: "\n")) || bytes.contains(UInt8(ascii: "\r")) {
            return .pathInvalid
        }
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        if parts.count < 2 { return .pathInvalid }
        for (index, part) in parts.enumerated() {
            if index == 0 {
                if !part.isEmpty { return .pathInvalid }
                continue
            }
            if part.isEmpty || part == "." || part == ".." { return .pathInvalid }
        }
        return bytes.count > maxBytes ? .pathTooLong : nil
    }

    static func parent(_ path: String) -> String {
        guard let slash = path.lastIndex(of: "/"), slash != path.startIndex else { return "/" }
        return String(path[..<slash])
    }
}

/// Same-user check used after `getpeereid`. Root is not this user unless the process itself is root.
enum PeerSocketPeer {
    static func isCurrentUser(_ uid: uid_t, current: uid_t = getuid()) -> Bool {
        uid == current
    }
}

/// Newline splitter that fails closed: a line over the cap aborts the client instead of being skipped.
private struct PeerLineBuffer {
    let maxBytes: Int
    private var partial: [UInt8] = []

    init(maxBytes: Int) { self.maxBytes = max(1, maxBytes) }

    mutating func feed(_ chunk: UnsafeRawBufferPointer, onLine: (Data) -> Void) -> Bool {
        guard let base = chunk.baseAddress, chunk.count > 0 else { return true }
        var index = 0
        while index < chunk.count {
            let remaining = chunk.count - index
            if let newline = memchr(base + index, 0x0A, remaining) {
                let end = base.distance(to: UnsafeRawPointer(newline))
                let length = end - index
                if partial.count + length > maxBytes { return false }
                if length > 0 {
                    partial.append(contentsOf: UnsafeRawBufferPointer(start: base + index, count: length))
                }
                var line = partial
                partial.removeAll(keepingCapacity: true)
                if line.last == UInt8(ascii: "\r") { line.removeLast() }
                onLine(Data(line))
                index = end + 1
            } else {
                if partial.count + remaining > maxBytes { return false }
                partial.append(contentsOf: UnsafeRawBufferPointer(start: base + index, count: remaining))
                return true
            }
        }
        return true
    }
}

/// Local `AF_UNIX` `SOCK_STREAM` listener for `/usr/bin/nc -U`. Bytes are not a protocol: the provider frames them.
///
/// The socket exists only while `start` has succeeded. `stop` closes existing streams and unlinks the socket, so a
/// new `nc` exits 1. Directory mode is 0700 and the socket mode is 0600, both owned by this uid; a peer
/// whose `getpeereid` uid differs is dropped. There is no TCP listener.
public final class PeerSocketServer: @unchecked Sendable {
    /// Sharing defaults off and still obeys the network master switch. The app calls `stop` when this is false.
    public static func shouldListen(networkEnabled: Bool, sharingEnabled: Bool = false) -> Bool {
        networkEnabled && sharingEnabled
    }

    /// Set before `start`, and not from another thread while the server is running. Invoked on the server queue.
    /// `send` / `publish` / `close` may be called directly from there. `start` and `stop` are queued behind the callback.
    public var onStatus: (@Sendable (PeerSocketStatus) -> Void)?
    /// A same-user client was accepted. Nothing is buffered for it: `send` the snapshot to this id, then `publish` live bytes.
    public var onClient: (@Sendable (PeerSocketClientID) -> Void)?
    public var onClientClosed: (@Sendable (PeerSocketClientID, PeerSocketCloseReason) -> Void)?
    /// One inbound line without its trailing newline. Oversized lines close the client and are not delivered.
    public var onLine: (@Sendable (PeerSocketClientID, Data) -> Void)?

    private let queueKey = DispatchSpecificKey<UInt8>()
    let queue: DispatchQueue
    private var limits = PeerSocketLimits().sanitized()
    private var status = PeerSocketStatus.stopped
    private var accepting = false
    private var suppressStatus = false
    private var nextID: UInt64 = 1
    private var listenFD: Int32 = -1
    private var listenSource: DispatchSourceRead?
    private var lockFD: Int32 = -1
    private var boundPath: String?
    private var boundDev: dev_t = 0
    private var boundInode: ino_t = 0
    private var clients: [PeerSocketClientID: Client] = [:]

    private static let lockName = ".peer.lock"
    private static let sendBufferBytes: Int32 = 65_536

    public init() {
        queue = DispatchQueue(label: "com.agentspeed.peer.socket")
        queue.setSpecific(key: queueKey, value: 1)
    }

    deinit {
        if DispatchQueue.getSpecific(key: queueKey) != nil {
            teardown(unlink: true)
        } else {
            queue.sync { teardown(unlink: true) }
        }
    }

    public func currentStatus() -> PeerSocketStatus {
        if DispatchQueue.getSpecific(key: queueKey) != nil { return status }
        return queue.sync { status }
    }

    public func start(at path: String, limits: PeerSocketLimits = PeerSocketLimits()) {
        queue.async { self.startOnQueue(path: path, limits: limits) }
    }

    public func stop() {
        if DispatchQueue.getSpecific(key: queueKey) != nil { queue.async { self.stopOnQueue() } }
        else { queue.sync { stopOnQueue() } }
    }

    /// Raw bytes to every current client, with no newline added. A client that would queue more than its high-water
    /// mark is closed; the others still get the bytes.
    public func publish(_ data: Data) {
        hop { self.publishOnQueue(data) }
    }

    /// Raw bytes to one client. Peer sessions differ (`start`, clock, watch), so the protocol must `send` per id.
    /// `publish` would deliver the same bytes to every connection.
    public func send(_ data: Data, to id: PeerSocketClientID) {
        hop { self.transmit(data, to: id) }
    }

    public func close(_ id: PeerSocketClientID) {
        hop { self.close(id, .localStop) }
    }

    // MARK: - Lifecycle

    private func hop(_ body: @escaping @Sendable () -> Void) {
        if DispatchQueue.getSpecific(key: queueKey) != nil { body() } else { queue.async(execute: body) }
    }

    private func startOnQueue(path: String, limits: PeerSocketLimits) {
        let limits = limits.sanitized()
        if status.state == .listening, status.path == path, self.limits == limits, accepting { return }
        teardown(unlink: true)
        self.limits = limits
        if let issue = PeerSocketPath.issue(path) {
            fail(issue, path: path)
            return
        }
        let directory = PeerSocketPath.parent(path)
        if let problem = ensureDirectory(directory) {
            fail(problem, path: path)
            return
        }
        if let problem = acquireLock(directory) {
            fail(problem, path: path)
            return
        }
        if let problem = reclaim(path) {
            fail(problem, path: path)
            return
        }
        if let problem = openListener(path) {
            fail(problem, path: path)
            return
        }
        status = PeerSocketStatus(state: .listening, path: path, clients: clients.count)
        onStatus?(status)
    }

    private func stopOnQueue() {
        teardown(unlink: true)
        guard status.state != .stopped || status.failure != nil else { return }
        status = PeerSocketStatus(state: .stopped, path: status.path, clients: 0)
        onStatus?(status)
    }

    private func fail(_ failure: PeerSocketFailure, path: String) {
        teardown(unlink: true)
        status = PeerSocketStatus(state: .failed, path: path, clients: 0, failure: failure)
        onStatus?(status)
    }

    private func teardown(unlink: Bool) {
        suppressStatus = true
        defer { suppressStatus = false }
        accepting = false
        if unlink, let path = boundPath {
            unlinkSocket(path: path, dev: boundDev, ino: boundInode)
        }
        boundPath = nil
        boundDev = 0
        boundInode = 0
        if let source = listenSource {
            listenSource = nil
            listenFD = -1
            source.cancel()
        } else if listenFD >= 0 {
            Darwin.close(listenFD)
            listenFD = -1
        }
        for id in Array(clients.keys) { close(id, .localStop) }
        if lockFD >= 0 {
            Darwin.close(lockFD)
            lockFD = -1
        }
    }

    // MARK: - Directory, lock, stale socket

    private func ensureDirectory(_ directory: String) -> PeerSocketFailure? {
        var missing: [String] = []
        var cursor = directory
        while cursor != "/" {
            var st = stat()
            if Darwin.lstat(cursor, &st) == 0 {
                if cursor == directory { return makePrivate(cursor) }
                let kind = st.st_mode & S_IFMT
                if kind == S_IFLNK { return .symlinkRefused }
                if kind == S_IFDIR { break }
                return .directoryNotPrivate
            }
            if errno != ENOENT { return .directoryNotPrivate }
            missing.append(cursor)
            let parent = PeerSocketPath.parent(cursor)
            if parent == cursor { return .directoryNotPrivate }
            cursor = parent
        }
        for path in missing.reversed() {
            if Darwin.mkdir(path, 0o700) != 0, errno != EEXIST { return .directoryNotPrivate }
        }
        return makePrivate(directory)
    }

    /// `O_NOFOLLOW` so a symlink is refused instead of `chmod` changing its target. Only this directory is tightened.
    private func makePrivate(_ directory: String) -> PeerSocketFailure? {
        let fd = Darwin.open(directory, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        if fd < 0 {
            // Darwin can return ENOTDIR for O_DIRECTORY | O_NOFOLLOW on a symlink.
            var st = stat()
            if Darwin.lstat(directory, &st) == 0, (st.st_mode & S_IFMT) == S_IFLNK { return .symlinkRefused }
            return .directoryNotPrivate
        }
        defer { Darwin.close(fd) }
        var st = stat()
        guard Darwin.fstat(fd, &st) == 0, (st.st_mode & S_IFMT) == S_IFDIR else { return .directoryNotPrivate }
        if st.st_uid != getuid() { return .directoryNotOwned }
        if (st.st_mode & 0o777) != 0o700 {
            guard Darwin.fchmod(fd, 0o700) == 0, Darwin.fstat(fd, &st) == 0, (st.st_mode & 0o777) == 0o700 else {
                return .directoryNotPrivate
            }
        }
        return st.st_uid == getuid() ? nil : .directoryNotOwned
    }

    private func acquireLock(_ directory: String) -> PeerSocketFailure? {
        let path = directory + "/" + Self.lockName
        let fd = Darwin.open(path, O_CREAT | O_RDWR | O_CLOEXEC | O_NOFOLLOW, 0o600)
        if fd < 0 { return errno == ELOOP ? .symlinkRefused : .listenFailed }
        var st = stat()
        guard Darwin.fstat(fd, &st) == 0 else {
            Darwin.close(fd)
            return .listenFailed
        }
        if (st.st_mode & S_IFMT) != S_IFREG {
            Darwin.close(fd)
            return .directoryNotPrivate
        }
        if st.st_uid != getuid() {
            Darwin.close(fd)
            return .directoryNotOwned
        }
        if (st.st_mode & 0o777) != 0o600, Darwin.fchmod(fd, 0o600) != 0 {
            Darwin.close(fd)
            return .listenFailed
        }
        if peerFlock(fd, LOCK_EX | LOCK_NB) != 0 {
            let err = errno
            Darwin.close(fd)
            return err == EWOULDBLOCK || err == EAGAIN ? .inUse : .listenFailed
        }
        lockFD = fd
        return nil
    }

    /// A crashed process leaves the socket name behind and releases the lock. Unlink only when nothing is listening
    /// and the inode did not change. A live socket, a regular file or a symlink stays where it is.
    private func reclaim(_ path: String) -> PeerSocketFailure? {
        var st = stat()
        if Darwin.lstat(path, &st) != 0 { return errno == ENOENT ? nil : .listenFailed }
        let kind = st.st_mode & S_IFMT
        if kind == S_IFLNK { return .symlinkRefused }
        if kind != S_IFSOCK { return .notASocket }
        if st.st_uid != getuid() { return .socketNotOwned }
        let dev = st.st_dev
        let inode = st.st_ino
        switch probe(path) {
        case .alive:
            return .inUse
        case .error:
            return .listenFailed
        case .absent:
            var again = stat()
            if Darwin.lstat(path, &again) != 0 { return errno == ENOENT ? nil : .listenFailed }
            guard again.st_dev == dev, again.st_ino == inode, (again.st_mode & S_IFMT) == S_IFSOCK else { return .inUse }
            if Darwin.unlink(path) != 0, errno != ENOENT { return .listenFailed }
            return nil
        }
    }

    private enum Probe { case alive, absent, error }

    private func probe(_ path: String) -> Probe {
        guard let address = unixAddress(path) else { return .error }
        let fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        if fd < 0 { return .error }
        defer { Darwin.close(fd) }
        configure(fd, nonblocking: false)
        let length = socklen_t(address.sun_len)
        let result = withUnsafePointer(to: address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.connect(fd, $0, length)
            }
        }
        if result == 0 { return .alive }
        return errno == ECONNREFUSED || errno == ENOENT ? .absent : .error
    }

    private func openListener(_ path: String) -> PeerSocketFailure? {
        guard let address = unixAddress(path) else { return .pathInvalid }
        let fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { return .listenFailed }
        configure(fd, nonblocking: true)
        let length = socklen_t(address.sun_len)
        let bound = withUnsafePointer(to: address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, length)
            }
        }
        if bound != 0 {
            let err = errno
            Darwin.close(fd)
            return err == EADDRINUSE ? .inUse : .listenFailed
        }
        var st = stat()
        // On Darwin the socket descriptor and the bound filesystem entry are different objects.
        guard Darwin.lstat(path, &st) == 0, (st.st_mode & S_IFMT) == S_IFSOCK, st.st_uid == getuid() else {
            Darwin.close(fd)
            return .listenFailed
        }
        let dev = st.st_dev
        let inode = st.st_ino
        guard Darwin.lchmod(path, 0o600) == 0, Darwin.lstat(path, &st) == 0,
              st.st_dev == dev, st.st_ino == inode, (st.st_mode & S_IFMT) == S_IFSOCK,
              (st.st_mode & 0o777) == 0o600, st.st_uid == getuid() else {
            Darwin.close(fd)
            unlinkSocket(path: path, dev: dev, ino: inode)
            return .listenFailed
        }
        guard Darwin.listen(fd, Int32(limits.maxClients)) == 0 else {
            Darwin.close(fd)
            unlinkSocket(path: path, dev: dev, ino: inode)
            return .listenFailed
        }
        boundPath = path
        boundDev = dev
        boundInode = inode
        listenFD = fd
        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        source.setEventHandler { [weak self] in self?.acceptPending() }
        source.setCancelHandler { Darwin.close(fd) }
        listenSource = source
        accepting = true
        source.resume()
        return nil
    }

    private func unlinkSocket(path: String, dev: dev_t, ino: ino_t) {
        var st = stat()
        guard Darwin.lstat(path, &st) == 0 else { return }
        guard (st.st_mode & S_IFMT) == S_IFSOCK, st.st_dev == dev, st.st_ino == ino else { return }
        _ = Darwin.unlink(path)
    }

    private func unixAddress(_ path: String) -> sockaddr_un? {
        guard PeerSocketPath.issue(path) == nil else { return nil }
        let bytes = path.utf8CString
        var address = sockaddr_un()
        let capacity = MemoryLayout.size(ofValue: address.sun_path)
        guard bytes.count <= capacity else { return nil }
        address.sun_family = sa_family_t(AF_UNIX)
        withUnsafeMutablePointer(to: &address.sun_path) { pointer in
            pointer.withMemoryRebound(to: CChar.self, capacity: capacity) { raw in
                for (offset, byte) in bytes.enumerated() { raw[offset] = byte }
            }
        }
        address.sun_len = UInt8(2 + bytes.count)
        return address
    }

    private func configure(_ fd: Int32, nonblocking: Bool) {
        var one: Int32 = 1
        _ = setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
        let descriptor = fcntl(fd, F_GETFD)
        if descriptor >= 0 { _ = fcntl(fd, F_SETFD, descriptor | FD_CLOEXEC) }
        if nonblocking {
            let flags = fcntl(fd, F_GETFL)
            if flags >= 0 { _ = fcntl(fd, F_SETFL, flags | O_NONBLOCK) }
        }
    }

    // MARK: - Clients

    private func acceptPending() {
        guard accepting, listenFD >= 0 else { return }
        while true {
            let fd = Darwin.accept(listenFD, nil, nil)
            if fd < 0 {
                if errno == EINTR { continue }
                return
            }
            configure(fd, nonblocking: true)
            if !accepting || clients.count >= limits.maxClients || !sameUser(fd) {
                Darwin.close(fd)
                continue
            }
            var sendBuffer = Self.sendBufferBytes
            _ = setsockopt(fd, SOL_SOCKET, SO_SNDBUF, &sendBuffer, socklen_t(MemoryLayout<Int32>.size))
            adopt(fd)
        }
    }

    private func sameUser(_ fd: Int32) -> Bool {
        var uid: uid_t = 0
        var gid: gid_t = 0
        guard getpeereid(fd, &uid, &gid) == 0 else { return false }
        return PeerSocketPeer.isCurrentUser(uid)
    }

    private func adopt(_ fd: Int32) {
        let id = PeerSocketClientID(rawValue: nextID)
        nextID += 1
        let client = Client(id: id, fd: fd, maxLine: limits.maxLineBytes)
        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        source.setEventHandler { [weak self] in self?.read(id) }
        source.setCancelHandler { Darwin.close(fd) }
        client.readSource = source
        clients[id] = client
        source.resume()
        if !suppressStatus, status.state == .listening {
            status.clients = clients.count
            onStatus?(status)
        }
        onClient?(id)
    }

    private func read(_ id: PeerSocketClientID) {
        guard let client = clients[id], !client.closed else { return }
        var scratch = [UInt8](repeating: 0, count: 16 * 1024)
        while clients[id] != nil {
            let count = scratch.withUnsafeMutableBytes { raw -> Int in
                guard let base = raw.baseAddress else { return -1 }
                return Darwin.read(client.fd, base, raw.count)
            }
            if count > 0 {
                let ok = scratch.withUnsafeBytes { raw in
                    client.buffer.feed(UnsafeRawBufferPointer(rebasing: raw.prefix(count))) { line in
                        guard self.clients[id] != nil else { return }
                        self.onLine?(id, line)
                    }
                }
                if !ok {
                    if clients[id] != nil { close(id, .lineTooLong) }
                    return
                }
                if clients[id] == nil { return }
                continue
            }
            if count == 0 {
                close(id, .peerClosed)
                return
            }
            if errno == EINTR { continue }
            if errno == EAGAIN || errno == EWOULDBLOCK { return }
            close(id, .peerClosed)
        }
    }

    private func publishOnQueue(_ data: Data) {
        guard !data.isEmpty else { return }
        for id in Array(clients.keys) { transmit(data, to: id) }
    }

    private func transmit(_ data: Data, to id: PeerSocketClientID) {
        guard !data.isEmpty, let client = clients[id], !client.closed else { return }
        if client.queued > 0 {
            enqueue(data, client)
            return
        }
        switch writeSocket(client.fd, data) {
        case .done:
            break
        case .error:
            close(id, .writeFailed)
        case .partial(let sent):
            enqueue(Data(data.dropFirst(sent)), client)
        }
    }

    private func enqueue(_ data: Data, _ client: Client) {
        guard !data.isEmpty, !client.closed, clients[client.id] != nil else { return }
        if client.queued + data.count > limits.outboundHighWaterBytes {
            close(client.id, .backpressure)
            return
        }
        if client.pendingRead > 65_536, client.pendingRead * 2 > client.pending.count {
            client.pending.removeFirst(client.pendingRead)
            client.pendingRead = 0
        }
        client.pending.append(data)
        armWrite(client)
    }

    private enum SocketWrite { case done, partial(Int), error }

    private func writeSocket(_ fd: Int32, _ data: Data) -> SocketWrite {
        var sent = 0
        while sent < data.count {
            let count = data.withUnsafeBytes { raw -> Int in
                guard let base = raw.baseAddress else { return -1 }
                return Darwin.write(fd, base.advanced(by: sent), data.count - sent)
            }
            if count > 0 {
                sent += count
                continue
            }
            if count < 0, errno == EINTR { continue }
            if count < 0, errno == EAGAIN || errno == EWOULDBLOCK { return .partial(sent) }
            return .error
        }
        return .done
    }

    private func armWrite(_ client: Client) {
        guard !client.closed else { return }
        if client.writeSource == nil {
            let source = DispatchSource.makeWriteSource(fileDescriptor: client.fd, queue: queue)
            let id = client.id
            source.setEventHandler { [weak self] in self?.flush(id) }
            client.writeSource = source
            client.writeResumed = true
            source.resume()
            return
        }
        if !client.writeResumed {
            client.writeResumed = true
            client.writeSource?.resume()
        }
    }

    private func disarmWrite(_ client: Client) {
        guard let source = client.writeSource, client.writeResumed else { return }
        client.writeResumed = false
        source.suspend()
    }

    private func cancelWrite(_ client: Client) {
        guard let source = client.writeSource else { return }
        if !client.writeResumed {
            client.writeResumed = true
            source.resume()
        }
        client.writeSource = nil
        source.cancel()
    }

    private func flush(_ id: PeerSocketClientID) {
        guard let client = clients[id], !client.closed else { return }
        let rest = client.pending.dropFirst(client.pendingRead)
        if rest.isEmpty {
            disarmWrite(client)
            return
        }
        switch writeSocket(client.fd, Data(rest)) {
        case .done:
            client.pending.removeAll(keepingCapacity: false)
            client.pendingRead = 0
            disarmWrite(client)
        case .error:
            close(id, .writeFailed)
        case .partial(let sent):
            client.pendingRead += sent
        }
    }

    private func close(_ id: PeerSocketClientID, _ reason: PeerSocketCloseReason) {
        guard let client = clients[id], !client.closed else { return }
        client.closed = true
        clients.removeValue(forKey: id)
        cancelWrite(client)
        if let source = client.readSource {
            client.readSource = nil
            source.cancel()
        } else {
            Darwin.close(client.fd)
        }
        if !suppressStatus, status.state == .listening {
            status.clients = clients.count
            onStatus?(status)
        }
        onClientClosed?(id, reason)
    }
}

private final class Client {
    let id: PeerSocketClientID
    let fd: Int32
    var buffer: PeerLineBuffer
    var pending = Data()
    var pendingRead = 0
    var readSource: DispatchSourceRead?
    var writeSource: DispatchSourceWrite?
    var writeResumed = false
    var closed = false

    init(id: PeerSocketClientID, fd: Int32, maxLine: Int) {
        self.id = id
        self.fd = fd
        buffer = PeerLineBuffer(maxBytes: maxLine)
    }

    var queued: Int { pending.count - pendingRead }
}
