import Foundation

/// JSONSerialization trims a leading U+FEFF from string values. Persisted note
/// text and patches must retain those scalars when converted to Foundation trees.
enum NativeJSON {
    private enum Value: Decodable {
        case object([String: Value]), array([Value]), text(String), bool(Bool), integer(Int64), unsigned(UInt64), number(Double), null
        init(from decoder: Decoder) throws {
            let container = try decoder.singleValueContainer()
            if container.decodeNil() { self = .null }
            else if let value = try? container.decode([String: Value].self) { self = .object(value) }
            else if let value = try? container.decode([Value].self) { self = .array(value) }
            else if let value = try? container.decode(String.self) { self = .text(value) }
            else if let value = try? container.decode(Bool.self) { self = .bool(value) }
            else if let value = try? container.decode(Int64.self) { self = .integer(value) }
            else if let value = try? container.decode(UInt64.self) { self = .unsigned(value) }
            else { self = .number(try container.decode(Double.self)) }
        }
        var object: Any {
            switch self {
            case .object(let value): value.mapValues(\.object)
            case .array(let value): value.map(\.object)
            case .text(let value): value
            case .bool(let value): NSNumber(value: value)
            case .integer(let value): NSNumber(value: value)
            case .unsigned(let value): NSNumber(value: value)
            case .number(let value): NSNumber(value: value)
            case .null: NSNull()
            }
        }
    }
    static func object(with bytes: Data) throws -> Any {
        // Bound recursion before entering Decodable on an actor's small stack.
        // Brackets inside strings (including escaped quotes) are ordinary text.
        var depth = 0, quoted = false, escaped = false
        for byte in bytes {
            if quoted {
                if escaped { escaped = false }
                else if byte == 92 { escaped = true }
                else if byte == 34 { quoted = false }
            } else if byte == 34 { quoted = true }
            else if byte == 123 || byte == 91 {
                depth += 1
                guard depth <= 64 else { throw VaultFailure(message: "JSON nesting exceeds the supported limit of 64 levels. The original file is preserved.") }
            } else if byte == 125 || byte == 93 { depth -= 1 }
        }
        return try JSONDecoder().decode(Value.self, from: bytes).object
    }
}

