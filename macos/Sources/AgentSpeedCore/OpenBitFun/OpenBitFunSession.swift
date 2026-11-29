import Foundation

/// The fields of a session's `metadata.json` that METRICS 4.21 *Sessions* reads; conversation text is skipped unread.
struct OpenBitFunMetadata: Equatable, Sendable {
    struct LastTurn: Equatable, Sendable {
        var turnId: String?
        var inProgress = false
        var endTime: Int64?
    }

    struct ContextUsage: Equatable, Sendable {
        var fromModelRequest = false
        var turnId: String?
        /// Integers only.
        var inputTokens: Int64?
        var outputTokens: Int64?
        var timestamp: Int64?
    }

    var sessionId: String?
    /// `sessionKind` or `relationship.kind` is `subagent`.
    var isSubagent = false
    /// `relationship.parentSessionId` when it is not blank.
    var parentSessionId: String?
    /// `workspacePath` when it is not blank.
    var workspacePath: String?
    var lastActiveAt: Int64?
    var lastFinishedAt: Int64?
    /// Nil when `lastTurn` is not an object.
    var lastTurn: LastTurn?
    /// Nil when `currentContextUsage` is not an object.
    var usage: ContextUsage?

    /// Repeated members resolve like Python's `json.loads`: the last one wins.
    static func parse(_ bytes: UnsafeRawBufferPointer) -> OpenBitFunMetadata? {
        var scanner = JSONScanner(bytes)
        var metadata = OpenBitFunMetadata()
        var kindIsSubagent = false, relationshipIsSubagent = false
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "sessionId") {
                    metadata.sessionId = try scanner.readString()
                } else if scanner.key(key, is: "sessionKind") {
                    kindIsSubagent = try scanner.readStringMatch(["subagent"]) == 0
                } else if scanner.key(key, is: "relationship") {
                    relationshipIsSubagent = false
                    metadata.parentSessionId = nil
                    try OpenBitFunJSON.object(&scanner) { scanner, member throws(JSONScanError) in
                        if scanner.key(member, is: "kind") {
                            relationshipIsSubagent = try scanner.readStringMatch(["subagent"]) == 0
                        } else if scanner.key(member, is: "parentSessionId") {
                            metadata.parentSessionId = try scanner.readString().flatMap { OpenBitFunPaths.isBlank($0) ? nil : $0 }
                        } else {
                            try scanner.skipValue()
                        }
                    }
                } else if scanner.key(key, is: "workspacePath") {
                    metadata.workspacePath = try scanner.readString().flatMap { OpenBitFunPaths.isBlank($0) ? nil : $0 }
                } else if scanner.key(key, is: "lastActiveAt") {
                    metadata.lastActiveAt = try OpenBitFunJSON.finiteMs(&scanner)
                } else if scanner.key(key, is: "lastFinishedAt") {
                    metadata.lastFinishedAt = try OpenBitFunJSON.finiteMs(&scanner)
                } else if scanner.key(key, is: "lastTurn") {
                    var last = LastTurn()
                    let isObject = try OpenBitFunJSON.object(&scanner) { scanner, member throws(JSONScanError) in
                        if scanner.key(member, is: "turnId") {
                            last.turnId = try scanner.readString()
                        } else if scanner.key(member, is: "status") {
                            last.inProgress = try scanner.readStringMatch(["inprogress"]) == 0
                        } else if scanner.key(member, is: "endTime") {
                            last.endTime = try OpenBitFunJSON.finiteMs(&scanner)
                        } else {
                            try scanner.skipValue()
                        }
                    }
                    metadata.lastTurn = isObject ? last : nil
                } else if scanner.key(key, is: "currentContextUsage") {
                    var usage = ContextUsage()
                    let isObject = try OpenBitFunJSON.object(&scanner) { scanner, member throws(JSONScanError) in
                        if scanner.key(member, is: "source") {
                            usage.fromModelRequest = try scanner.readStringMatch(["model_request"]) == 0
                        } else if scanner.key(member, is: "turnId") {
                            usage.turnId = try scanner.readString()
                        } else if scanner.key(member, is: "inputTokens") {
                            usage.inputTokens = try OpenBitFunJSON.integer(&scanner)
                        } else if scanner.key(member, is: "outputTokens") {
                            usage.outputTokens = try OpenBitFunJSON.integer(&scanner)
                        } else if scanner.key(member, is: "timestamp") {
                            usage.timestamp = try OpenBitFunJSON.finiteMs(&scanner)
                        } else {
                            try scanner.skipValue()
                        }
                    }
                    metadata.usage = isObject ? usage : nil
                } else {
                    try scanner.skipValue()
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        metadata.isSubagent = kindIsSubagent || relationshipIsSubagent
        return metadata
    }
}

