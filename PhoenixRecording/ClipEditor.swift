import AVFoundation
import AppKit
import SwiftUI

enum CropShape: String, CaseIterable, Identifiable {
    case free = "Free"
    case original = "Original"
    case wide = "16:9"
    case tall = "9:16"
    case square = "1:1"
    case classic = "4:3"

    var id: String { rawValue }

    func ratio(for videoSize: CGSize) -> CGFloat? {
        switch self {
        case .free: nil
        case .original: videoSize.width / videoSize.height
        case .wide: 16 / 9
        case .tall: 9 / 16
        case .square: 1
        case .classic: 4 / 3
        }
    }
}

@MainActor
final class ClipEditorModel: ObservableObject {
    let capture: Capture
    let player: AVPlayer
    private let asset: AVURLAsset

    @Published private(set) var duration: Double = 0
    @Published private(set) var videoSize = CGSize(width: 16, height: 9)
    @Published private(set) var frames: [NSImage] = []
    @Published private(set) var currentTime: Double = 0
    @Published private(set) var isPlaying = false
    @Published private(set) var isSaving = false
    @Published var start: Double = 0
    @Published var end: Double = 0
    // Normalised to the video frame, so it stays correct at any window size.
    @Published var crop = CGRect(x: 0, y: 0, width: 1, height: 1)
    @Published var cropShape = CropShape.free {
        didSet { applyShape() }
    }

    private var timeObserver: Any?

