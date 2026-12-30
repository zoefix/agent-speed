import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// OpenBitFun in the app (DESIGN 1, 5, 9): color, settings row and location list, CSV code and strings.
@Suite("OpenBitFun settings")
@MainActor
struct OpenBitFunSettingsTests {
    private static func store() -> UserDefaults {
        let suite = "OpenBitFunSettingsTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        return defaults
    }

    @Test func settingsSavedBeforeOpenBitFunTurnItOnWithItsAutomaticEntry() {
        let defaults = Self.store()
        let before = SourceKind.allCases.filter { $0 != .openbitfun }.map(\.rawValue)
        defaults.set(before.filter { $0 != "devin" }, forKey: "enabledSources")
        defaults.set(before, forKey: "knownSources")
        let settings = AppSettings(defaults: defaults)
        #expect(settings.isEnabled(.openbitfun) && !settings.isEnabled(.devin))
        #expect(settings.sourceLocations[.openbitfun] == [.automatic])
        #expect(SourceKind.openbitfun.transcriptFolder == .openbitfun)
        #expect(TranscriptFolder.allCases.suffix(5) == [.openbitfun, .commandCode, .qianwenGo, .minimaxCode, .alma]
            && SourceKind.allCases.suffix(7) == [.openbitfun, .commandCode, .qianwenGo, .minimaxCode, .almaSideChat, .alma, .almaTool])
    }

    @Test func theAutomaticEntryNamesTheLedgerAndTheHome() {
        let entry = TranscriptFolder.openbitfun.entry(.automatic)
        #expect(entry.shownURLs == LiveMonitor.defaultOpenbitfunRoots && entry.shownURLs.count == 2)
        let environment = ProcessInfo.processInfo.environment
        if environment["OPENBITFUN_USER_ROOT"] == nil, environment["OPENBITFUN_HOME"] == nil {
            let home = FileManager.default.homeDirectoryForCurrentUser
            #expect(entry.shownURLs.map(\.path) == [
                home.appendingPathComponent("Library/Application Support/openbitfun/data/token_usage/records").path,
                home.appendingPathComponent(".openbitfun").path,
            ])
        }
        #expect(TranscriptFolder.openbitfun.chooseMessageKey == "mac.settings.sources.chooseOpenbitfun")
        #expect(TranscriptFolder.openbitfun.footnoteKey == "settings.sources.openbitfunHint")
        #expect(!TranscriptFolder.openbitfun.acceptsDatabaseFile && !TranscriptFolder.openbitfun.automaticIsWiderThanDefault)
    }

    @Test func aFolderCountsWhenItNamesALedgerOrAHome() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("openbitfun-settings-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: root) }
        let user = root.appendingPathComponent("openbitfun", isDirectory: true)
        let config = user.appendingPathComponent("config", isDirectory: true)
        try FileManager.default.createDirectory(at: config, withIntermediateDirectories: true)
        #expect(!TranscriptFolder.openbitfun.locationExists(user), "a user data folder without its ledger holds nothing to read")
        let ledger = user.appendingPathComponent("data/token_usage/records", isDirectory: true)
        try FileManager.default.createDirectory(at: ledger, withIntermediateDirectories: true)
        for folder in [user, user.appendingPathComponent("data/token_usage")] {
            #expect(TranscriptFolder.openbitfun.locationExists(folder)
                && TranscriptFolder.openbitfun.entry(.path(folder.path)).exists, "\(folder.path)")
        }
        let home = root.appendingPathComponent(".openbitfun", isDirectory: true)
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        #expect(!TranscriptFolder.openbitfun.locationExists(home), "a home without projects holds nothing to read")
        try FileManager.default.createDirectory(at: home.appendingPathComponent("projects"), withIntermediateDirectories: true)
        #expect(TranscriptFolder.openbitfun.locationExists(home))

        var locations = SourceLocations()
        let none = SourceLocations.AutomaticKeys(keys: [])
        #expect(locations.add(user.path, to: .openbitfun, automatic: none) == .added)
        #expect(locations.add(user.appendingPathComponent("data/token_usage").path, to: .openbitfun, automatic: none)
            == .alreadyListed, "a user data folder and its token_usage folder name one ledger")
        #expect(locations.add(home.path, to: .openbitfun, automatic: none) == .added, "a home is a location of its own")
    }

    @Test func colorCodeAndStrings() {
        #expect(SourceKind.openbitfun.tint == RGBColor(hex: 0xF637F6))
        #expect(HistoryCSV.sourceID(.openbitfun) == "openbitfun")
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(l10n("source.openbitfun") == "OpenBitFun", "\(language)")
            for key in ["settings.sources.openbitfunHint", "mac.settings.sources.chooseOpenbitfun"] {
                let text = l10n(key)
                #expect(text != key && text.contains("OpenBitFun") && text.contains("data/token_usage")
                    && text.contains(".openbitfun"), "\(key) \(language)")
            }
        }
        #expect(Localizer(preference: .zhHant)("mac.settings.sources.chooseOpenbitfun").contains("資料夾"))
        #expect(Localizer(preference: .zhHans)("mac.settings.sources.chooseOpenbitfun").contains("文件夹"))
    }
}
