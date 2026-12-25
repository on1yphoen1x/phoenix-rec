import Foundation
import Security

final class Preferences {
    static let shared = Preferences()

    private let defaults = UserDefaults.standard

    var saveFolder: URL {
        get {
            if let path = defaults.string(forKey: "saveFolder") {
                return URL(fileURLWithPath: path, isDirectory: true)
            }
            let movies = FileManager.default.urls(for: .moviesDirectory, in: .userDomainMask)[0]
            // Clips saved while the app was called Flint stay where they are.
            let earlier = movies.appendingPathComponent("Flint", isDirectory: true)
            if FileManager.default.fileExists(atPath: earlier.path) { return earlier }
            return movies.appendingPathComponent("Ember", isDirectory: true)
        }
        set { defaults.set(newValue.path, forKey: "saveFolder") }
    }

    static let defaultUploadEndpoint = URL(string: "https://flint.men/clip")!

    var uploadEndpoint: URL? {
        get { defaults.string(forKey: "uploadEndpoint").flatMap(URL.init(string:)) }
        set { defaults.set(newValue?.absoluteString, forKey: "uploadEndpoint") }
    }

    var copiesAfterCapture: Bool {
        get { defaults.object(forKey: "copiesAfterCapture") as? Bool ?? true }
        set { defaults.set(newValue, forKey: "copiesAfterCapture") }
    }

    var clipSeconds: Int {
        get { defaults.object(forKey: "clipSeconds") as? Int ?? 30 }
        set { defaults.set(newValue, forKey: "clipSeconds") }
    }

    var clipQuality: ClipQuality {
        get { defaults.string(forKey: "clipQuality").flatMap(ClipQuality.init(rawValue:)) ?? .hd1080 }
        set { defaults.set(newValue.rawValue, forKey: "clipQuality") }
    }

    var recordsMicrophone: Bool {
        get { defaults.bool(forKey: "recordsMicrophone") }
        set { defaults.set(newValue, forKey: "recordsMicrophone") }
    }

    var shrinksSharedClips: Bool {
        get { defaults.object(forKey: "shrinksSharedClips") as? Bool ?? true }
        set { defaults.set(newValue, forKey: "shrinksSharedClips") }
    }

    var playsSaveSound: Bool {
        get { defaults.object(forKey: "playsSaveSound") as? Bool ?? true }
        set { defaults.set(newValue, forKey: "playsSaveSound") }
    }

    var saveSoundName: String {
        get { defaults.string(forKey: "saveSoundName") ?? "Tink" }
        set { defaults.set(newValue, forKey: "saveSoundName") }
    }

    var saveSoundVolume: Double {
        get { defaults.object(forKey: "saveSoundVolume") as? Double ?? 1 }
        set { defaults.set(newValue, forKey: "saveSoundVolume") }
    }

    var captureSource: CaptureSource {
        get { defaults.string(forKey: "captureSource").flatMap(CaptureSource.init(rawValue:)) ?? .screen }
        set { defaults.set(newValue.rawValue, forKey: "captureSource") }
    }

    var captureDisplayID: String {
        get { defaults.string(forKey: "captureDisplayID") ?? "" }
        set { defaults.set(newValue, forKey: "captureDisplayID") }
    }

    var captureWindowID: String {
        get { defaults.string(forKey: "captureWindowID") ?? "" }
        set { defaults.set(newValue, forKey: "captureWindowID") }
    }

    var captureAppID: String {
        get { defaults.string(forKey: "captureAppID") ?? "" }
        set { defaults.set(newValue, forKey: "captureAppID") }
    }

    var audioSource: AudioSource {
        get { defaults.string(forKey: "audioSource").flatMap(AudioSource.init(rawValue:)) ?? .all }
        set { defaults.set(newValue.rawValue, forKey: "audioSource") }
    }

    var audioAppID: String {
        get { defaults.string(forKey: "audioAppID") ?? "" }
        set { defaults.set(newValue, forKey: "audioAppID") }
    }

    // Apps the user has picked or clipped before, newest first, so they can be
    // chosen again after they quit.
    var rememberedApps: [Library.Source] {
        get {
            let pairs = defaults.array(forKey: "rememberedApps") as? [[String]] ?? []
            return pairs.compactMap { $0.count == 2 ? Library.Source(bundleID: $0[0], name: $0[1]) : nil }
        }
        set { defaults.set(newValue.map { [$0.bundleID, $0.name] }, forKey: "rememberedApps") }
    }

    func remember(_ app: Library.Source) {
        guard !app.bundleID.isEmpty, app.bundleID != Bundle.main.bundleIdentifier else { return }
        var apps = rememberedApps.filter { $0.bundleID != app.bundleID }
        apps.insert(app, at: 0)
        rememberedApps = Array(apps.prefix(40))
    }

    func forget(_ bundleID: String) {
        rememberedApps = rememberedApps.filter { $0.bundleID != bundleID }
        autoClipApps.remove(bundleID)
    }

    var autoClipApps: Set<String> {
        get { Set(defaults.stringArray(forKey: "autoClipApps") ?? []) }
        set { defaults.set(Array(newValue).sorted(), forKey: "autoClipApps") }
    }

    var discordLimit: DiscordLimit {
        get { defaults.object(forKey: "discordLimitMB").flatMap { $0 as? Int }.flatMap(DiscordLimit.init(rawValue:)) ?? .free }
        set { defaults.set(newValue.rawValue, forKey: "discordLimitMB") }
    }

    var detectsHighlights: Bool {
        get { defaults.object(forKey: "detectsHighlights") as? Bool ?? true }
        set { defaults.set(newValue, forKey: "detectsHighlights") }
    }

    var autoSavesHighlights: Bool {
        get { defaults.bool(forKey: "autoSavesHighlights") }
        set { defaults.set(newValue, forKey: "autoSavesHighlights") }
    }

    var startsBufferOnLaunch: Bool {
        get { defaults.object(forKey: "startsBufferOnLaunch") as? Bool ?? true }
        set { defaults.set(newValue, forKey: "startsBufferOnLaunch") }
    }

    // Clips saved under the app's earlier names live in ~/Movies/Ember or
    // ~/Movies/Phoenix; bring them across unless the user picked their own folder.
    func migrateDefaultFolder() {
        guard defaults.string(forKey: "saveFolder") == nil else { return }
        let movies = FileManager.default.urls(for: .moviesDirectory, in: .userDomainMask)[0]
        let fileManager = FileManager.default
        guard !fileManager.fileExists(atPath: saveFolder.path),
              let old = ["Ember", "Phoenix"]
                .map({ movies.appendingPathComponent($0, isDirectory: true) })
                .first(where: { fileManager.fileExists(atPath: $0.path) }) else { return }
        try? fileManager.moveItem(at: old, to: saveFolder)
    }

    func ensureSaveFolder() throws -> URL {
        let folder = saveFolder
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }
}

enum Keychain {
    private static let service = "app.phoenixclips.PhoenixRecording"

    static func read(_ account: String) -> String? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
        ]
        var result: AnyObject?
        guard SecItemCopyMatching(query as CFDictionary, &result) == errSecSuccess,
              let data = result as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    static func write(_ value: String, for account: String) {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        SecItemDelete(query as CFDictionary)
        guard !value.isEmpty else { return }

        var item = query
        item[kSecValueData as String] = Data(value.utf8)
        SecItemAdd(item as CFDictionary, nil)
    }
}
