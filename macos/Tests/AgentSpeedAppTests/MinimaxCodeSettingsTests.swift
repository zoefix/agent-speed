import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// MiniMax Code in the app (DESIGN 1, 5, 9): color, settings row and location list, CSV code and strings.
@Suite("MiniMax Code settings")
@MainActor
struct MinimaxCodeSettingsTests {
    private static func store() -> UserDefaults {
        let suite = "MinimaxCodeSettingsTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        return defaults
    }

    @Test func settingsSavedBeforeMinimaxCodeTurnItOnWithItsAutomaticEntry() {
        let defaults = Self.store()
        let before = SourceKind.allCases.filter { $0 != .minimaxCode }.map(\.rawValue)
        defaults.set(before.filter { $0 != "devin" }, forKey: "enabledSources")
        defaults.set(before, forKey: "knownSources")
        let settings = AppSettings(defaults: defaults)
        #expect(settings.isEnabled(.minimaxCode) && !settings.isEnabled(.devin))
        #expect(settings.sourceLocations[.minimaxCode] == [.automatic])
        #expect(TranscriptFolder.allCases.suffix(3) == [.qianwenGo, .minimaxCode, .alma]
            && SourceKind.allCases.suffix(5) == [.qianwenGo, .minimaxCode, .almaSideChat, .alma, .almaTool])
    }

    @Test func theAutomaticEntryNamesTheDataFolderOnly() {
        let entry = TranscriptFolder.minimaxCode.entry(.automatic)
        #expect(entry.shownURLs == [LiveMonitor.defaultMinimaxRoots[0]], "profile folders are read but not listed")
        #expect(entry.urls == LiveMonitor.defaultMinimaxRoots)
        #expect(TranscriptFolder.minimaxCode.chooseMessageKey == "mac.settings.sources.chooseMinimaxCode")
        #expect(TranscriptFolder.minimaxCode.footnoteKey == "settings.sources.minimaxCodeHint")
        #expect(!TranscriptFolder.minimaxCode.acceptsDatabaseFile && TranscriptFolder.minimaxCode.automaticIsWiderThanDefault)
    }

    @Test func aDataFolderItsV2AndItsSqliteFolderAreOneLocation() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("minimax-settings-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: root) }
        let data = root.appendingPathComponent(".minimax-work", isDirectory: true)
        let sqlite = data.appendingPathComponent("v2/sqlite", isDirectory: true)
        try FileManager.default.createDirectory(at: sqlite, withIntermediateDirectories: true)
        #expect(!TranscriptFolder.minimaxCode.locationExists(data), "a folder without the database names nothing")
        try Data().write(to: sqlite.appendingPathComponent("runtime-state.sqlite"))
        var locations = SourceLocations()
        #expect(locations.add(data.path, to: .minimaxCode) == .added)
        #expect(locations.add(data.appendingPathComponent("v2").path, to: .minimaxCode) == .alreadyListed)
        #expect(locations.add(sqlite.path, to: .minimaxCode) == .alreadyListed)
        #expect(TranscriptFolder.minimaxCode.locationExists(data) && TranscriptFolder.minimaxCode.locationExists(sqlite))
    }

    @Test func colorCodeAndStrings() {
        #expect(SourceKind.minimaxCode.tint == RGBColor(hex: 0xD10065))
        #expect(HistoryCSV.sourceID(.minimaxCode) == "minimax-code")
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(l10n("source.minimaxCode") == "MiniMax Code", "\(language)")
            for key in ["settings.sources.minimaxCodeHint", "mac.settings.sources.chooseMinimaxCode"] {
                #expect(l10n(key) != key && l10n(key).contains("MiniMax Code") && l10n(key).contains(".minimax")
                        && l10n(key).contains("v2/sqlite"), "\(key) \(language)")
            }
        }
    }
}
