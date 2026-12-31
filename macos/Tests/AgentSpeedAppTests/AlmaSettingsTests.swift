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
        #expect(TranscriptFolder.allCases.last == .alma && SourceKind.allCases.last == .alma)
        #expect(TranscriptFolder.alma.entry(.automatic).shownURLs == [LiveMonitor.defaultAlmaRoot])
    }

    @Test func colorCodeAndStrings() {
        #expect(SourceKind.alma.tint == RGBColor(hex: 0x009B95))
        #expect(HistoryCSV.sourceID(.alma) == "alma")
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(l10n("source.alma") == "Alma", "\(language)")
            for key in ["settings.sources.almaHint", "mac.settings.sources.chooseAlma"] {
                #expect(l10n(key) != key && l10n(key).contains("Alma") && l10n(key).contains("chat_threads.db"), "\(key) \(language)")
            }
        }
    }
}
