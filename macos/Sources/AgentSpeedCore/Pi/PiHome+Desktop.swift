import Foundation

/// PI-Desktop's folder (METRICS 4.13 *PI-Desktop*), the last of Pi's automatic roots.
extension PiHome {
    static let desktopDatabaseName = "pi.sqlite"

    /// Pi's own roots, then PI-Desktop's `sessions` folder, each once.
    var allRoots: [URL] {
        let own = roots, desktop = desktopRoot
        return own.contains { Self.normalized($0.path) == Self.normalized(desktop.path) } ? own : own + [desktop]
    }

    var desktopRoot: URL { desktopDataFolder.appendingPathComponent("sessions", isDirectory: true) }

    /// `$PI_DESKTOP_DATA_DIR` when it is an absolute path, else the folder the relocation pointer names, else
    /// `~/.pi-desktop`.
    var desktopDataFolder: URL {
        let chosen = (environment["PI_DESKTOP_DATA_DIR"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let moved = chosen.hasPrefix("/") ? chosen : Self.movedDesktopFolder(HarnessMetadata.read(desktopPointer.path))
        return moved.map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? home.appendingPathComponent(".pi-desktop", isDirectory: true)
    }

    /// Written by PI-Desktop when the user moves its data.
    var desktopPointer: URL {
        home.appendingPathComponent("Library/Application Support/PI-Desktop/storage-location.json")
    }

    /// `roots.data` of the relocation pointer when it is an absolute path.
    static func movedDesktopFolder(_ pointer: JSONValue?) -> String? {
        guard let folder = pointer?["roots"]?["data"]?.string, folder.hasPrefix("/") else { return nil }
        return folder
    }

    /// The root a user location of this source names: the `sessions` folder of a PI-Desktop data folder, which holds
    /// `pi.sqlite`, else the location itself.
    static func locationRoot(_ folder: URL) -> URL {
        guard FileStat.lstat(folder.appendingPathComponent(desktopDatabaseName).path)?.isRegularFile == true else { return folder }
        return folder.appendingPathComponent("sessions", isDirectory: true)
    }
}
