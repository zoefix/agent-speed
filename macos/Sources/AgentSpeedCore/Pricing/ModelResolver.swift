import Foundation
import os

/// What a response's model resolves to (METRICS 9.2).
public enum ModelResolution: Equatable, Sendable {
    /// A priced entry (its index in `PriceTable.models`) and the speed mode the id itself selects.
    case priced(index: Int, mode: SpeedMode)
    case free
    case unknown(reason: String)
}

/// Model resolution of METRICS 9.2. Strings are compared by Unicode scalars, the way `spec/tools/prices.py` compares
/// code points, and the character classes follow Python's (`\s`, `\d`, `str.strip`).
public struct ModelResolver: Sendable {
    typealias Key = [Unicode.Scalar]

    /// One normalization step's candidate key; nil for the `free` step, which resolves without a lookup.
    struct Candidate: Equatable {
        var step: String
        var key: String?
        var mode: SpeedMode
    }

    /// A resolution with the key that decided it and, when unknown, which rule left it so.
    struct Outcome: Sendable {
        enum Cause: Sendable {
            case noModel, notInTable, noFastPrice, rule
        }

        var resolution: ModelResolution
        var key: String?
        var cause: Cause?

        init(_ resolution: ModelResolution, key: String? = nil, cause: Cause? = nil) {
            self.resolution = resolution
            self.key = key
            self.cause = cause
        }
    }

    private let normalize: PriceNormalization
    private let byKey: [String: Int]
    private let freeModels: Set<Int>
    /// Per entry, the speed modes it has prices for.
    private let speedModes: [Set<SpeedMode>]
    private let unknownExact: [String: String]
    private let unknownPrefixes: [(Key, String)]
    private let cache = ResolutionCache()

    init(normalize: PriceNormalization, models: [PriceModel], unknown: [UnknownModelRule]) {
        self.normalize = normalize
        var byKey: [String: Int] = [:]
        for (index, model) in models.enumerated() {
            for key in [model.id] + model.aliases { byKey[key] = index }
        }
        self.byKey = byKey
        freeModels = Set(models.indices.filter { models[$0].isFree })
        speedModes = models.map { model in Set([SpeedMode.fast, .ultrafast].filter { model.prices(of: $0) != nil }) }
        var exact: [String: String] = [:]
        var prefixes: [(Key, String)] = []
        for rule in unknown {
            if rule.isPrefix {
                prefixes.append((Array(rule.value.unicodeScalars), rule.reason))
            } else {
                exact[rule.value] = rule.reason
            }
        }
        unknownExact = exact
        unknownPrefixes = prefixes
    }

    public func resolve(model: String?, provider: String?) -> ModelResolution {
        outcome(model: model, provider: provider).resolution
    }

    /// The table entry a model names (METRICS 11.3): the one it resolves to, also when its id selects a speed mode the
    /// entry has no prices for; nil when it names none.
    public func entryIndex(model: String?, provider: String?) -> Int? {
        let result = outcome(model: model, provider: provider)
        switch (result.resolution, result.cause) {
        case (.priced(let index, _), _): return index
        case (.free, _), (.unknown, .noFastPrice?): return result.key.flatMap { byKey[$0] }
        case (.unknown, _): return nil
        }
    }

    /// Why a response with these facts has no price (METRICS 9.10), or nil when it is priced or free: `Index.diagnose`
    /// of `spec/tools/prices.py`.
    public func diagnose(model: String?, provider: String?, fast: Bool) -> UnpricedDiagnosis? {
        let result = outcome(model: model, provider: provider)
        switch (result.resolution, result.cause) {
        case (.free, _):
            return nil
        case (.priced(let index, let byName), _):
            let mode = byName.applying(fast: fast)
            guard mode != .standard, !speedModes[index].contains(mode) else { return nil }
            return UnpricedDiagnosis(reason: .noFastPrice, canonical: result.key)
        case (.unknown, .noModel?):
            return UnpricedDiagnosis(reason: .noModel)
        case (.unknown, .notInTable?):
            let exact = Self.exactKey(model ?? "")
            return UnpricedDiagnosis(reason: .notInTable, canonical: exact.isEmpty ? nil : exact)
        case (.unknown, .noFastPrice?):
            return UnpricedDiagnosis(reason: .noFastPrice, canonical: result.key)
        case (.unknown(let reason), _):
            return UnpricedDiagnosis(reason: .unpriceable, canonical: result.key, rule: reason)
        }
    }

