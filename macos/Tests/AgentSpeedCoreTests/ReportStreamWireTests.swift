import Foundation
import Testing
@testable import AgentSpeedCore

/// The bytes of the WebSocket transport (METRICS 11.9, RFC 6455): the upgrade, its answer and the frames.
struct ReportStreamWireTests {
    private static let key = "dGhlIHNhbXBsZSBub25jZQ=="

    private static func request(_ url: String, extra: [ReportRequest.Header] = []) -> ReportRequest {
        ReportRequest(method: "GET", url: URL(string: url)!, headers: [
            .init(name: "User-Agent", value: "AgentSpeed/1.0"),
            .init(name: "Sec-WebSocket-Protocol", value: ReportStreamSettings.subprotocol),
        ] + extra, body: Data())
    }

    private static func answer(_ status: String = "101 Switching Protocols", _ headers: [String]? = nil) -> Data {
        let lines = headers ?? ["Upgrade: WebSocket", "Connection: keep-alive, Upgrade",
                                "Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=",
                                "Sec-WebSocket-Protocol: \(ReportStreamSettings.subprotocol)"]
        return Data((["HTTP/1.1 \(status)"] + lines).joined(separator: "\r\n").utf8) + Data("\r\n\r\n".utf8)
    }

    @Test func theUpgradeIsWrittenLineByLine() throws {
        let request = Self.request("wss://api.example.com/base/v1/reports/ws")
        let url = try #require(ReportStreamWire.webURL(request.url))
        let text = String(decoding: try #require(ReportStreamWire.upgrade(request, url: url, key: Self.key)), as: UTF8.self)
        #expect(text.hasPrefix("GET /base/v1/reports/ws HTTP/1.1\r\nHost: api.example.com\r\n"))
        #expect(text.contains("\r\nSec-WebSocket-Key: \(Self.key)\r\n"))
        #expect(text.contains("\r\nSec-WebSocket-Protocol: agent-speed-report.v1\r\n"))
        #expect(!text.contains("Extensions") && text.hasSuffix("\r\n\r\n"))
        let ported = Self.request("wss://api.example.com:8443/v1/reports/ws")
        let portedURL = try #require(ReportStreamWire.webURL(ported.url))
        #expect(String(decoding: ReportStreamWire.upgrade(ported, url: portedURL, key: Self.key)!, as: UTF8.self)
            .contains("\r\nHost: api.example.com:8443\r\n"))
    }

    @Test func aHeaderCannotAddLines() throws {
        let request = Self.request("wss://api.example.com/", extra: [.init(name: "Authorization", value: "Bearer a\r\nX: b")])
        #expect(ReportStreamWire.upgrade(request, url: URL(string: "https://api.example.com/")!, key: Self.key) == nil)
    }

    @Test func onlySecureOrLoopbackURLsConnect() {
        func scheme(_ text: String) -> String? { ReportStreamWire.webURL(URL(string: text)!)?.scheme }
        #expect(scheme("wss://api.example.com/ws") == "https")
        #expect(scheme("ws://127.0.0.1:8080/ws") == "http" && scheme("ws://[::1]:8080/ws") == "http")
        #expect(scheme("ws://api.example.com/ws") == nil && scheme("https://api.example.com/ws") == nil)
    }

    @Test func theAnswerMustAcceptThisUpgrade() throws {
        let whole = Self.answer()
        #expect(try ReportStreamWire.answer(whole.dropLast()) == nil)
        let answer = try #require(try ReportStreamWire.answer(whole + Data([0x81, 0x00])))
        #expect(answer.length == whole.count && ReportStreamWire.opens(answer, key: Self.key))
        #expect(!ReportStreamWire.opens(answer, key: "AAAAAAAAAAAAAAAAAAAAAA=="))
        let base = ["Upgrade: websocket", "Connection: Upgrade", "Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo="]
        for headers in [base, base + ["Sec-WebSocket-Protocol: other"],
                        base + ["Sec-WebSocket-Protocol: agent-speed-report.v1", "Sec-WebSocket-Extensions: permessage-deflate"]] {
            let given = try #require(try ReportStreamWire.answer(Self.answer("101 OK", headers)))
            #expect(!ReportStreamWire.opens(given, key: Self.key))
        }
    }