/// Keeps foreign YAML and Markdown bytes intact until the user changes them.
struct NoteDocument: Identifiable, Hashable, Sendable {
    /// Strict UTF-8 decoding that retains the original encoding prefix. Foundation
    /// removes a leading BOM, which would make byte comparisons and saves lossy.
    static func decodeUTF8(_ bytes: Data) -> String? {
        guard let text = String(data: bytes, encoding: .utf8) else { return nil }
        return bytes.starts(with: [0xef, 0xbb, 0xbf]) ? String(decoding: bytes, as: UTF8.self) : text
    }
    var path: String
    var content: String
    var modified: Date
    // Runtime provenance; never serialized into Markdown.
    var workspaceID: UUID? = nil
    var created: Date? = nil
    var id: String { path }
    var parts: (header: String, body: String) { Self.split(content) }
    var title: String {
        Self.cachedTitle(content) ?? URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent
    }
    /// Extracts the first top-level H1 heading outside fenced code blocks,
    /// supporting ATX (`# `) and Setext (`===`) headings across CRLF and Unicode newlines.
    static func extractHeadingTitle(from body: String) -> String? {
        let source = body as NSString
        var offset = 0
        var fence: (char: Character, count: Int)?
        var paragraphLines: [String] = []
        while offset < source.length {
            let newline = source.rangeOfCharacter(from: .newlines, range: NSRange(location: offset, length: source.length - offset))
            let end = newline.location == NSNotFound ? source.length : newline.location
            let line = source.substring(with: NSRange(location: offset, length: end - offset))
            var nextOffset = newline.location == NSNotFound ? source.length : NSMaxRange(newline)
            if newline.location != NSNotFound,
               source.character(at: newline.location) == 13,
               nextOffset < source.length,
               source.character(at: nextOffset) == 10 {
                nextOffset += 1
            }

            if let active = fence {
                if isClosingFence(line, char: active.char, count: active.count) { fence = nil }
                paragraphLines.removeAll(keepingCapacity: true)
                offset = nextOffset
                continue
            }
            if let opened = openingFence(line) {
                fence = opened
                paragraphLines.removeAll(keepingCapacity: true)
                offset = nextOffset
                continue
            }

            // Preserve Swift's grapheme-aware heading prefix and trimming.
            if line.hasPrefix("# ") {
                return String(line.dropFirst(2)).trimmingCharacters(in: .whitespaces)
            }
            if !paragraphLines.isEmpty, isSetextH1Underline(line) {
                return paragraphLines.map { $0.trimmingCharacters(in: .whitespaces) }.joined(separator: " ")
            }

            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.isEmpty || isBlockInterruptor(line) {
                paragraphLines.removeAll(keepingCapacity: true)
            } else {
                paragraphLines.append(line)
            }
            offset = nextOffset
        }
        return nil
    }
    private static func stripUpToThreeLeadingSpaces(_ line: String) -> Substring? {
        var index = line.startIndex, spaces = 0
        while index < line.endIndex, line[index] == " ", spaces < 3 {
            index = line.index(after: index); spaces += 1
        }
        guard index < line.endIndex, line[index] != " ", line[index] != "\t" else { return nil }
        return line[index...]
    }
    private static func openingFence(_ line: String) -> (char: Character, count: Int)? {
        guard let rest = stripUpToThreeLeadingSpaces(line), let marker = rest.first, marker == "`" || marker == "~" else { return nil }
        let count = rest.prefix(while: { $0 == marker }).count
        guard count >= 3 else { return nil }
        if marker == "`", rest.dropFirst(count).contains("`") { return nil }
        return (marker, count)
    }
    private static func isClosingFence(_ line: String, char: Character, count: Int) -> Bool {
        guard let rest = stripUpToThreeLeadingSpaces(line), rest.first == char else { return false }
        let run = rest.prefix(while: { $0 == char }).count
        guard run >= count else { return false }
        return rest.dropFirst(run).allSatisfy { $0 == " " || $0 == "\t" }
    }
    private static func isSetextH1Underline(_ line: String) -> Bool {
        guard let rest = stripUpToThreeLeadingSpaces(line), rest.first == "=" else { return false }
        let run = rest.prefix(while: { $0 == "=" }).count
        guard run >= 1 else { return false }
        return rest.dropFirst(run).allSatisfy { $0 == " " || $0 == "\t" }
    }
    private static func isBlockInterruptor(_ line: String) -> Bool {
        guard let rest = stripUpToThreeLeadingSpaces(line), let first = rest.first else { return true }
        if first == ">" || first == "#" { return true }
        if first == "-" || first == "*" || first == "_" {
            let stripped = rest.filter { $0 != " " && $0 != "\t" }
            if stripped.count >= 3 && stripped.allSatisfy({ $0 == first }) { return true }
            if (first == "-" || first == "*"), rest.count >= 2 {
                let second = rest[rest.index(after: rest.startIndex)]
                if second == " " || second == "\t" { return true }
            }
        }
        if first == "+", rest.count >= 2 {
            let second = rest[rest.index(after: rest.startIndex)]
            if second == " " || second == "\t" { return true }
        }
        if first.isASCII && first.isNumber {
            let digits = rest.prefix(while: { $0.isASCII && $0.isNumber })
            let afterDigits = rest.dropFirst(digits.count)
            if digits.count <= 9, let punct = afterDigits.first, punct == "." || punct == ")" {
                let afterPunct = afterDigits.dropFirst()
                if afterPunct.isEmpty || afterPunct.first == " " || afterPunct.first == "\t" { return true }
            }
        }
        return false
    }
    /// The parent folder path; empty for notes at the vault root
    /// (displayed through `NativeVaultRoot.label`).
    var folder: String {
        let logical = trashed ? String(path.dropFirst(7)) : path
        if logical.hasPrefix(".zerus/links/") { return "Saved links" }
        if logical.hasPrefix(".zerus/files/") { return "Files" }
        return (logical as NSString).deletingLastPathComponent
    }
    var pinned: Bool { property("zerus-pinned")?.lowercased() == "true" }
    var archived: Bool { property("zerus-archived")?.lowercased() == "true" }
    var trashed: Bool { path.hasPrefix(".trash/") }
    var stableID: String? { property("zerus-id") }
    var snippet: String {
        NativeMarkdownPreview.text(self)
    }