    /// The `exact` step key of METRICS 9.2: brackets removed, whitespace collapsed, trimmed, lowercased.
    static func exactKey(_ model: String) -> String {
        let key = lowercasedKey(strip(collapseWhitespace(removeBrackets(Array(model.unicodeScalars)))))
        return String(String.UnicodeScalarView(key))
    }

    private func outcome(model: String?, provider: String?) -> Outcome {
        let cacheKey = (provider.map { "1" + $0 } ?? "0") + "\u{0}" + (model.map { "1" + $0 } ?? "0")
        if let hit = cache.value(for: cacheKey) { return hit }
        let result = computeResolution(model: model, provider: provider)
        cache.store(result, for: cacheKey)
        return result
    }

    /// Step 1 of METRICS 9.2: a local runtime's provider with a model that does not run in its cloud.
    func isLocalProvider(model: String?, provider: String?) -> Bool {
        guard let provider, normalize.freeProviders.contains(Self.lowercasedText(Self.strip(Array(provider.unicodeScalars)))) else {
            return false
        }
        let cloud = model.map { Self.lowercasedKey(Self.strip(Array($0.unicodeScalars))) }
        return !(cloud.map { key in normalize.cloudSuffixes.contains { Self.hasSuffix(key, $0) } } ?? false)
    }

    private func computeResolution(model: String?, provider: String?) -> Outcome {
        if isLocalProvider(model: model, provider: provider) { return Outcome(.free) }
        guard let model, !Self.strip(Array(model.unicodeScalars)).isEmpty else {
            return Outcome(.unknown(reason: "no model"), cause: .noModel)
        }
        var seen: Set<String> = []
        for candidate in candidates(model) {
            guard let key = candidate.key else { return Outcome(.free) }
            guard !key.isEmpty, seen.insert(candidate.mode.rawValue + "\u{0}" + key).inserted else { continue }
            if let hit = lookup(key, mode: candidate.mode) { return hit }
        }
        return Outcome(.unknown(reason: "not in table"), cause: .notInTable)
    }

    private func lookup(_ key: String, mode: SpeedMode) -> Outcome? {
        if let index = byKey[key] {
            if freeModels.contains(index) { return Outcome(.free, key: key) }
            if mode != .standard, !speedModes[index].contains(mode) {
                return Outcome(.unknown(reason: "no \(mode.rawValue)-mode price"), key: key, cause: .noFastPrice)
            }
            return Outcome(.priced(index: index, mode: mode), key: key)
        }
        if let reason = unknownExact[key] { return Outcome(.unknown(reason: reason), key: key, cause: .rule) }
        let scalars = Array(key.unicodeScalars)
        for (prefix, reason) in unknownPrefixes where scalars.starts(with: prefix) {
            return Outcome(.unknown(reason: reason), key: key, cause: .rule)
        }
        return nil
    }

