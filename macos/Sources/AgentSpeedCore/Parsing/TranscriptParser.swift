import Foundation

/// Which family of transcript file a file belongs to. A new file-based source adds a case here, a line extractor and
/// parser (`DecodedLine`, `TranscriptParser`, `TranscriptDecoder`) and its location (`TranscriptLocations`).
enum TranscriptFamily: String, CaseIterable, Sendable {
    case codex
    case claude
    /// DeepSeek Harness (dsh).
    case dsh
    /// Gemini CLI.
    case gemini
    /// omp (oh-my-pi).
    case omp
    /// Antigravity: one SQLite database per conversation, read as a whole unit per change (METRICS 4.8, 5.4).
    case antigravity
    /// WorkBuddy (China edition) and WorkBuddy AI (international edition): one format, one root each (METRICS 4.9).
    case workbuddy
    case workbuddyAi
    case kimi
    case grokBuild
    case pi
    /// Factory Droid: a session transcript read with its settings file (METRICS 4.16).
    case droid
    /// Qoder CLI: Claude Code's transcript format, read by the Claude parser with its own rules (METRICS 4.19).
    case qoderCli
    /// CodeBuddy Code: the WorkBuddy format in the standalone CLI's own folder (METRICS 4.20).
    case codebuddyCode
    /// Command Code: one transcript of typed entries per session (METRICS 4.22).
    case commandCode
    /// Qianwen Go: one thread log per task session, below an account's `projects` folder (METRICS 4.23).
    case qianwenGo

    /// Nil for sources that are not read from transcript files: OpenCode, ZCode and OpenClaw keep databases
    /// (`OpencodeSource`, `ZcodeSource`, `OpenClawSource`); Hermes Agent's log sets share one state per folder
    /// (`HermesSource`); Devin, Qoder IDE, MiniMax Code and Alma read databases (`DevinSource`, `QoderSource`,
    /// `MinimaxSource`, `AlmaSource`); OpenBitFun reads its ledger and session folders (`OpenBitFunSource`).
    init?(_ source: SourceKind) {
        switch source {
        case .codex: self = .codex
        case .claudeCode, .claudeDesktop: self = .claude
        case .deepseek: self = .dsh
        case .gemini: self = .gemini
        case .omp: self = .omp
        case .antigravity: self = .antigravity
        case .workbuddy: self = .workbuddy
        case .workbuddyAi: self = .workbuddyAi
        case .kimi: self = .kimi
        case .grokBuild: self = .grokBuild
        case .pi: self = .pi
        case .droid: self = .droid
        case .qoderCli: self = .qoderCli
        case .codebuddyCode: self = .codebuddyCode
        case .commandCode: self = .commandCode
        case .qianwenGo: self = .qianwenGo
        case .opencode, .zcode, .openclaw, .hermes, .devin, .qoder, .openbitfun, .minimaxCode, .alma: return nil
        }
    }

    /// Sources whose transcripts belong to this family.
    var sources: [SourceKind] {
        switch self {
        case .codex: [.codex]
        case .claude: [.claudeCode, .claudeDesktop]
        case .dsh: [.deepseek]
        case .gemini: [.gemini]
        case .omp: [.omp]
        case .antigravity: [.antigravity]
        case .workbuddy: [.workbuddy]
        case .workbuddyAi: [.workbuddyAi]
        case .kimi: [.kimi]
        case .grokBuild: [.grokBuild]
        case .pi: [.pi]
        case .droid: [.droid]
        case .qoderCli: [.qoderCli]
        case .codebuddyCode: [.codebuddyCode]
        case .commandCode: [.commandCode]
        case .qianwenGo: [.qianwenGo]
        }
    }

    /// File names (and for Gemini CLI, omp, Antigravity, WorkBuddy, Pi and Command Code, folder layout) of this
    /// family's transcripts (METRICS 2, 4.6 – 4.22).
    var names: TranscriptNames {
        switch self {
        case .codex: .codexSession
        case .claude, .qoderCli: .jsonl
        case .dsh: .dshSession
        case .gemini: .geminiSession
        case .omp: .ompSession
        case .antigravity: .antigravityDatabase
        case .workbuddy, .workbuddyAi, .codebuddyCode: .workbuddySession
        case .kimi: .kimiSession
        case .grokBuild: .grokBuildSession
        case .pi: .piSession
        case .droid: .droidSession
        case .commandCode: .commandCodeSession
        case .qianwenGo: .qianwenGoSession
        }
    }

    /// The first lines that may hold the session header, which a read starting past the beginning takes first: omp's
    /// and Pi's first two (PI-Desktop's is always the first), Command Code's first (METRICS 4.7, 4.13, 4.22); none for
    /// the other families.
    var headerLines: Int {
        switch self {
        case .omp, .pi: 2
        case .commandCode: 1
        default: 0
        }
    }

