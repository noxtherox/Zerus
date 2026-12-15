import Foundation

/// Removes every link to one attachment from Markdown source: inline links and
/// images (`[a](x)`, `![a](x)`), reference definitions and HTML tags. A line
/// left blank by the removal is dropped too; other text keeps its bytes.
enum MacAttachmentText {
    static func removing(_ reference: String, from source: String) -> String {
        guard let links = try? MarkdownMoveLinks.links(in: source) else { return source }
        let text = source as NSString
        var spans: [NSRange] = []
        for link in links {
            if case .wiki = link.kind { continue }
            guard MarkdownMoveLinks.destinationURL(link.value)?.relativeString == reference else { continue }
            let span: NSRange?
            switch link.kind {
            case .html: span = htmlSpan(link.range, in: text)
            case .destination: span = inlineSpan(link.range, in: text) ?? definitionSpan(link.range, in: text)
            case .wiki: span = nil
            }
            if let span { spans.append(span) }
        }
        // A linked image (`[![a](x)](x)`) yields nested spans; keep the outer one.
        var merged: [NSRange] = []
        for span in spans.sorted(by: { $0.location < $1.location }) {
            if let last = merged.last, span.location < NSMaxRange(last) {
                merged[merged.count - 1] = NSUnionRange(last, span)
            } else { merged.append(span) }
        }
        let output = NSMutableString(string: source)
        for span in merged.reversed() {
            let line = output.lineRange(for: span)
            let before = NSRange(location: line.location, length: span.location - line.location)
            let after = NSRange(location: NSMaxRange(span), length: NSMaxRange(line) - NSMaxRange(span))
            let rest = output.substring(with: before) + output.substring(with: after)
            guard rest.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { output.deleteCharacters(in: span); continue }
            output.deleteCharacters(in: line)
            // Between two blank lines, drop one of them so paragraphs keep a single gap.
            guard line.location > 0, line.location < output.length else { continue }
            let previous = output.lineRange(for: NSRange(location: line.location - 1, length: 0))
            let next = output.lineRange(for: NSRange(location: line.location, length: 0))
            if blank(output.substring(with: previous)), blank(output.substring(with: next)) { output.deleteCharacters(in: next) }
        }
        return output as String
    }

