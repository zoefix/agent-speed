import Foundation

/// Where Alma keeps its data (METRICS 4.25). A root of its location list is a data folder, automatic or a user
/// location; its database is the `chat_threads.db` in it.
enum AlmaPaths {
    static let databaseName = "chat_threads.db"

    /// `$ALMA_DATA_DIR` as it is, else the app's own folder, whose name is lowercase.
    static func automaticFolders(environment: [String: String], home: String) -> [String] {
        if let folder = environment["ALMA_DATA_DIR"], !folder.isEmpty { return [folder] }
        return [(home as NSString).appendingPathComponent("Library/Application Support/alma")]
    }

    /// Where a data folder keeps its database, whether it exists or not.
    static func databasePath(in folder: String) -> String {
        (folder as NSString).appendingPathComponent(databaseName)
    }

    /// The database a data folder has now: a regular file, never a symbolic link.
    static func database(in folder: String) -> String? {
        let path = databasePath(in: folder)
        return DevinPaths.isRegularFile(path) ? path : nil
    }

    /// The databases a list of data folders has now: each once (resolved), in list order.
    static func databases(in folders: [String]) -> [String] {
        var seen: Set<String> = []
        return folders.compactMap(database(in:)).filter { seen.insert(LocationPaths.resolved($0)).inserted }
    }
}
