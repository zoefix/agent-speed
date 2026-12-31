import Darwin
import Foundation
import Testing
@testable import AgentSpeedCore

@Suite(.serialized) struct PeerSocketServerTests {
    @Test func pathRulesMatchTheRemoteCommandAndTheFourMiBLine() {
        let home = "/Volumes/Example/test-user"
        #expect(PeerSocketPath.socketPath(home: home) == home + "/.cache/agent-speed/peer.sock")
        #expect(PeerSocketPath.socketPath(home: home + "/") == PeerSocketPath.socketPath(home: home))
        #expect(PeerSocketPath.relativePath == ".cache/agent-speed/peer.sock")
        #expect(PeerSocketPath.socketPath(home: "~") == PeerSocketPath.defaultSocketPath())
        #expect(PeerSocketPath.remoteCommand == #"/usr/bin/nc -U "$HOME/.cache/agent-speed/peer.sock""#)
        #expect(PeerSocketPath.issue("peer.sock") == .pathInvalid)
        #expect(PeerSocketPath.issue(home + "/../peer.sock") == .pathInvalid)
        #expect(PeerSocketPath.issue(home + "//peer.sock") == .pathInvalid)
        #expect(PeerSocketPath.issue(home + "/peer\u{0}.sock") == .pathInvalid)
        let fitted = "/" + String(repeating: "a", count: PeerSocketPath.maxBytes - 1)
        #expect(fitted.utf8.count == PeerSocketPath.maxBytes)
        #expect(PeerSocketPath.issue(fitted) == nil)
        #expect(PeerSocketPath.issue(fitted + "b") == .pathTooLong)
        #expect(PeerSocketLimits.maxLineBytes == RelayLineEncoder.maxLineBytes)
        #expect(PeerSocketLimits.maxLineBytes == 4 << 20)
        #expect(PeerSocketLimits().outboundHighWaterBytes == 8 << 20)
        #expect(!PeerSocketServer.shouldListen(networkEnabled: true))
        #expect(PeerSocketServer.shouldListen(networkEnabled: true, sharingEnabled: true))
        #expect(!PeerSocketServer.shouldListen(networkEnabled: false, sharingEnabled: true))
        #expect(!PeerSocketServer.shouldListen(networkEnabled: true, sharingEnabled: false))
        #expect(PeerSocketPeer.isCurrentUser(getuid()))
        #expect(!PeerSocketPeer.isCurrentUser(getuid() == 0 ? 1 : 0))
    }

