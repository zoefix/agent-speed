import Foundation

/// Qianwen Go's cached limits (QUOTAS 5.7): the `5H` and `WEEKLY` windows and the available points. Points have no
/// percentage or cap and never enter estimates or reports, so they stay beside the windows.
struct QianwenGoQuota: Equatable, Hashable, Sendable {
    /// The app keeps the cache for ten minutes (seen in 5.4.2.326).
    static let cacheLifetimeMs: Int64 = 600_000
    /// The latest time the Windows reader accepts (.NET's `DateTimeOffset.MaxValue`).
    static let latestMs: Int64 = 253_402_300_799_999
    static let maxValueBytes = 131_072

    /// Estimated: `expireAt` minus the cache lifetime.
    var observedMs: Int64
    /// In section 2's order.
    var windows: [QuotaWindow]
    /// `data.totalBalance`.
    var availablePoints: Int64?

    /// The windows as a snapshot of `source`; the points are not part of it.
    func snapshot(source: SourceKind) -> QuotaSnapshot {
        QuotaSnapshot(source: source, observedMs: observedMs, windows: windows)
    }

    /// A Blink local-storage value: a tag, then UTF-16LE (0) or Latin-1 (1) JSON. Nil unless a window is valid.
    static func parse(_ value: ArraySlice<UInt8>) -> QianwenGoQuota? {
        guard (2...maxValueBytes).contains(value.count), let tag = value.first, tag <= 1,
              let utf8 = tag == 0 ? utf16LittleEndian(value.dropFirst()) : latin1(value.dropFirst()),
              let root = try? JSONParser.parse(Data(utf8)), root.object != nil,
              let expires = root["expireAt"]?.int64, expires > cacheLifetimeMs, expires <= latestMs,
              let data = root["data"], data.object != nil, let scopes = data["scopes"]?.array else { return nil }
        let observed = expires - cacheLifetimeMs
        var windows: [QuotaWindow] = []
        for scope in scopes {
            guard let name = scope["scope"]?.string, let used = scope["usedPercent"]?.literal?.double, used.isFinite,
                  (0...100).contains(used) else { continue }
            let kind: QuotaWindowKind
            switch name {
            case "5H": kind = .fiveHour
            case "WEEKLY": kind = .sevenDay
            default: continue
            }
            guard !windows.contains(where: { $0.kind == kind }) else { continue }
            // Before first use the 5-hour window has no countdown: its refreshAt is the observation itself.
            let reset = scope["refreshAt"]?.int64.flatMap { $0 > observed + 1000 && $0 <= latestMs ? $0 : nil }
            windows.append(QuotaWindow(kind: kind, usedPercent: used, resetsAtMs: reset))
        }
        guard !windows.isEmpty else { return nil }
        let points = data["totalBalance"]?.int64.flatMap { $0 >= 0 ? $0 : nil }
        return QianwenGoQuota(observedMs: observed, windows: QuotaSnapshot.ordered(windows), availablePoints: points)
    }

    /// UTF-8 of strict UTF-16LE: an odd length or a lone surrogate gives nil.
    private static func utf16LittleEndian(_ bytes: ArraySlice<UInt8>) -> [UInt8]? {
        guard bytes.count % 2 == 0 else { return nil }
        var units: [UInt16] = []
        units.reserveCapacity(bytes.count / 2)
        var index = bytes.startIndex
        while index < bytes.endIndex {
            units.append(UInt16(bytes[index]) | UInt16(bytes[index + 1]) << 8)
            index += 2
        }
        var utf8: [UInt8] = []
        utf8.reserveCapacity(units.count)
        let failed = transcode(units.makeIterator(), from: UTF16.self, to: UTF8.self, stoppingOnError: true) {
            utf8.append($0)
        }
        return failed ? nil : utf8
    }

    private static func latin1(_ bytes: ArraySlice<UInt8>) -> [UInt8] {
        var utf8: [UInt8] = []
        utf8.reserveCapacity(bytes.count)
        for byte in bytes {
            if byte < 0x80 {
                utf8.append(byte)
            } else {
                utf8.append(0xC0 | byte >> 6)
                utf8.append(0x80 | byte & 0x3F)
            }
        }
        return utf8
    }
}