    init(capture: Capture) {
        self.capture = capture
        asset = AVURLAsset(url: capture.fileURL)
        player = AVPlayer(playerItem: AVPlayerItem(asset: asset))
        timeObserver = player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 30), queue: .main) { [weak self] time in
            MainActor.assumeIsolated { self?.tick(time.seconds) }
        }
    }

    func load() async {
        guard let seconds = try? await asset.load(.duration).seconds, seconds.isFinite else { return }
        duration = seconds
        end = seconds
        if let track = try? await asset.loadTracks(withMediaType: .video).first,
           let loaded = try? await track.load(.naturalSize, .preferredTransform) {
            let turned = loaded.0.applying(loaded.1)
            videoSize = CGSize(width: abs(turned.width), height: abs(turned.height))
        }
        await loadFrames()
    }

    private func loadFrames() async {
        let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 240, height: 135)
        let count = 12
        let times = (0..<count).map { CMTime(seconds: duration * (Double($0) + 0.5) / Double(count), preferredTimescale: 600) }
        var images: [NSImage] = []
        for await result in generator.images(for: times) {
            if let image = try? result.image {
                images.append(NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height)))
            }
        }
        frames = images
    }

    var isTrimmed: Bool { start > 0.05 || end < duration - 0.05 }
    var isCropped: Bool { crop.width < 0.999 || crop.height < 0.999 }
    var hasChanges: Bool { isTrimmed || isCropped }

    func togglePlay() {
        if isPlaying {
            player.pause()
            isPlaying = false
        } else {
            if currentTime < start || currentTime >= end - 0.05 { seek(to: start) }
            player.play()
            isPlaying = true
        }
    }

    func seek(to seconds: Double) {
        let time = CMTime(seconds: min(max(0, seconds), duration), preferredTimescale: 600)
        player.seek(to: time, toleranceBefore: .zero, toleranceAfter: .zero)
        currentTime = time.seconds
    }

    private func tick(_ seconds: Double) {
        guard seconds.isFinite else { return }
        currentTime = seconds
        if isPlaying, seconds >= end {
            player.pause()
            isPlaying = false
            seek(to: start)
        }
    }

    func resetCrop() {
        cropShape = .free
        crop = CGRect(x: 0, y: 0, width: 1, height: 1)
    }

    // Fits the largest box of the chosen shape inside the current crop, keeping
    // its centre, so switching shapes doesn't jump the crop somewhere else.
    private func applyShape() {
        guard let ratio = cropShape.ratio(for: videoSize) else { return }
        let normalisedRatio = ratio * videoSize.height / videoSize.width
        let centre = CGPoint(x: crop.midX, y: crop.midY)
        var width = 1.0
        var height = width / normalisedRatio
        if height > 1 {
            height = 1
            width = normalisedRatio
        }
        let x = min(max(0, centre.x - width / 2), 1 - width)
        let y = min(max(0, centre.y - height / 2), 1 - height)
        crop = CGRect(x: x, y: y, width: width, height: height)
    }

    /// Writes the edited clip. With `replacing`, the original goes to the Bin and
    /// the edit takes its name; otherwise the edit is saved beside it.
    func save(replacing: Bool) async throws -> URL {
        isSaving = true
        defer { isSaving = false }
        player.pause()
        isPlaying = false

        let range = CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 600),
                                end: CMTime(seconds: end, preferredTimescale: 600))
        let composition = AVMutableComposition()
        var compositionVideo: AVMutableCompositionTrack?
        for track in try await asset.load(.tracks) where track.mediaType == .video || track.mediaType == .audio {
            guard let target = composition.addMutableTrack(withMediaType: track.mediaType,
                                                           preferredTrackID: kCMPersistentTrackID_Invalid) else { continue }
            if track.mediaType == .video {
                try target.insertTimeRange(range, of: track, at: .zero)
            } else {
                try? target.insertTimeRange(range, of: track, at: .zero)
            }
            if track.mediaType == .video, compositionVideo == nil {
                target.preferredTransform = try await track.load(.preferredTransform)
                compositionVideo = target
            }
        }

        let folder = capture.fileURL.deletingLastPathComponent()
        let base = capture.fileURL.deletingPathExtension().lastPathComponent
        let output = folder.appendingPathComponent(replacing ? "\(base) editing.mp4" : Self.freeName(for: base, in: folder))
        try? FileManager.default.removeItem(at: output)

        let preset = isCropped ? AVAssetExportPresetHighestQuality : AVAssetExportPresetPassthrough
        guard let export = AVAssetExportSession(asset: composition, presetName: preset) else {
            throw CocoaError(.fileWriteUnknown)
        }
        if isCropped, let compositionVideo {
            export.videoComposition = cropComposition(for: compositionVideo, length: range.duration)
        }
        export.shouldOptimizeForNetworkUse = true
        try await export.export(to: output, as: .mp4)

        guard replacing else { return output }
        try FileManager.default.trashItem(at: capture.fileURL, resultingItemURL: nil)
        try FileManager.default.moveItem(at: output, to: capture.fileURL)
        return capture.fileURL
    }

    private func cropComposition(for track: AVMutableCompositionTrack, length: CMTime) -> AVMutableVideoComposition {
        let pixels = CGRect(x: crop.minX * videoSize.width, y: crop.minY * videoSize.height,
                            width: crop.width * videoSize.width, height: crop.height * videoSize.height)
        let renderSize = CGSize(width: max(2, Int(pixels.width) & ~1), height: max(2, Int(pixels.height) & ~1))

        let instruction = AVMutableVideoCompositionInstruction()
        instruction.timeRange = CMTimeRange(start: .zero, duration: length)
        let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: track)
        let moved = track.preferredTransform.concatenating(CGAffineTransform(translationX: -pixels.minX, y: -pixels.minY))
        layer.setTransform(moved, at: .zero)
        instruction.layerInstructions = [layer]

        let composition = AVMutableVideoComposition()
        composition.renderSize = renderSize
        composition.frameDuration = CMTime(value: 1, timescale: 60)
        composition.instructions = [instruction]
        return composition
    }

    private static func freeName(for base: String, in folder: URL) -> String {
        var name = "\(base) edit.mp4"
        var number = 2
        while FileManager.default.fileExists(atPath: folder.appendingPathComponent(name).path) {
            name = "\(base) edit \(number).mp4"
            number += 1
        }
        return name
    }
}