    @Test func aBadPathNeverCreatesASocket() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let server = PeerSocketServer()
        defer { server.stop() }
        let statuses = StateBox<PeerSocketStatus>()
        server.onStatus = { statuses.set($0) }
        server.start(at: "peer.sock")
        let relative = try await statuses.wait(until: { $0.state == .failed })
        #expect(relative.failure == .pathInvalid)
        let long = home.path + "/" + String(repeating: "p", count: 80)
        #expect(long.utf8.count > PeerSocketPath.maxBytes)
        server.start(at: long)
        let tooLong = try await statuses.wait(until: { $0.failure == .pathTooLong })
        #expect(tooLong.state == .failed)
        #expect(unixStat(long) == nil)
    }

    @Test func listensAsAPrivateSameUserStream() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let server = try await listeningServer(at: home.socketPath)
        let directory = PeerSocketPath.parent(home.socketPath)
        let socket = try #require(unixStat(home.socketPath))
        let folder = try #require(unixStat(directory))
        #expect(folder.kind == S_IFDIR && folder.bits == 0o700 && folder.uid == getuid())
        #expect(socket.kind == S_IFSOCK && socket.bits == 0o600 && socket.uid == getuid())
        let names = try FileManager.default.contentsOfDirectory(atPath: directory)
        #expect(names.contains("peer.sock"))
        for name in names {
            let info = try #require(unixStat(directory + "/" + name))
            #expect(info.bits == 0o600 && info.uid == getuid())
        }
        let client = try UnixClient(home.socketPath)
        _ = try await server.statuses.wait(until: { $0.clients == 1 })
        #expect(client.family() == sa_family_t(AF_UNIX))
        server.socket.publish(Data("hello".utf8))
        server.socket.publish(Data("!\n".utf8))
        #expect(try await client.readUntil("hello!\n") == Data("hello!\n".utf8))
    }

    @Test func tightensTheSocketDirectoryWithoutTouchingCache() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let cache = home.url.appendingPathComponent(".cache", isDirectory: true)
        let directory = cache.appendingPathComponent("agent-speed", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: cache.path)
        try FileManager.default.setAttributes([.posixPermissions: 0o757], ofItemAtPath: directory.path)
        let server = try await listeningServer(at: home.socketPath)
        withExtendedLifetime(server) {
            #expect(unixStat(cache.path)?.bits == 0o755)
            #expect(unixStat(directory.path)?.bits == 0o700)
            #expect(unixStat(home.socketPath)?.bits == 0o600)
        }
    }

    @Test func refusesSymlinksAndDoesNotDeleteOrdinaryFiles() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let real = home.url.appendingPathComponent("real", isDirectory: true)
        try FileManager.default.createDirectory(at: real, withIntermediateDirectories: true)
        let link = home.url.appendingPathComponent("link")
        #expect(symlink(real.path, link.path) == 0)
        let linked = try await failedStart(link.appendingPathComponent("new/peer.sock").path)
        #expect(linked == .symlinkRefused)
        #expect(unixStat(real.appendingPathComponent("new").path) == nil)
        #expect(try await failedStart(link.appendingPathComponent("peer.sock").path) == .symlinkRefused)

        let directory = home.url.appendingPathComponent("dir", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let note = directory.appendingPathComponent("note")
        try Data("keep".utf8).write(to: note)
        let socketLink = directory.appendingPathComponent("peer.sock")
        #expect(symlink(note.path, socketLink.path) == 0)
        #expect(try await failedStart(socketLink.path) == .symlinkRefused)
        #expect(try Data(contentsOf: note) == Data("keep".utf8))
        #expect(try #require(unixStat(socketLink.path)).kind == S_IFLNK)

        let file = home.url.appendingPathComponent("file-dir/peer.sock")
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("keep".utf8).write(to: file)
        #expect(try await failedStart(file.path) == .notASocket)
        #expect(try Data(contentsOf: file) == Data("keep".utf8))

        let folder = home.url.appendingPathComponent("as-dir/peer.sock", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        #expect(try await failedStart(folder.path) == .notASocket)
        var st = stat()
        #expect(Darwin.lstat(folder.path, &st) == 0 && (st.st_mode & S_IFMT) == S_IFDIR)
    }

    @Test func replacesAStaleSocketButNotALiveOne() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let directory = home.url.appendingPathComponent(".cache/agent-speed", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: directory.path)
        let stale = try HeldListener(home.socketPath)
        let staleInode = try #require(unixStat(home.socketPath)).inode
        stale.close()
        let server = try await listeningServer(at: home.socketPath)
        #expect(try #require(unixStat(home.socketPath)).inode != staleInode)
        let client = try UnixClient(home.socketPath)
        _ = try await server.statuses.wait(until: { $0.clients == 1 })
        server.socket.publish(Data("fresh\n".utf8))
        #expect(try await client.readUntil("fresh\n") == Data("fresh\n".utf8))

        let otherHome = try ShortPeerHome()
        defer { otherHome.remove() }
        let otherDir = otherHome.url.appendingPathComponent(".cache/agent-speed", isDirectory: true)
        try FileManager.default.createDirectory(at: otherDir, withIntermediateDirectories: true)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: otherDir.path)
        let live = try HeldListener(otherHome.socketPath)
        defer { live.close() }
        let inode = try #require(unixStat(otherHome.socketPath)).inode
        #expect(try await failedStart(otherHome.socketPath) == .inUse)
        #expect(try #require(unixStat(otherHome.socketPath)).inode == inode)
        _ = try UnixClient(otherHome.socketPath)
    }

    @Test func aSecondInstanceLeavesTheFirstSocketAlone() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let first = try await listeningServer(at: home.socketPath)
        let inode = try #require(unixStat(home.socketPath)).inode
        let client = try UnixClient(home.socketPath)
        _ = try await first.statuses.wait(until: { $0.clients == 1 })
        let second = PeerSocketServer()
        defer { second.stop() }
        let secondStatus = StateBox<PeerSocketStatus>()
        second.onStatus = { secondStatus.set($0) }
        second.start(at: home.socketPath)
        let blocked = try await secondStatus.wait(until: { $0.state == .failed })
        #expect(blocked.failure == .inUse)
        #expect(try #require(unixStat(home.socketPath)).inode == inode)
        first.socket.publish(Data("still\n".utf8))
        #expect(try await client.readUntil("still\n") == Data("still\n".utf8))
        #expect(first.socket.currentStatus().state == .listening)
    }

    @Test func sendIsPerClientAndRestartDropsTheOldStream() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let server = try await listeningServer(at: home.socketPath)
        let first = try UnixClient(home.socketPath)
        let firstID = try await server.clientIDs.wait(until: { _ in true })
        let second = try UnixClient(home.socketPath)
        let secondID = try await server.clientIDs.wait(until: { $0 != firstID })
        server.socket.send(Data("only-a\n".utf8), to: firstID)
        #expect(try await first.readUntil("only-a\n") == Data("only-a\n".utf8))
        #expect(try second.readOnce(timeoutMs: 200) == nil)
        server.socket.publish(Data("both\n".utf8))
        #expect(try await first.readUntil("both\n") == Data("both\n".utf8))
        #expect(try await second.readUntil("both\n") == Data("both\n".utf8))

        server.socket.stop()
        _ = try await server.statuses.wait(until: { $0.state == .stopped })
        #expect(unixStat(home.socketPath) == nil)
        #expect(try first.readOnce(timeoutMs: 500) == Data())
        server.socket.start(at: home.socketPath)
        try #require(server.socket.currentStatus().state == .listening)
        let restarted = try UnixClient(home.socketPath)
        let newID = try await server.clientIDs.wait(until: { $0 != firstID && $0 != secondID })
        server.socket.send(Data("stale\n".utf8), to: firstID)
        server.socket.send(Data("next\n".utf8), to: newID)
        #expect(try await restarted.readUntil("next\n") == Data("next\n".utf8))
    }

    @Test func inboundLinesCloseWhenTooLongAndAPeerDropStaysLocal() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let limits = PeerSocketLimits(maxClients: 4, maxLineBytes: 8, outboundHighWaterBytes: 64)
        let lines = StateBox<Data>()
        let server = try await listeningServer(at: home.socketPath, limits: limits) { _, line in lines.set(line) }
        let client = try UnixClient(home.socketPath)
        try client.send(Data("ab\r\ncd\n".utf8))
        #expect(try await lines.wait(until: { $0 == Data("ab".utf8) }) == Data("ab".utf8))
        #expect(try await lines.wait(until: { $0 == Data("cd".utf8) }) == Data("cd".utf8))
        try client.send(Data("01234567\n".utf8))
        #expect(try await lines.wait(until: { $0.count == 8 }) == Data("01234567".utf8))
        try client.send(Data("012345678\n".utf8))
        let reason = try await server.reasons.wait(until: { $0 == .lineTooLong })
        #expect(reason == .lineTooLong)
        #expect(!lines.all.contains(Data("012345678".utf8)))

        let again = try UnixClient(home.socketPath)
        try again.send(Data("again\n".utf8))
        #expect(try await lines.wait(until: { $0 == Data("again".utf8) }) == Data("again".utf8))
        #expect(server.socket.currentStatus().clients == 1)
    }

    @Test func aLargeLineCrossesTheReadBuffer() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let lines = StateBox<Data>()
        let server = try await listeningServer(at: home.socketPath, limits: PeerSocketLimits(maxLineBytes: 64 * 1024)) {
            _, line in lines.set(line)
        }
        let client = try UnixClient(home.socketPath)
        _ = try await server.statuses.wait(until: { $0.clients == 1 })
        let payload = Data(repeating: 0x62, count: 20_000)
        try client.send(payload + Data([0x0A]))
        let line = try await lines.wait(until: { $0.count == payload.count }, seconds: 5)
        #expect(line == payload)
        #expect(server.socket.currentStatus().clients == 1)
    }

    @Test func backpressureAndTheClientCapDropOnlyTheExtraConnection() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let limits = PeerSocketLimits(maxClients: 1, maxLineBytes: 1024, outboundHighWaterBytes: 4_096)
        let server = try await listeningServer(at: home.socketPath, limits: limits)
        let slow = try UnixClient(home.socketPath)
        _ = try await server.statuses.wait(until: { $0.clients == 1 })
        let extra = try UnixClient(home.socketPath)
        #expect(try extra.readOnce(timeoutMs: 1_000) == Data())
        #expect(server.socket.currentStatus().clients == 1)
        server.socket.publish(Data(repeating: 0x61, count: 1024 * 1024))
        #expect(try await server.reasons.wait(until: { $0 == .backpressure }) == .backpressure)
        #expect(server.socket.currentStatus().state == .listening)
        #expect(server.socket.currentStatus().clients == 0)
        _ = slow
        let fresh = try UnixClient(home.socketPath)
        _ = try await server.clientIDs.wait(until: { $0.rawValue == 2 })
        server.socket.publish(Data("ok\n".utf8))
        #expect(try await fresh.readUntil("ok\n") == Data("ok\n".utf8))
    }

    @Test func disconnectingOneClientDoesNotSilenceTheOther() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let server = try await listeningServer(at: home.socketPath, limits: PeerSocketLimits(maxClients: 4))
        let gone = try UnixClient(home.socketPath)
        let stays = try UnixClient(home.socketPath)
        _ = try await server.statuses.wait(until: { $0.clients == 2 })
        gone.close()
        #expect(try await server.reasons.wait(until: { $0 == .peerClosed }) == .peerClosed)
        #expect(server.socket.currentStatus().clients == 1)
        server.socket.publish(Data("left\n".utf8))
        #expect(try await stays.readUntil("left\n") == Data("left\n".utf8))
    }

    @Test func ncDashUStreamsBothWaysUntilTheServerCloses() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let lines = StateBox<Data>()
        let server = try await listeningServer(at: home.socketPath) { _, line in lines.set(line) }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "exec " + PeerSocketPath.remoteCommand]
        process.environment = ["HOME": home.path]
        let input = Pipe()
        let output = Pipe()
        let errors = Pipe()
        process.standardInput = input
        process.standardOutput = output
        process.standardError = errors
        try process.run()
        defer { if process.isRunning { process.terminate() } }
        _ = try await server.statuses.wait(until: { $0.clients == 1 })
        try input.fileHandleForWriting.write(contentsOf: Data("ping\n".utf8))
        #expect(try await lines.wait(until: { $0 == Data("ping".utf8) }) == Data("ping".utf8))
        #expect(process.isRunning)
        #expect(server.socket.currentStatus().clients == 1)
        server.socket.publish(Data("hello\n".utf8))
        server.socket.stop()
        try #require(await waitUntilExit(process, seconds: 5))
        #expect(output.fileHandleForReading.readDataToEndOfFile() == Data("hello\n".utf8))
        #expect(errors.fileHandleForReading.readDataToEndOfFile().isEmpty)
        #expect(process.terminationStatus == 0)
    }

    @Test func ncExitsQuietlyWhenTheSocketIsGone() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        let server = try await listeningServer(at: home.socketPath)
        server.socket.stop()
        _ = try await server.statuses.wait(until: { $0.state == .stopped })
        #expect(unixStat(home.socketPath) == nil)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/nc")
        process.arguments = ["-U", home.socketPath]
        let output = Pipe()
        let errors = Pipe()
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = output
        process.standardError = errors
        try process.run()
        try #require(await waitUntilExit(process, seconds: 3))
        #expect(process.terminationStatus == 1)
        #expect(output.fileHandleForReading.readDataToEndOfFile().isEmpty)
        #expect(errors.fileHandleForReading.readDataToEndOfFile().isEmpty)
    }

    @Test func releasingTheServerUnlinksTheSocket() async throws {
        let home = try ShortPeerHome()
        defer { home.remove() }
        var server: PeerSocketServer? = PeerSocketServer()
        let statuses = StateBox<PeerSocketStatus>()
        server?.onStatus = { statuses.set($0) }
        server?.start(at: home.socketPath)
        _ = try await statuses.wait(until: { $0.state == .listening })
        server = nil
        #expect(unixStat(home.socketPath) == nil)
    }
}