    func property(_ key: String) -> String? {
        guard let entry = Self.readFrontmatter(content).entry(key), let value = entry.value else { return nil }
        // Preserve the legacy accessor's raw list spelling. Typed editors use
        // NativeFrontmatter directly, while flags and stable IDs are scalars.
        if case .list = value {
            let line = (content as NSString).substring(with: entry.range).components(separatedBy: .newlines).first ?? ""
            return line.firstIndex(of: ":").map { String(line[line.index(after: $0)...]).trimmingCharacters(in: .whitespaces) }
        }
        return value.display
    }
    func replacingBody(_ body: String) -> String { parts.header + body }
    func setting(_ key: String, to value: String) throws -> String {
        let typed: NativePropertyValue = value == "true" || value == "false" ? .checkbox(value == "true") : .text(value)
        return try NativeFrontmatter(content).setting(key, value: typed)
    }
    // Titles, flags, identities and bodies are read many times per render;
    // parse each exact note text once (see NativeFrontmatterCache).
    private static func readFrontmatter(_ text: String) -> NativeFrontmatter { NativeFrontmatterCache.read(text) }
    private static func cachedTitle(_ text: String) -> String? { NativeFrontmatterCache.title(text) }
    static func split(_ text: String) -> (header: String, body: String) { NativeFrontmatterCache.parts(text) }
}

struct NativeFileDates: Sendable, Equatable { let modified: Date; let created: Date? }

struct VaultSnapshot: Sendable {
    var notes: [NoteDocument]
    var files: [String]
    var fileDates: [String: NativeFileDates] = [:]
    var folders: [String] = []
    var folderIcons: [String: String] = [:]
    var folderIssue: String?
    /// `.zerus/note-defaults.json`, read with every scan.
    var noteDefaultsBytes: Data?
    #if os(macOS)
    var macFolderIconBytes: Data?
    #endif
}

struct VaultFailure: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

/// Mutations and snapshots are serialized off the UI actor; preview reads can
/// wait independently while retaining the original security scope. Every mutation
/// checks original bytes inside the coordinated write, including outside edits.
private final class VaultFileAccess: @unchecked Sendable {
    let root: URL
    let scoped: Bool
    init(_ root: URL) { self.root = root; scoped = root.startAccessingSecurityScopedResource() }
    deinit { if scoped { root.stopAccessingSecurityScopedResource() } }
}

