import AVFoundation
import Foundation

enum DiscordLimit: Int, CaseIterable, Identifiable {
    case off = 0
    case free = 10
    case basic = 50
    case nitro = 500

    var id: Int { rawValue }

    var title: String {
        switch self {
        case .off: "Off, always copy the original"
        case .free: "10 MB (Discord free)"
        case .basic: "50 MB (Nitro Basic)"
        case .nitro: "500 MB (Nitro)"
        }
    }

    // Left slightly under the real limit, since Discord counts megabytes in
    // powers of two on some clients and decimal on others.
    var bytes: Int { rawValue * 1_000_000 * 95 / 100 }
}

// Makes the copy that goes on the clipboard small enough to paste straight into
// Discord. Copies are cached, so copying the same clip twice is instant, and the
// original clip on disk is never changed.
enum DiscordCopy {
    struct Result {
        let url: URL
        let wasShrunk: Bool
        let bytes: Int
    }

    static func prepare(_ capture: Capture) async throws -> Result {
        let source = capture.fileURL
        let size = fileSize(source)
        let limit = Preferences.shared.discordLimit
        guard capture.kind.isVideo, limit != .off else { return Result(url: source, wasShrunk: false, bytes: size) }

        let audioTracks = try await AVURLAsset(url: source).loadTracks(withMediaType: .audio).count
        if size <= limit.bytes, audioTracks <= 1 {
            return Result(url: source, wasShrunk: false, bytes: size)
        }

        let output = cacheURL(for: source, limit: limit)
        if let cached = try? output.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate,
           let original = try? source.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate,
           cached >= original {
            return Result(url: output, wasShrunk: true, bytes: fileSize(output))
        }

        let asset = AVURLAsset(url: source)
        let duration = try await asset.load(.duration).seconds
        var height = 1080
        if let track = try await asset.loadTracks(withMediaType: .video).first {
            height = Int(try await track.load(.naturalSize).height)
        }

        // Clips under the limit that only need their audio mixed keep a high
        // bitrate. Otherwise aim at the limit, and try once more a little lower
        // if the encoder overshoots.
        var budget = min(limit.bytes, max(size, 1))
        for _ in 0..<3 {
            let plan = ShareCompressor.plan(forBytes: budget, duration: duration, sourceHeight: height)
            try await ShareCompressor.encode(source, to: output, plan: plan)
            let written = fileSize(output)
            if written <= limit.bytes { return Result(url: output, wasShrunk: true, bytes: written) }
            budget = budget * limit.bytes / written * 9 / 10
        }
        throw CopyError.tooLong(limit)
    }

    enum CopyError: LocalizedError {
        case tooLong(DiscordLimit)

        var errorDescription: String? {
            switch self {
            case .tooLong(let limit): "This is too long to fit in \(limit.rawValue) MB. Trim it first, or use Copy Link."
            }
        }
    }

    private static func cacheURL(for source: URL, limit: DiscordLimit) -> URL {
        let folder = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Ember Discord Copies", isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder.appendingPathComponent("\(source.deletingPathExtension().lastPathComponent) \(limit.rawValue)MB.mp4")
    }

    private static func fileSize(_ url: URL) -> Int {
        (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0
    }
}