    /// The layout under one of this family's roots: Orca's session folder holds Antigravity stores, one per slot
    /// (METRICS 4.8), and a Qianwen Go `projects` folder is one account's (4.23); every other root has the family's.
    func names(ofRoot root: String) -> TranscriptNames {
        if self == .antigravity, TranscriptLocations.isOrcaSessions(root) { return .orcaSlotDatabase }
        if self == .qianwenGo, QianwenGoPaths.isProjectsFolder(root) { return .qianwenGoProjects }
        return names
    }

    /// An Antigravity database is one SQLite file plus its `-wal`; every other family is a single file.
    var isDatabase: Bool { self == .antigravity }

    /// The two WorkBuddy editions.
    var isWorkBuddy: Bool { self == .workbuddy || self == .workbuddyAi }

    /// Families that write the WorkBuddy format (METRICS 4.9): both editions and CodeBuddy Code (4.20).
    var writesWorkBuddyFormat: Bool { isWorkBuddy || self == .codebuddyCode }

    /// The stat that identifies one transcript of this family; nil unless it is a regular file.
    func stat(_ path: String) -> FileStat? {
        if isDatabase { return FileStat.databaseStat(path) }
        if self == .grokBuild { return GrokBuildParser.stat(path) }
        if self == .droid { return DroidPaths.stat(path) }
        guard let stat = FileStat.lstat(path), stat.isRegularFile else { return nil }
        return stat
    }

    /// The transcript a changed path belongs to: an Antigravity `<id>.db-wal` stands for `<id>.db`, a Factory Droid
    /// `<id>.settings.json` for `<id>.jsonl`.
    func transcriptPath(forChanged path: String) -> String {
        if self == .droid { return DroidPaths.transcriptPath(ofSidecar: path) ?? path }
        if self == .grokBuild, (path as NSString).lastPathComponent == "summary.json" {
            return ((path as NSString).deletingLastPathComponent as NSString).appendingPathComponent("updates.jsonl")
        }
        guard isDatabase, path.hasSuffix(".db-wal") else { return path }
        return String(path.dropLast(4))
    }
}

enum DecodedLine: Sendable {
    case codex(LineExtraction<CodexLine>)
    case claude(LineExtraction<ClaudeLine>)
    case dsh(LineExtraction<DshLine>)
    case gemini(LineExtraction<GeminiLine>)
    case omp(LineExtraction<OmpLine>)
    case workbuddy(LineExtraction<WorkBuddyLine>)
    case kimi(LineExtraction<KimiLine>)
    case grokBuild(LineExtraction<GrokBuildLine>)
    case pi(LineExtraction<PiLine>)
    /// A line of a file of the Pi family that holds PI-Desktop's format.
    case piDesktop(LineExtraction<PiDesktopLine>)
    case droid(DroidLineRead)
    case commandCode(LineExtraction<CommandCodeLine>)
    case qianwenGo(LineExtraction<QianwenGoLine>)
}

/// Lines decoded ahead of time (off the state-machine thread) so seeding can extract in parallel. An Antigravity read
/// is one batch of database rows.
enum DecodedLines: Sendable {
    case codex([LineExtraction<CodexLine>])
    case claude([LineExtraction<ClaudeLine>])
    case dsh([LineExtraction<DshLine>])
    case gemini([LineExtraction<GeminiLine>])
    case omp([LineExtraction<OmpLine>])
    case antigravity(AntigravityBatch?)
    case workbuddy([LineExtraction<WorkBuddyLine>])
    case kimi([LineExtraction<KimiLine>])
    case grokBuild([LineExtraction<GrokBuildLine>])
    case pi([LineExtraction<PiLine>])
    case piDesktop([LineExtraction<PiDesktopLine>])
    /// With where the reader began (METRICS 4.16 Allocation).
    case droid([DroidLineRead], start: Int64?)
    case commandCode([LineExtraction<CommandCodeLine>])
    case qianwenGo([LineExtraction<QianwenGoLine>])
}

/// A family-agnostic per-file parser. Exactly one of the machines is stored in a tagged union so idle tracked files
/// do not reserve space for every parser type at once.
struct TranscriptParser: Sendable {
    private enum Machine: Sendable {
        case empty
        case codex(CodexParser)
        case claude(ClaudeParser)
        case dsh(DshParser)
        case gemini(GeminiParser)
        case omp(OmpParser)
        case antigravity(AntigravityParser)
        case workbuddy(WorkBuddyParser)
        case kimi(KimiParser)
        case grokBuild(GrokBuildParser)
        case pi(PiParser)
        /// Takes over from `pi` when the file's first line is PI-Desktop's header (METRICS 4.13).
        case piDesktop(PiDesktopParser)
        case droid(DroidParser)
        case commandCode(CommandCodeParser)
        case qianwenGo(QianwenGoParser)