    /// The normalization steps of METRICS 9.2, in order.
    func candidates(_ model: String) -> [Candidate] {
        var out: [Candidate] = []
        func yield(_ step: String, _ key: Key, _ mode: SpeedMode = .standard) {
            out.append(Candidate(step: step, key: String(String.UnicodeScalarView(key)), mode: mode))
        }
        var k = Self.lowercasedKey(Self.strip(Self.collapseWhitespace(Self.removeBrackets(Array(model.unicodeScalars)))))
        yield("exact", k)
        if k.starts(with: Self.customPrefix) {
            k = Self.stripCustomName(Self.removeCustomIndex(Array(k[Self.customPrefix.count...])))
            yield("custom", k)
        }
        if let slash = k.lastIndex(of: "/") {
            k = Array(k[(slash + 1)...])
            yield("route", k)
        }
        for region in normalize.bedrockRegions {
            let head = Array((region + ".").unicodeScalars)
            guard k.starts(with: head) else { continue }
            let rest = Array(k[head.count...])
            if normalize.bedrockVendors.contains(where: { rest.starts(with: Array(($0 + ".").unicodeScalars)) }) {
                k = rest
                break
            }
        }
        for vendor in normalize.bedrockVendors {
            let head = Array((vendor + ".").unicodeScalars)
            if k.starts(with: head) {
                k = Self.removeBedrockVersion(Array(k[head.count...]))
                break
            }
        }
        k = Self.removeVertexTag(Self.vertexDate(k))
        yield("cloud", k)
        if normalize.freeSuffixes.contains(where: { Self.hasSuffix(k, $0) && k.count > $0.unicodeScalars.count }) {
            out.append(Candidate(step: "free", key: nil, mode: .standard))
            return out
        }
        var stripped = true
        while stripped {
            stripped = false
            for suffix in normalize.variantSuffixes where Self.hasSuffix(k, suffix) && k.count > suffix.unicodeScalars.count {
                k.removeLast(suffix.unicodeScalars.count)
                stripped = true
            }
        }
        yield("variant", k)
        for rule in normalize.rewrites {
            let prefix = Array(rule.prefix.unicodeScalars)
            if k.starts(with: prefix) {
                k = Array(rule.to.unicodeScalars) + k[prefix.count...]
                break
            }
        }
        yield("rewrite", k)
        var mode = SpeedMode.standard
        for (selected, suffixes) in [(SpeedMode.fast, normalize.fastSuffixes), (.ultrafast, normalize.ultrafastSuffixes)] {
            guard let suffix = suffixes.first(where: { Self.hasSuffix(k, $0) && k.count > $0.unicodeScalars.count }) else {
                continue
            }
            k.removeLast(suffix.unicodeScalars.count)
            mode = selected
            yield("speed", k, mode)
            break
        }
        if normalize.dateSuffixPrefixes.contains(where: { k.starts(with: Array($0.unicodeScalars)) }) {
            k = Self.removeDateSuffix(k)
        }
        yield("date", k, mode)
        for rule in normalize.modifierSuffixes {
            let prefixLength = rule.prefix.unicodeScalars.count
            guard k.starts(with: Array(rule.prefix.unicodeScalars)) else { continue }
            stripped = true
            while stripped {
                stripped = false
                for suffix in rule.suffixes
                where Self.hasSuffix(k, suffix) && k.count > prefixLength + suffix.unicodeScalars.count {
                    k.removeLast(suffix.unicodeScalars.count)
                    stripped = true
                }
            }
            break
        }
        yield("modifier", k, mode)
        if normalize.dotHyphenPrefixes.contains(where: { k.starts(with: Array($0.unicodeScalars)) }) {
            k = k.map { $0 == "." ? "-" : $0 }
        }
        yield("dotHyphen", k, mode)
        return out
    }

    // MARK: - Python string semantics

    static func hasSuffix(_ key: Key, _ suffix: String) -> Bool {
        let tail = Array(suffix.unicodeScalars)
        return key.count >= tail.count && key[(key.count - tail.count)...].elementsEqual(tail)
    }

    /// `str.isspace()`: the ASCII separators and Unicode White_Space.
    static func isSpace(_ scalar: Unicode.Scalar) -> Bool {
        let value = scalar.value
        if (0x09...0x0D).contains(value) || (0x1C...0x20).contains(value) { return true }
        return value >= 0x80 && scalar.properties.isWhitespace
    }

    /// `\d`: a Unicode decimal digit.
    static func isDigit(_ scalar: Unicode.Scalar) -> Bool {
        scalar.properties.numericType == .decimal
    }

    static func strip(_ key: Key) -> Key {
        guard let first = key.firstIndex(where: { !isSpace($0) }), let last = key.lastIndex(where: { !isSpace($0) }) else {
            return []
        }
        return Array(key[first...last])
    }

    static func lowercasedKey(_ key: Key) -> Key {
        Array(lowercasedText(key).unicodeScalars)
    }

    static func lowercasedText(_ key: Key) -> String {
        String(String.UnicodeScalarView(key)).lowercased()
    }

