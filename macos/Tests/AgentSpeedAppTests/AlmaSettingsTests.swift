import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// Alma in the app (DESIGN 1, 5, 9): color, settings row and location list, CSV code and strings.
@Suite("Alma settings")
@MainActor
struct AlmaSettingsTests {
    private static func store() -> UserDefaults {
        let suite = "AlmaSettingsTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        return defaults
    }

    @Test func settingsSavedBeforeAlmaTurnItOnWithItsAutomaticEntry() {
        let defaults = Self.store()
        let before = SourceKind.allCases.filter { $0 != .alma }.map(\.rawValue)
        defaults.set(before.filter { $0 != "devin" }, forKey: "enabledSources")
        defaults.set(before, forKey: "knownSources")
        let settings = AppSettings(defaults: defaults)
        #expect(settings.isEnabled(.alma) && !settings.isEnabled(.devin))
        #expect(settings.sourceLocations[.alma] == [.automatic])
        #expect(TranscriptFolder.allCases.suffix(2) == [.minimaxCode, .alma]
            && SourceKind.allCases.suffix(2) == [.minimaxCode, .alma])
    }

    @Test func theAutomaticEntryNamesTheDataFolder() {
        let entry = TranscriptFolder.alma.entry(.automatic)
        #expect(entry.shownURLs == [LiveMonitor.defaultAlmaRoot] && entry.urls == [LiveMonitor.defaultAlmaRoot])
        #expect(TranscriptFolder.alma.chooseMessageKey == "mac.settings.sources.chooseAlma")
        #expect(TranscriptFolder.alma.footnoteKey == "settings.sources.almaHint")
        #expect(!TranscriptFolder.alma.acceptsDatabaseFile && !TranscriptFolder.alma.automaticIsWiderThanDefault)
    }

    @Test func aDataFolderIsALocationOnceItHasTheDatabase() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("alma-settings-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        #expect(!TranscriptFolder.alma.locationExists(folder), "a folder without the database names nothing")
        try Data().write(to: folder.appendingPathComponent("chat_threads.db"))
        #expect(TranscriptFolder.alma.locationExists(folder))
        var locations = SourceLocations()
        #expect(locations.add(folder.path, to: .alma) == .added && locations.add(folder.path, to: .alma) == .alreadyListed)
    }

    @Test func colorCodeAndStrings() {
        #expect(SourceKind.alma.tint == RGBColor(hex: 0x00766A))
        #expect(HistoryCSV.sourceID(.alma) == "alma")
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(l10n("source.alma") == "Alma", "\(language)")
            for key in ["settings.sources.almaHint", "mac.settings.sources.chooseAlma"] {
                #expect(l10n(key) != key && l10n(key).contains("Alma") && l10n(key).contains("chat_threads.db"),
                        "\(key) \(language)")
            }
        }
    }
}
