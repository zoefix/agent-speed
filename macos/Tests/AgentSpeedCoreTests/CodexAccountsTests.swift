import Foundation
import Testing
@testable import AgentSpeedCore

/// Several accounts at work in several Codex homes (`spec/fixtures/codex-accounts-cases.json`, QUOTAS 3, 6 and 10.1):
/// whose limits are shown, the sign-ins of all homes, and the account of every token count line in the estimate.
@Suite("Codex accounts")
struct CodexAccountsTests {
    typealias F = EstimateFixtures

    nonisolated(unsafe) static let cases: [String: Any] = (try? Fixtures.json("codex-accounts-cases.json")) ?? [:]
    static let hour: Int64 = 3_600_000
    /// 2026-12-01T08:00:00Z
    static let now: Int64 = 1_796_112_000_000

    static func time(_ line: [String: Any]) throws -> Int64 {
        let text = Array(try #require(line.string("timestamp")).utf8)
        return try #require(text.withUnsafeBufferPointer { Timestamp.parse($0) })
    }

    static func feed(_ line: [String: Any], to parser: inout TranscriptParser) throws {
        var deduper = Deduper()
        let data = try JSONSerialization.data(withJSONObject: line)
        data.withUnsafeBytes { parser.consume(rawLine: $0, deduper: &deduper) { _ in } }
    }

    static func tokenCount(_ at: Int64, five: (Double, Int64)? = nil, week: (Double, Int64)? = nil) -> [String: Any] {
        func slot(_ window: (Double, Int64)?, _ minutes: Int) -> Any {
            window.map { ["used_percent": $0.0, "window_minutes": minutes, "resets_at": $0.1 / 1000] as [String: Any] } as Any? ?? NSNull()
        }
        return ["timestamp": OmpSessionTests.iso(at), "type": "event_msg", "payload": [
            "type": "token_count", "info": [:] as [String: Any],
            "rate_limits": ["limit_id": "codex", "primary": slot(five, 300), "secondary": slot(week, 10080)] as [String: Any],
        ] as [String: Any]]
    }

    // MARK: - The shown account (QUOTAS 3)

    @Test func theShownAccountChangesWithTurnsAndOneHomeShowsTheNewestLine() throws {
        let shown = F.list(Self.cases["shown"])
        #expect(shown.count == 11 && Set(shown.compactMap { $0["severalHomes"] as? Bool }) == [true, false])
        for testCase in shown {
            let name = testCase.string("name") ?? "?"
            var homes = CodexHomeState(.none)
            homes.rootCount = testCase["severalHomes"] as? Bool == true ? 2 : 1
            var parsers: [String: TranscriptParser] = [:]
            let steps = F.list(testCase["steps"]), wanted = try #require(testCase["shown"] as? [Any])
            #expect(wanted.count == steps.count)
            var snapshot: QuotaSnapshot?
            for (index, step) in steps.enumerated() {
                let file = try #require(step.string("file")), line = F.object(step["line"])
                var parser = parsers[file] ?? TranscriptParser(family: .codex, agentId: file, fileID: FileID(parsers.count))
                if parsers[file] == nil, step["subagent"] as? Bool == true {
                    try Self.feed(["timestamp": try #require(line["timestamp"]), "type": "session_meta",
                                   "payload": ["id": "sub", "thread_source": "subagent"]], to: &parser)
                }
                try Self.feed(line, to: &parser)
                homes.note(parser.codexQuota, parser.takeCodexQuotaNotes())
                parsers[file] = parser
                snapshot = homes.quota(nowMs: try Self.time(line))
                let expected = try (wanted[index] as? NSNumber).map { try Self.time(F.object(steps[$0.intValue]["line"])) }
                #expect(snapshot?.observedMs == expected, "\(name), step \(index)")
            }
            #expect(snapshot == QuotaSnapshot(fixture: testCase["expected"], source: .codex), "\(name)")
        }
    }

    /// Old Codex versions count a reset from every line: the notes of one read stay few, and still one account's.
    @Test func resetsThatDriftStayOneAccountAndAreNotKeptPerLine() throws {
        var parser = TranscriptParser(family: .codex, agentId: "a", fileID: 1)
        for index in 0..<500 {
            let at = Self.now + Int64(index) * 1000
            var line = Self.tokenCount(at)
            line["payload"] = ["type": "token_count", "rate_limits": [
                "primary": ["used_percent": 5, "window_minutes": 10080, "resets_in_seconds": 86_400 + index % 60] as [String: Any],
            ] as [String: Any]] as [String: Any]
            try Self.feed(line, to: &parser)
        }
        let notes = parser.takeCodexQuotaNotes(), again = parser.takeCodexQuotaNotes()
        #expect(notes.count <= 40 && again.isEmpty)
        #expect(notes.map(\.snapshot.observedMs).max() == Self.now + 499_000)
    }

    // MARK: - Signed in (QUOTAS 6)

    @Test func anyHomesSignInCounts() throws {
        let cases = F.list(Self.cases["signIn"])
        #expect(cases.count == 5)
        for testCase in cases {
            let name = testCase.string("name") ?? "?", folder = try TempDirectory()
            var signIns = [QuotaSignIn(.codex, file: folder.file("codex/auth.json"))]
            if let text = testCase.string("default") { try folder.write("codex/auth.json", text) }
            for (index, text) in (testCase["homes"] as? [Any] ?? []).enumerated() {
                if let text = text as? String { try folder.write("h\(index)/auth.json", text) }
                signIns.append(QuotaSignIn(codexHome: folder.file("h\(index)").path))
            }
            for index in signIns.indices { signIns[index].refresh(nowMs: Self.now) }
            #expect(signIns.contains { $0.signedIn } == testCase["signedIn"] as? Bool, "\(name)")
            let ids = signIns.map { signIn -> String? in
                guard case .codex(let id) = signIn.identity else { return nil }
                return id
            }
            #expect(ids == (testCase["accountIds"] as? [Any])?.map { $0 as? String }, "\(name)")
        }
    }

    @Test func aLinkedSignInOfAnAccountHomeIsNotFollowed() throws {
        let folder = try TempDirectory()
        try folder.write("elsewhere.json", #"{"auth_mode":"chatgpt","tokens":{"account_id":"acct-1"}}"#)
        try folder.write("h/keep", "")
        try FileManager.default.createSymbolicLink(at: folder.file("h/auth.json"), withDestinationURL: folder.file("elsewhere.json"))
        var home = QuotaSignIn(codexHome: folder.file("h").path)
        home.refresh(nowMs: Self.now)
        #expect(!home.signedIn && home.identity == nil)
        var standard = QuotaSignIn(.codex, file: folder.file("h/auth.json"))
        standard.refresh(nowMs: Self.now)
        #expect(standard.signedIn, "the default home's may be a link, as ever")
    }

    // MARK: - The estimate's accounts (QUOTAS 10.1)

    static func built(_ inputs: QuotaEstimateInputs) -> QuotaEstimateBuild {
        QuotaEstimateBuild(inputs, salt: QuotaAccounts.salt, install: "00", nowMs: now)
    }

    /// `hours` from now on; before now when negative.
    static func week(_ percent: Double, resetsIn hours: Int64) -> QuotaWindow {
        QuotaWindow(kind: .sevenDay, usedPercent: percent, resetsAtMs: now + hours * hour)
    }

    @Test func everyLineFindsItsAccount() throws {
        let cases = F.list(Self.cases["accounts"])
        #expect(cases.count == 9)
        for testCase in cases {
            let got = try QuotaEstimatePipelineTests.run(F.object(testCase["input"]))
            let diff = F.differences(got, testCase["expected"])
            #expect(diff.isEmpty, "\(testCase.string("name") ?? "?"): \(diff.prefix(12))")
        }
    }

    /// The estimate beside the shown limits is the shown account's, not the newest line's.
    @Test func theEstimateFollowsTheShownAccount() throws {
        var inputs = QuotaEstimateInputs()
        let weeks: [String: (Double, Int64)] = ["/a": (20, Self.now + 40 * Self.hour), "/b": (60, Self.now + 90 * Self.hour)]
        for (file, week) in weeks {
            let ts = Self.now - (file == "/a" ? 600_000 : 60_000)
            inputs.codexLines.append(QuotaCodexLine(file: file, ts: ts, windows: [
                QuotaWindow(kind: .sevenDay, usedPercent: week.0, resetsAtMs: week.1)], plan: "pro"))
            inputs.codexCreators[file] = QuotaCodexCreator(key: "key" + file, firstLineMs: ts)
        }
        let source = QuotaEstimateSource(source: "codex")
        let shown = QuotaSnapshot(source: .codex, observedMs: Self.now - 600_000, windows: [Self.week(20, resetsIn: 40)])
        inputs.codexHomes.several = true
        let several = Self.built(inputs)
        #expect(several.account(of: source, showing: shown) == "key/a" && several.account(of: source) == "key/b")
        #expect(several.display(source: source, window: shown.windows[0], of: shown, nowMs: Self.now)?.percent == 20)
        inputs.codexHomes.several = false
        let one = Self.built(inputs)
        #expect(one.account(of: source, showing: shown) == one.account(of: source), "with one home the newest line's")
        #expect(one.account(of: source)?.hasPrefix("key") == false, "and no creator names it")
    }

    /// One sign-in covers a rollout: that of its account home in Orca, nobody's elsewhere in Orca's folders (a home that is
    /// gone) or with names in several homes, else the default one.
    @Test func aSignInNamesOnlyTheRolloutsItCovers() {
        let orca = "/orca/codex-accounts"
        let files = ["/c/r1", orca + "/a/home/sessions/r2", orca + "/gone/home/sessions/r3", "/c/r4"]
        var inputs = QuotaEstimateInputs()
        inputs.codexLines = files.enumerated().map { index, file in
            QuotaCodexLine(file: file, ts: Self.now - Self.hour, windows: [Self.week(10, resetsIn: Int64(20 + 20 * index))], plan: "pro")
        }
        inputs.codexKeys = [QuotaKeyEntry(at: Self.now - 2 * Self.hour, key: "default")]
        inputs.codexHomeKeys = [orca + "/a/home": "home"]
        inputs.codexHomes = QuotaCodexHomes(several: true, orcaFolders: [orca], names: [orca + "/a/home/sessions/r4": "/c/r4"])
        let observations = Self.built(inputs).observations
        let accounts = [20, 40, 60, 80].map { (hours: Int64) in
            observations.first { $0.resetsMs == Self.now + hours * Self.hour }?.account
        }
        func own(_ hours: Int64) -> String {
            QuotaAccounts.key(salt: QuotaAccounts.salt, vendor: "codex-chain", id: "sevenDay::10080@\(Self.now + hours * Self.hour)")
        }
        #expect(accounts == ["default", "home", own(60), own(80)])
    }

    // MARK: - Hosts (QUOTAS 10.1 *Remote hosts*)

    static func hostLine(_ hoursAgo: Int64, _ window: QuotaWindow, _ account: String?) -> QuotaEstimateSnapshot {
        QuotaEstimateSnapshot(source: "codex", host: "h", observedMs: now - hoursAgo * hour, windows: [window], account: account)
    }

    /// A relay shows one account's line at a time and can go back to an earlier one, which counts once.
    @Test func aHostsShownLineTellsItsAccount() {
        let clock = Self.now
        let estimator = QuotaEstimator(data: nil, pricing: PriceBook(), clock: { clock })
        estimator.setEnabled([.codex])
        let source = QuotaEstimateSource(source: "codex", host: "h")
        let a = QuotaSnapshot(source: .codex, observedMs: Self.now - 3 * Self.hour, windows: [Self.week(20, resetsIn: 40)])
        let b = QuotaSnapshot(source: .codex, observedMs: Self.now - 2 * Self.hour, windows: [Self.week(60, resetsIn: 90)])
        for (line, account) in [(a, "a"), (b, "b"), (a, "a")] { estimator.snapshot(line, host: "h", account: account) }
        estimator.flush()
        let inputs = estimator.inputs(nowMs: Self.now)
        #expect(inputs.snapshots.count == 2)
        let build = Self.built(inputs)
        #expect(build.account(of: source, showing: a) == "a" && build.account(of: source, showing: b) == "b")
        #expect(build.account(of: source) == "b")
        #expect(build.display(source: source, window: a.windows[0], of: a, nowMs: Self.now)?.percent == 20)
    }

    @Test func aHostsLineWithoutAnAccountIsThatOfItsLongestWindow() {
        var inputs = QuotaEstimateInputs()
        let own = QuotaTimelines.ownKey(QuotaEstimateSource(source: "codex", host: "h"), salt: QuotaAccounts.salt, install: "00")
        inputs.snapshots = [Self.hostLine(3, Self.week(20, resetsIn: 40), "a"), Self.hostLine(2, Self.week(21, resetsIn: 40), nil),
                            Self.hostLine(1, Self.week(5, resetsIn: 90), nil)]
        #expect(Self.built(inputs).observations.map(\.account) == ["a", "a", own])
        // An older relay names none.
        inputs.snapshots[0].account = nil
        #expect(Self.built(inputs).observations.map(\.account) == [own, own, own])
    }

    /// An account of the host that is this computer's too is compared by its own lines, not by those of the host's others.
    @Test func aHostsAccountIsComparedByItsOwnLines() {
        var inputs = QuotaEstimateInputs()
        inputs.codexKeys = [QuotaKeyEntry(at: Self.now - 72 * Self.hour, key: "b")]
        inputs.codexLines = [QuotaCodexLine(file: "/c/r", ts: Self.now - 48 * Self.hour, windows: [Self.week(70, resetsIn: -24)],
                                            plan: "pro")]
        inputs.snapshots = [Self.hostLine(3, Self.week(20, resetsIn: 40), "a"), Self.hostLine(2, Self.week(5, resetsIn: 150), "b")]
        #expect(Self.built(inputs).observations.map(\.account) == ["b", "a", "b"])
    }

    // MARK: - Creators

    @Test func aRolloutsCreatorComesWithItsFirstTokenCount() throws {
        let meta: [String: Any] = ["timestamp": OmpSessionTests.iso(Self.now), "type": "session_meta",
                                   "payload": ["id": "t", "creator_account_id": "acct-1"]]
        let line = Self.tokenCount(Self.now + 5000, week: (10, Self.now + 40 * Self.hour))
        var parser = TranscriptParser(family: .codex, agentId: "/a", fileID: 1)
        parser.collectCodexQuotaLines()
        try Self.feed(meta, to: &parser)
        #expect(parser.codexCreator == nil, "nothing to name yet")
        try Self.feed(line, to: &parser)
        try Self.feed(Self.tokenCount(Self.now + 9000, week: (11, Self.now + 40 * Self.hour)), to: &parser)
        #expect(parser.codexCreator == QuotaCodexCreator(key: QuotaAccountKeys().codex(accountId: "acct-1"), firstLineMs: Self.now + 5000))

        // Read from the middle, the first line seen is not the rollout's first.
        var tail = TranscriptParser(family: .codex, agentId: "/a", fileID: 2)
        tail.collectCodexQuotaLines()
        for next in [line, meta, line] { try Self.feed(next, to: &tail) }
        #expect(tail.codexCreator == nil)
    }

    @Test func theHistorysShareKeepsTheCreator() throws {
        let creator = QuotaCodexCreator(key: "0123456789abcdef", firstLineMs: 5000)
        let line = QuotaCodexLine(file: "/a", ts: 5000, windows: [QuotaWindow(kind: .sevenDay, usedPercent: 1, resetsAtMs: 9000)], plan: nil)
        let share = QuotaEstimateFile(lines: [line], creator: creator)
        #expect(try #require(QuotaEstimateFile.decode(share.encoded(), file: "/a")).creator == creator)
        #expect(QuotaEstimateFile.decode(QuotaEstimateFile(lines: [line]).encoded(), file: "/a")?.creator == nil)
        #expect(share.compacted(keepMs: 5000).creator == creator && share.compacted(keepMs: 5001).creator == nil)
    }

    @Test func theEstimatorHearsOfHomesAndCreatorsOnlyWithSeveral() throws {
        let clock = Self.now
        let estimator = QuotaEstimator(data: nil, pricing: PriceBook(), clock: { clock })
        estimator.setEnabled([.codex])
        let window = QuotaWindow(kind: .sevenDay, usedPercent: 1, resetsAtMs: Self.now + 40 * Self.hour)
        let creator = QuotaCodexCreator(key: "made", firstLineMs: Self.now - 5000)
        func line(_ file: String, _ ago: Int64, tLo: Int64? = nil) -> QuotaCodexLine {
            QuotaCodexLine(file: file, ts: Self.now - ago, windows: [window], plan: "pro", tLo: tLo)
        }
        // The history holds the rollout under the account home's name, the live reader under `~/.codex`.
        let share = QuotaEstimateFile(spend: [QuotaEstimateSpend(source: "codex", model: "gpt-5.5", startMs: nil, endMs: Self.now - 9500,
                                                                costMicroUsd: 5, file: "/h1/a", codexLine: line("/h1/a", 9000).id)],
                                      lines: [line("/h1/a", 9000, tLo: Self.now - 20_000)], creator: creator)
        estimator.historyUpdated(QuotaEstimateHistory(files: ["/h1/a": share], cutMs: Self.now))
        // Before it started over, it read the rollout under that name too.
        estimator.codexLines([line("/h1/a", 5000)], creator: nil)
        estimator.codexLines([line("/c/a", 9000), line("/c/a", 5000)], creator: creator)
        estimator.codexHomeSignIns(["/h1": "signed"])
        estimator.flush()
        let one = estimator.inputs(nowMs: Self.now)
        #expect(one.codexHomes == QuotaCodexHomes() && one.codexCreators.isEmpty && one.codexHomeKeys.isEmpty)
        #expect(one.codexLines.count == 4)

        estimator.codexHomes(QuotaCodexHomes(several: true, orcaFolders: ["/h1"], names: ["/h1/a": "/c/a"]))
        estimator.codexHomeSignIns([:])
        estimator.flush()
        let several = estimator.inputs(nowMs: Self.now)
        #expect(several.codexCreators == ["/c/a": creator] && several.codexHomeKeys == ["/h1": "signed"])
        #expect(several.codexLines.map(\.file) == ["/c/a", "/c/a"] && several.codexLines[0].tLo == Self.now - 20_000)
        #expect(several.spend.first?.codexLine == several.codexLines[0].id, "one line, with the response it reports")
    }
}