    /// `\[[^\]]*\]` → one space.
    static func removeBrackets(_ key: Key) -> Key {
        var out: Key = []
        var index = 0
        while index < key.count {
            if key[index] == "[", let close = key[(index + 1)...].firstIndex(of: "]") {
                out.append(" ")
                index = close + 1
            } else {
                out.append(key[index])
                index += 1
            }
        }
        return out
    }

    /// `\s+` → one space.
    static func collapseWhitespace(_ key: Key) -> Key {
        var out: Key = []
        var inRun = false
        for scalar in key {
            if isSpace(scalar) {
                if !inRun { out.append(" ") }
                inRun = true
            } else {
                out.append(scalar)
                inRun = false
            }
        }
        return out
    }

    /// Removes a trailing `-v\d+(:\d+)?`.
    static func removeBedrockVersion(_ key: Key) -> Key {
        var index = 0
        while index + 2 < key.count {
            if key[index] == "-", key[index + 1] == "v", matchesVersionTail(key[(index + 2)...]) {
                return Array(key[..<index])
            }
            index += 1
        }
        return key
    }

    private static func matchesVersionTail(_ tail: ArraySlice<Unicode.Scalar>) -> Bool {
        var digits = 0
        var index = tail.startIndex
        while index < tail.endIndex, isDigit(tail[index]) {
            digits += 1
            index += 1
        }
        guard digits > 0 else { return false }
        if index == tail.endIndex { return true }
        guard tail[index] == ":" else { return false }
        index += 1
        let rest = tail[index...]
        return !rest.isEmpty && rest.allSatisfy(isDigit)
    }

    /// A trailing `@` + 8 digits becomes `-` + the digits.
    static func vertexDate(_ key: Key) -> Key {
        guard key.count >= 9, key[key.count - 9] == "@", key[(key.count - 8)...].allSatisfy(isDigit) else { return key }
        var out = key
        out[key.count - 9] = "-"
        return out
    }

    /// Removes a trailing `@…` that contains no `@` or `/`.
    static func removeVertexTag(_ key: Key) -> Key {
        guard let at = key.lastIndex(of: "@"), !key[at...].contains("/") else { return key }
        return Array(key[..<at])
    }

    /// Factory Droid's ids of the user's own models, `custom:<name>-<n>` (METRICS 4.16).
    static let customPrefix: Key = Array("custom:".unicodeScalars)

    /// `-[0-9]+$`: droid's index after the name.
    static func removeCustomIndex(_ key: Key) -> Key {
        var end = key.count
        while end > 0, ("0"..."9").contains(key[end - 1]) { end -= 1 }
        guard end < key.count, end > 0, key[end - 1] == "-" else { return key }
        return Array(key[..<(end - 1)])
    }

    /// `str.strip(" -")`: spaces and hyphens at both ends (left by a removed `[…]` group).
    static func stripCustomName(_ key: Key) -> Key {
        let kept = { (scalar: Unicode.Scalar) in scalar != " " && scalar != "-" }
        guard let first = key.firstIndex(where: kept), let last = key.lastIndex(where: kept) else { return [] }
        return Array(key[first...last])
    }

    /// Removes a trailing `-` + 8 digits.
    static func removeDateSuffix(_ key: Key) -> Key {
        guard key.count >= 9, key[key.count - 9] == "-", key[(key.count - 8)...].allSatisfy(isDigit) else { return key }
        return Array(key[..<(key.count - 9)])
    }
}

/// Resolutions by (provider, model): a running app sees a handful of distinct models over and over.
private final class ResolutionCache: Sendable {
    static let limit = 4096

    private let entries = OSAllocatedUnfairLock<[String: ModelResolver.Outcome]>(initialState: [:])

    func value(for key: String) -> ModelResolver.Outcome? {
        entries.withLock { $0[key] }
    }

    func store(_ value: ModelResolver.Outcome, for key: String) {
        entries.withLock { entries in
            if entries.count >= Self.limit { entries.removeAll(keepingCapacity: true) }
            entries[key] = value
        }
    }
}