private func listeningServer(at path: String, limits: PeerSocketLimits = PeerSocketLimits(),
                             onLine: (@Sendable (PeerSocketClientID, Data) -> Void)? = nil) async throws -> StartedPeer {
    let started = StartedPeer()
    started.socket.onStatus = { [weak started] status in started?.statuses.set(status) }
    started.socket.onClient = { [weak started] id in started?.clientIDs.set(id) }
    started.socket.onClientClosed = { [weak started] _, reason in started?.reasons.set(reason) }
    started.socket.onLine = onLine
    started.socket.start(at: path, limits: limits)
    let status = try await started.statuses.wait(until: { $0.state != .stopped })
    try #require(status.state == .listening, "\(status)")
    return started
}

private func failedStart(_ path: String) async throws -> PeerSocketFailure {
    let server = PeerSocketServer()
    defer { server.stop() }
    let statuses = StateBox<PeerSocketStatus>()
    server.onStatus = { statuses.set($0) }
    server.start(at: path)
    let status = try await statuses.wait(until: { $0.state == .failed })
    return try #require(status.failure)
}

private final class StartedPeer: @unchecked Sendable {
    let socket = PeerSocketServer()
    let statuses = StateBox<PeerSocketStatus>()
    let reasons = StateBox<PeerSocketCloseReason>()
    let clientIDs = StateBox<PeerSocketClientID>()
}