struct ClipEditor: View {
    @ObservedObject var controller: CaptureController
    @StateObject private var model: ClipEditorModel
    @Environment(\.theme) private var theme
    @Environment(\.dismiss) private var dismiss
    @State private var error: String?

    init(controller: CaptureController, capture: Capture) {
        self.controller = controller
        _model = StateObject(wrappedValue: ClipEditorModel(capture: capture))
    }

    var body: some View {
        VStack(spacing: 16) {
            HStack {
                Text("Edit Clip")
                    .font(.system(size: 17, weight: .semibold))
                Text(model.capture.fileURL.deletingPathExtension().lastPathComponent)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Spacer()
            }

            GeometryReader { proxy in
                let frame = fittedRect(in: proxy.size)
                ZStack(alignment: .topLeading) {
                    Color.black
                    PlayerLayerView(player: model.player)
                        .frame(width: frame.width, height: frame.height)
                        .offset(x: frame.minX, y: frame.minY)
                    CropOverlay(crop: $model.crop, shape: model.cropShape, videoSize: model.videoSize)
                        .frame(width: frame.width, height: frame.height)
                        .offset(x: frame.minX, y: frame.minY)
                }
                .clipShape(RoundedRectangle(cornerRadius: 8))
            }
            .frame(minHeight: 300)

            HStack(spacing: 12) {
                Button(action: model.togglePlay) {
                    Image(systemName: model.isPlaying ? "pause.fill" : "play.fill")
                        .frame(width: 18)
                }
                .buttonStyle(QuietButtonStyle())
                .keyboardShortcut(.space, modifiers: [])

                Text("\(Self.stamp(model.currentTime)) / \(Self.stamp(model.end - model.start)) kept")
                    .font(.system(size: 12, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .fixedSize()

                Spacer(minLength: 12)

                Text("Crop")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.secondary)
                Picker("", selection: $model.cropShape) {
                    ForEach(CropShape.allCases) { Text($0.rawValue).tag($0) }
                }
                .labelsHidden()
                .fixedSize()
                Button("Reset Crop", action: model.resetCrop)
                    .buttonStyle(QuietButtonStyle())
                    .disabled(!model.isCropped)
            }

            TrimBar(model: model)
                .frame(height: 56)

            HStack(spacing: 10) {
                if let error {
                    Text(error)
                        .font(.callout)
                        .foregroundStyle(.red)
                        .lineLimit(2)
                } else {
                    Text("Drag the ends of the strip to trim. Drag the box on the video to crop.")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 12)
                Button("Cancel") { dismiss() }
                    .buttonStyle(QuietButtonStyle())
                    .keyboardShortcut(.cancelAction)
                Button("Replace Original") { save(replacing: true) }
                    .buttonStyle(QuietButtonStyle())
                    .disabled(!model.hasChanges || model.isSaving)
                    .help("The original goes to the Bin, so you can still get it back")
                Button(model.isSaving ? "Saving..." : "Save as New Clip") { save(replacing: false) }
                    .buttonStyle(AccentButtonStyle())
                    .disabled(!model.hasChanges || model.isSaving)
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(minWidth: 820, idealWidth: 960, minHeight: 620, idealHeight: 700)
        .background(theme.background)
        .task { await model.load() }
        .onDisappear { model.player.pause() }
    }

    private func fittedRect(in size: CGSize) -> CGRect {
        let video = model.videoSize
        let scale = min(size.width / video.width, size.height / video.height)
        let fitted = CGSize(width: video.width * scale, height: video.height * scale)
        return CGRect(x: (size.width - fitted.width) / 2, y: (size.height - fitted.height) / 2,
                      width: fitted.width, height: fitted.height)
    }

    private func save(replacing: Bool) {
        error = nil
        Task {
            do {
                let url = try await model.save(replacing: replacing)
                let original = model.capture
                if !replacing, let source = Library.source(for: original) {
                    Library.setSource(source, for: Capture(kind: original.kind, fileURL: url, createdAt: Date()))
                }
                if replacing { Library.setShareLink(nil, for: original) }
                controller.reloadLibrary()
                dismiss()
            } catch {
                self.error = "Couldn't save the edit: \(error.localizedDescription)"
            }
        }
    }

    static func stamp(_ seconds: Double) -> String {
        let value = max(0, seconds)
        return String(format: "%d:%04.1f", Int(value) / 60, value.truncatingRemainder(dividingBy: 60))
    }
}

struct PlayerLayerView: NSViewRepresentable {
    let player: AVPlayer

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        let layer = AVPlayerLayer(player: player)
        layer.videoGravity = .resizeAspect
        view.layer = layer
        view.wantsLayer = true
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {}
}

struct TrimBar: View {
    @ObservedObject var model: ClipEditorModel
    @Environment(\.theme) private var theme

    private let handleWidth: CGFloat = 12
    private let minimumLength = 0.5

    var body: some View {
        GeometryReader { proxy in
            let width = proxy.size.width
            let total = max(model.duration, 0.01)
            let startX = width * model.start / total
            let endX = width * model.end / total

            ZStack(alignment: .leading) {
                HStack(spacing: 0) {
                    ForEach(Array(model.frames.enumerated()), id: \.offset) { _, frame in
                        Image(nsImage: frame)
                            .resizable()
                            .aspectRatio(contentMode: .fill)
                            .frame(width: width / CGFloat(max(1, model.frames.count)), height: proxy.size.height)
                            .clipped()
                    }
                }
                .background(theme.surface)
                .clipShape(RoundedRectangle(cornerRadius: 6))
                .contentShape(Rectangle())
                .gesture(DragGesture(minimumDistance: 0).onChanged { value in
                    let time = total * Double(value.location.x / width)
                    model.seek(to: min(max(model.start, time), model.end))
                })

                Rectangle().fill(.black.opacity(0.6)).frame(width: max(0, startX)).allowsHitTesting(false)
                Rectangle().fill(.black.opacity(0.6)).frame(width: max(0, width - endX)).offset(x: endX).allowsHitTesting(false)

                RoundedRectangle(cornerRadius: 6)
                    .stroke(theme.accent, lineWidth: 3)
                    .frame(width: max(0, endX - startX), height: proxy.size.height)
                    .offset(x: startX)
                    .allowsHitTesting(false)

                Rectangle()
                    .fill(.white)
                    .frame(width: 2, height: proxy.size.height + 8)
                    .offset(x: width * model.currentTime / total - 1, y: 0)
                    .allowsHitTesting(false)

                handle(at: startX - handleWidth / 2, height: proxy.size.height) { x in
                    let time = total * Double(x / width)
                    model.start = min(max(0, time), model.end - minimumLength)
                    model.seek(to: model.start)
                }
                handle(at: endX - handleWidth / 2, height: proxy.size.height) { x in
                    let time = total * Double(x / width)
                    model.end = max(min(total, time), model.start + minimumLength)
                    model.seek(to: model.end)
                }
            }
            .coordinateSpace(name: "trim")
        }
    }

    private func handle(at x: CGFloat, height: CGFloat, move: @escaping (CGFloat) -> Void) -> some View {
        RoundedRectangle(cornerRadius: 3)
            .fill(theme.accent)
            .overlay(Capsule().fill(theme.onAccent.opacity(0.8)).frame(width: 2, height: 16))
            .frame(width: handleWidth, height: height + 8)
            .offset(x: x)
            .gesture(DragGesture(minimumDistance: 0, coordinateSpace: .named("trim")).onChanged { value in
                move(value.location.x)
            })
            .onHover { inside in
                if inside { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() }
            }
    }
}

struct CropOverlay: View {
    @Binding var crop: CGRect
    let shape: CropShape
    let videoSize: CGSize
    @Environment(\.theme) private var theme
    @State private var dragStart: CGRect?

    private enum Corner: CaseIterable {
        case topLeading, topTrailing, bottomLeading, bottomTrailing
    }

    var body: some View {
        GeometryReader { proxy in
            let size = proxy.size
            let box = CGRect(x: crop.minX * size.width, y: crop.minY * size.height,
                             width: crop.width * size.width, height: crop.height * size.height)
            ZStack(alignment: .topLeading) {
                Path { path in
                    path.addRect(CGRect(origin: .zero, size: size))
                    path.addRect(box)
                }
                .fill(.black.opacity(crop.width < 0.999 || crop.height < 0.999 ? 0.55 : 0), style: FillStyle(eoFill: true))
                .allowsHitTesting(false)

                Rectangle()
                    .stroke(theme.accent, lineWidth: 2)
                    .background(Color.white.opacity(0.001))
                    .frame(width: box.width, height: box.height)
                    .offset(x: box.minX, y: box.minY)
                    .gesture(DragGesture().onChanged { value in
                        let origin = dragStart ?? crop
                        dragStart = origin
                        let dx = value.translation.width / size.width
                        let dy = value.translation.height / size.height
                        crop.origin = CGPoint(x: min(max(0, origin.minX + dx), 1 - origin.width),
                                              y: min(max(0, origin.minY + dy), 1 - origin.height))
                    }.onEnded { _ in dragStart = nil })

                ForEach(Corner.allCases, id: \.self) { corner in
                    let point = position(of: corner, in: box)
                    RoundedRectangle(cornerRadius: 2)
                        .fill(theme.accent)
                        .frame(width: 14, height: 14)
                        .offset(x: point.x - 7, y: point.y - 7)
                        .gesture(DragGesture().onChanged { value in
                            let origin = dragStart ?? crop
                            dragStart = origin
                            resize(from: origin, corner: corner,
                                   by: CGSize(width: value.translation.width / size.width,
                                              height: value.translation.height / size.height),
                                   viewSize: size)
                        }.onEnded { _ in dragStart = nil })
                }
            }
        }
    }

    private func position(of corner: Corner, in box: CGRect) -> CGPoint {
        switch corner {
        case .topLeading: CGPoint(x: box.minX, y: box.minY)
        case .topTrailing: CGPoint(x: box.maxX, y: box.minY)
        case .bottomLeading: CGPoint(x: box.minX, y: box.maxY)
        case .bottomTrailing: CGPoint(x: box.maxX, y: box.maxY)
        }
    }

    // The opposite corner stays pinned. With a fixed shape the height follows
    // the width, and the box is clamped so it never leaves the video.
    private func resize(from origin: CGRect, corner: Corner, by delta: CGSize, viewSize: CGSize) {
        let minimum = 0.08
        let movesLeft = corner == .topLeading || corner == .bottomLeading
        let movesTop = corner == .topLeading || corner == .topTrailing
        let anchorX = movesLeft ? origin.maxX : origin.minX
        let anchorY = movesTop ? origin.maxY : origin.minY

        var width = origin.width + (movesLeft ? -delta.width : delta.width)
        var height = origin.height + (movesTop ? -delta.height : delta.height)
        let roomX = movesLeft ? anchorX : 1 - anchorX
        let roomY = movesTop ? anchorY : 1 - anchorY
        width = min(max(minimum, width), roomX)
        height = min(max(minimum, height), roomY)

        if let ratio = shape.ratio(for: videoSize) {
            let normalised = ratio * videoSize.height / videoSize.width
            height = width / normalised
            if height > roomY {
                height = roomY
                width = height * normalised
            }
            if height < minimum {
                height = minimum
                width = min(roomX, height * normalised)
            }
        }

        crop = CGRect(x: movesLeft ? anchorX - width : anchorX,
                      y: movesTop ? anchorY - height : anchorY,
                      width: width, height: height)
    }
}
