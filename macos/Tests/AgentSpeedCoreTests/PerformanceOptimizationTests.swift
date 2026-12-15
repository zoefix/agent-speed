import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Performance optimizations")
struct PerformanceOptimizationTests {
    @Test func transcriptParserUsesTaggedUnionStorage() {
        #expect(MemoryLayout<TranscriptParser>.size < 2048)
    }

    @Test func quotaAccountsHexMatchesLowercaseFormatting() {
        let bytes: [UInt8] = [0x00, 0x09, 0x0a, 0x1f, 0x7e, 0xa0, 0xff]
        #expect(QuotaAccounts.hex(bytes) == "00090a1f7ea0ff")
        #expect(QuotaAccounts.hex([UInt8]()) == "")
    }

    @Test func trafficPlatformNormalizedPathPrefixBoundaries() {
        let mac = TrafficPlatform(kind: .macos, home: "/Users/dev")
        #expect(mac.normalize("/Applications/Claude.app/Contents/MacOS/Claude/") == "/Applications/Claude.app/Contents/MacOS/Claude")
        #expect(mac.normalize("~/Library/Application Support/Claude/") == "/Users/dev/Library/Application Support/Claude")
        #expect(mac.isUnder("/Applications/Claude.app/Contents/MacOS/Claude", ["/Applications/Claude.app/Contents/MacOS/Claude"]))
        #expect(mac.isUnder("/Applications/Claude.app/Contents/MacOS/Claude/helper", ["/Applications/Claude.app/Contents/MacOS/Claude"]))
        #expect(!mac.isUnder("/Applications/Claude.app2", ["/Applications/Claude.app"]))

        let win = TrafficPlatform(kind: .windows, home: #"C:\Users\Dev"#, environment: ["LOCALAPPDATA": #"C:\Users\Dev\AppData\Local"#])
        #expect(win.normalize(#"%LOCALAPPDATA%\AnthropicClaude\Claude.exe"#) == "c:/users/dev/appdata/local/anthropicclaude/claude.exe")
        #expect(win.isUnder(#"C:\Users\Dev\AppData\Local\AnthropicClaude\Claude.exe"#, ["%LOCALAPPDATA%/AnthropicClaude/"]))
    }
}