        /// Moves PI-Desktop's parser out, made from a Pi parser that has read nothing yet.
        mutating func takePiDesktop() -> PiDesktopParser? {
            switch self {
            case .piDesktop(let p):
                self = .empty
                return p
            case .pi(let p):
                self = .empty
                return PiDesktopParser(replacing: p)
            default:
                return nil
            }
        }
    }

    let family: TranscriptFamily
    let fileID: FileID
    private var machine: Machine

    /// `root` is the root folder the file was discovered under (omp and WorkBuddy derive `isSubagent` from it,
    /// METRICS 4.7, 4.9).
    init(family: TranscriptFamily, agentId: String, fileID: FileID, root: String? = nil) {
        self.family = family
        self.fileID = fileID
        switch family {
        case .codex: machine = .codex(CodexParser(agentId: agentId, fileID: fileID))
        case .claude: machine = .claude(ClaudeParser(agentId: agentId, fileID: fileID))
        case .qoderCli: machine = .claude(ClaudeParser(agentId: agentId, fileID: fileID, variant: .qoderCli))
        case .dsh: machine = .dsh(DshParser(agentId: agentId, fileID: fileID))
        case .gemini: machine = .gemini(GeminiParser(agentId: agentId, fileID: fileID))
        case .omp: machine = .omp(OmpParser(agentId: agentId, fileID: fileID, root: root))
        case .antigravity: machine = .antigravity(AntigravityParser(agentId: agentId, fileID: fileID))
        case .workbuddy, .workbuddyAi, .codebuddyCode:
            machine = .workbuddy(WorkBuddyParser(source: family.sources[0], agentId: agentId, fileID: fileID, root: root))
        case .kimi: machine = .kimi(KimiParser(agentId: agentId, fileID: fileID))
        case .grokBuild: machine = .grokBuild(GrokBuildParser(agentId: agentId, fileID: fileID))
        case .pi: machine = .pi(PiParser(agentId: agentId, fileID: fileID))
        case .droid: machine = .droid(DroidParser(agentId: agentId, fileID: fileID))
        case .commandCode: machine = .commandCode(CommandCodeParser(agentId: agentId, fileID: fileID))
        case .qianwenGo: machine = .qianwenGo(QianwenGoParser(agentId: agentId, fileID: fileID))
        }
    }

    /// Moves `machine` out so a case body can take its parser with refcount 1: bind it with `guard case .x(var p) =
    /// current`, set `current = .empty`, mutate, store it back. Never switch on a tuple holding `current` — the tuple keeps
    /// a second reference and every mutation copies the parser's collections.
    @inline(__always)
    private mutating func withMachine<R>(_ body: (inout Machine) -> R) -> R {
        var current = Machine.empty
        swap(&current, &machine)
        defer { machine = current }
        return body(&current)
    }

    var state: AgentState {
        switch machine {
        case .codex(let p): p.state
        case .claude(let p): p.state
        case .dsh(let p): p.state
        case .gemini(let p): p.state
        case .omp(let p): p.state
        case .antigravity(let p): p.state
        case .workbuddy(let p): p.state
        case .kimi(let p): p.state
        case .grokBuild(let p): p.state
        case .pi(let p): p.state
        case .piDesktop(let p): p.state
        case .droid(let p): p.state
        case .commandCode(let p): p.state
        case .qianwenGo(let p): p.state
        case .empty: AgentState(source: family.sources[0])
        }
    }

    /// An Antigravity database without the expected tables (`unsupportedFormat`).
    var isUnsupported: Bool {
        if case .antigravity(let p) = machine { return p.isUnsupported }
        return false
    }

    /// True after an Antigravity parser dropped its internal dictionaries while keeping `state`.
    var isHibernated: Bool {
        if case .antigravity(let p) = machine { return p.isHibernated }
        return false
    }

    @discardableResult
    mutating func hibernateIfPossible() -> Bool {
        withMachine { current in
            guard case .antigravity(var p) = current else { return false }
            current = .empty
            let released = p.hibernate()
            current = .antigravity(p)
            return released
        }
    }

    private var isGeminiDocument: Bool {
        if case .gemini(let p) = machine { return p.isDocument }
        return false
    }

