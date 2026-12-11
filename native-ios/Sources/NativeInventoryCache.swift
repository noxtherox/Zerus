import CryptoKit
import Foundation

struct NativeInventoryEntry {
    let path: String
    let modified: Date
    let created: Date?
    /// Inode change time. The kernel updates it on every write, replace and
    /// rename; user space cannot set it back.
    let changed: Date?
    let size: Int?
}

/// Note text from the last coordinated read, keyed by vault root and exact path
/// bytes. An entry is reused only while modification time, change time and size
/// are all unchanged; any write, replacement or download changes the change
/// time. Writes never trust this cache: transactions re-read and compare the
/// bytes on disk before replacing a file. A full fresh read happens at least
/// every two minutes. Shared by the iOS and Mac inventories.
///
/// On iOS the cache is also saved in the app's Caches directory, so a cold
/// launch re-reads only the notes whose stamps changed since the last run
/// instead of every note in the vault. The first full read then happens in the
/// background, from the periodic refresh, once the vault is already visible.
final class NativeInventoryCache: @unchecked Sendable {
    struct Stamp: Equatable { let modified: Date; let changed: Date; let size: Int }
    private struct Vault { var notes: [Data: (stamp: Stamp, path: String, content: String)] = [:]; var lastFull = Date.distantPast }
    static let shared = NativeInventoryCache(directory: persistentDirectory)
    static let fullReadInterval: TimeInterval = 120
    /// Larger vaults stay memory-only rather than writing their text again on every change.
    static let persistentLimit = 64 << 20
    private let lock = NSLock()
    private var vaults: [String: Vault] = [:]
    private var attempted: Set<String> = []
    private let directory: URL?
    private let writer = DispatchQueue(label: "zerus.inventory-cache", qos: .utility)

    #if os(macOS)
    static let persistentDirectory: URL? = nil
    #else
    static let persistentDirectory: URL? = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first?.appendingPathComponent("ZerusInventory", isDirectory: true)
    #endif

    init(directory: URL? = nil) { self.directory = directory }

    /// Cached text for `entry`, or nil when it must be read again.
    func content(root: String, entry: NativeInventoryEntry, now: Date) -> String? {
        guard let stamp = Self.stamp(entry) else { return nil }
        lock.lock(); defer { lock.unlock() }
        guard let vault = vaults[root], now.timeIntervalSince(vault.lastFull) < Self.fullReadInterval,
              let cached = vault.notes[Data(entry.path.utf8)], cached.stamp == stamp, cached.path.utf8.elementsEqual(entry.path.utf8) else { return nil }
        return cached.content
    }
    /// True when the cache holds a fresh entry matching `stamp` and exact UTF-8 `expected` bytes.
    func matches(root: String, path: String, modified: Date, changed: Date, size: Int, expected: Data, now: Date) -> Bool {
        let stamp = Stamp(modified: modified, changed: changed, size: size)
        let key = Data(path.utf8)
        lock.lock(); defer { lock.unlock() }
        guard let vault = vaults[root], now.timeIntervalSince(vault.lastFull) < Self.fullReadInterval,
              let cached = vault.notes[key], cached.stamp == stamp,
              cached.path.utf8.elementsEqual(path.utf8),
              cached.content.utf8.elementsEqual(expected) else { return false }
        return true
    }
    /// Incrementally updates a warm vault entry after targeted file mutations
    /// without re-scanning or re-comparing every unchanged note.
    func applyMutations(root: String, updated: [(entry: NativeInventoryEntry, content: String)], removed: [String]) {
        guard !updated.isEmpty || !removed.isEmpty else { return }
        lock.lock(); defer { lock.unlock() }
        guard var vault = vaults[root] else { return }
        var changed = false
        for path in removed {
            if vault.notes.removeValue(forKey: Data(path.utf8)) != nil { changed = true }
        }
        for item in updated {
            let key = Data(item.entry.path.utf8)
            if let stamp = Self.stamp(item.entry) {
                vault.notes[key] = (stamp, item.entry.path, item.content)
                changed = true
            } else if vault.notes.removeValue(forKey: key) != nil {
                changed = true
            }
        }
        guard changed else { return }
        vaults[root] = vault
        persist(root: root, notes: vault.notes)
    }
    func needsFullRead(root: String, now: Date) -> Bool {
        restorePersisted(root: root, now: now)
        lock.lock(); defer { lock.unlock() }
        return vaults[root].map { now.timeIntervalSince($0.lastFull) >= Self.fullReadInterval } ?? true
    }
    /// Replace the vault's entries with this inventory. Notes absent from it are dropped.
    func store(root: String, entries: [NativeInventoryEntry], notes: [NoteDocument], full: Bool, now: Date) {
        var values: [Data: (stamp: Stamp, path: String, content: String)] = [:]
        values.reserveCapacity(entries.count)
        for (entry, note) in zip(entries, notes) {
            guard let stamp = Self.stamp(entry) else { continue }
            values[Data(entry.path.utf8)] = (stamp, entry.path, note.content)
        }
        lock.lock(); defer { lock.unlock() }
        var vault = vaults[root] ?? Vault()
        let changed = vault.notes.count != values.count || values.contains { key, value in
            guard let old = vault.notes[key] else { return true }
            return old.stamp != value.stamp || old.content != value.content
        }
        vault.notes = values
        if full { vault.lastFull = now }
        vaults[root] = vault
        if changed { persist(root: root, notes: values) }
    }
    func reset() { lock.lock(); vaults = [:]; attempted = []; lock.unlock() }
    /// Delete the saved copy for a vault that is no longer registered.
    func forget(_ url: URL) {
        let keys = Set([url.standardizedFileURL.path, url.resolvingSymlinksInPath().standardizedFileURL.path])
        lock.lock()
        for key in keys { vaults[key] = nil; attempted.remove(key) }
        lock.unlock()
        guard let directory else { return }
        writer.async { for key in keys { try? FileManager.default.removeItem(at: Self.file(directory, root: key)) } }
    }
    /// Wait for queued disk writes; used by tests.
    func drain() { writer.sync {} }