/// The fields of a turn file (`turns/turn-<n>.json`) that METRICS 4.21 reads.
struct OpenBitFunTurn: Equatable, Sendable {
    struct Round: Equatable, Sendable {
        var id: String?
        /// `status` is `streaming` or `pending`.
        var isOpen = false
        var startTime: Int64?
        var endTime: Int64?
        /// Integers only.
        var attemptCount: Int64?
        var ttftMs: Int64?
        var firstVisibleOutputMs: Int64?
        var streamDurationMs: Int64?
    }

    var turnId: String?
    var startTime: Int64?
    /// The object elements of `modelRounds`; empty when it is not an array.
    var rounds: [Round] = []

    static func parse(_ bytes: UnsafeRawBufferPointer) -> OpenBitFunTurn? {
        var scanner = JSONScanner(bytes)
        var turn = OpenBitFunTurn()
        do {
            try scanner.beginObject()
            while let key = try scanner.nextMember() {
                if scanner.key(key, is: "turnId") {
                    turn.turnId = try scanner.readString()
                } else if scanner.key(key, is: "startTime") {
                    turn.startTime = try OpenBitFunJSON.finiteMs(&scanner)
                } else if scanner.key(key, is: "modelRounds") {
                    turn.rounds = []
                    guard try scanner.beginArrayIfPresent() else {
                        try scanner.skipValue()
                        continue
                    }
                    while try scanner.nextElement() {
                        var round = Round()
                        let isObject = try OpenBitFunJSON.object(&scanner) { scanner, member throws(JSONScanError) in
                            try scanRound(&scanner, member, into: &round)
                        }
                        if isObject { turn.rounds.append(round) }
                    }
                } else {
                    try scanner.skipValue()
                }
            }
            try scanner.finish()
        } catch {
            return nil
        }
        return turn
    }

    private static func scanRound(_ scanner: inout JSONScanner, _ member: JSONKey,
                                  into round: inout Round) throws(JSONScanError) {
        if scanner.key(member, is: "id") {
            round.id = try scanner.readString()
        } else if scanner.key(member, is: "status") {
            round.isOpen = try (scanner.readStringMatch(["streaming", "pending"]) ?? -1) >= 0
        } else if scanner.key(member, is: "startTime") {
            round.startTime = try OpenBitFunJSON.finiteMs(&scanner)
        } else if scanner.key(member, is: "endTime") {
            round.endTime = try OpenBitFunJSON.finiteMs(&scanner)
        } else if scanner.key(member, is: "attemptCount") {
            round.attemptCount = try OpenBitFunJSON.integer(&scanner)
        } else if scanner.key(member, is: "ttftMs") {
            round.ttftMs = try OpenBitFunJSON.finiteMs(&scanner)
        } else if scanner.key(member, is: "firstVisibleOutputMs") {
            round.firstVisibleOutputMs = try OpenBitFunJSON.finiteMs(&scanner)
        } else if scanner.key(member, is: "streamDurationMs") {
            round.streamDurationMs = try OpenBitFunJSON.finiteMs(&scanner)
        } else {
            try scanner.skipValue()
        }
    }
}

/// Value rules shared by the session documents.
enum OpenBitFunJSON {
    /// A finite number (METRICS 3.6), truncated and saturated; nil for anything else.
    static func finiteMs(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int64? {
        guard let number = try scanner.readNumber(), number.isFinite else { return nil }
        return number.truncated
    }

    /// An integer literal; nil for anything else.
    static func integer(_ scanner: inout JSONScanner) throws(JSONScanError) -> Int64? {
        guard let number = try scanner.readNumber(), number.isInteger else { return nil }
        return number.truncated
    }

    /// Calls `member` for every member when the next value is an object (true), else skips it (false).
    @discardableResult
    static func object(_ scanner: inout JSONScanner,
                       _ member: (inout JSONScanner, JSONKey) throws(JSONScanError) -> Void) throws(JSONScanError) -> Bool {
        guard scanner.nextIsObject else {
            try scanner.skipValue()
            return false
        }
        try scanner.beginObject()
        while let key = try scanner.nextMember() { try member(&scanner, key) }
        return true
    }
}

/// One session folder (METRICS 4.21 *Sessions*): its metadata and its turn files, each read again only when the file
/// changed.
///
/// Not thread-safe: owned by one reader or history planner.
final class OpenBitFunSessionFolder {
    /// What tells a change apart: the metadata file and, for a tracked session, every turn file.
    struct Identity: Equatable, Sendable {
        var metadata: FileStat?
        var turns: [String: FileStat?]?
    }

