import Foundation

/// What PI-Desktop's `pi.sqlite` says about a session (METRICS 4.13 *Metadata and actions*); no transcript holds it.
struct PiDesktopSession: Equatable, Sendable {
    /// The project's folder name; nil for a session without a project.
    var project: String?
    /// The session's current effort (EXECUTION-MODES, Session-current facts).
    var modes: ExecutionModes = .empty

    /// The database in the folder that holds the transcript's folder.
    static func database(ofTranscript path: String) -> String {
        let data = ((path as NSString).deletingLastPathComponent as NSString).deletingLastPathComponent
        return (data as NSString).appendingPathComponent(PiHome.desktopDatabaseName)
    }

    static func id(ofTranscript path: String) -> String {
        ((path as NSString).lastPathComponent as NSString).deletingPathExtension
    }

    /// Only these two columns are ever selected.
    static func read(database: String, sessions: [String]) -> [String: PiDesktopSession] {
        let answers = ForeignDatabase.texts(path: database, sql: [
            "SELECT p.path FROM sessions s JOIN projects p ON p.id = s.project_id WHERE s.id = ?1",
            "SELECT thinking_level FROM sessions WHERE id = ?1",
        ], ids: sessions)
        var found: [String: PiDesktopSession] = [:]
        for (id, path) in answers[0] { found[id, default: PiDesktopSession()].project = OmpParser.basename(path) }
        // `omit` leaves the level to the provider.
        for (id, level) in answers[1] where level != "omit" {
            let effort = ExecutionModeAdapters.effort(level, evidence: .selected, scope: .session)
            found[id, default: PiDesktopSession()].modes = ExecutionModes([effort].compactMap { $0 })
        }
        return found
    }
}