    private static func stamp(_ entry: NativeInventoryEntry) -> Stamp? {
        guard let changed = entry.changed, let size = entry.size else { return nil }
        return .init(modified: entry.modified, changed: changed, size: size)
    }

    // MARK: Persistence

    private struct Saved: Codable {
        struct Note: Codable { let path: Data; let modified: Date; let changed: Date; let size: Int; let content: Data }
        static let currentVersion = 1
        let version: Int
        let root: Data
        let notes: [Note]
    }
    private static func file(_ directory: URL, root: String) -> URL {
        let digest = SHA256.hash(data: Data(root.utf8)).map { String(format: "%02x", $0) }.joined()
        return directory.appendingPathComponent(digest).appendingPathExtension("plist")
    }
    /// Load the saved copy once per vault per process. It is trusted exactly
    /// like the in-memory cache: only entries whose stamps still match are reused.
    private func restorePersisted(root: String, now: Date) {
        guard let directory else { return }
        lock.lock()
        guard vaults[root] == nil, !attempted.contains(root) else { lock.unlock(); return }
        attempted.insert(root)
        lock.unlock()
        guard let bytes = try? Data(contentsOf: Self.file(directory, root: root)),
              let saved = try? PropertyListDecoder().decode(Saved.self, from: bytes),
              saved.version == Saved.currentVersion, saved.root == Data(root.utf8) else { return }
        var notes: [Data: (stamp: Stamp, path: String, content: String)] = [:]
        notes.reserveCapacity(saved.notes.count)
        for note in saved.notes {
            // Lossless: both values were written from these strings' UTF-8 bytes.
            notes[note.path] = (.init(modified: note.modified, changed: note.changed, size: note.size), String(decoding: note.path, as: UTF8.self), String(decoding: note.content, as: UTF8.self))
        }
        lock.lock(); defer { lock.unlock() }
        guard vaults[root] == nil else { return }
        vaults[root] = Vault(notes: notes, lastFull: now)
    }
    /// Called with `lock` held; the encode and write run on the serial writer
    /// queue, so saved copies land in the order the inventories were stored.
    private func persist(root: String, notes: [Data: (stamp: Stamp, path: String, content: String)]) {
        guard let directory else { return }
        writer.async {
            let file = Self.file(directory, root: root)
            var total = 0
            var records: [Saved.Note] = []
            records.reserveCapacity(notes.count)
            for (key, value) in notes {
                let content = Data(value.content.utf8)
                total += content.count + key.count
                guard total <= Self.persistentLimit else { try? FileManager.default.removeItem(at: file); return }
                records.append(.init(path: key, modified: value.stamp.modified, changed: value.stamp.changed, size: value.stamp.size, content: content))
            }
            let encoder = PropertyListEncoder(); encoder.outputFormat = .binary
            guard let bytes = try? encoder.encode(Saved(version: Saved.currentVersion, root: Data(root.utf8), notes: records)) else { return }
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
                #if os(macOS)
                try bytes.write(to: file, options: .atomic)
                #else
                try bytes.write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
                #endif
            } catch { try? FileManager.default.removeItem(at: file) }
        }
    }
}