    /// Decodes one unit of input: a line, or a whole document for Gemini CLI legacy `.json` files. Antigravity
    /// databases are never fed bytes; their reads arrive as batches. `offset` is the line's position in the file
    /// (Factory Droid only).
    func decode(_ bytes: UnsafeRawBufferPointer, offset: Int64 = 0) -> DecodedLine? {
        switch family {
        case .codex: .codex(CodexLineExtractor.extract(bytes))
        case .claude, .qoderCli: .claude(ClaudeLineExtractor.extract(bytes))
        case .dsh: .dsh(DshLineExtractor.extract(bytes))
        case .gemini:
            .gemini(isGeminiDocument ? GeminiLineExtractor.extractDocument(bytes) : GeminiLineExtractor.extract(bytes))
        case .omp: .omp(OmpLineExtractor.extract(bytes))
        case .workbuddy, .workbuddyAi, .codebuddyCode: .workbuddy(WorkBuddyLineExtractor.extract(bytes))
        case .antigravity: nil
        case .kimi: .kimi(KimiLineExtractor.extract(bytes))
        case .grokBuild: .grokBuild(GrokBuildLine.extract(bytes))
        case .pi:
            readsPiDesktop(bytes) ? .piDesktop(PiDesktopLineExtractor.extract(bytes)) : .pi(PiLineExtractor.extract(bytes))
        case .droid: .droid(DroidLineRead(extraction: DroidLineExtractor.extract(bytes), offset: offset, length: bytes.count))
        case .commandCode: .commandCode(CommandCodeLineExtractor.extract(bytes))
        case .qianwenGo: .qianwenGo(QianwenGoLineExtractor.extract(bytes))
        }
    }

    /// A file of the Pi family that turned out to be PI-Desktop's.
    var isPiDesktop: Bool {
        if case .piDesktop = machine { return true }
        return false
    }

    /// The file's first line decides between Pi's format and PI-Desktop's (METRICS 4.13).
    private func readsPiDesktop(_ line: UnsafeRawBufferPointer) -> Bool {
        switch machine {
        case .piDesktop: true
        case .pi(let p): !p.hasReadLine && PiDesktopLineExtractor.isHeader(line)
        default: false
        }
    }

    /// PI-Desktop replaces a transcript whenever an earlier row changes (METRICS 4.13): the parser of the new file knows
    /// the tool calls the old one read, so none of them counts again.
    mutating func keepPiDesktopActions(of previous: TranscriptParser) {
        guard case .piDesktop(let old) = previous.machine else { return }
        withMachine { current in
            guard case .pi(var p) = current else { return }
            current = .empty
            p.keepActions(old.state.actions)
            current = .pi(p)
        }
    }

    var hasPartialHistory: Bool {
        if case .grokBuild(let p) = machine { return p.partialHistory }
        return false
    }

    /// A Codex file's newest account limits (QUOTAS 3).
    var codexQuota: QuotaSnapshot? {
        if case .codex(let p) = machine { return p.quota }
        return nil
    }

    /// A Codex file keeps every token count with limits for the quota estimate until they are taken (QUOTAS 10.4).
    mutating func collectCodexQuotaLines() {
        withMachine { current in
            guard case .codex(var p) = current else { return }
            current = .empty
            p.collectQuotaLines()
            current = .codex(p)
        }
    }

    /// The account that created a Codex rollout, for the quota estimate (QUOTAS 10.1).
    var codexCreator: QuotaCodexCreator? {
        if case .codex(let p) = machine { return p.creator }
        return nil
    }

    /// What a Codex file's token counts since the last take say about its accounts' limits (QUOTAS 3).
    mutating func takeCodexQuotaNotes() -> [CodexQuotaNote] {
        withMachine { current in
            guard case .codex(var p) = current else { return [] }
            current = .empty
            let notes = p.takeQuotaNotes()
            current = .codex(p)
            return notes
        }
    }

    mutating func takeCodexQuotaLines() -> [QuotaCodexLine] {
        withMachine { current in
            guard case .codex(var p) = current else { return [] }
            current = .empty
            let lines = p.takeQuotaLines()
            current = .codex(p)
            return lines
        }
    }

    mutating func refreshMetadata(deduper: inout Deduper, emit: (ResponseUpsert) -> Void) -> Bool {
        withMachine { current in
            guard case .grokBuild(var p) = current else { return false }
            current = .empty
            let changed = p.refreshMetadata(deduper: &deduper, emit: emit)
            current = .grokBuild(p)
            return changed
        }
    }