final class ShortPeerHome {
    let url: URL

    init() throws {
        let temporary = URL(fileURLWithPath: NSTemporaryDirectory(), isDirectory: true)
        let workspace = temporary.appendingPathComponent("opencode", isDirectory: true)
        let base = FileManager.default.fileExists(atPath: workspace.path) ? workspace : temporary
        let template = base.appendingPathComponent("psXXXXXX").path
        guard PeerSocketPath.socketPath(home: template).utf8.count <= PeerSocketPath.maxBytes else {
            throw PeerSocketTestError.tooLong
        }
        var bytes = Array(template.utf8CString)
        let path = try bytes.withUnsafeMutableBufferPointer { buffer in
            guard let base = buffer.baseAddress, let path = mkdtemp(base) else { throw PeerSocketTestError.socket }
            return String(cString: path)
        }
        url = URL(fileURLWithPath: path, isDirectory: true)
    }

    var path: String { url.path }
    var socketPath: String { PeerSocketPath.socketPath(home: path) }
    func remove() { try? FileManager.default.removeItem(at: url) }
}

private struct UnixInfo {
    var kind: mode_t
    var bits: mode_t
    var uid: uid_t
    var inode: ino_t
}

private func unixStat(_ path: String) -> UnixInfo? {
    var st = stat()
    guard Darwin.lstat(path, &st) == 0 else { return nil }
    return UnixInfo(kind: st.st_mode & S_IFMT, bits: st.st_mode & 0o777, uid: st.st_uid, inode: st.st_ino)
}

