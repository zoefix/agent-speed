import Foundation

/// The client side of RFC 6455 as METRICS 11.9 uses it: the upgrade request, the service's answer to it and masked
/// client frames. Pure bytes; `ReportStreamReader` reads the frames that follow.
enum ReportStreamWire {
    static let maxHeadBytes = 16_384
    static let maxRefusalBytes = 65_536
    private static let loopbackHosts: Set<String> = ["127.0.0.1", "::1", "localhost"]

    enum Opcode: UInt8 {
        case continuation = 0x0
        case text = 0x1
        case binary = 0x2
        case close = 0x8
        case ping = 0x9
        case pong = 0xA
    }

    struct Malformed: Error {}

    struct Answer: Equatable {
        var status: Int
        /// Lower-cased names; the values of a repeated header joined with commas.
        var headers: [String: String]
        /// The bytes the head took.
        var length: Int
    }

    /// The `https` form of a connection URL: `wss`, or `ws` to a loopback host (the test service of REPORTING 2.2).
    static func webURL(_ url: URL) -> URL? {
        guard var parts = URLComponents(url: url, resolvingAgainstBaseURL: false), let host = url.host, !host.isEmpty else {
            return nil
        }
        switch url.scheme?.lowercased() {
        case "wss": parts.scheme = "https"
        case "ws" where loopbackHosts.contains(host.lowercased()): parts.scheme = "http"
        default: return nil
        }
        return parts.url
    }

    /// 16 random bytes, base64.
    static func newKey() -> String {
        Data((0..<16).map { _ in UInt8.random(in: .min ... .max) }).base64EncodedString()
    }

    /// The signed upgrade as sent; nil when a value would break out of its line.
    static func upgrade(_ request: ReportRequest, url: URL, key: String) -> Data? {
        var lines = [
            "GET \(ReportURLs.requestPath(of: url)) HTTP/1.1", "Host: \(ReportURLs.authority(of: url))",
            "Connection: Upgrade", "Upgrade: websocket", "Sec-WebSocket-Version: 13", "Sec-WebSocket-Key: \(key)",
        ]
        lines += request.headers.map { "\($0.name): \($0.value)" }
        guard lines.allSatisfy({ line in !line.utf8.contains { $0 < 0x20 || $0 == 0x7F } }) else { return nil }
        return Data((lines.joined(separator: "\r\n") + "\r\n\r\n").utf8)
    }

    /// The answer at the start of `bytes`; nil while its head is incomplete.
    static func answer(_ bytes: Data) throws -> Answer? {
        guard let end = bytes.range(of: Data("\r\n\r\n".utf8)) else {
            if bytes.count >= maxHeadBytes { throw Malformed() }
            return nil
        }
        let length = bytes.distance(from: bytes.startIndex, to: end.upperBound)
        guard length <= maxHeadBytes, let text = String(data: bytes[bytes.startIndex..<end.lowerBound], encoding: .utf8) else {
            throw Malformed()
        }
        var lines = text.components(separatedBy: "\r\n")
        let status = lines.removeFirst().split(separator: " ", maxSplits: 2, omittingEmptySubsequences: false)
        guard status.count >= 2, status[0] == "HTTP/1.1" || status[0] == "HTTP/1.0", status[1].utf8.count == 3,
              let code = Int(status[1]), code >= 100 else { throw Malformed() }
        var headers: [String: String] = [:]
        for line in lines {
            guard let colon = line.firstIndex(of: ":") else { throw Malformed() }
            let name = line[..<colon].lowercased()
            let value = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            headers[name] = headers[name].map { $0 + ", " + value } ?? value
        }
        return Answer(status: code, headers: headers, length: length)
    }

    /// The `101` answers `key`, selects the subprotocol and no extension.
    static func opens(_ answer: Answer, key: String) -> Bool {
        let connection = answer.headers["connection"]?.lowercased().split(separator: ",")
            .map { $0.trimmingCharacters(in: .whitespaces) } ?? []
        return answer.status == 101 && connection.contains("upgrade") && answer.headers["upgrade"]?.lowercased() == "websocket"
            && answer.headers["sec-websocket-accept"] == LanWebSocket.accept(key)
            && answer.headers["sec-websocket-protocol"] == ReportStreamSettings.subprotocol
            && (answer.headers["sec-websocket-extensions"] ?? "").isEmpty
    }

