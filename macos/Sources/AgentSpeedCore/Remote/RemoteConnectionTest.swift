import Foundation

/// What *Test Connection* found (DESIGN 13, Add / Edit sheet): the probe of REMOTE 4.2 step 1 succeeded on a supported
/// system, or the status the connection would show. A Darwin host is checked again with `nc -U` before it counts as
/// supported: nothing is uploaded either way.
public enum RemoteTestOutcome: Equatable, Sendable {
    /// `uname -s -m` as the host printed it, and the relay (Linux) or socket (Darwin) it would use.
    case supported(system: String, arch: RemoteArch)
    case failed(RemoteStatus)
}

/// One run of the probe command for a host that may not be saved yet: nothing is uploaded or started, and nothing on
/// the host is written. Darwin then opens the app socket and sends one `start`, so a missing share or a wrong
/// protocol shows up here. The result arrives once on `queue`; `cancel()` ends the `ssh` process and drops the result.
///
/// `@unchecked Sendable`: every mutable property is only touched on `queue`.
public final class RemoteConnectionTest: @unchecked Sendable {
    /// Longer than `ConnectTimeout` plus a slow login shell; a host that never answers reads as `unreachable`.
    public static let timeLimit: TimeInterval = 45

    private enum Phase {
        case probe, peer
    }

    private let queue: DispatchQueue
    private let environment: RemoteEnvironment
    private var completion: (@Sendable (RemoteTestOutcome) -> Void)?
    private var process: (any RemoteProcess)?
    private var timer: (any RemoteScheduledWork)?
    private var stdout = Data()
    private var stderr = Data()
    private var timedOut = false
    private var phase = Phase.probe
    private var destination = ""
    private var peerSystem = ""
    private var peerArch = RemoteArch.aarch64
    private var peerHostId = ""
    private var framer = RemoteLineFramer()

    private init(environment: RemoteEnvironment, queue: DispatchQueue,
                 completion: @escaping @Sendable (RemoteTestOutcome) -> Void) {
        self.environment = environment
        self.queue = queue
        self.completion = completion
    }

    /// Starts the probe of `host` and returns the running test.
    @discardableResult
    public static func start(_ host: RemoteHost, environment: RemoteEnvironment = RemoteEnvironment(),
                             queue: DispatchQueue = .main,
                             completion: @escaping @Sendable (RemoteTestOutcome) -> Void) -> RemoteConnectionTest {
        let test = RemoteConnectionTest(environment: environment, queue: queue, completion: completion)
        queue.async { test.launch(host) }
        return test
    }

    /// Ends the probe; its result is never delivered.
    public func cancel() {
        queue.async { [self] in
            completion = nil
            end()
        }
    }

    private func launch(_ host: RemoteHost) {
        guard completion != nil else { return }
        guard host.isConnectable, let command = RemoteCommand.probe(folder: host.effectiveRelayFolder),
              let arguments = RemoteSSH.arguments(destination: host.destination, remoteCommand: command,
                                                  configFile: RemoteSSH.developmentConfigFile(environment.processEnvironment))
        else {
            finish(.failed(.invalidDestination))
            return
        }
        guard environment.transport.isAvailable(RemoteSSH.executable) else {
            finish(.failed(.sshMissing))
            return
        }
        destination = host.destination
        peerHostId = host.id
        guard spawn(arguments, closeInput: true) else { return }
        let deadline = environment.scheduling.now.addingTimeInterval(Self.timeLimit)
        timer = environment.scheduling.schedule(at: deadline, on: queue) { [weak self] in
            guard let self, self.process != nil else { return }
            self.timedOut = true
            self.end()
        }
    }

    /// Replaces `process`. `closeInput` is for the probe, which never reads stdin; Darwin `nc` must keep stdin open
    /// until `start` has been written, or it half-closes before the peer can answer.
    private func spawn(_ arguments: [String], closeInput: Bool) -> Bool {
        let handlers = RemoteProcessHandlers(
            stdout: { data in self.queue.async { self.received(stdout: data) } },
            stderr: { data in self.queue.async { self.received(stderr: data) } },
            exit: { status in self.queue.async { self.exited(status) } }
        )
        let request = RemoteProcessRequest(executable: RemoteSSH.executable, arguments: arguments,
                                           environment: RemoteSSH.environment(environment.processEnvironment))
        do {
            process = try environment.transport.launch(request, handlers: handlers)
        } catch {
            finish(.failed(.exited(status: 127)))
            return false
        }
        if closeInput { process?.closeInput() }
        return true
    }

