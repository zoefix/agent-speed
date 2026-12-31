import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// Command Code in the app (DESIGN 1, 5, 9): color, settings row and location list, CSV code and strings.
@Suite("Command Code settings")
@MainActor
struct CommandCodeSettingsTests {
    private static func store() -> UserDefaults {
        let suite = "CommandCodeSettingsTests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        return defaults
    }

    @Test func settingsSavedBeforeCommandCodeTurnItOnWithItsAutomaticEntry() {
        let defaults = Self.store()
        let before = SourceKind.allCases.filter { $0 != .commandCode }.map(\.rawValue)
        defaults.set(before.filter { $0 != "devin" }, forKey: "enabledSources")
        defaults.set(before, forKey: "knownSources")
        let settings = AppSettings(defaults: defaults)
        #expect(settings.isEnabled(.commandCode) && !settings.isEnabled(.devin))
        #expect(settings.sourceLocations[.commandCode] == [.automatic])
        #expect(TranscriptFolder.allCases.suffix(4) == [.commandCode, .qianwenGo, .minimaxCode, .alma]
            && SourceKind.allCases.suffix(6) == [.commandCode, .qianwenGo, .minimaxCode, .almaSideChat, .alma, .almaTool])
    }

    @Test func theAutomaticEntryNamesTheProjectsFolder() {
        let entry = TranscriptFolder.commandCode.entry(.automatic)
        #expect(entry.shownURLs == [LiveMonitor.defaultCommandCodeRoot])
        if let home = ProcessInfo.processInfo.environment["HOME"], !home.trimmingCharacters(in: .whitespaces).isEmpty {
            #expect(entry.shownURLs[0].path == URL(fileURLWithPath: home).appendingPathComponent(".commandcode/projects").path)
        }
        #expect(TranscriptFolder.commandCode.chooseMessageKey == "mac.settings.sources.chooseCommandCode")
        #expect(TranscriptFolder.commandCode.footnoteKey == "settings.sources.commandCodeHint")
        #expect(!TranscriptFolder.commandCode.acceptsDatabaseFile && !TranscriptFolder.commandCode.automaticIsWiderThanDefault)
    }

    @Test func aConfigFolderAndItsProjectsFolderAreOneLocation() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("commandcode-settings-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: root) }
        let config = root.appendingPathComponent(".commandcode", isDirectory: true)
        try FileManager.default.createDirectory(at: config.appendingPathComponent("projects"), withIntermediateDirectories: true)
        var locations = SourceLocations()
        #expect(locations.add(config.path, to: .commandCode) == .added)
        #expect(locations.add(config.appendingPathComponent("projects").path, to: .commandCode) == .alreadyListed)
        #expect(TranscriptFolder.commandCode.locationExists(config))
    }

    @Test func colorCodeAndStrings() {
        #expect(SourceKind.commandCode.tint == RGBColor(hex: 0xB675C6))
        #expect(HistoryCSV.sourceID(.commandCode) == "command-code")
        for language in [LanguagePreference.zhHant, .zhHans, .en, .ja] {
            let l10n = Localizer(preference: language)
            #expect(l10n("source.commandCode") == "Command Code", "\(language)")
            for key in ["settings.sources.commandCodeHint", "mac.settings.sources.chooseCommandCode"] {
                #expect(l10n(key) != key && l10n(key).contains("Command Code") && l10n(key).contains(".commandcode"),
                        "\(key) \(language)")
            }
        }
    }
}