    let folder: String
    private var metadataStat: FileStat?
    private var metadataRead = false
    /// Nil when `metadata.json` is missing or does not parse.
    private(set) var metadata: OpenBitFunMetadata?
    private var turns: [String: (stat: FileStat, turn: OpenBitFunTurn?)] = [:]
    /// Turn id → the file name it was found in.
    private var turnNames: [String: String] = [:]

    init(folder: String) {
        self.folder = folder
    }

    var metadataPath: String { OpenBitFunPaths.metadataPath(of: folder) }

    /// Reads `metadata.json` again when it changed since the last read.
    func refresh() {
        let stat = FileStat.lstat(metadataPath)
        if metadataRead, stat == metadataStat { return }
        metadataRead = true
        metadataStat = stat
        metadata = stat?.isRegularFile == true
            ? OpenBitFunPaths.withContents(of: metadataPath, limit: OpenBitFunPaths.maxMetadataBytes) { bytes, _ in
                OpenBitFunMetadata.parse(bytes)
            } : nil
    }

    /// The metadata as last read; whether the folder is a session of `id` (a parsed `sessionId` other than `id`, or
    /// none, makes it no session).
    func isSession(_ id: String) -> Bool {
        refresh()
        guard metadataStat?.isRegularFile == true else { return false }
        guard let metadata else { return true }
        return metadata.sessionId == id
    }

    func identity(withTurns: Bool) -> Identity {
        var identity = Identity(metadata: FileStat.lstat(metadataPath).flatMap { $0.isRegularFile ? $0 : nil })
        guard withTurns else { return identity }
        let folder = OpenBitFunPaths.turnsPath(of: self.folder)
        var turns: [String: FileStat?] = [:]
        identity.turns = turns
        guard OpenBitFunPaths.isPlainFolder(folder) else { return identity }
        for name in OpenBitFunPaths.names(in: folder) where OpenBitFunPaths.turnNumber(ofFileName: name) != nil {
            turns[name] = FileStat.lstat((folder as NSString).appendingPathComponent(name)).flatMap { $0.isRegularFile ? $0 : nil }
        }
        identity.turns = turns
        return identity
    }

    /// The turn file whose `turnId` is `id`, searched from the highest `<n>` down; the file of a turn found is checked
    /// first while it keeps its size and modification time.
    func turn(_ id: String?) -> OpenBitFunTurn? {
        guard let id else { return nil }
        let folder = OpenBitFunPaths.turnsPath(of: self.folder)
        if let name = turnNames[id], let cached = turns[name], OpenBitFunPaths.isPlainFolder(folder),
           FileStat.lstat((folder as NSString).appendingPathComponent(name)) == cached.stat,
           cached.turn?.turnId == id {
            return cached.turn
        }
        let listed = OpenBitFunPaths.isPlainFolder(folder) ? OpenBitFunPaths.names(in: folder) : []
        let names = OpenBitFunPaths.turnFilesDescending(listed)
        var present: Set<String> = []
        defer { turns = turns.filter { present.contains($0.key) } }
        for name in names {
            let path = (folder as NSString).appendingPathComponent(name)
            guard let stat = FileStat.lstat(path), stat.isRegularFile else { continue }
            present.insert(name)
            let turn: OpenBitFunTurn?
            if let cached = turns[name], cached.stat == stat {
                turn = cached.turn
            } else {
                turn = OpenBitFunPaths.withContents(of: path, limit: OpenBitFunPaths.maxTurnBytes) { bytes, _ in
                    OpenBitFunTurn.parse(bytes)
                }
                turns[name] = (stat, turn)
            }
            if turn?.turnId == id {
                turnNames[id] = name
                present.formUnion(names)
                return turn
            }
        }
        turnNames[id] = nil
        return nil
    }

    /// The phase from `lastTurn` (METRICS 4.21 *Sessions*), with its time (`lastActiveAt` when it has none).
    func phase() -> (phase: AgentPhase, sinceMs: Int64?) {
        let last = metadata?.lastTurn
        var phase: AgentPhase
        var at: Int64?
        if last?.inProgress == true {
            let turn = self.turn(last?.turnId)
            let rounds = turn?.rounds ?? []
            if let final = rounds.last, final.isOpen {
                (phase, at) = (.generating, final.startTime)
            } else if let final = rounds.last {
                (phase, at) = (.tools, final.endTime)
            } else {
                let usage = metadata?.usage
                let usageTime = usage.flatMap { $0.turnId == last?.turnId ? $0.timestamp : nil }
                (phase, at) = (.generating, [turn?.startTime, usageTime].compactMap { $0 }.max())
            }
        } else {
            (phase, at) = (.idle, last?.endTime ?? metadata?.lastFinishedAt)
        }
        return (phase, at ?? metadata?.lastActiveAt)
    }
}
