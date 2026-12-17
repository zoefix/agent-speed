import Foundation

/// The relative text weight the Qianwen desktop app uses for its own token estimates (METRICS 4.23 *Reasoning*): 6 per
/// Han character (U+3400–4DBF, U+4E00–9FFF, U+F900–FAFF), 1 per other UTF-16 code unit.
enum QianwenGoWeight {
    /// The weight of UTF-8 text: a decoded string, or a tool input's raw JSON text.
    static func of(_ text: UnsafeRawBufferPointer) -> Int {
        var weight = 0
        var index = 0
        while index < text.count {
            let lead = text[index]
            switch lead {
            case 0..<0x80, 0x80..<0xE0:
                // ASCII, a two-byte sequence, or a stray continuation byte: one UTF-16 unit each.
                weight += 1
                index += lead < 0xC0 ? 1 : 2
            case 0xE0..<0xF0:
                let scalar = index + 2 < text.count
                    ? (UInt32(lead & 0x0F) << 12) | (UInt32(text[index + 1] & 0x3F) << 6) | UInt32(text[index + 2] & 0x3F)
                    : 0
                weight += isHan(scalar) ? 6 : 1
                index += 3
            default:
                weight += 2
                index += 4
            }
        }
        return weight
    }

    static func of(_ text: String) -> Int {
        var copy = text
        return copy.withUTF8 { of(UnsafeRawBufferPointer($0)) }
    }

    private static func isHan(_ scalar: UInt32) -> Bool {
        (0x3400...0x4DBF).contains(scalar) || (0x4E00...0x9FFF).contains(scalar) || (0xF900...0xFAFF).contains(scalar)
    }
}

/// The parts of one model call whose usage was not read yet: reasoning (R) and the rest of its output (V), each item
/// once per kind and id. Only weights and ids are kept.
struct QianwenGoParts: Sendable {
    private var items: Set<QianwenGoPart.ID> = []
    private(set) var reasoning = 0
    private(set) var other = 0

    mutating func add(_ part: QianwenGoPart) {
        if let id = part.id, !items.insert(id).inserted { return }
        if part.kind == .reasoning {
            reasoning = reasoning.saturatingAdd(part.weight)
        } else {
            other = other.saturatingAdd(part.weight)
        }
    }

    /// `output × R / (R + V)`, rounded to the nearest integer with ties up and computed exactly; 0 without reasoning.
    func estimate(output: Int) -> Int {
        guard reasoning > 0, output > 0 else { return 0 }
        let total = reasoning.saturatingAdd(other)
        let product = output.multipliedFullWidth(by: reasoning)
        let (whole, rest) = total.dividingFullWidth(product)
        return rest >= total - rest ? whole + 1 : whole
    }
}
