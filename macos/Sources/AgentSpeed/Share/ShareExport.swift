import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// Turns a card into a PNG and hands it on (SHARE 7): the pasteboard, a file, or the system share menu.
@MainActor
enum ShareExport {
    static let scale: CGFloat = 2

    static func render(content: ShareCardContent, character: ShareCharacterArt?) -> CGImage? {
        let renderer = ImageRenderer(content: ShareCardView(content: content, character: character, icon: appIcon))
        renderer.scale = scale
        renderer.isOpaque = true
        renderer.proposedSize = ProposedViewSize(ShareCardView.size)
        return renderer.cgImage
    }

    static var appIcon: CGImage? {
        var rect = CGRect(x: 0, y: 0, width: 64, height: 64)
        return NSApp?.applicationIconImage?.cgImage(forProposedRect: &rect, context: nil, hints: nil)
    }

    static func png(_ image: CGImage) -> Data? {
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(destination, image, nil)
        return CGImageDestinationFinalize(destination) ? data as Data : nil
    }

    /// PNG plus an image object, so chat apps, editors and Finder each find a type they take.
    static func copy(_ image: CGImage) {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        let picture = NSImage(cgImage: image, size: NSSize(width: CGFloat(image.width) / scale, height: CGFloat(image.height) / scale))
        pasteboard.writeObjects([picture])
        if let data = png(image) { pasteboard.setData(data, forType: .png) }
    }

    static func save(_ image: CGImage, suggestedName: String, from window: NSWindow?, done: @escaping @MainActor (Bool) -> Void) {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.nameFieldStringValue = suggestedName
        panel.canCreateDirectories = true
        let finish: (NSApplication.ModalResponse) -> Void = { response in
            guard response == .OK, let url = panel.url, let data = png(image) else { return done(false) }
            do {
                try data.write(to: url, options: .atomic)
                done(true)
            } catch {
                NSAlert(error: error).runModal()
                done(false)
            }
        }
        if let window { panel.beginSheetModal(for: window, completionHandler: finish) } else { finish(panel.runModal()) }
    }

    /// The system share menu, offered a PNG file (AirDrop, Messages and Mail take a file; a bare image loses its name).
    static func share(_ image: CGImage, fileName: String, from view: NSView) {
        guard let data = png(image) else { return }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("AgentSpeedShare", isDirectory: true)
        try? FileManager.default.removeItem(at: folder)
        guard (try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)) != nil else { return }
        let url = folder.appendingPathComponent(fileName)
        guard (try? data.write(to: url, options: .atomic)) != nil else { return }
        let picker = NSSharingServicePicker(items: [url])
        picker.show(relativeTo: view.bounds, of: view, preferredEdge: .minY)
    }

    /// A name Finder takes: no path separators or control characters, at most 120 characters.
    static func safeFileName(_ name: String) -> String {
        let banned = CharacterSet(charactersIn: "/\\:?%*|\"<>").union(.controlCharacters).union(.newlines)
        let cleaned = name.unicodeScalars.map { banned.contains($0) ? "-" : String($0) }.joined()
            .trimmingCharacters(in: .whitespaces.union(CharacterSet(charactersIn: ".")))
        return String((cleaned.isEmpty ? "Agent Speed" : cleaned).prefix(120))
    }
}
