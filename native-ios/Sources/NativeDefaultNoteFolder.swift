import Foundation

/// Notes stored directly in the vault folder. Internally the root is the empty
/// folder path; this is only its user-facing name. A real folder named “Inbox”
/// is an ordinary folder.
enum NativeVaultRoot {
    static let label = "Vault root"
    static func isRoot(_ folder: String) -> Bool { folder.isEmpty }
    /// The display name of a folder path, naming the root explicitly.
    static func label(_ folder: String) -> String { folder.isEmpty ? label : folder }
}

/// The vault-wide default folder for new notes, shared by every device through
/// `.zerus/note-defaults.json` (`{"version": 1, "defaultFolder": "Notes"}`).
///
/// The effective folder is resolved in this order:
/// 1. a valid `defaultFolder` in the vault file;
/// 2. this device's legacy per-vault preference (migrated into the file once);
/// 3. an existing top-level folder named “Inbox”, in any letter case, so older
///    vaults keep their folder;
/// 4. “Notes”.
enum NativeDefaultNoteFolder {
    static let path = ".zerus/note-defaults.json"
    static let fallback = "Notes"
    /// The only remaining use of the old name: earlier versions defaulted to it.
    static let legacyName = "Inbox"
    static let version = 1

    /// A vault-relative folder path, or nil when the value is unusable.
    static func validated(_ value: String) -> String? {
        let parts = value.split(separator: "/", omittingEmptySubsequences: false)
        guard !value.isEmpty, parts.count <= 8, value != "assets", !value.hasPrefix("assets/"),
              parts.allSatisfy({ part in
                  !part.isEmpty && !part.hasPrefix(".") && part.utf8.count <= 100 && !part.contains("\\") && !part.contains(":")
                  && !part.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) })
              }) else { return nil }
        return value
    }
    /// Validates typed input, trimming surrounding whitespace.
    static func clean(_ input: String) throws -> String {
        guard let value = validated(input.trimmingCharacters(in: .whitespacesAndNewlines)) else {
            throw VaultFailure(message: "Use a folder path such as Work/Projects, with up to eight folder names. Hidden folders, assets, empty names, colons and backslashes are unavailable.")
        }
        return value
    }
    /// The saved folder in the vault file, if the file and its value are valid.
    static func stored(_ bytes: Data?) -> String? {
        guard let bytes, let object = try? JSONSerialization.jsonObject(with: bytes) as? [String: Any],
              let value = object["defaultFolder"] as? String else { return nil }
        return validated(value)
    }
    /// Read-modify-write of the vault file. Unknown keys are preserved; a
    /// missing or unreadable file starts a new object. `nil` removes the value.
    static func updating(_ bytes: Data?, folder: String?) throws -> Data {
        var object: [String: Any] = [:]
        if let bytes, let decoded = try? JSONSerialization.jsonObject(with: bytes) as? [String: Any] { object = decoded }
        object["version"] = version
        if let folder {
            guard let valid = validated(folder) else { throw VaultFailure(message: "Choose an ordinary folder for new notes.") }
            object["defaultFolder"] = valid
        } else { object.removeValue(forKey: "defaultFolder") }
        return try JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
    }
    /// An existing top-level folder named Inbox, with its actual spelling.
    static func legacyFolder(in folders: [String]) -> String? {
        folders.filter { !$0.contains("/") && $0.caseInsensitiveCompare(legacyName) == .orderedSame }.sorted().first
    }
    /// A device preference saved before the vault file existed. Earlier
    /// versions saved “Inbox” to mean the default (the vault root on iPhone),
    /// so that value counts only when a folder with that name exists.
    static func legacyPreference(_ saved: String?, folders: [String]) -> String? {
        guard let saved, let value = validated(saved.trimmingCharacters(in: .whitespacesAndNewlines)) else { return nil }
        if value.caseInsensitiveCompare(legacyName) == .orderedSame { return folders.contains(value) ? value : nil }
        return value
    }
    static func resolve(stored: String?, legacy: String?, folders: [String]) -> String {
        stored ?? legacy ?? legacyFolder(in: folders) ?? fallback
    }
    /// The default after renaming or moving `source`, or nil when unaffected.
    static func remapped(_ current: String, from source: String, to destination: String) -> String? {
        guard current == source || current.hasPrefix(source + "/") else { return nil }
        return NativeFolderPath.remap(current, from: source, to: destination)
    }
    static func within(_ current: String, folder: String) -> Bool { current == folder || current.hasPrefix(folder + "/") }
}

extension VaultFiles {
    func noteDefaultsBytes() -> Data? { try? historyData(NativeDefaultNoteFolder.path) }
    /// Saves the vault-wide default folder (nil removes it) through a recorded
    /// transaction, returning the new file bytes.
    @discardableResult
    func setDefaultNoteFolder(_ folder: String?) throws -> Data? {
        let before = try historyData(NativeDefaultNoteFolder.path)
        if before == nil, folder == nil { return nil }
        if let folder, NativeDefaultNoteFolder.stored(before) == folder { return before }
        let after = try NativeDefaultNoteFolder.updating(before, folder: folder)
        guard after != before else { return before }
        try applyTransaction([.init(path: NativeDefaultNoteFolder.path, before: before, after: after)])
        return after
    }
    /// Writes a device's legacy preference into the vault file unless the
    /// file already has a valid value. Returns the file's resulting bytes.
    func migrateDefaultNoteFolder(_ legacy: String) throws -> Data? {
        let before = try historyData(NativeDefaultNoteFolder.path)
        if NativeDefaultNoteFolder.stored(before) != nil { return before }
        return try setDefaultNoteFolder(legacy)
    }
    /// Follows a renamed or moved folder (destination) or forgets a trashed one
    /// (nil) when it holds the effective default.
    func updateDefaultNoteFolder(effective: String, from source: String, to destination: String?) throws {
        guard NativeDefaultNoteFolder.within(effective, folder: source) else { return }
        if let destination {
            try setDefaultNoteFolder(NativeDefaultNoteFolder.remapped(effective, from: source, to: destination))
        } else if let stored = NativeDefaultNoteFolder.stored(try historyData(NativeDefaultNoteFolder.path)), NativeDefaultNoteFolder.within(stored, folder: source) {
            try setDefaultNoteFolder(nil)
        }
    }
}