private func waitUntilExit(_ process: Process, seconds: Double) async -> Bool {
    let deadline = Date().addingTimeInterval(seconds)
    while Date() < deadline {
        if !process.isRunning { return true }
        try? await Task.sleep(for: .milliseconds(20))
    }
    if process.isRunning { process.terminate() }
    return false
}

private enum PeerSocketTestError: Error { case tooLong, socket }

private func unixAddress(_ path: String) throws -> sockaddr_un {
    let bytes = path.utf8CString
    var address = sockaddr_un()
    let capacity = MemoryLayout.size(ofValue: address.sun_path)
    guard bytes.count <= capacity else { throw PeerSocketTestError.socket }
    address.sun_family = sa_family_t(AF_UNIX)
    withUnsafeMutablePointer(to: &address.sun_path) { pointer in
        pointer.withMemoryRebound(to: CChar.self, capacity: capacity) { raw in
            for (offset, byte) in bytes.enumerated() { raw[offset] = byte }
        }
    }
    address.sun_len = UInt8(2 + bytes.count)
    return address
}

private final class UnixClient: @unchecked Sendable {
    private var fd: Int32

    init(_ path: String) throws {
        fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        if fd < 0 { throw PeerSocketTestError.socket }
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
        var address = try unixAddress(path)
        let length = socklen_t(address.sun_len)
        let connected = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.connect(fd, $0, length) }
        }
        if connected != 0 {
            Darwin.close(fd)
            fd = -1
            throw PeerSocketTestError.socket
        }
    }

    deinit { close() }

    func close() {
        if fd >= 0 {
            Darwin.close(fd)
            fd = -1
        }
    }

    func family() -> sa_family_t? {
        var storage = sockaddr_storage()
        var length = socklen_t(MemoryLayout<sockaddr_storage>.size)
        let result = withUnsafeMutablePointer(to: &storage) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getpeername(fd, $0, &length) }
        }
        return result == 0 ? storage.ss_family : nil
    }

    func send(_ data: Data) throws {
        var sent = 0
        while sent < data.count {
            let count = data.withUnsafeBytes { raw -> Int in
                guard let base = raw.baseAddress else { return -1 }
                return Darwin.write(fd, base.advanced(by: sent), data.count - sent)
            }
            if count > 0 { sent += count; continue }
            if count < 0, errno == EINTR { continue }
            throw PeerSocketTestError.socket
        }
    }

    func readOnce(timeoutMs: Int32) throws -> Data? {
        var poller = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
        let ready = poll(&poller, 1, timeoutMs)
        if ready == 0 { return nil }
        if ready < 0 {
            if errno == EINTR { return nil }
            throw PeerSocketTestError.socket
        }
        var buffer = [UInt8](repeating: 0, count: 64 * 1024)
        let count = buffer.withUnsafeMutableBytes { Darwin.read(fd, $0.baseAddress, $0.count) }
        if count > 0 { return Data(buffer.prefix(count)) }
        if count == 0 { return Data() }
        if errno == EAGAIN || errno == EWOULDBLOCK { return nil }
        throw PeerSocketTestError.socket
    }

    func readUntil(_ marker: String, seconds: Double = 2) async throws -> Data {
        let needle = Data(marker.utf8)
        var got = Data()
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if let range = got.range(of: needle) { return Data(got[..<range.upperBound]) }
            let left = max(1, Int32(deadline.timeIntervalSinceNow * 1_000))
            guard let chunk = try readOnce(timeoutMs: min(left, 200)) else { continue }
            if chunk.isEmpty { return got }
            got.append(chunk)
        }
        return got
    }
}

private final class HeldListener {
    private var fd: Int32 = -1

    init(_ path: String) throws {
        fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        if fd < 0 { throw PeerSocketTestError.socket }
        var address = try unixAddress(path)
        let length = socklen_t(address.sun_len)
        let bound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, length) }
        }
        if bound != 0 || Darwin.lchmod(path, 0o600) != 0 || Darwin.listen(fd, 8) != 0 {
            Darwin.close(fd)
            fd = -1
            throw PeerSocketTestError.socket
        }
    }

    deinit { close() }

    func close() {
        if fd >= 0 {
            Darwin.close(fd)
            fd = -1
        }
    }
}