    private static func blank(_ line: String) -> Bool { line.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    /// `[label](destination "title")`, with a leading `!` for images.
    private static func inlineSpan(_ destination: NSRange, in text: NSString) -> NSRange? {
        var start = destination.location - 1
        while start >= 0, [9, 32, 60].contains(text.character(at: start)) { start -= 1 } // whitespace, "<"
        guard start >= 1, text.character(at: start) == 40, text.character(at: start - 1) == 93 else { return nil } // "(" after "]"
        var open = start - 2, depth = 1
        while open >= 0 {
            let character = text.character(at: open)
            let escaped = open > 0 && text.character(at: open - 1) == 92
            if !escaped { if character == 93 { depth += 1 } else if character == 91 { depth -= 1; if depth == 0 { break } } }
            open -= 1
        }
        guard open >= 0 else { return nil }
        if open > 0, text.character(at: open - 1) == 33 { open -= 1 } // "!"
        var end = NSMaxRange(destination), quote: unichar?
        var parens = 0
        while end < text.length {
            let character = text.character(at: end)
            if let active = quote { if character == active { quote = nil } }
            else if character == 34 || character == 39 { quote = character }
            else if character == 40 { parens += 1 }
            else if character == 41 { if parens == 0 { break }; parens -= 1 }
            end += 1
        }
        guard end < text.length else { return nil }
        return NSRange(location: open, length: end + 1 - open)
    }

    /// `[id]: destination` occupies its whole line.
    private static func definitionSpan(_ destination: NSRange, in text: NSString) -> NSRange? {
        let line = text.lineRange(for: destination)
        let prefix = text.substring(with: NSRange(location: line.location, length: destination.location - line.location))
        guard prefix.range(of: #"^ {0,3}\[[^\]]+\]:\s*<?$"#, options: .regularExpression) != nil else { return nil }
        return line
    }

    /// The whole `<img …>` or `<a …>` tag holding the attribute.
    private static func htmlSpan(_ attribute: NSRange, in text: NSString) -> NSRange? {
        var open = attribute.location
        while open >= 0, text.character(at: open) != 60 { open -= 1 }
        var close = NSMaxRange(attribute)
        while close < text.length, text.character(at: close) != 62 { close += 1 }
        guard open >= 0, close < text.length else { return nil }
        // `<a href>` wraps its content up to `</a>`.
        let tag = text.substring(with: NSRange(location: open, length: close + 1 - open)).lowercased()
        if tag.hasPrefix("<a ") || tag.hasPrefix("<a\t") || tag.hasPrefix("<a\n") {
            let rest = NSRange(location: close + 1, length: text.length - close - 1)
            let end = text.range(of: "</a>", options: .caseInsensitive, range: rest)
            if end.location != NSNotFound { return NSRange(location: open, length: NSMaxRange(end) - open) }
        }
        return NSRange(location: open, length: close + 1 - open)
    }
}

/// An attachment chosen for removal, planned before anything is written.
struct MacAttachmentRemoval: Identifiable {
    let id = UUID()
    let workspaceID: UUID
    let notePath: String
    let reference: String
    let name: String
    let image: Bool
    /// The file's vault path, or nil when the link points to a missing file.
    let filePath: String?
    /// Other notes that link the same file; the file then stays in place.
    let sharedWith: [String]
    var message: String {
        var text = image
            ? "“\(name)” is removed from this note, including where the image is shown in the text."
            : "“\(name)” is removed from this note, including its link in the text."
        if filePath == nil { text += " The file itself is already missing from the vault." }
        else if sharedWith.isEmpty { text += " The file moves to the vault’s Trash." }
        else { text += " The file stays in the vault because " + (sharedWith.count == 1 ? "“\(sharedWith[0])” also uses it." : "\(sharedWith.count) other notes also use it.") }
        return text + " You can undo this afterwards."
    }
}

/// Puts back the note text and the trashed file of the last removal.
struct MacAttachmentUndo: Equatable {
    let workspaceID: UUID
    let notePath: String
    let name: String
    let before: String
    let after: String
    let filePath: String?
    let trashPath: String?
}

extension MacWorkspace {
    func prepareAttachmentRemoval(_ reference: String) async -> MacAttachmentRemoval? {
        guard !busy, let io, let path = selection else { return nil }
        // Resolve against the IO root so paths compare with what IO reads and moves.
        let root = io.root
        let origin = workspaceID
        guard await save(), origin == workspaceID, selection == path, let note = current else { return nil }
        let name = (URL(string: reference)?.lastPathComponent).flatMap { $0.isEmpty ? nil : $0 } ?? reference
        let image = ["png", "jpg", "jpeg", "gif", "heic", "webp", "svg", "tif", "tiff", "bmp"].contains((name as NSString).pathExtension.lowercased())
        let rootPath = root.standardizedFileURL.path + "/"
        func vaultPath(_ url: URL) -> String? {
            let full = url.standardizedFileURL.path
            return full.hasPrefix(rootPath) ? String(full.dropFirst(rootPath.count)) : nil
        }
        let file = (try? await io.resolveResource(reference, notePath: note.path)).flatMap(vaultPath)
        var shared: [String] = []
        if let file {
            let needle = (file as NSString).lastPathComponent
            let encoded = needle.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? needle
            for other in notes where other.path != note.path && !other.trashed && !other.path.hasPrefix(".zerus/") {
                // Cheap filter first: only notes naming the file can link it.
                guard other.content.contains(needle) || other.content.contains(encoded) else { continue }
                let uses = MarkdownResources.localReferences(in: other.parts.body).contains { value in
                    (try? VaultFiles.resourceCandidates(value, notePath: other.path, root: root))?.contains { vaultPath($0) == file } == true
                }
                if uses { shared.append(other.title) }
            }
        }
        guard origin == workspaceID, selection == path else { return nil }
        return MacAttachmentRemoval(workspaceID: origin, notePath: path, reference: reference, name: name, image: image, filePath: file, sharedWith: shared)
    }

    func commitAttachmentRemoval(_ removal: MacAttachmentRemoval) async {
        guard let io, removal.workspaceID == workspaceID, selection == removal.notePath else { issue = "The note changed. Remove the attachment again."; return }
        guard await save(), removal.workspaceID == workspaceID, let note = current, note.path == removal.notePath else { return }
        let body = MacAttachmentText.removing(removal.reference, from: note.parts.body)
        guard body != note.parts.body else { issue = "This attachment is no longer linked from the note."; return }
        let after = note.replacingBody(body)
        do {
            try await io.write(note.path, data: Data(after.utf8), expected: Data(note.content.utf8))
            var trashPath: String?
            if let file = removal.filePath, removal.sharedWith.isEmpty {
                do {
                    let bytes = try await io.read(file)
                    let target = try await io.availablePath(".trash/" + file)
                    try await io.move(file, to: target, expected: bytes)
                    trashPath = target
                } catch { issue = "The link was removed, but the file could not be moved to Trash: " + error.localizedDescription }
            }
            apply(try await io.scan()); await reloadCurrent()
            attachmentUndo = .init(workspaceID: removal.workspaceID, notePath: note.path, name: removal.name, before: note.content, after: after, filePath: removal.filePath, trashPath: trashPath)
            scheduleVersionHistoryRefresh()
        } catch { issue = error.localizedDescription }
    }

    func undoAttachmentRemoval() async {
        guard let undo = attachmentUndo, let io, undo.workspaceID == workspaceID, selection == undo.notePath else { attachmentUndo = nil; return }
        guard await save(), undo.workspaceID == workspaceID, selection == undo.notePath else { return }
        do {
            if let trash = undo.trashPath, let file = undo.filePath {
                let bytes = try await io.read(trash)
                // The note links the original name, so restore only to it.
                guard try await io.availablePath(file) == file else { throw VaultFailure(message: "Another file named “\(undo.name)” is now in its place. Restore the attachment from the vault’s Trash folder instead.") }
                try await io.move(trash, to: file, expected: bytes)
                // Leave no empty folder behind in the vault's Trash.
                let folder = (trash as NSString).deletingLastPathComponent
                if folder.hasPrefix(".trash/"), let url = try? await io.url(for: folder),
                   (try? FileManager.default.contentsOfDirectory(atPath: url.path))?.isEmpty == true { try? FileManager.default.removeItem(at: url) }
            }
            try await io.write(undo.notePath, data: Data(undo.before.utf8), expected: Data(undo.after.utf8))
            apply(try await io.scan()); await reloadCurrent()
            attachmentUndo = nil
            scheduleVersionHistoryRefresh()
        } catch { issue = error.localizedDescription }
    }
}