    private func received(stdout data: Data) {
        guard stdout.count < RemoteProbeResult.maxOutputBytes else { return }
        stdout.append(data.prefix(RemoteProbeResult.maxOutputBytes - stdout.count))
        if phase == .peer { readPeerLines() }
    }

    private func received(stderr data: Data) {
        stderr.append(data)
        if stderr.count > RemoteStatusClassifier.maxStderrBytes {
            stderr = Data(stderr.suffix(RemoteStatusClassifier.maxStderrBytes))
        }
    }

    private func exited(_ status: Int32) {
        process = nil
        guard completion != nil else { return }
        if timedOut {
            timer?.cancel()
            timer = nil
            finish(.failed(.unreachable))
            return
        }
        switch phase {
        case .probe: probeExited(status)
        case .peer: peerExited(status)
        }
    }

    private func probeExited(_ status: Int32) {
        if status == 0 {
            let result = RemoteProbeResult.parse(stdout)
            if case .peer(let arch) = result.verdict {
                beginPeer(system: result.system, arch: arch)
                return
            }
        }
        timer?.cancel()
        timer = nil
        finish(Self.outcome(exitStatus: status, stdout: stdout, stderr: stderr))
    }

    /// Opens the app socket and sends the same `start` a connection would, with no sources and an empty price table.
    private func beginPeer(system: String, arch: RemoteArch) {
        guard completion != nil else { return }
        guard let arguments = RemoteSSH.arguments(destination: destination,
                                                  remoteCommand: RemoteCommand.peer(),
                                                  configFile: RemoteSSH.developmentConfigFile(environment.processEnvironment))
        else {
            finish(.failed(.invalidDestination))
            return
        }
        phase = .peer
        peerSystem = system
        peerArch = arch
        stdout = Data()
        stderr = Data()
        framer = RemoteLineFramer()
        guard spawn(arguments, closeInput: false) else { return }
        let prices = RemotePriceTableJSON(Data("{}".utf8))
        let start = prices.flatMap {
            RelayLineEncoder.start(todayStartMs: environment.todayStartMs(at: environment.scheduling.now),
                                   sources: [], zone: RemoteZone.current(environment.timeZone()), prices: $0)
        }
        guard let start else {
            finish(.failed(.protocolError))
            end()
            return
        }
        process?.write(start, completion: nil)
    }

    private func readPeerLines() {
        let (lines, _) = framer.consume(stdout)
        stdout.removeAll()
        let decoder = RelayLineDecoder(hostId: peerHostId,
                                       quotaSources: RemoteQuotaConfig.allPeerSources)
        for line in lines where completion != nil {
            switch decoder.decode(line) {
            case .message(.hello(let hello)):
                if hello.protocolVersion == RemoteProtocol.version {
                    finish(.supported(system: peerSystem, arch: peerArch))
                } else {
                    finish(.failed(.versionMismatch(relayProtocol: hello.protocolVersion)))
                }
                end()
            case .message(.error(let error)) where error.code == .sharingOff:
                finish(.failed(.sharingOff))
                end()
            case .message(.error):
                finish(.failed(.protocolError))
                end()
            default:
                break
            }
        }
    }

    private func peerExited(_ status: Int32) {
        guard completion != nil else { return }
        timer?.cancel()
        timer = nil
        finish(.failed(RemoteStatusClassifier.classify(exitStatus: status, stderr: stderr, stage: .run, peer: true)))
    }

    /// How a finished Linux probe reads: its exit and stderr as a connection classifies them, else the probe's verdict.
    static func outcome(exitStatus: Int32, stdout: Data, stderr: Data) -> RemoteTestOutcome {
        guard exitStatus == 0 else {
            return .failed(RemoteStatusClassifier.classify(exitStatus: exitStatus, stderr: stderr, stage: .probe))
        }
        let result = RemoteProbeResult.parse(stdout)
        switch result.verdict {
        case .supported(let arch): return .supported(system: result.system, arch: arch)
        case .peer: return .failed(.exited(status: exitStatus))
        case .unsupportedSystem(let system): return .failed(.unsupportedSystem(system: system))
        case .cannotVerify: return .failed(.cannotVerify)
        case .malformed: return .failed(.exited(status: exitStatus))
        }
    }

    private func end() {
        timer?.cancel()
        timer = nil
        guard let process else { return }
        process.closeInput()
        process.terminate()
        let deadline = environment.scheduling.now.addingTimeInterval(RemoteConnection.killDelay)
        _ = environment.scheduling.schedule(at: deadline, on: queue) { process.kill() }
    }

    private func finish(_ outcome: RemoteTestOutcome) {
        guard let completion else { return }
        self.completion = nil
        completion(outcome)
    }
}