actor VaultFiles {
    private let access: VaultFileAccess
    let root: URL
    var writesSuspendedForRecovery = false
    var pendingExternalHistory: [String: NativePendingExternalHistory] = [:]
    var externalHistoryBootstrapped = false
    let historyOriginID: String = {
        let key = "zerus.native.historyOriginId.v1"
        if let value = UserDefaults.standard.string(forKey: key) { return value }
        let value = UUID().uuidString.lowercased(); UserDefaults.standard.set(value, forKey: key); return value
    }()
    init(root: URL) { self.root = root; access = VaultFileAccess(root) }

    func url(for path: String) throws -> URL {
        guard !path.isEmpty, !path.hasPrefix("/"), !path.contains("\\"),
              !path.split(separator: "/", omittingEmptySubsequences: false).contains(where: { $0 == ".." || $0 == "." || $0.isEmpty }) else {
            throw VaultFailure(message: "This path is outside the vault.")
        }
        let result = root.appendingPathComponent(path).standardizedFileURL
        _ = try Self.confinedPath(for: result, root: root)
        return result
    }

    nonisolated static func canonicalPath(_ url: URL) throws -> String {
        // Foundation does not reliably resolve an aliased parent when the full
        // descendant does not exist yet. Resolve the nearest existing ancestor
        // before appending missing components; retain the scoped URL for IO.
        var ancestor = url.standardizedFileURL
        var missing: [String] = []
        while !FileManager.default.fileExists(atPath: ancestor.path) {
            if (try? FileManager.default.destinationOfSymbolicLink(atPath: ancestor.path)) != nil {
                throw VaultFailure(message: "An unavailable link in the vault cannot be opened.")
            }
            let parent = ancestor.deletingLastPathComponent()
            guard parent.path != ancestor.path else { throw VaultFailure(message: "The vault location is unavailable.") }
            missing.append(ancestor.lastPathComponent)
            ancestor = parent
        }
        var resolved = ancestor.resolvingSymlinksInPath()
        for component in missing.reversed() { resolved.appendPathComponent(component) }
        return resolved.standardizedFileURL.path
    }

    nonisolated static func confinedPath(for location: URL, root: URL) throws -> String {
        try confinedPath(for: location, rootPath: canonicalPath(root))
    }

    nonisolated static func confinedPath(for location: URL, rootPath: String) throws -> String {
        let path = try canonicalPath(location)
        let prefix = rootPath == "/" ? "/" : rootPath + "/"
        guard path != rootPath, path.hasPrefix(prefix) else { throw VaultFailure(message: "Links outside the vault cannot be opened.") }
        return path
    }

    func resolveResource(_ reference: String, notePath: String) throws -> URL {
        try Self.resolveResource(reference, notePath: notePath, root: root)
    }
    nonisolated static func resourceCandidates(_ reference: String, notePath: String, root: URL) throws -> [URL] {
        guard let parsed = URL(string: reference), parsed.scheme == nil else { throw VaultFailure(message: "This file is not stored in the vault.") }
        // relativePath has already decoded percent escapes exactly once.
        let decoded = parsed.relativePath
        guard !decoded.isEmpty, !decoded.hasPrefix("/"), !decoded.contains("\\") else { throw VaultFailure(message: "This file is outside the vault.") }
        // Trashing a note preserves its logical folder and attachment base.
        let logical = notePath.hasPrefix(".trash/") ? String(notePath.dropFirst(7)) : notePath
        let note = root.appendingPathComponent(logical).standardizedFileURL
        _ = try confinedPath(for: note, root: root)
        let prefix = root.standardizedFileURL.path + "/"
        let relative = note.deletingLastPathComponent().appendingPathComponent(decoded).standardizedFileURL
        let absolute = root.appendingPathComponent(decoded).standardizedFileURL
        let candidates = decoded.hasPrefix("assets/") || decoded.hasPrefix(".zerus/") ? [absolute, relative] : [relative, absolute]
        var seen = Set<String>()
        return try candidates.filter { $0.path.hasPrefix(prefix) && seen.insert($0.path).inserted }.map {
            _ = try confinedPath(for: $0, root: root)
            return $0
        }
    }
    nonisolated static func resolveResource(_ reference: String, notePath: String, root: URL) throws -> URL {
        for candidate in try resourceCandidates(reference, notePath: notePath, root: root) where FileManager.default.fileExists(atPath: candidate.path) { return candidate }
        throw VaultFailure(message: "The linked file is unavailable in this vault.")
    }

    func read(_ path: String) throws -> Data {
        let location = try url(for: path)
        var coordinationError: NSError?
        var result: Result<Data, Error> = .failure(VaultFailure(message: "Could not read this file."))
        NSFileCoordinator().coordinate(readingItemAt: location, options: [], error: &coordinationError) { url in
            result = Result { try Data(contentsOf: url) }
        }
        if let coordinationError { throw coordinationError }
        return try result.get()
    }

    func resourceData(_ reference: String, notePath: String) throws -> Data {
        try Self.resourceBytes(reference, notePath: notePath, root: root)
    }

    /// Provider downloads may block a coordinated read. Inline previews use an
    /// independent reader so unrelated note/task writes can keep progressing.
    /// Retain the original security scope until even a canceled read finishes.
    func imagePreviewData(_ reference: String, notePath: String) async throws -> Data {
        let access = self.access, root = self.root
        let read = NativeCoordinatedRead<Data>()
        let bytes = try await read.value(timeout: 15) { operation in
            try withExtendedLifetime(access) { try Self.resourceBytes(reference, notePath: notePath, root: root, preview: operation) }
        }
        try Task.checkCancellation()
        return bytes
    }

    private nonisolated static func missingResource(_ error: Error) -> Bool {
        var value = error as NSError
        for _ in 0..<5 {
            if value.domain == NSCocoaErrorDomain, [NSFileNoSuchFileError, NSFileReadNoSuchFileError].contains(value.code) { return true }
            if value.domain == NSPOSIXErrorDomain, value.code == Int(POSIXErrorCode.ENOENT.rawValue) { return true }
            guard let underlying = value.userInfo[NSUnderlyingErrorKey] as? NSError, underlying !== value else { break }
            value = underlying
        }
        return false
    }

    private nonisolated static func resourceBytes(_ reference: String, notePath: String, root: URL, preview: NativeCoordinatedRead<Data>? = nil) throws -> Data {
        let limit = 50 * 1024 * 1024
        let tooLarge = VaultFailure(message: "This image is larger than the 50 MB inline-preview limit.")
        var missing: Error = VaultFailure(message: "The linked file is unavailable in this vault.")
        for location in try resourceCandidates(reference, notePath: notePath, root: root) {
            try Task.checkCancellation()
            do {
                // Let the provider materialize the preferred URL before reading
                // its metadata or bytes. A preview deadline covers that wait.
                try preview?.check()
                var coordinationError: NSError?
                var result: Result<Data, Error> = .failure(VaultFailure(message: "Could not read this image."))
                let coordinator = NSFileCoordinator()
                let coordinate = {
                    coordinator.coordinate(readingItemAt: location, options: [], error: &coordinationError) { actual in
                        result = Result {
                            try preview?.check()
                            try Task.checkCancellation()
                            _ = try confinedPath(for: actual, root: root)
                            let size = try actual.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
                            guard size <= limit else { throw tooLarge }
                            let file = try FileHandle(forReadingFrom: actual)
                            defer { try? file.close() }
                            var bytes = Data()
                            while bytes.count <= limit {
                                try preview?.check()
                                try Task.checkCancellation()
                                let part = try file.read(upToCount: min(1024 * 1024, limit + 1 - bytes.count)) ?? Data()
                                if part.isEmpty { break }
                                bytes.append(part)
                            }
                            guard bytes.count <= limit else { throw tooLarge }
                            return bytes
                        }
                    }
                }
                if let preview { try preview.coordinating(coordinator, coordinate) } else { coordinate() }
                try preview?.check()
                if let coordinationError { throw coordinationError }
                return try result.get()
            } catch {
                // An unavailable preferred item is not permission to show a
                // different folder's bytes after a size/access/provider error.
                guard missingResource(error) else { throw error }
                missing = error
            }
        }
        throw missing
    }

    func write(_ path: String, data: Data, expected: Data?) throws {
        guard !writesSuspendedForRecovery else { throw VaultFailure(message: "Review the interrupted change before saving. Your draft is kept on this device.") }
        if expected != nil || path.hasPrefix(".zerus/links/"), (path as NSString).pathExtension.lowercased() == "md", let text = NoteDocument.decodeUTF8(data), NoteDocument(path: path, content: text, modified: Date()).stableID != nil {
            try applyTransaction([.init(path: path, before: expected, after: data)])
            return
        }
        let location = try url(for: path)
        try FileManager.default.createDirectory(at: location.deletingLastPathComponent(), withIntermediateDirectories: true)
        var coordinationError: NSError?
        var result: Result<Void, Error> = .failure(VaultFailure(message: "Could not save this file."))
        NSFileCoordinator().coordinate(writingItemAt: location, options: .forReplacing, error: &coordinationError) { url in
            result = Result {
                let exists = FileManager.default.fileExists(atPath: url.path)
                let current = exists ? try Data(contentsOf: url) : nil
                guard current == expected else {
                    throw VaultFailure(message: "This file changed outside Zerus. Your draft is kept here. Share it to keep a separate copy, then reopen the note to load the latest version.")
                }
                #if os(macOS)
                try MacAtomicFileWrite.write(data, to: url)
                #else
                try data.write(to: url, options: .atomic)
                #endif
            }
        }
        if let coordinationError { throw coordinationError }
        try result.get()
    }

    /// The first vault path at or after `path` that has no file on disk:
    /// `Folder/Note.md`, then `Folder/Note 2.md`, `Folder/Note 3.md`, and so on.
    /// Used for Trash moves and restores, where an earlier note with the same
    /// name must not block the move. `move` still rejects a late collision.
    func availablePath(_ path: String) throws -> String {
        let directory = (path as NSString).deletingLastPathComponent
        let name = (path as NSString).lastPathComponent
        let ext = (name as NSString).pathExtension, stem = (name as NSString).deletingPathExtension
        for index in 1...10_000 {
            let file = index == 1 ? name : "\(stem) \(index)" + (ext.isEmpty ? "" : ".\(ext)")
            let candidate = directory.isEmpty ? file : directory + "/" + file
            if !FileManager.default.fileExists(atPath: try url(for: candidate).path) { return candidate }
        }
        throw VaultFailure(message: "Could not find a free name for this note.")
    }

    func move(_ path: String, to destination: String, expected: Data) throws {
        guard !writesSuspendedForRecovery else { throw VaultFailure(message: "Review the interrupted change before moving files.") }
        if path.hasPrefix(".zerus/links/") || destination.hasPrefix(".zerus/links/") {
            try applyTransaction([.init(path: destination, before: nil, after: expected), .init(path: path, before: expected, after: nil)])
            return
        }
        let source = try url(for: path), target = try url(for: destination)
        try FileManager.default.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        var coordinationError: NSError?
        var result: Result<Void, Error> = .failure(VaultFailure(message: "Could not move this note."))
        NSFileCoordinator().coordinate(writingItemAt: source, options: .forMoving, writingItemAt: target, options: [], error: &coordinationError) { from, to in
            result = Result {
                guard try Data(contentsOf: from) == expected else { throw VaultFailure(message: "The note changed outside Zerus. Refresh before moving it.") }
                guard !FileManager.default.fileExists(atPath: to.path) else { throw VaultFailure(message: "A note already exists at the destination.") }
                try FileManager.default.moveItem(at: from, to: to)
            }
        }
        if let coordinationError { throw coordinationError }
        try result.get()
    }

    nonisolated static func visibleHiddenDirectory(_ path: String) -> Bool {
        [".trash", ".zerus", ".zerus/links", ".zerus/files", ".trash/.zerus", ".trash/.zerus/links", ".trash/.zerus/files"].contains(path)
    }

    nonisolated static func isScannedNotePath(_ path: String) -> Bool {
        let components = path.split(separator: "/", omittingEmptySubsequences: false)
        guard let file = components.last, !file.isEmpty, !file.hasPrefix("."),
              (String(file) as NSString).pathExtension.lowercased() == "md" else { return false }
        var prefix = ""
        for part in components.dropLast() {
            let name = String(part)
            let parent = prefix
            prefix = prefix.isEmpty ? name : prefix + "/" + name
            let allowedHidden = visibleHiddenDirectory(prefix)
            if name.hasPrefix(".") && !allowedHidden { return false }
            if (parent == ".zerus" || parent == ".trash/.zerus") && !allowedHidden { return false }
        }
        return true
    }

    /// Incrementally patches a pre-transaction `VaultSnapshot` and warms
    /// `NativeInventoryCache` for the written `.md` files instead of rescanning
    /// the whole vault. Returns `nil` when non-note metadata/files changed.
    func patchedSnapshot(from base: VaultSnapshot, applying changes: [VaultFileChange]) throws -> VaultSnapshot? {
        let written = changes.filter { $0.before != $0.after }
        if written.isEmpty { return base }
        for change in written {
            if change.path == ".zerus/type-icons.json"
                || change.path == ".zerus/note-defaults.json"
                || change.path.hasPrefix(".zerus/native-folder-renames/")
                || change.path.hasPrefix(".zerus/native-folder-trash/")
                || change.path.hasPrefix(".zerus/native-folder-trash-pending/") {
                return nil
            }
            let isMarkdown = (change.path as NSString).pathExtension.lowercased() == "md"
            if !isMarkdown && !change.path.hasPrefix(".zerus/") && !change.path.hasPrefix(".trash/") { return nil }
        }
        var noteMap = Dictionary(uniqueKeysWithValues: base.notes.map { ($0.path, $0) })
        var folderSet = Set(base.folders)
        var cacheUpdated: [(entry: NativeInventoryEntry, content: String)] = []
        var cacheRemoved: [String] = []
        let keys: Set<URLResourceKey> = [.contentModificationDateKey, .creationDateKey, .attributeModificationDateKey, .fileSizeKey]
        for change in written where Self.isScannedNotePath(change.path) {
            if let data = change.after {
                guard let text = NoteDocument.decodeUTF8(data) else { return nil }
                let location = try url(for: change.path)
                let values = try location.resourceValues(forKeys: keys)
                let modified = values.contentModificationDate ?? Date()
                let created = values.creationDate
                noteMap[change.path] = NoteDocument(path: change.path, content: text, modified: modified, created: created)
                cacheUpdated.append((.init(path: change.path, modified: modified, created: created, changed: values.attributeModificationDate, size: values.fileSize), text))
                let parts = change.path.split(separator: "/").dropLast()
                if !parts.isEmpty {
                    for depth in 1...parts.count {
                        let dir = parts.prefix(depth).joined(separator: "/")
                        if !dir.hasPrefix("."), dir != "assets", !dir.hasPrefix("assets/") { folderSet.insert(dir) }
                    }
                }
            } else {
                noteMap.removeValue(forKey: change.path)
                cacheRemoved.append(change.path)
            }
        }
        NativeInventoryCache.shared.applyMutations(root: root.standardizedFileURL.path, updated: cacheUpdated, removed: cacheRemoved)
        #if os(macOS)
        return VaultSnapshot(notes: noteMap.values.sorted { $0.modified > $1.modified }, files: base.files, fileDates: base.fileDates, folders: folderSet.sorted(), folderIcons: base.folderIcons, folderIssue: base.folderIssue, noteDefaultsBytes: base.noteDefaultsBytes, macFolderIconBytes: base.macFolderIconBytes)
        #else
        return VaultSnapshot(notes: noteMap.values.sorted { $0.modified > $1.modified }, files: base.files, fileDates: base.fileDates, folders: folderSet.sorted(), folderIcons: base.folderIcons, folderIssue: base.folderIssue, noteDefaultsBytes: base.noteDefaultsBytes)
        #endif
    }

    /// Updates a single note's metadata in `snapshot` and `NativeInventoryCache`
    /// after an in-place attribute mutation (such as creation-date restoration).
    func refreshingNoteMetadata(in snapshot: VaultSnapshot, paths: [String]) -> VaultSnapshot {
        guard !paths.isEmpty else { return snapshot }
        let keys: Set<URLResourceKey> = [.contentModificationDateKey, .creationDateKey, .attributeModificationDateKey, .fileSizeKey]
        var notes = snapshot.notes
        var indexByPath = Dictionary(uniqueKeysWithValues: notes.enumerated().map { ($0.element.path, $0.offset) })
        var cacheUpdated: [(entry: NativeInventoryEntry, content: String)] = []
        var modifiedChanged = false
        for path in paths {
            guard let index = indexByPath[path],
                  let location = try? url(for: path),
                  let values = try? location.resourceValues(forKeys: keys) else { continue }
            let modified = values.contentModificationDate ?? notes[index].modified
            let created = values.creationDate
            if modified != notes[index].modified { modifiedChanged = true }
            notes[index].modified = modified
            notes[index].created = created
            cacheUpdated.append((.init(path: path, modified: modified, created: created, changed: values.attributeModificationDate, size: values.fileSize), notes[index].content))
        }
        NativeInventoryCache.shared.applyMutations(root: root.standardizedFileURL.path, updated: cacheUpdated, removed: [])
        if modifiedChanged { notes.sort { $0.modified > $1.modified } }
        #if os(macOS)
        return VaultSnapshot(notes: notes, files: snapshot.files, fileDates: snapshot.fileDates, folders: snapshot.folders, folderIcons: snapshot.folderIcons, folderIssue: snapshot.folderIssue, noteDefaultsBytes: snapshot.noteDefaultsBytes, macFolderIconBytes: snapshot.macFolderIconBytes)
        #else
        return VaultSnapshot(notes: notes, files: snapshot.files, fileDates: snapshot.fileDates, folders: snapshot.folders, folderIcons: snapshot.folderIcons, folderIssue: snapshot.folderIssue, noteDefaultsBytes: snapshot.noteDefaultsBytes)
        #endif
    }
    #if !os(macOS)
    /// Read each note that changed since the last inventory (every note on a
    /// full read) with a coordinated read; reuse unchanged text. See
    /// `NativeInventoryCache` for the reuse rule and its safety boundary.
    func readInventory(_ entries: [NativeInventoryEntry]) throws -> [NoteDocument] {
        let cache = NativeInventoryCache.shared, key = root.standardizedFileURL.path, now = Date()
        let full = cache.needsFullRead(root: key, now: now)
        var notes: [NoteDocument] = []
        notes.reserveCapacity(entries.count)
        for entry in entries {
            if !full, let content = cache.content(root: key, entry: entry, now: now) {
                notes.append(NoteDocument(path: entry.path, content: content, modified: entry.modified, created: entry.created)); continue
            }
            let bytes = try read(entry.path)
            guard let text = NoteDocument.decodeUTF8(bytes) else { throw VaultFailure(message: "\(entry.path) is not a UTF-8 Markdown file.") }
            notes.append(NoteDocument(path: entry.path, content: text, modified: entry.modified, created: entry.created))
        }
        cache.store(root: key, entries: entries, notes: notes, full: full, now: now)
        return notes
    }
    #endif
    func scan() throws -> VaultSnapshot {
        try recoverTransactions()
        var notes: [NoteDocument] = [], files: [String] = [], fileDates: [String: NativeFileDates] = [:], folders: [String] = []
        // Change time and size let the inventory reuse unchanged note text.
        let keys: [URLResourceKey] = [.isDirectoryKey, .isSymbolicLinkKey, .contentModificationDateKey, .creationDateKey, .attributeModificationDateKey, .fileSizeKey]
        var inventory: [NativeInventoryEntry] = []
        var directories = [""]
        while let directory = directories.popLast() {
            let parent = directory.isEmpty ? root : try url(for: directory)
            // Directory enumeration does not follow a symbolic-link root on
            // all providers. The selected root retains its security scope;
            // enumerate its resolved directory and keep note IO scoped above.
            let children = try FileManager.default.contentsOfDirectory(at: parent.resolvingSymlinksInPath(), includingPropertiesForKeys: keys)
            for location in children {
                let name = location.lastPathComponent
                let path = directory.isEmpty ? name : directory + "/" + name
                let values = try location.resourceValues(forKeys: Set(keys))
                if values.isSymbolicLink == true { continue }
                if values.isDirectory == true {
                    let allowedHidden = Self.visibleHiddenDirectory(path)
                    if name.hasPrefix(".") && !allowedHidden { continue }
                    if (directory == ".zerus" || directory == ".trash/.zerus") && !allowedHidden { continue }
                    directories.append(path)
                    if !path.hasPrefix("."), path != "assets", !path.hasPrefix("assets/") { folders.append(path) }
                    continue
                }
                if name.hasPrefix(".") { continue }
                if location.pathExtension.lowercased() == "md" {
                    inventory.append(.init(path: path, modified: values.contentModificationDate ?? .distantPast, created: values.creationDate, changed: values.attributeModificationDate, size: values.fileSize))
                } else if !path.hasPrefix(".zerus/") && !path.hasPrefix(".trash/") {
                    files.append(path); fileDates[path] = .init(modified: values.contentModificationDate ?? .distantPast, created: values.creationDate)
                }
            }
        }
        #if os(macOS)
        notes = try macReadInventory(inventory)
        #else
        notes = try readInventory(inventory)
        #endif
        #if os(macOS)
        var icons: [String: String] = [:], folderIssue: String?, iconBytes: Data?
        do { let snapshot = try folderIconSnapshot(); icons = snapshot.icons; iconBytes = snapshot.bytes }
        catch { folderIssue = "Folder icons could not be read. Their original file is preserved. " + error.localizedDescription }
        return VaultSnapshot(notes: notes.sorted { $0.modified > $1.modified }, files: files.sorted(), fileDates: fileDates, folders: folders.sorted(), folderIcons: icons, folderIssue: folderIssue, noteDefaultsBytes: noteDefaultsBytes(), macFolderIconBytes: iconBytes)
        #else
        var icons: [String: String] = [:], folderIssue: String?
        do { icons = try folderIconSnapshot().icons }
        catch { folderIssue = "Folder icons could not be read. Their original file is preserved. " + error.localizedDescription }
        return VaultSnapshot(notes: notes.sorted { $0.modified > $1.modified }, files: files.sorted(), fileDates: fileDates, folders: folders.sorted(), folderIcons: icons, folderIssue: folderIssue, noteDefaultsBytes: noteDefaultsBytes())
        #endif
    }
}