    /// Counts a unit of input that could not be decoded at all, such as a corrupt zstd frame (METRICS 5.1).
    mutating func noteMalformedLine() {
        withMachine { current in
            switch current {
            case .codex(var p): current = .empty; p.noteMalformedLine(); current = .codex(p)
            case .claude(var p): current = .empty; p.noteMalformedLine(); current = .claude(p)
            case .dsh(var p): current = .empty; p.noteMalformedLine(); current = .dsh(p)
            case .gemini(var p): current = .empty; p.noteMalformedLine(); current = .gemini(p)
            case .omp(var p): current = .empty; p.noteMalformedLine(); current = .omp(p)
            case .antigravity(var p): current = .empty; p.noteMalformedLine(); current = .antigravity(p)
            case .workbuddy(var p): current = .empty; p.noteMalformedLine(); current = .workbuddy(p)
            case .kimi(var p): current = .empty; p.noteMalformedLine(); current = .kimi(p)
            case .grokBuild(var p): current = .empty; p.noteMalformedLine(); current = .grokBuild(p)
            case .pi(var p): current = .empty; p.noteMalformedLine(); current = .pi(p)
            case .piDesktop(var p): current = .empty; p.noteMalformedLine(); current = .piDesktop(p)
            case .droid(var p): current = .empty; p.noteMalformedLine(); current = .droid(p)
            case .commandCode(var p): current = .empty; p.noteMalformedLine(); current = .commandCode(p)
            case .qianwenGo(var p): current = .empty; p.noteMalformedLine(); current = .qianwenGo(p)
            case .empty: break
            }
        }
    }

