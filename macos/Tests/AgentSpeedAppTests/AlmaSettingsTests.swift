import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

@MainActor
struct AlmaSettingsTests {
    @Test func groupsLocationsButKeepsFiltersIndependent() {
        let suite = "AlmaSettingsTests." + UUID().uuidString
        let defaults = UserDefaults(suiteName: suite)!
        defer { defaults.removePersistentDomain(forName: suite) }
        let kinds = TranscriptFolder.alma.sources
        #expect(kinds == [.almaSideChat, .alma, .almaTool])
        defaults.set(SourceKind.allCases.dropLast(3).map(\.rawValue), forKey: "knownSources")
        defaults.set(["codex"], forKey: "enabledSources")
        let settings = AppSettings(defaults: defaults)
        #expect(settings.enabledSources == Set(kinds + [.codex]))
        settings.setEnabled(.almaTool, false)
        #expect(AppSettings(defaults: defaults).enabledSources == [.codex, .almaSideChat, .alma])
        #expect(kinds.map { HistoryCSV.sourceID($0) } == ["alma-side-chat", "alma", "alma-tool"])
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(kinds.allSatisfy { l10n($0.titleKey).contains("Alma") })
            #expect(l10n("settings.sources.almaHint").contains("chat_threads.db"))
        }
    }
}
