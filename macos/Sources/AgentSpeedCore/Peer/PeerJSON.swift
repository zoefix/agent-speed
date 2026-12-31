import Foundation

/// Compact JSON fragments for peer lines. Integers stay integer literals (the relay decoder rejects a fraction
/// where REMOTE 5.6 requires an integer). Doubles use `JSONSerialization`, which is locale-independent and
/// round-trips through `JSONParser`.
enum PeerJSON {
    static func quoted(_ text: String) -> String {
        ReportJSON.quoted(text)
    }

    static func optionalQuoted(_ text: String?) -> String {
        text.map(quoted) ?? "null"
    }

    /// A non-negative integer within ±2^53.
    static func count(_ value: Int) -> String {
        count(Int64(clamping: value))
    }

    static func count(_ value: Int64) -> String {
        String(min(max(0, value), RemoteFields.integerLimit))
    }

    /// A signed integer within ±2^53 (costs may be stored negative; the decoder allows it).
    static func signed(_ value: Int64) -> String {
        String(min(max(value, -RemoteFields.integerLimit), RemoteFields.integerLimit))
    }

    static func optionalSigned(_ value: Int64?) -> String {
        value.map(signed) ?? "null"
    }

    static func optionalCount(_ value: Int?) -> String {
        value.map(count) ?? "null"
    }

    /// A finite JSON number. Zero, including negative zero, is `0`. Anything non-finite is `0`.
    static func number(_ value: Double) -> String {
        guard value.isFinite, value != 0 else { return "0" }
        guard let data = try? JSONSerialization.data(withJSONObject: [value]),
              let wrapped = String(data: data, encoding: .utf8), wrapped.count >= 2 else { return "0" }
        let text = String(wrapped.dropFirst().dropLast())
        if text.isEmpty || text == "null" { return "0" }
        return text
    }

    /// `text` plus a newline when it fits one relay line (REMOTE 5.1); nil when it does not.
    static func line(_ text: String) -> Data? {
        guard text.utf8.count <= RemoteLineFramer.maxLineBytes else { return nil }
        return Data((text + "\n").utf8)
    }
}