    /// `tools`: the line's tool calls and results (METRICS 6.10).
    mutating func consume(_ line: DecodedLine, tools: [ToolEvent] = [], deduper: inout Deduper, emit: (ResponseUpsert) -> Void) {
        withMachine { current in
            switch line {
            case .codex(let extraction):
                guard case .codex(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .codex(p)
            case .claude(let extraction):
                guard case .claude(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .claude(p)
            case .dsh(let extraction):
                guard case .dsh(var p) = current else { return }
                current = .empty; p.consume(extraction, deduper: &deduper, emit: emit); current = .dsh(p)
            case .gemini(let extraction):
                guard case .gemini(var p) = current else { return }
                current = .empty; p.consume(extraction, deduper: &deduper, emit: emit); current = .gemini(p)
            case .omp(let extraction):
                guard case .omp(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .omp(p)
            case .workbuddy(let extraction):
                guard case .workbuddy(var p) = current else { return }
                current = .empty; p.consume(extraction, deduper: &deduper, emit: emit); current = .workbuddy(p)
            case .kimi(let extraction):
                guard case .kimi(var p) = current else { return }
                current = .empty; p.consume(extraction, deduper: &deduper, emit: emit); current = .kimi(p)
            case .grokBuild(let extraction):
                guard case .grokBuild(var p) = current else { return }
                current = .empty; p.consume(extraction, deduper: &deduper, emit: emit); current = .grokBuild(p)
            case .pi(let extraction):
                guard case .pi(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .pi(p)
            case .piDesktop(let extraction):
                guard var p = current.takePiDesktop() else { return }
                p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .piDesktop(p)
            case .droid(let line):
                guard case .droid(var p) = current else { return }
                current = .empty; p.consume(line, tools: tools, deduper: &deduper); current = .droid(p)
            case .commandCode(let extraction):
                guard case .commandCode(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .commandCode(p)
            case .qianwenGo(let extraction):
                guard case .qianwenGo(var p) = current else { return }
                current = .empty; p.consume(extraction, tools: tools, deduper: &deduper, emit: emit); current = .qianwenGo(p)
            }
        }
    }

    /// A live line: its responses and its tool calls. `onToolResult` receives the calls whose first result it holds
    /// (METRICS 6.10), after its responses. `offset` is the line's position in the file (Factory Droid only).
    mutating func consume(
        rawLine bytes: UnsafeRawBufferPointer,
        offset: Int64 = 0,
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void,
        onToolResult: (ToolCompletion) -> Void = { _ in }
    ) {
        guard let line = decode(bytes, offset: offset) else { return }
        let tools: [ToolEvent] = if case .piDesktop = line {
            ToolEventExtractor.piDesktopEvents(bytes)
        } else {
            ToolEventExtractor.reads(family) ? ToolEventExtractor.events(family, bytes) : []
        }
        consume(line, tools: tools, deduper: &deduper, emit: emit)
        drainToolCompletions(onToolResult)
    }

    /// Decoded lines with the tool events the decoding thread read for them (`tools[i]` belongs to line `i`; empty
    /// when the family has none). Completions follow each line's responses, in order.
    mutating func consume(
        _ lines: DecodedLines,
        tools: [[ToolEvent]] = [],
        deduper: inout Deduper,
        emit: (ResponseUpsert) -> Void,
        onToolResult: (ToolCompletion) -> Void = { _ in }
    ) {
        func toolsOf(_ index: Int) -> [ToolEvent] { index < tools.count ? tools[index] : [] }
        withMachine { current in
            switch lines {
            case .codex(let extractions):
                guard case .codex(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .codex(p)
            case .claude(let extractions):
                guard case .claude(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .claude(p)
            case .dsh(let extractions):
                guard case .dsh(var p) = current else { return }
                current = .empty
                for extraction in extractions { p.consume(extraction, deduper: &deduper, emit: emit) }
                current = .dsh(p)
            case .gemini(let extractions):
                guard case .gemini(var p) = current else { return }
                current = .empty
                for extraction in extractions { p.consume(extraction, deduper: &deduper, emit: emit) }
                current = .gemini(p)
            case .omp(let extractions):
                guard case .omp(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .omp(p)
            case .antigravity(let batch):
                guard let batch, case .antigravity(var p) = current else { return }
                current = .empty
                p.consume(batch, deduper: &deduper, emit: emit)
                current = .antigravity(p)
            case .workbuddy(let extractions):
                guard case .workbuddy(var p) = current else { return }
                current = .empty
                for extraction in extractions { p.consume(extraction, deduper: &deduper, emit: emit) }
                current = .workbuddy(p)
            case .kimi(let extractions):
                guard case .kimi(var p) = current else { return }
                current = .empty
                for extraction in extractions { p.consume(extraction, deduper: &deduper, emit: emit) }
                current = .kimi(p)
            case .grokBuild(let extractions):
                guard case .grokBuild(var p) = current else { return }
                current = .empty
                for extraction in extractions { p.consume(extraction, deduper: &deduper, emit: emit) }
                current = .grokBuild(p)
            case .pi(let extractions):
                guard case .pi(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .pi(p)
            case .piDesktop(let extractions):
                guard var p = current.takePiDesktop() else { return }
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .piDesktop(p)
            case .droid(let lines, let start):
                guard case .droid(var p) = current else { return }
                current = .empty
                p.noteReadStart(start)
                for (index, line) in lines.enumerated() {
                    p.consume(line, tools: toolsOf(index), deduper: &deduper)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .droid(p)
            case .commandCode(let extractions):
                guard case .commandCode(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .commandCode(p)
            case .qianwenGo(let extractions):
                guard case .qianwenGo(var p) = current else { return }
                current = .empty
                for (index, extraction) in extractions.enumerated() {
                    p.consume(extraction, tools: toolsOf(index), deduper: &deduper, emit: emit)
                    for completion in p.takeToolCompletions() { onToolResult(completion) }
                }
                current = .qianwenGo(p)
            }
        }
    }

    // MARK: - Actions (METRICS 6.10)

    /// Lines read while seeding add seeded actions; their results are not live.
    mutating func setSeeding(_ seeding: Bool) {
        withMachine { current in
            switch current {
            case .codex(var p): current = .empty; p.setSeeding(seeding); current = .codex(p)
            case .claude(var p): current = .empty; p.setSeeding(seeding); current = .claude(p)
            case .omp(var p): current = .empty; p.setSeeding(seeding); current = .omp(p)
            case .pi(var p): current = .empty; p.setSeeding(seeding); current = .pi(p)
            case .piDesktop(var p): current = .empty; p.setSeeding(seeding); current = .piDesktop(p)
            case .droid(var p): current = .empty; p.setSeeding(seeding); current = .droid(p)
            case .commandCode(var p): current = .empty; p.setSeeding(seeding); current = .commandCode(p)
            case .qianwenGo(var p): current = .empty; p.setSeeding(seeding); current = .qianwenGo(p)
            default: break
            }
        }
    }

    /// The history analysis keeps no stored actions, only the completions of whole files.
    mutating func keepCompletionsOnly() {
        withMachine { current in
            switch current {
            case .codex(var p): current = .empty; p.keepCompletionsOnly(); current = .codex(p)
            case .claude(var p): current = .empty; p.keepCompletionsOnly(); current = .claude(p)
            case .omp(var p): current = .empty; p.keepCompletionsOnly(); current = .omp(p)
            case .pi(var p): current = .empty; p.keepCompletionsOnly(); current = .pi(p)
            case .piDesktop(var p): current = .empty; p.keepCompletionsOnly(); current = .piDesktop(p)
            case .droid(var p): current = .empty; p.keepCompletionsOnly(); current = .droid(p)
            case .commandCode(var p): current = .empty; p.keepCompletionsOnly(); current = .commandCode(p)
            case .qianwenGo(var p): current = .empty; p.keepCompletionsOnly(); current = .qianwenGo(p)
            default: break
            }
        }
    }

    private mutating func drainToolCompletions(_ body: (ToolCompletion) -> Void) {
        let completions: [ToolCompletion] = withMachine { current in
            switch current {
            case .codex(var p): current = .empty; let c = p.takeToolCompletions(); current = .codex(p); return c
            case .claude(var p): current = .empty; let c = p.takeToolCompletions(); current = .claude(p); return c
            case .omp(var p): current = .empty; let c = p.takeToolCompletions(); current = .omp(p); return c
            case .pi(var p): current = .empty; let c = p.takeToolCompletions(); current = .pi(p); return c
            case .piDesktop(var p): current = .empty; let c = p.takeToolCompletions(); current = .piDesktop(p); return c
            case .droid(var p): current = .empty; let c = p.takeToolCompletions(); current = .droid(p); return c
            case .commandCode(var p): current = .empty; let c = p.takeToolCompletions(); current = .commandCode(p); return c
            case .qianwenGo(var p): current = .empty; let c = p.takeToolCompletions(); current = .qianwenGo(p); return c
            default: return []
            }
        }
        for completion in completions { body(completion) }
    }

    // MARK: - Factory Droid read cycles (METRICS 4.16)

    /// Where the reader began, for a live read of new lines.
    mutating func noteReadStart(_ offset: Int64?) {
        withMachine { current in
            guard case .droid(var p) = current else { return }
            current = .empty
            p.noteReadStart(offset)
            current = .droid(p)
        }
    }

    /// After a read's lines: reads a changed sidecar and emits the calls its growth covers. True when anything changed.
    mutating func finishReadCycle(emit: (ResponseUpsert) -> Void) -> Bool {
        withMachine { current in
            guard case .droid(var p) = current else { return false }
            current = .empty
            let changed = p.finishReadCycle(emit: emit)
            current = .droid(p)
            return changed
        }
    }

    /// A Factory Droid session whose transcript is read from its end takes its sidecar's counters as a baseline.
    mutating func takeBaseline(_ snapshot: DroidSidecar.Snapshot) {
        withMachine { current in
            guard case .droid(var p) = current else { return }
            current = .empty
            p.takeBaseline(snapshot)
            current = .droid(p)
        }
    }

    /// History only: a Factory Droid session's counters left without a call.
    mutating func finishHistory(emit: (ResponseUpsert) -> Void) {
        withMachine { current in
            guard case .droid(var p) = current else { return }
            current = .empty
            p.finishHistory(emit: emit)
            current = .droid(p)
        }
    }

    /// A Factory Droid sidecar that is not the version last looked at.
    var sidecarHasChanged: Bool {
        if case .droid(let p) = machine { return p.sidecarHasChanged }
        return false
    }

    /// A Factory Droid session's counter growth not yet allocated (P).
    var droidPending: DroidCounters? {
        if case .droid(let p) = machine { return p.pending }
        return nil
    }

    /// The last read of a Factory Droid session could not tell its own counters: history does not store it.
    var droidOwnCountersUnknown: Bool {
        if case .droid(let p) = machine { return p.ownCountersUnknown }
        return false
    }

    /// The parent sidecar a Factory Droid session last found unreadable, kept between history analyses.
    var droidUnreadableParent: DroidPaths.Signature? {
        get {
            if case .droid(let p) = machine { return p.unreadableParent }
            return nil
        }
        set {
            withMachine { current in
                guard case .droid(var p) = current else { return }
                current = .empty
                p.unreadableParent = newValue
                current = .droid(p)
            }
        }
    }
}

/// Reads a whole transcript (from the reader's position) and decodes its lines, off the state-machine thread. With
/// `tools` it also reads each line's tool events without hashing their inputs (METRICS 6.10): `tools[i]` belongs to
/// line `i`.
enum TranscriptDecoder {
    struct Output: Sendable {
        var lines: DecodedLines
        var read: FileTailer.ReadResult
        /// Empty without `tools` or for a family without tool calls.
        var tools: [[ToolEvent]] = []
    }

    static func decode(_ family: TranscriptFamily, reader: inout TranscriptReader) -> (lines: DecodedLines, read: FileTailer.ReadResult) {
        let output = decode(family, reader: &reader, tools: false)
        return (output.lines, output.read)
    }

    static func decode(_ family: TranscriptFamily, reader: inout TranscriptReader, tools: Bool) -> Output {
        let readsTools = tools && ToolEventExtractor.reads(family)
        switch family {
        case .codex:
            return extract(CodexLineExtractor.extract, reader: &reader, family: family, tools: readsTools, wrap: DecodedLines.codex)
        case .claude, .qoderCli:
            return extract(ClaudeLineExtractor.extract, reader: &reader, family: family, tools: readsTools, wrap: DecodedLines.claude)
        case .dsh:
            return extract(DshLineExtractor.extract, reader: &reader, family: family, tools: false, wrap: DecodedLines.dsh)
        case .gemini:
            let extractor = reader.isDocument ? GeminiLineExtractor.extractDocument : GeminiLineExtractor.extract
            return extract(extractor, reader: &reader, family: family, tools: false, wrap: DecodedLines.gemini)
        case .omp:
            return extract(OmpLineExtractor.extract, reader: &reader, family: family, tools: readsTools, wrap: DecodedLines.omp)
        case .antigravity:
            let (batch, read) = reader.readDatabase()
            return Output(lines: .antigravity(batch), read: read)
        case .workbuddy, .workbuddyAi, .codebuddyCode:
            return extract(WorkBuddyLineExtractor.extract, reader: &reader, family: family, tools: false, wrap: DecodedLines.workbuddy)
        case .kimi:
            return extract(KimiLineExtractor.extract, reader: &reader, family: family, tools: false, wrap: DecodedLines.kimi)
        case .grokBuild:
            return extract(GrokBuildLine.extract, reader: &reader, family: family, tools: false, wrap: DecodedLines.grokBuild)
        case .pi:
            return extractPi(reader: &reader, tools: readsTools)
        case .droid:
            var lines: [DroidLineRead] = []
            var toolLines: [[ToolEvent]] = []
            let read = reader.read(onLineAt: { bytes, offset in
                let extraction = DroidLineExtractor.extract(bytes)
                if case .blank = extraction { return }
                lines.append(DroidLineRead(extraction: extraction, offset: offset, length: bytes.count))
                guard readsTools else { return }
                if case .line = extraction {
                    toolLines.append(ToolEventExtractor.events(.droid, bytes, hashes: false))
                } else {
                    toolLines.append([])
                }
            })
            return Output(lines: .droid(lines, start: read.startOffset), read: read, tools: toolLines)
        case .commandCode:
            return extract(CommandCodeLineExtractor.extract, reader: &reader, family: family, tools: readsTools,
                           wrap: DecodedLines.commandCode)
        case .qianwenGo:
            return extract(QianwenGoLineExtractor.extract, reader: &reader, family: family, tools: readsTools,
                           wrap: DecodedLines.qianwenGo)
        }
    }

    /// A file of the Pi family, in the format its first line names (METRICS 4.13): a reader delivers that line first,
    /// also when it starts past it.
    private static func extractPi(reader: inout TranscriptReader, tools: Bool) -> Output {
        var pi: [LineExtraction<PiLine>] = []
        var desktop: [LineExtraction<PiDesktopLine>] = []
        var isDesktop: Bool?
        var toolLines: [[ToolEvent]] = []
        let read = reader.read(onLine: { bytes in
            let readsDesktop = isDesktop ?? PiDesktopLineExtractor.isHeader(bytes)
            isDesktop = readsDesktop
            var isValid = true
            if readsDesktop {
                let extraction = PiDesktopLineExtractor.extract(bytes)
                if case .blank = extraction { return }
                if case .malformed = extraction { isValid = false }
                desktop.append(extraction)
            } else {
                let extraction = PiLineExtractor.extract(bytes)
                if case .blank = extraction { return }
                if case .malformed = extraction { isValid = false }
                pi.append(extraction)
            }
            guard tools else { return }
            guard isValid else {
                toolLines.append([])
                return
            }
            toolLines.append(readsDesktop ? ToolEventExtractor.piDesktopEvents(bytes, hashes: false)
                : ToolEventExtractor.events(.pi, bytes, hashes: false))
        })
        return Output(lines: isDesktop == true ? .piDesktop(desktop) : .pi(pi), read: read, tools: toolLines)
    }

    private static func extract<Line: Sendable>(
        _ extractor: (UnsafeRawBufferPointer) -> LineExtraction<Line>,
        reader: inout TranscriptReader,
        family: TranscriptFamily,
        tools: Bool,
        wrap: ([LineExtraction<Line>]) -> DecodedLines
    ) -> Output {
        var lines: [LineExtraction<Line>] = []
        var toolLines: [[ToolEvent]] = []
        let read = reader.read(onMalformed: {
            lines.append(.malformed)
            if tools { toolLines.append([]) }
        }) { bytes in
            let extraction = extractor(bytes)
            if case .blank = extraction { return }
            lines.append(extraction)
            guard tools else { return }
            if case .line = extraction {
                toolLines.append(ToolEventExtractor.events(family, bytes, hashes: false))
            } else {
                toolLines.append([])
            }
        }
        return Output(lines: wrap(lines), read: read, tools: toolLines)
    }
}