    @Test func aRefusalTellsHowLongItsBodyIs() throws {
        func length(_ headers: [String]) throws -> Int? {
            ReportStreamWire.refusalLength(try #require(try ReportStreamWire.answer(Self.answer("401 Unauthorized", headers))))
        }
        #expect(try length(["Content-Length: 42", "Retry-After: 7"]) == 42)
        #expect(try length(["Content-Length: 0"]) == nil && length(["Content-Length: 70000"]) == nil && length([]) == nil)
        #expect(try length(["Content-Length: 42", "Transfer-Encoding: chunked"]) == nil)
    }

    @Test func brokenHeadsAreRefused() {
        for text in ["SSH-2.0-OpenSSH\r\n\r\n", "HTTP/1.1 abc\r\n\r\n", "HTTP/1.1 200 OK\r\nno colon\r\n\r\n",
                     String(repeating: "a", count: ReportStreamWire.maxHeadBytes)] {
            #expect(throws: ReportStreamWire.Malformed.self) { try ReportStreamWire.answer(Data(text.utf8)) }
        }
    }

    @Test(arguments: [0, 5, 125, 126, 65_535, 65_536]) func clientFramesAreMaskedAndReadBack(size: Int) throws {
        let payload = Data((0..<size).map { UInt8(truncatingIfNeeded: $0 &* 31) })
        let bytes = [UInt8](ReportStreamWire.frame(.text, payload, mask: [1, 2, 3, 4]))
        #expect(bytes[0] == 0x81 && bytes[1] & 0x80 != 0)
        let head = size < 126 ? 2 : size <= 0xFFFF ? 4 : 10
        #expect(bytes.count == head + 4 + size && Array(bytes[head..<head + 4]) == [1, 2, 3, 4])
        #expect(Data(bytes[(head + 4)...].enumerated().map { $0.element ^ [1, 2, 3, 4][$0.offset % 4] }) == payload)
    }

    private static func read(_ frames: [Data], max: Int = 65_536, chunk: Int = .max) -> [ReportStreamReader.Item] {
        var reader = ReportStreamReader(maxMessageBytes: max)
        var items: [ReportStreamReader.Item] = []
        let bytes = [UInt8](frames.reduce(Data(), +))
        var at = 0
        while at < bytes.count {
            let end = chunk == .max ? bytes.count : min(bytes.count, at + chunk)
            reader.append(Data(bytes[at..<end]))
            while let item = reader.next() { items.append(item) }
            at = end
        }
        return items
    }

    @Test(arguments: [1, 3, Int.max]) func framesAreReadInAnyChunks(chunk: Int) {
        let long = Data(repeating: UInt8(ascii: "x"), count: 300)
        let frames = [LanWebSocket.text(Data("hi".utf8)), LanWebSocket.frame(opcode: 0x9, Data("p".utf8)), LanWebSocket.text(long),
                      Data([0x01, 0x02]) + Data("ab".utf8), LanWebSocket.frame(opcode: 0xA, Data()), Data([0x80, 0x01]) + Data("c".utf8),
                      LanWebSocket.close(4009), LanWebSocket.text(Data("late".utf8))]
        #expect(Self.read(frames, chunk: chunk) == [.text(Data("hi".utf8)), .ping(Data("p".utf8)), .text(long), .pong(Data()),
                                                    .text(Data("abc".utf8)), .close(code: 4009)])
    }

    @Test func unwantedFramesEndTheConnection() {
        let cases: [Data] = [
            LanWebSocket.frame(opcode: 0x2, Data([1])), LanWebSocket.frame(opcode: 0x3, Data()),
            Data([0xC1, 0x00]), ReportStreamWire.frame(.text, Data("masked".utf8)), Data([0x80, 0x00]),
            Data([0x09, 0x00]), LanWebSocket.frame(opcode: 0x9, Data(count: 126)), LanWebSocket.frame(opcode: 0x8, Data([3])),
            LanWebSocket.text(Data([0xFF, 0xFE])), Data([0x01, 0x01, 0x61]) + LanWebSocket.text(Data("b".utf8)),
        ]
        for (index, frame) in cases.enumerated() { #expect(Self.read([frame]).last == .violation, "\(index)") }
        #expect(Self.read([LanWebSocket.text(Data(count: 1025))], max: 1024) == [.violation])
        #expect(Self.read([Data([0x01, 0x02]) + Data("ab".utf8), Data([0x80, 0x03]) + Data("cde".utf8)], max: 4) == [.violation])
        #expect(Self.read([LanWebSocket.close(nil)]) == [.close(code: 1005)])
    }
}
