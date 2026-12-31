import Foundation
import Network

/// The WebSocket transport over `NWConnection` (METRICS 11.9, Connection): the signed upgrade and the frames are written
/// here, TLS 1.2 or later with the system's trust and proxies, no cookies, no authentication challenge answered, no
/// redirect followed, a Ping every `pingIntervalSeconds` and an abort when its Pong takes longer than
/// `pongTimeoutSeconds`. `URLSessionWebSocketTask` is not used: CFNetwork never frees a finished one with its session,
/// certificates and caches, about 200 KB for every connection (issue #132).
public struct NetworkReportStream: ReportStreamTransport {
    public init() {}

    public func link(
        settings: ReportStreamSettings, queue: DispatchQueue,
        onEvent: @escaping @Sendable (ReportStreamEvent) -> Void,
        onSigningFailure: @escaping @Sendable () -> Void
    ) -> any ReportStreamLink {
        NetworkReportStreamLink(settings: settings, queue: queue, onEvent: onEvent, onSigningFailure: onSigningFailure)
    }
}

/// One connection. Its state lives on `work`, the connection's own queue; `lock` guards how it ended, so nothing
/// reaches the owner on `queue` after it closed or aborted the link.
final class NetworkReportStreamLink: ReportStreamLink, @unchecked Sendable {
    static let handshakeTimeout = 10
    private static let closeGrace = DispatchTimeInterval.seconds(1)

    /// A refused upgrade whose body is still arriving.
    private struct Refusal {
        var status: Int
        var retryAfter: String?
        var length: Int
    }

    private let settings: ReportStreamSettings
    private let queue: DispatchQueue
    private let onEvent: @Sendable (ReportStreamEvent) -> Void
    private let onSigningFailure: @Sendable () -> Void
    private let work = DispatchQueue(label: "io.github.zoefix.agentspeed.report.stream")
    private let lock = NSLock()
    private var ended = false
    private var silenced = false

    private(set) var connection: NWConnection?
    private var key = ""
    private var head = Data()
    private var refusal: Refusal?
    private var opened = false
    private var reader: ReportStreamReader
    private var pingTimer: DispatchSourceTimer?
    private var pings: UInt32 = 0
    private var awaitedPong: Data?

    init(settings: ReportStreamSettings, queue: DispatchQueue, onEvent: @escaping @Sendable (ReportStreamEvent) -> Void,
         onSigningFailure: @escaping @Sendable () -> Void) {
        self.settings = settings
        self.queue = queue
        self.onEvent = onEvent
        self.onSigningFailure = onSigningFailure
        reader = ReportStreamReader(maxMessageBytes: settings.maxMessageBytes)
    }

    // MARK: - ReportStreamLink

    func start(_ makeRequest: @escaping @Sendable () throws -> ReportRequest) {
        work.async { [self] in
            guard !isEnded else { return }
            guard let request = try? makeRequest() else {
                signingFailed()
                return
            }
            key = ReportStreamWire.newKey()
            guard let url = ReportStreamWire.webURL(request.url), let host = url.host,
                  let upgrade = ReportStreamWire.upgrade(request, url: url, key: key) else {
                finish(.closed(code: 1002))
                return
            }
            let secure = url.scheme == "https"
            let port = NWEndpoint.Port(rawValue: UInt16(clamping: url.port ?? (secure ? 443 : 80))) ?? .https
            let connection = NWConnection(host: NWEndpoint.Host(host), port: port, using: Self.parameters(secure: secure))
            self.connection = connection
            connection.stateUpdateHandler = { [weak self] state in
                switch state {
                case .ready:
                    self?.write(upgrade)
                    self?.receive()
                case .waiting, .failed:
                    self?.finish(.closed(code: 1006))
                default:
                    break
                }
            }
            connection.start(queue: work)
            work.asyncAfter(deadline: .now() + .seconds(Self.handshakeTimeout)) { [weak self] in
                if let self, !opened { lost() }
            }
        }
    }

    func send(_ makeText: @escaping @Sendable () throws -> String) {
        work.async { [self] in
            guard !isEnded, opened else { return }
            guard let text = try? makeText() else {
                signingFailed()
                return
            }
            write(ReportStreamWire.frame(.text, Data(text.utf8)))
        }
    }

    func close() { leave(farewell: 1000) }

    func abort() { leave(farewell: nil) }

    // MARK: - Reading

    private func receive() {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { [weak self] data, _, isComplete, error in
            guard let self, !isEnded else { return }
            if let data, !data.isEmpty { opened ? read(data) : readAnswer(data) }
            guard !isEnded else { return }
            isComplete || error != nil ? lost() : receive()
        }
    }

