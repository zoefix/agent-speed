import Foundation

/// What the other Mac sent (REMOTE 5.3). Unknown members are ignored. A line that is not a command is dropped.
enum PeerCommand: Equatable {
    case ping(Int64)
    case start(PeerRemoteConfig)
    case today(Int64)
    case prices(String)
    case zone(id: String, tzif: String)
    case history([String: String])
    case watch(Bool)
    case quota(RemoteQuotaConfig)
}

/// The app → peer `start`, kept so history and quota see the same zone, prices and source set.
public struct PeerRemoteConfig: Equatable, Sendable {
    public var protocolVersion: Int64
    public var todayStartMs: Int64
    public var sources: Set<SourceKind>
    public var zoneID: String
    public var zoneTZifBase64: String
    /// Compact JSON of the price table object. Parse it; do not hash these exact bytes.
    public var pricesJSON: String
    public var quota: RemoteQuotaConfig?

    public init(protocolVersion: Int64, todayStartMs: Int64, sources: Set<SourceKind>, zoneID: String,
                zoneTZifBase64: String, pricesJSON: String, quota: RemoteQuotaConfig? = nil) {
        self.protocolVersion = protocolVersion
        self.todayStartMs = todayStartMs
        self.sources = sources
        self.zoneID = zoneID
        self.zoneTZifBase64 = zoneTZifBase64
        self.pricesJSON = pricesJSON
        self.quota = quota
    }
}

enum PeerCommandDecoder {
    static let maxInputLineBytes = RelayLineEncoder.maxLineBytes

    static func decode(_ line: Data) -> PeerCommand? {
        guard line.count <= maxInputLineBytes, let root = try? JSONParser.parse(line), let object = root.object,
              let type = object["t"]?.string else { return nil }
        switch type {
        case "ping":
            guard let id = safe(object["id"]) else { return nil }
            return .ping(id)
        case "start":
            guard let config = start(object) else { return nil }
            return .start(config)
        case "today":
            guard let today = safe(object["todayStartMs"]) else { return nil }
            return .today(today)
        case "prices":
            guard let table = object["table"], table.object != nil else { return nil }
            return .prices(PeerJSONText.compact(table))
        case "zone":
            guard let id = object["id"]?.string, let tzif = object["tzif"]?.string else { return nil }
            return .zone(id: id, tzif: tzif)
        case "history":
            guard let digests = object["digests"]?.object, digests.count <= 4096 else { return nil }
            var map: [String: String] = [:]
            for (key, value) in digests {
                guard let digest = value.string else { continue }
                map[key] = digest
            }
            return .history(map)
        case "watch":
            guard let on = object["on"]?.bool else { return nil }
            return .watch(on)
        case "quota":
            guard let config = quota(object["config"]) else { return nil }
            return .quota(config)
        default:
            return nil
        }
    }

    private static func start(_ object: [String: JSONValue]) -> PeerRemoteConfig? {
        guard let protocolVersion = safe(object["protocol"]),
              let today = safe(object["todayStartMs"]),
              let sources = sourceSet(object["sources"]),
              let zone = object["zone"]?.object,
              let zoneID = zone["id"]?.string,
              let tzif = zone["tzif"]?.string,
              let prices = object["prices"], prices.object != nil else { return nil }
        var quotaConfig: RemoteQuotaConfig?
        if let quotaValue = object["quota"], !quotaValue.isNull {
            guard let parsed = quota(quotaValue) else { return nil }
            quotaConfig = parsed
        }
        return PeerRemoteConfig(protocolVersion: protocolVersion, todayStartMs: today, sources: sources, zoneID: zoneID,
                                 zoneTZifBase64: tzif, pricesJSON: PeerJSONText.compact(prices), quota: quotaConfig)
    }

    private static func quota(_ value: JSONValue?) -> RemoteQuotaConfig? {
        guard let object = value?.object,
              let sources = sourceSet(object["sources"]),
              let network = object["network"]?.bool,
              let grokLive = object["grokLive"]?.bool,
              let bridge = object["claudeBridge"]?.bool else { return nil }
        return RemoteQuotaConfig(sources: sources, network: network, grokLive: grokLive, claudeBridge: bridge,
                                salt: object["salt"]?.string)
    }

    /// Unknown source keys are skipped. A non-string element makes the command invalid.
    private static func sourceSet(_ value: JSONValue?) -> Set<SourceKind>? {
        guard let items = value?.array else { return nil }
        var sources: Set<SourceKind> = []
        for item in items {
            guard let key = item.string else { return nil }
            if let source = SourceKind(rawValue: key) { sources.insert(source) }
        }
        return sources
    }

    private static func safe(_ value: JSONValue?) -> Int64? {
        guard let number = value?.int64, (-RemoteFields.integerLimit...RemoteFields.integerLimit).contains(number) else {
            return nil
        }
        return number
    }
}

enum PeerJSONText {
    static func compact(_ value: JSONValue) -> String {
        switch value {
        case .null: return "null"
        case .bool(let flag): return flag ? "true" : "false"
        case .number(let literal): return literal.text
        case .string(let text): return PeerJSON.quoted(text)
        case .array(let items): return "[" + items.map(compact).joined(separator: ",") + "]"
        case .object(let members):
            let body = members.keys.sorted().map { key in
                PeerJSON.quoted(key) + ":" + compact(members[key] ?? .null)
            }.joined(separator: ",")
            return "{" + body + "}"
        }
    }
}