    /// The length of a refusal's body when it can be read whole; nil leaves the refusal to its status.
    static func refusalLength(_ answer: Answer) -> Int? {
        guard answer.headers["transfer-encoding"] == nil, let length = answer.headers["content-length"].flatMap({ Int($0) }),
              (1...maxRefusalBytes).contains(length) else { return nil }
        return length
    }

    static func newMask() -> [UInt8] {
        (0..<4).map { _ in UInt8.random(in: .min ... .max) }
    }

    /// One whole masked frame.
    static func frame(_ opcode: Opcode, _ payload: Data, mask: [UInt8] = newMask()) -> Data {
        var out = Data(capacity: payload.count + 14)
        out.append(0x80 | opcode.rawValue)
        let size = payload.count
        if size < 126 {
            out.append(0x80 | UInt8(size))
        } else if size <= 0xFFFF {
            out.append(0x80 | 126)
            withUnsafeBytes(of: UInt16(size).bigEndian) { out.append(contentsOf: $0) }
        } else {
            out.append(0x80 | 127)
            withUnsafeBytes(of: UInt64(size).bigEndian) { out.append(contentsOf: $0) }
        }
        out.append(contentsOf: mask)
        out.append(contentsOf: payload.enumerated().map { $0.element ^ mask[$0.offset % 4] })
        return out
    }

    static func close(_ code: Int) -> Data {
        frame(.close, withUnsafeBytes(of: UInt16(clamping: code).bigEndian) { Data($0) })
    }
}

/// The service's frames as bytes arrive (RFC 6455 5–7, METRICS 11.9 *Messages*). Nothing follows a `close` or a
/// `violation`.
struct ReportStreamReader {
    enum Item: Equatable {
        case text(Data)
        case ping(Data)
        case pong(Data)
        /// The service's code; 1005 for a close frame without one.
        case close(code: Int)
        /// A binary, masked, oversized, malformed or extension frame.
        case violation
    }

    let maxMessageBytes: Int
    private var buffer: [UInt8] = []
    /// The text of a fragmented message so far.
    private var partial: [UInt8]?
    private var finished = false

    init(maxMessageBytes: Int) {
        self.maxMessageBytes = maxMessageBytes
    }

    mutating func append(_ data: Data) {
        if !finished { buffer.append(contentsOf: data) }
    }

    /// The next item, or nil until more bytes arrive.
    mutating func next() -> Item? {
        while !finished {
            guard buffer.count >= 2 else { return nil }
            let last = buffer[0] & 0x80 != 0
            guard buffer[0] & 0x70 == 0, buffer[1] & 0x80 == 0, let opcode = ReportStreamWire.Opcode(rawValue: buffer[0] & 0x0F),
                  opcode != .binary else { return end(.violation) }
            var size = UInt64(buffer[1] & 0x7F), start = 2
            if size >= 126 {
                start += size == 126 ? 2 : 8
                guard buffer.count >= start else { return nil }
                size = buffer[2..<start].reduce(0) { $0 << 8 | UInt64($1) }
            }
            let control = opcode.rawValue >= ReportStreamWire.Opcode.close.rawValue
            if control {
                guard last, size <= 125 else { return end(.violation) }
            } else {
                guard (opcode == .continuation) == (partial != nil),
                      size <= UInt64(max(0, maxMessageBytes - (partial?.count ?? 0))) else { return end(.violation) }
            }
            let stop = start + Int(size)
            guard buffer.count >= stop else { return nil }
            let payload = Array(buffer[start..<stop])
            buffer.removeFirst(stop)
            switch opcode {
            case .ping: return .ping(Data(payload))
            case .pong: return .pong(Data(payload))
            case .close:
                guard payload.count != 1 else { return end(.violation) }
                return end(.close(code: payload.count < 2 ? 1005 : Int(payload[0]) << 8 | Int(payload[1])))
            default:
                let text = (partial ?? []) + payload
                guard last else {
                    partial = text
                    continue
                }
                partial = nil
                guard String(bytes: text, encoding: .utf8) != nil else { return end(.violation) }
                return .text(Data(text))
            }
        }
        return nil
    }

    private mutating func end(_ item: Item) -> Item {
        finished = true
        buffer = []
        partial = nil
        return item
    }
}