    private func readAnswer(_ data: Data) {
        head.append(data)
        while refusal == nil {
            let next: ReportStreamWire.Answer?
            do {
                next = try ReportStreamWire.answer(head)
            } catch {
                finish(.closed(code: 1006))
                return
            }
            guard let answer = next else { return }
            head = Data(head.dropFirst(answer.length))
            if answer.status == 101 {
                guard ReportStreamWire.opens(answer, key: key) else {
                    finish(.closed(code: 1002))
                    return
                }
                opened = true
                deliver(.opened)
                startPings()
                let rest = head
                head = Data()
                read(rest)
                return
            }
            guard answer.status >= 200 else { continue }
            let refused = Refusal(status: answer.status, retryAfter: answer.headers["retry-after"],
                                  length: ReportStreamWire.refusalLength(answer) ?? 0)
            guard refused.length > 0 else {
                refuse(refused, body: nil)
                return
            }
            refusal = refused
        }
        if let refusal, head.count >= refusal.length { refuse(refusal, body: Data(head.prefix(refusal.length))) }
    }

    private func refuse(_ refusal: Refusal, body: Data?) {
        finish(.rejected(status: refusal.status, retryAfter: refusal.retryAfter, body: body))
    }

    /// The stream ended or took too long: a refusal keeps its status, anything else is a lost connection.
    private func lost() {
        if let refusal { refuse(refusal, body: nil) } else { finish(.closed(code: 1006)) }
    }

    private func read(_ data: Data) {
        reader.append(data)
        while !isEnded, let item = reader.next() {
            switch item {
            case .text(let text):
                guard let message = ReportServiceMessage.parse(text, maxBytes: settings.maxMessageBytes) else {
                    finish(.closed(code: 1002), farewell: 1002)
                    return
                }
                if message != .other { deliver(.message(message)) }
            case .ping(let payload):
                write(ReportStreamWire.frame(.pong, payload))
            case .pong(let payload):
                if payload == awaitedPong { awaitedPong = nil }
            case .close(let code):
                finish(.closed(code: code), farewell: 1000)
            case .violation:
                finish(.closed(code: 1002), farewell: 1002)
            }
        }
    }

    // MARK: - Writing

    private func write(_ data: Data) {
        connection?.send(content: data, completion: .contentProcessed { [weak self] error in
            if error != nil { self?.finish(.closed(code: 1006)) }
        })
    }

    private func startPings() {
        let timer = DispatchSource.makeTimerSource(queue: work)
        let interval = DispatchTimeInterval.seconds(settings.pingIntervalSeconds)
        timer.schedule(deadline: .now() + interval, repeating: interval)
        timer.setEventHandler { [weak self] in self?.ping() }
        pingTimer = timer
        timer.resume()
    }

    private func ping() {
        guard !isEnded, awaitedPong == nil else { return }
        pings &+= 1
        let token = withUnsafeBytes(of: pings.bigEndian) { Data($0) }
        awaitedPong = token
        write(ReportStreamWire.frame(.ping, token))
        work.asyncAfter(deadline: .now() + .seconds(settings.pongTimeoutSeconds)) { [weak self] in
            guard let self, awaitedPong == token else { return }
            finish(.closed(code: 1006))
        }
    }

    // MARK: - Ending

    private var isEnded: Bool { lock.withLock { ended } }

    /// The owner leaves: nothing more reaches it.
    private func leave(farewell: Int?) {
        lock.withLock {
            silenced = true
            ended = true
        }
        work.async { [self] in release(farewell: farewell) }
    }

    private func signingFailed() {
        lock.withLock {
            silenced = true
            ended = true
        }
        release(farewell: nil)
        let onSigningFailure = onSigningFailure
        queue.async { onSigningFailure() }
    }

    /// The connection ended on its own (or broke the protocol): the last event, then nothing more.
    private func finish(_ event: ReportStreamEvent, farewell: Int? = nil) {
        let first = lock.withLock { () -> Bool in
            defer { ended = true }
            return !ended
        }
        guard first else { return }
        release(farewell: farewell)
        deliver(event, final: true)
    }

    /// Frees the connection: at once, or after a close frame when one can still be sent.
    private func release(farewell code: Int?) {
        pingTimer?.cancel()
        pingTimer = nil
        awaitedPong = nil
        guard let connection else { return }
        self.connection = nil
        connection.stateUpdateHandler = nil
        guard let code, opened else {
            connection.cancel()
            return
        }
        connection.send(content: ReportStreamWire.close(code), contentContext: .finalMessage, isComplete: true,
                        completion: .contentProcessed { _ in })
        work.asyncAfter(deadline: .now() + Self.closeGrace) { connection.cancel() }
    }

    /// Events are queued in the order they happen on `work`; the owner's close or abort silences the rest.
    private func deliver(_ event: ReportStreamEvent, final: Bool = false) {
        guard final || !isEnded else { return }
        queue.async { [self] in
            if !lock.withLock({ silenced }) { onEvent(event) }
        }
    }

    private static func parameters(secure: Bool) -> NWParameters {
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        tcp.connectionTimeout = handshakeTimeout
        guard secure else {
            let parameters = NWParameters(tls: nil, tcp: tcp)
            parameters.preferNoProxies = true
            return parameters
        }
        let tls = NWProtocolTLS.Options()
        sec_protocol_options_set_min_tls_protocol_version(tls.securityProtocolOptions, .TLSv12)
        sec_protocol_options_add_tls_application_protocol(tls.securityProtocolOptions, "http/1.1")
        return NWParameters(tls: tls, tcp: tcp)
    }
}
