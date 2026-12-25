import AppKit

enum Clipboard {
    // Writing the file URL lets Finder, Messages, Slack and Discord paste the
    // actual file. Screenshots also get raw PNG data so image editors and
    // browsers that ignore file URLs still receive the picture.
    /// Copies the capture, swapping in a Discord-sized version of a clip when it
    /// is over the limit set in Settings. Returns a short line for the UI.
    @discardableResult
    static func copy(_ capture: Capture) async throws -> String {
        let prepared = try await DiscordCopy.prepare(capture)
        writeFile(prepared.url, capture: capture)
        guard capture.kind.isVideo else { return "Image copied" }
        let size = ByteCountFormatter.string(fromByteCount: Int64(prepared.bytes), countStyle: .file)
        return prepared.wasShrunk ? "Copied, shrunk to \(size)" : "Video copied"
    }

    static func copyFile(_ capture: Capture) {
        writeFile(capture.fileURL, capture: capture)
    }

    private static func writeFile(_ url: URL, capture: Capture) {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()

        let item = NSPasteboardItem()
        item.setString(url.absoluteString, forType: .fileURL)
        if capture.kind == .screenshot, let data = try? Data(contentsOf: capture.fileURL) {
            item.setData(data, forType: .png)
        }
        pasteboard.writeObjects([item])
    }

    static func copyText(_ text: String) {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        pasteboard.setString(text, forType: .string)
    }
}
