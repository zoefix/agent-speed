import Foundation

/// Where Qianwen Go keeps its thread logs (METRICS 2, 4.23).
enum QianwenGoPaths {
    static let fileName = "thread-events.jsonl"

    /// The data root in the app's Chromium user data folder, which on macOS has no `User Data` level. The engine places
    /// it there itself: no variable or preference moves it.
    static func automaticRoot(home: URL) -> URL {
        home.appendingPathComponent("Library/Application Support/Qianwen/qwen-agent", isDirectory: true)
    }

    /// A location whose own name is `projects` (any case) is one account's projects folder; any other is a data root.
    static func isProjectsFolder(_ path: String) -> Bool {
        (TranscriptDiscovery.normalizedRoot(path) as NSString).lastPathComponent.lowercased() == "projects"
    }
}
