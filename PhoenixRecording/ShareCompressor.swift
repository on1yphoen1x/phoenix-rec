import AVFoundation

// Makes a smaller copy of a clip for uploading. The original on disk is never
// touched. Game and mic tracks are mixed into one, because browsers and Discord
// only ever play the first audio track of an MP4.
enum ShareCompressor {
    static let maxHeight = 1080
    static let videoBitrate = 6_000_000
    static let audioBitrate = 128_000
    static let maxUploadBytes = 95_000_000

    static func needsCompressing(_ url: URL, shrinking: Bool) async throws -> Bool {
        let fileSize = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
        if fileSize > maxUploadBytes { return true }
        guard shrinking else { return false }
        let asset = AVURLAsset(url: url)
        guard let track = try await asset.loadTracks(withMediaType: .video).first else { return false }
        let (size, bitrate) = try await track.load(.naturalSize, .estimatedDataRate)
        let audioCount = try await asset.loadTracks(withMediaType: .audio).count
        return Int(size.height) > maxHeight || Int(bitrate) > videoBitrate + 1_000_000 || audioCount > 1
    }

    // Long recordings get a lower bitrate so the upload still fits in one
    // request. 10% is left over for the MP4 container and keyframe spikes.
    static func bitrate(for duration: CMTime) -> Int {
        let seconds = max(1, duration.seconds)
        let budget = Int(Double(maxUploadBytes) * 8 * 0.9 / seconds) - audioBitrate
        return max(500_000, min(videoBitrate, budget))
    }

    static func compress(_ source: URL) async throws -> URL {
        let output = FileManager.default.temporaryDirectory
            .appendingPathComponent("share-\(UUID().uuidString).mp4")
        let duration = try await AVURLAsset(url: source).load(.duration)
        try await encode(source, to: output, plan: Plan(height: maxHeight, bitrate: bitrate(for: duration), frameRate: nil))
        return output
    }

    struct Plan {
        let height: Int
        let bitrate: Int
        let frameRate: Int?
    }

    // Picks the sharpest settings that fit a byte budget. Spreading a small
    // budget over fewer pixels and frames looks far clearer than a blocky 1080p60,
    // so resolution and frame rate step down as the bitrate does.
    static func plan(forBytes budget: Int, duration: Double, sourceHeight: Int) -> Plan {
        let seconds = max(1, duration)
        let total = Int(Double(budget) * 8 * 0.92 / seconds)
        let audio = total > 1_500_000 ? audioBitrate : 64_000
        let video = max(250_000, min(12_000_000, total - audio))
        let height: Int
        switch video {
        case 4_500_000...: height = 1080
        case 2_200_000...: height = 720
        case 1_000_000...: height = 540
        default: height = 360
        }
        return Plan(height: min(height, sourceHeight), bitrate: video, frameRate: video < 3_000_000 ? 30 : nil)
    }

    static func encode(_ source: URL, to output: URL, plan: Plan) async throws {
        let asset = AVURLAsset(url: source)
        try? FileManager.default.removeItem(at: output)

        guard let videoTrack = try await asset.loadTracks(withMediaType: .video).first else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let audioTracks = try await asset.loadTracks(withMediaType: .audio)
        let (naturalSize, frameRate) = try await videoTrack.load(.naturalSize, .nominalFrameRate)
        let height = min(plan.height, Int(naturalSize.height)) & ~1
        let width = (Int(naturalSize.width) * height / Int(naturalSize.height)) & ~1

        let reader = try AVAssetReader(asset: asset)
        let writer = try AVAssetWriter(outputURL: output, fileType: .mp4)
        writer.shouldOptimizeForNetworkUse = true

        let videoOut = AVAssetReaderTrackOutput(track: videoTrack, outputSettings: [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
            kCVPixelBufferWidthKey as String: width,
            kCVPixelBufferHeightKey as String: height,
        ])
        videoOut.alwaysCopiesSampleData = false
        reader.add(videoOut)

        let videoIn = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: width,
            AVVideoHeightKey: height,
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: plan.bitrate,
                AVVideoExpectedSourceFrameRateKey: plan.frameRate ?? max(30, Int(frameRate.rounded())),
                AVVideoMaxKeyFrameIntervalKey: 120,
                AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
            ],
        ])
        writer.add(videoIn)

        var audioOut: AVAssetReaderAudioMixOutput?
        var audioIn: AVAssetWriterInput?
        if !audioTracks.isEmpty {
            let mix = AVAssetReaderAudioMixOutput(audioTracks: audioTracks, audioSettings: [
                AVFormatIDKey: kAudioFormatLinearPCM,
                AVSampleRateKey: 48_000,
                AVNumberOfChannelsKey: 2,
            ])
            reader.add(mix)
            audioOut = mix

            let input = AVAssetWriterInput(mediaType: .audio, outputSettings: [
                AVFormatIDKey: kAudioFormatMPEG4AAC,
                AVSampleRateKey: 48_000,
                AVNumberOfChannelsKey: 2,
                AVEncoderBitRateKey: plan.bitrate < 1_000_000 ? 64_000 : audioBitrate,
            ])
            writer.add(input)
            audioIn = input
        }

        guard reader.startReading(), writer.startWriting() else {
            throw writer.error ?? reader.error ?? CocoaError(.fileWriteUnknown)
        }
        writer.startSession(atSourceTime: .zero)

        await withTaskGroup(of: Void.self) { group in
            let gap = plan.frameRate.map { 1 / Double($0) - 0.002 }
            group.addTask { await pump(from: videoOut, to: videoIn, label: "video", minimumGap: gap) }
            if let audioOut, let audioIn {
                group.addTask { await pump(from: audioOut, to: audioIn, label: "audio") }
            }
        }

        if reader.status == .failed {
            writer.cancelWriting()
            throw reader.error ?? CocoaError(.fileReadUnknown)
        }
        await writer.finishWriting()
        if writer.status != .completed {
            throw writer.error ?? CocoaError(.fileWriteUnknown)
        }
    }

    // With a minimum gap, frames closer together than that are dropped, which
    // is how a 60 fps clip becomes 30 fps without a separate pass.
    private static func pump(from output: AVAssetReaderOutput, to input: AVAssetWriterInput,
                             label: String, minimumGap: Double? = nil) async {
        let queue = DispatchQueue(label: "app.phoenixclips.phoenix.compress.\(label)")
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            var lastKept = -Double.infinity
            input.requestMediaDataWhenReady(on: queue) {
                while input.isReadyForMoreMediaData {
                    guard let buffer = output.copyNextSampleBuffer() else {
                        input.markAsFinished()
                        continuation.resume()
                        return
                    }
                    if let minimumGap {
                        let time = buffer.presentationTimeStamp.seconds
                        if time - lastKept < minimumGap { continue }
                        lastKept = time
                    }
                    guard input.append(buffer) else {
                        input.markAsFinished()
                        continuation.resume()
                        return
                    }
                }
            }
        }
    }
}
