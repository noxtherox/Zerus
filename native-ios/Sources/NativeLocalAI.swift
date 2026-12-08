import Foundation
import Observation
import ZerusLocalAI
import ZerusLocalAICore

// On-device AI shared by the native iOS and macOS apps (docs/local-ai-plan.md):
// model downloads, the per-vault search index, semantic search, the action
// runner and the Ask engine. Each app supplies only its UI. Everything runs
// locally; the only network use is the opt-in model download.

/// What the AI layer needs from an open vault.
@MainActor protocol LocalAIVaultSource: AnyObject {
    var root: URL? { get }
    /// Every note of the vault, trashed ones included (they are filtered out).
    var localAINotes: [NoteDocument] { get }
}

@MainActor @Observable final class NativeLocalAI {
    static let shared = NativeLocalAI()

    enum ModelState: Equatable {
        case notInstalled
        case partial
        case downloading(Double)
        case installed
    }

    struct IndexProgress: Equatable {
        var indexed = 0
        var total = 0
        var running = false
        var issue: String?
    }

    /// An edit or new-note request from Ask, picked up by its window or note screen.
    struct HandOff: Equatable {
        let id = UUID()
        let workspaceID: UUID
        let kind: LocalAIActionKind
        let instruction: String
        let path: String?
    }

    private(set) var states: [String: ModelState] = [:]
    private(set) var downloadIssue: String?
    private(set) var capabilities = LocalAICapabilities(semanticSearch: false, languageModel: false, limitation: nil)
    private(set) var index = IndexProgress()
    private(set) var diskUsage: Int64 = 0
    var handOff: HandOff?
    /// Off by default: downloads wait for Wi-Fi or Ethernet.
    var allowExpensiveNetwork = UserDefaults.standard.bool(forKey: "zerus.localAI.allowExpensiveNetwork") {
        didSet { UserDefaults.standard.set(allowExpensiveNetwork, forKey: "zerus.localAI.allowExpensiveNetwork") }
    }

    private let store: LocalAIModelStore?
    private let runtime: LocalAIRuntime?
    private let indexDirectory: URL?
    private var downloadTask: Task<Void, Never>?
    private var indexTask: Task<Void, Never>?
    private var indexes: [String: LocalAISearchIndex] = [:]
    private var idleUnload: Task<Void, Never>?

    private convenience init() {
        self.init(store: try? LocalAIModelStore.standard(), indexDirectory: nil)
    }

    /// Tests use a temporary model store and index folder.
    init(store: LocalAIModelStore?, indexDirectory: URL?) {
        self.store = store
        self.indexDirectory = indexDirectory
        runtime = store.map { LocalAIRuntime(store: $0) }
        refreshStates()
        Task { await refreshCapabilities() }
    }

    // MARK: Status

    var specs: [LocalAIModelSpec] { LocalAIModelSpec.all }
    var installed: Bool { specs.allSatisfy { states[$0.id] == .installed } }
    /// The embedding model alone (enough for semantic search on 4 GB iPhones).
    var searchModelInstalled: Bool { states[LocalAIModelSpec.embeddingGemma300M.id] == .installed }
    var downloading: Bool { downloadTask != nil }
    /// Semantic search is ready for the current vault.
    var searchReady: Bool { searchModelInstalled && capabilities.semanticSearch && index.total > 0 && index.indexed >= index.total }
    /// Ask, summaries and edits can run.
    var canGenerate: Bool { installed && capabilities.languageModel }
    /// Models this device can use (no language model below 6 GB).
    var usefulSpecs: [LocalAIModelSpec] {
        ProcessInfo.processInfo.physicalMemory >= LocalAIRuntime.languageModelMinimumMemory ? specs : [.embeddingGemma300M]
    }

    func refreshStates() {
        guard let store else { return }
        for spec in specs {
            if case .downloading = states[spec.id] { continue }
            switch store.state(of: spec) {
            case .installed: states[spec.id] = .installed
            case .partial: states[spec.id] = .partial
            case .notInstalled: states[spec.id] = .notInstalled
            }
        }
        diskUsage = store.diskUsage()
    }

    func refreshCapabilities() async {
        guard let runtime else { return }
        if searchModelInstalled { await runtime.ensureSelfTest() }
        capabilities = await runtime.capabilities()
    }

    /// Runs the MLX self-test now (before offering a download on iPhone).
    func checkDevice() async {
        guard let runtime else { return }
        await runtime.ensureSelfTest()
        capabilities = await runtime.capabilities()
    }

    // MARK: Downloads

    func download() {
        guard downloadTask == nil, let store else { return }
        downloadIssue = nil
        let policy: LocalAIModelDownloader.NetworkPolicy = allowExpensiveNetwork ? .anyNetwork : .wifiOnly
        let wanted = usefulSpecs
        downloadTask = Task { [weak self] in
            let downloader = LocalAIModelDownloader(store: store, policy: policy)
            do {
                for spec in wanted where store.state(of: spec) != .installed {
                    self?.states[spec.id] = .downloading(0)
                    try await downloader.install(spec) { progress in
                        Task { @MainActor in self?.states[spec.id] = .downloading(progress.fraction) }
                    }
                    self?.states[spec.id] = .installed
                }
            } catch is CancellationError {
            } catch let error as URLError where error.code == .notConnectedToInternet || error.networkUnavailableReason != nil {
                self?.downloadIssue = "No Wi-Fi connection. Connect to Wi-Fi, or allow downloads on other networks."
            } catch {
                self?.downloadIssue = error.localizedDescription
            }
            self?.downloadTask = nil
            self?.refreshStates()
            await self?.refreshCapabilities()
        }
    }

    func cancelDownload() {
        downloadTask?.cancel()
    }

    /// Removes the models and every vault index on this device.
    func deleteModels() async {
        cancelDownload()
        indexTask?.cancel()
        await runtime?.unloadAll()
        for index in indexes.values { try? await index.reset() }
        indexes = [:]
        try? store?.deleteAll()
        if let directory = indexDirectory ?? (try? LocalAISearchIndex.standardURL(vaultKey: "x").deletingLastPathComponent()) {
            try? FileManager.default.removeItem(at: directory)
        }
        index = IndexProgress()
        refreshStates()
        await refreshCapabilities()
    }

    /// Frees the language model (memory warnings, background).
    func releaseMemory() async {
        idleUnload?.cancel()
        await runtime?.unloadLanguageModel()
    }

    // MARK: Index

    private func vaultKey(_ root: URL) -> String {
        NativeHistory.hash(root.standardizedFileURL.resolvingSymlinksInPath().path)
    }

    private func searchIndex(for root: URL) throws -> LocalAISearchIndex {
        let key = vaultKey(root)
        if let existing = indexes[key] { return existing }
        let url = try indexDirectory.map { $0.appendingPathComponent(key + ".sqlite") } ?? LocalAISearchIndex.standardURL(vaultKey: key)
        let created = try LocalAISearchIndex(url: url, embeddingModelID: LocalAIModelSpec.embeddingGemma300M.id)
        indexes[key] = created
        return created
    }

    /// Hands the vault's notes to its index and embeds what changed.
    /// Called (debounced) whenever the vault's notes change.
    @discardableResult
    func sync(_ vault: LocalAIVaultSource) -> Task<Void, Never>? {
        guard let root = vault.root else { return nil }
        let notes = vault.localAINotes.filter { !$0.trashed }.map { LocalAINote(path: $0.path, content: $0.content) }
        indexTask?.cancel()
        let task = Task(priority: .utility) { [weak self] in
            guard let self else { return }
            do {
                let index = try self.searchIndex(for: root)
                await index.setNotes(notes)
                let status = await index.status()
                self.index = IndexProgress(indexed: status.indexedNotes, total: status.notes, running: false)
                guard self.searchModelInstalled, let runtime = self.runtime else { return }
                await self.refreshCapabilities()
                guard self.capabilities.semanticSearch, !status.isComplete else { return }
                self.index.running = true
                let embedder = try await runtime.embedder()
                try await index.update(embedder: embedder) { done, total in
                    Task { @MainActor in self.index.indexed = status.notes - total + done }
                }
                let final = await index.status()
                self.index = IndexProgress(indexed: final.indexedNotes, total: final.notes, running: false)
            } catch is CancellationError {
                self.index.running = false
            } catch {
                self.index.running = false
                self.index.issue = error.localizedDescription
            }
        }
        indexTask = task
        return task
    }

    /// Stops indexing (app leaving the foreground); written work is kept.
    func pauseIndexing() { indexTask?.cancel() }

    /// Waits for the current indexing pass (tests, background tasks).
    func waitForIndex() async { await indexTask?.value }

    func rebuildIndex(_ vault: LocalAIVaultSource) async {
        guard let root = vault.root, let index = try? searchIndex(for: root) else { return }
        indexTask?.cancel()
        try? await index.reset()
        sync(vault)
    }

    // MARK: Search and pipelines

    /// Semantic hits for search; empty unless the index is ready.
    func search(_ query: String, in vault: LocalAIVaultSource, limit: Int = 5) async -> [LocalAISearchHit] {
        guard searchReady, let root = vault.root, let runtime, let index = try? searchIndex(for: root) else { return [] }
        do {
            let embedder = try await runtime.embedder()
            return try await index.search(query, embedder: embedder, limit: limit)
        } catch { return [] }
    }

    /// Notes for Ask: best hits with their most relevant passages.
    func askSources(for query: String, in vault: LocalAIVaultSource, notes: Int = 4, passages: Int = 3) async throws -> [LocalAIAskSource] {
        guard let root = vault.root, let runtime else { return [] }
        let index = try searchIndex(for: root)
        let embedder: LocalAIEmbedding? = searchReady ? try await runtime.embedder() : nil
        let hits = try await index.search(query, embedder: embedder, limit: notes)
        var ids = Set<String>()
        var sources: [LocalAIAskSource] = []
        let notesByPath = Dictionary(vault.localAINotes.map { ($0.path, $0) }, uniquingKeysWith: { first, _ in first })
        for hit in hits {
            // Properties always go along (tags, status, dates…), then the best passages.
            let properties = notesByPath[hit.path].map { LocalAINote(path: $0.path, content: $0.content).properties } ?? ""
            let parts = try await index.passages(of: hit.path, for: query, embedder: embedder, limit: passages + 1)
                .filter { !$0.hasPrefix("Properties:\n") }.prefix(passages)
            var id = Self.slug(hit.title)
            var n = 2
            while !ids.insert(id).inserted { id = Self.slug(hit.title) + "-\(n)"; n += 1 }
            let header = "# \(hit.title)\n\n" + (properties.isEmpty ? "" : "Properties:\n\(properties)\n\n")
            sources.append(LocalAIAskSource(id: id, path: hit.path, content: header + parts.joined(separator: "\n…\n")))
        }
        return sources
    }

    /// Everything the assistant reads for one request.
    func snapshot(_ vault: LocalAIVaultSource, currentPath: String?) async throws -> LocalAIVaultSnapshot {
        guard let root = vault.root, let runtime else { throw VaultFailure(message: "Open a vault first.") }
        let index = try searchIndex(for: root)
        let notes = vault.localAINotes.filter { !$0.trashed }.map { LocalAINote(path: $0.path, content: $0.content) }
        await index.setNotes(notes)
        let embedder: LocalAIEmbedding? = searchReady ? try await runtime.embedder() : nil
        return LocalAIVaultSnapshot(notes: notes, index: index, embedder: embedder, currentPath: currentPath, linkText: { note in
            // Stable ids keep the link working after renames.
            if let id = LocalAIFrontmatter.scalar("zerus-id", in: note.content), !id.isEmpty { return "[[zerus:\(id)|\(note.title)]]" }
            return "[[\(note.title)]]"
        })
    }

    /// The top notes for a request (edit target confirmation).
    func candidates(for query: String, in vault: LocalAIVaultSource, limit: Int = 3) async -> [LocalAISearchHit] {
        guard let root = vault.root, let runtime, let index = try? searchIndex(for: root) else { return [] }
        let embedder: LocalAIEmbedding? = searchReady ? try? await runtime.embedder() : nil
        return (try? await index.search(query, embedder: embedder, limit: limit)) ?? []
    }

    func pipelines() async throws -> LocalAIPipelines {
        guard let runtime else { throw LocalAIRuntime.Failure.unsupportedDevice("On-device AI storage is unavailable.") }
        guard installed else { throw LocalAIRuntime.Failure.notInstalled(.qwen35_2B) }
        let model = try await runtime.languageModel()
        scheduleIdleUnload()
        return LocalAIPipelines(model: model)
    }

    /// Frees the language model's memory after idle minutes.
    private func scheduleIdleUnload() {
        idleUnload?.cancel()
        #if os(iOS)
        let idle: Duration = .seconds(120)
        #else
        let idle: Duration = .seconds(300)
        #endif
        idleUnload = Task { [runtime] in
            try? await Task.sleep(for: idle)
            guard !Task.isCancelled else { return }
            await runtime?.unloadLanguageModel()
        }
    }

    static func slug(_ title: String) -> String {
        let folded = title.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: nil)
        let words = folded.split { !$0.isLetter && !$0.isNumber }.prefix(4)
        return words.isEmpty ? "note" : words.joined(separator: "-")
    }
}

// MARK: - Actions on one note

enum LocalAIActionKind: String, Equatable, Sendable {
    case summarize, rewrite, append, edit, properties, create

    var title: String {
        switch self {
        case .summarize: "Summarize Note"
        case .rewrite: "Rewrite Selection"
        case .append: "Add to Note"
        case .edit: "Edit Note"
        case .properties: "Change Properties"
        case .create: "New Note"
        }
    }
    var prompt: String {
        switch self {
        case .rewrite: "How should the selection change?"
        case .append: "What should be added at the end?"
        case .edit: "What should change in this note?"
        case .properties: "Which properties should change?"
        case .create: "What should the new note contain?"
        case .summarize: ""
        }
    }
    var presets: [String] {
        switch self {
        case .rewrite: ["Fix spelling and grammar", "Make it shorter", "Make it clearer", "Turn into a bulleted list", "Translate to English"]
        case .append: ["Add a short summary", "Add a list of action items"]
        case .edit: ["Mark completed tasks as done", "Fix spelling and grammar"]
        case .properties: ["Add a tag for the main topic"]
        case .create, .summarize: []
        }
    }
    var icon: String {
        switch self {
        case .summarize: "text.alignleft"
        case .rewrite: "pencil.and.scribble"
        case .append: "text.append"
        case .edit: "wand.and.stars"
        case .properties: "tag"
        case .create: "square.and.pencil"
        }
    }
}

/// A proposal the user reviews before anything is written.
enum LocalAIActionOutcome {
    case summary(String)
    /// The note's new Markdown (editor body).
    case text(String)
    case properties([LocalAIPropertyOperation], before: [String: LocalAIPropertyValue])
    case newNote(title: String, body: String)
}

enum LocalAIActions {
    /// Checks a rewrite request before running the model.
    static func validateRewrite(selection: String?, in markdown: String) throws -> String {
        guard let selection, !selection.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw VaultFailure(message: "Select the text to rewrite first.")
        }
        guard markdown.components(separatedBy: selection).count == 2 else {
            throw VaultFailure(message: "The selection appears more than once or spans formatting the rewrite can't place. Select a passage within one section.")
        }
        return selection
    }

    /// Runs one action. `markdown` is the editor's text (body), `content` the
    /// whole note including frontmatter.
    @MainActor static func run(
        _ kind: LocalAIActionKind, markdown: String, content: String, selection: String?, instruction: String,
        reference: Bool, onSummary: (@Sendable (String) -> Void)? = nil
    ) async throws -> LocalAIActionOutcome {
        let pipelines = try await NativeLocalAI.shared.pipelines()
        switch kind {
        case .summarize:
            return .summary(try await pipelines.summarize(markdown, onText: onSummary))
        case .rewrite:
            let selection = try validateRewrite(selection: selection, in: markdown)
            var rewritten = try await pipelines.rewrite(selection: selection, in: content, instruction: instruction)
            if selection.hasSuffix("\n"), !rewritten.hasSuffix("\n") { rewritten += "\n" }
            return .text(markdown.replacingOccurrences(of: selection, with: rewritten))
        case .append:
            let addition = try await pipelines.append(to: content, instruction: instruction)
            return .text(LocalAIPipelines.appending(addition, to: markdown))
        case .edit:
            return .text(try await pipelines.edit(markdown, instruction: instruction).result)
        case .properties:
            let before = properties(content)
            let ops = try await pipelines.properties(before, instruction: instruction).filter { !$0.key.lowercased().hasPrefix("zerus-") }
            guard !ops.isEmpty else { throw LocalAIPipelineError.invalidOutput }
            return .properties(ops, before: before)
        case .create:
            let created = try await pipelines.create(instruction: instruction, reference: reference && !content.isEmpty ? content : nil)
            return .newNote(title: created.title, body: created.body)
        }
    }

    /// User-visible properties (Zerus-managed keys are hidden from the model).
    static func properties(_ content: String) -> [String: LocalAIPropertyValue] {
        var out: [String: LocalAIPropertyValue] = [:]
        for entry in NativeFrontmatter(content).entries where !entry.key.lowercased().hasPrefix("zerus-") {
            switch entry.value {
            case .list(let values): out[entry.key] = .list(values)
            case .some(let value): out[entry.key] = .text(value.display)
            case nil: break
            }
        }
        return out
    }

    /// `content` with the operations written into its frontmatter, typed by
    /// the vault's property definitions.
    static func applying(_ ops: [LocalAIPropertyOperation], to content: String, definitions: [NativePropertyDefinition]) throws -> String {
        let updated = LocalAIPipelines.applying(ops, to: properties(content))
        var text = content
        for key in Set(ops.map(\.key)) {
            let definition = definitions.first { $0.name.caseInsensitiveCompare(key) == .orderedSame }
            if definition?.type == .relation { throw VaultFailure(message: "Relations need their dedicated editor; \(key) was left unchanged.") }
            var value: NativePropertyValue?
            switch updated[key] {
            case nil: value = nil
            case .list(let list): value = .list(list)
            case .text(let s):
                switch definition?.type {
                case .checkbox?: value = .checkbox(["true", "yes", "1"].contains(s.lowercased()))
                case .number?: value = .number(s)
                default: value = definition?.type == .list ? .list([s]) : .text(s)
                }
            }
            if let value, let definition { try definition.validateValue(value) }
            text = try NativeFrontmatter(text).setting(key, value: value)
        }
        return text
    }

    /// A new note's body without a repeated "# Title" heading.
    static func bodyWithoutTitle(_ body: String, title: String) -> String {
        var text = body.trimmingCharacters(in: .newlines)
        if let first = text.split(separator: "\n", maxSplits: 1, omittingEmptySubsequences: false).first,
           first.hasPrefix("# "), first.dropFirst(2).trimmingCharacters(in: .whitespaces).caseInsensitiveCompare(title) == .orderedSame {
            text = String(text.dropFirst(first.count)).trimmingCharacters(in: .newlines)
        }
        return text
    }
}

// MARK: - Chat

/// What chat proposals need to write. Each app routes these through its own
/// coordinated saves.
@MainActor protocol LocalAIVaultWriter: LocalAIVaultSource {
    /// Replaces a note's whole text, refusing if it no longer equals `expected`.
    func writeLocalAINote(_ path: String, expected: String, content: String) async throws
    /// Creates a note in the default folder and returns its path.
    func createLocalAIChatNote(title: String, body: String) async throws -> String
    func localAIPropertyDefinitions(_ path: String) async -> [NativePropertyDefinition]
}

/// A change proposed in chat. Nothing is written until the user applies it.
struct LocalAIProposal: Identifiable, Equatable {
    enum Kind: Equatable {
        case change(LocalAINoteChange)
        case properties(path: String, title: String, ops: [LocalAIPropertyOperation], before: [String: LocalAIPropertyValue])
        case newNote(LocalAINewNote)
    }
    struct Written: Equatable {
        let path: String
        /// Text before and after the write (nil for a created note).
        let before: String?
        let after: String
    }
    enum State: Equatable { case pending, applied(Written), discarded, undone, failed(String) }

    let id = UUID()
    let kind: Kind
    var state: State = .pending
    /// Other likely target notes, when the assistant picked one.
    var alternatives: [LocalAISearchHit] = []

    var title: String {
        switch kind {
        case .change(let change):
            switch change.kind {
            case .link: "Add links to “\(change.title)”"
            case .append: "Add to “\(change.title)”"
            case .edit: "Edit “\(change.title)”"
            }
        case .properties(_, let title, _, _): "Change properties of “\(title)”"
        case .newNote(let note): "New note “\(note.title.isEmpty ? "Untitled" : note.title)”"
        }
    }
    var path: String? {
        switch kind {
        case .change(let change): change.path
        case .properties(let path, _, _, _): path
        case .newNote: nil
        }
    }
    var icon: String {
        switch kind {
        case .change(let change): change.kind == .link ? "link" : "pencil"
        case .properties: "tag"
        case .newNote: "square.and.pencil"
        }
    }
}

/// One assistant reply: Markdown for the transcript (links use
/// `LocalAIChat.link`) plus the proposals to review.
struct LocalAIChatReply {
    var markdown: String
    var proposals: [LocalAIProposal]
}

enum LocalAIChat {
    static let scheme = "zerus-local-note"

    static func link(_ path: String) -> String {
        var components = URLComponents()
        components.scheme = scheme
        components.host = "open"
        components.queryItems = [URLQueryItem(name: "path", value: path)]
        return components.url?.absoluteString ?? ""
    }

    static func path(from url: URL) -> String? {
        guard url.scheme == scheme else { return nil }
        return URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first(where: { $0.name == "path" })?.value
    }

    static func escape(_ title: String) -> String {
        title.replacingOccurrences(of: "[", with: "(").replacingOccurrences(of: "]", with: ")")
    }

    static func noteLink(_ title: String, _ path: String) -> String { "[\(escape(title))](\(link(path)))" }

    /// Plans and runs `text`. `history` holds earlier "Q/A" pairs; `currentPath`
    /// is the open note ("this note").
    @MainActor static func respond(
        _ text: String, history: [String], vault: LocalAIVaultSource, currentPath: String?,
        progress: @escaping @MainActor (String) -> Void
    ) async -> LocalAIChatReply {
        let ai = NativeLocalAI.shared
        do {
            let pipelines = try await ai.pipelines()
            let snapshot = try await ai.snapshot(vault, currentPath: currentPath)
            progress("Thinking…")
            let assistant = LocalAIAssistant(pipelines: pipelines)
            let steps = try await assistant.respond(text, history: history, in: snapshot) { step in
                let message = Self.progressMessage(step)
                Task { @MainActor in progress(message) }
            }
            try Task.checkCancellation()
            return reply(steps, snapshot: snapshot)
        } catch is CancellationError {
            return LocalAIChatReply(markdown: "Stopped.", proposals: [])
        } catch {
            return LocalAIChatReply(markdown: error.localizedDescription, proposals: [])
        }
    }

    static func progressMessage(_ step: LocalAIPlanStep) -> String {
        let note = step.note.isEmpty || step.note == "@new" ? "" : " “\(step.note)”"
        switch step.action {
        case .answer: return step.note.isEmpty ? "Searching your notes…" : "Reading\(note)…"
        case .summarize: return "Summarizing\(note)…"
        case .update: return "Preparing a change\(note.isEmpty ? "" : " to" + note)…"
        case .create: return "Writing a new note…"
        case .link: return "Finding notes to link…"
        }
    }

    /// Transcript text and proposals for a run. Consecutive changes to one
    /// note merge into one proposal; a new note keeps its final version.
    static func reply(_ steps: [LocalAIAssistantStep], snapshot: LocalAIVaultSnapshot) -> LocalAIChatReply {
        var lines: [String] = []
        var proposals: [LocalAIProposal] = []
        func title(_ path: String) -> String { snapshot.note(at: path)?.title ?? (path as NSString).deletingPathExtension }
        for step in steps {
            switch step.outcome {
            case .answer(let answer):
                var text = answer.answer
                if answer.found, !answer.verified { text += "\n\n_Check the cited notes: some quoted text wasn't found verbatim._" }
                if !answer.sources.isEmpty { text += "\n\nSources: " + answer.sources.map { noteLink(title($0), $0) }.joined(separator: " · ") }
                lines.append(text)
            case .summary(let summary, let path, let noteTitle):
                lines.append(summary + "\n\nSource: " + noteLink(noteTitle, path))
            case .change(let change):
                if let i = proposals.lastIndex(where: { $0.path == change.path }), case .change(let earlier) = proposals[i].kind {
                    let merged = LocalAINoteChange(path: change.path, title: change.title, kind: earlier.kind == change.kind ? change.kind : .edit,
                                                   before: earlier.before, after: change.after, linked: earlier.linked + change.linked)
                    proposals[i] = LocalAIProposal(kind: .change(merged), alternatives: proposals[i].alternatives)
                } else {
                    proposals.append(LocalAIProposal(kind: .change(change), alternatives: step.alternatives))
                }
                lines.append(change.kind == .link
                    ? "Links to \(change.linked.map { "**\($0)**" }.joined(separator: ", ")) can be added to \(noteLink(change.title, change.path))."
                    : "I prepared a change to \(noteLink(change.title, change.path)). Review it below.")
            case .properties(let path, let noteTitle, let ops, let before):
                proposals.append(LocalAIProposal(kind: .properties(path: path, title: noteTitle, ops: ops, before: before), alternatives: step.alternatives))
                lines.append("I prepared property changes for \(noteLink(noteTitle, path)).")
            case .newNote(let note):
                proposals.removeAll { if case .newNote = $0.kind { true } else { false } }
                proposals.append(LocalAIProposal(kind: .newNote(note)))
                if !lines.contains(where: { $0.hasPrefix("I drafted a new note") }) {
                    let from = note.sources.isEmpty ? "" : " from " + note.sources.map { noteLink(title($0), $0) }.joined(separator: ", ")
                    lines.append("I drafted a new note\(from). Review it below.")
                }
            case .unchanged(let message):
                lines.append(message)
            case .failed(let message):
                lines.append(steps.count > 1 ? "I couldn't finish “\(step.step.instruction.prefix(80))”: \(message)" : message)
            }
        }
        return LocalAIChatReply(markdown: lines.joined(separator: "\n\n"), proposals: proposals)
    }

    /// Writes a proposal; returns what was written (for Undo).
    @MainActor static func apply(_ proposal: LocalAIProposal, to vault: LocalAIVaultWriter) async throws -> LocalAIProposal.Written {
        switch proposal.kind {
        case .change(let change):
            try await vault.writeLocalAINote(change.path, expected: change.before, content: change.after)
            return .init(path: change.path, before: change.before, after: change.after)
        case .properties(let path, _, let ops, _):
            guard let note = vault.localAINotes.first(where: { $0.path == path && !$0.trashed }) else { throw VaultFailure(message: "That note is no longer in this vault.") }
            let after = try LocalAIActions.applying(ops, to: note.content, definitions: await vault.localAIPropertyDefinitions(path))
            try await vault.writeLocalAINote(path, expected: note.content, content: after)
            return .init(path: path, before: note.content, after: after)
        case .newNote(let note):
            let title = note.title.isEmpty ? "Untitled" : note.title
            let path = try await vault.createLocalAIChatNote(title: title, body: LocalAIActions.bodyWithoutTitle(note.body, title: title))
            return .init(path: path, before: nil, after: "")
        }
    }

    /// Restores the text before an applied change (refused if edited since).
    @MainActor static func undo(_ written: LocalAIProposal.Written, in vault: LocalAIVaultWriter) async throws {
        guard let before = written.before else { throw VaultFailure(message: "Move the new note to the trash to remove it.") }
        try await vault.writeLocalAINote(written.path, expected: written.after, content: before)
    }

    /// Earlier turns as "Q/A" pairs for follow-ups.
    static func history(_ turns: [(question: String, answer: String)]) -> [String] {
        turns.suffix(2).map { "Q: \($0.question)\nA: \(String($0.answer.prefix(600)))" }
    }

    /// Plain text of a transcript message (links reduced to their titles).
    static func plain(_ markdown: String) -> String {
        guard let attributed = try? AttributedString(markdown: markdown, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace)) else { return markdown }
        return String(attributed.characters)
    }
}

// MARK: - Saved conversations

/// One on-device conversation, saved on this device per vault (never in the vault).
struct LocalAIConversation: Identifiable, Codable, Equatable {
    struct Message: Identifiable, Codable, Equatable {
        var id = UUID()
        let role: String
        var content: String
        var date = Date()
    }
    var id = UUID()
    var messages: [Message] = []
    var created = Date()
    var modified = Date()

    var title: String {
        let first = messages.first { $0.role == "user" }?.content.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return first.isEmpty ? "New conversation" : String(first.prefix(80))
    }
}

/// Conversations of one vault in Application Support (on this device only).
@MainActor @Observable final class LocalAIConversationStore {
    private(set) var conversations: [LocalAIConversation] = []
    private(set) var issue: String?
    private let directory: URL?

    init(vaultRoot: URL?, base: URL? = nil) {
        guard let vaultRoot else { directory = nil; return }
        let key = NativeHistory.hash(vaultRoot.standardizedFileURL.resolvingSymlinksInPath().path)
        let support = base ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
        directory = support?.appendingPathComponent("Zerus/LocalAI/Conversations/\(key)", isDirectory: true)
        load()
    }

    func load() {
        guard let directory, let files = try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil) else { conversations = []; return }
        conversations = files.filter { $0.pathExtension == "json" }
            .compactMap { try? JSONDecoder().decode(LocalAIConversation.self, from: Data(contentsOf: $0)) }
            .filter { !$0.messages.isEmpty }
            .sorted { $0.modified > $1.modified }
    }

    func save(_ conversation: LocalAIConversation) {
        guard let directory, !conversation.messages.isEmpty else { return }
        var saved = conversation
        saved.modified = Date()
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            try JSONEncoder().encode(saved).write(to: directory.appendingPathComponent(saved.id.uuidString + ".json"), options: .atomic)
            conversations.removeAll { $0.id == saved.id }
            conversations.insert(saved, at: 0)
            issue = nil
        } catch { issue = "Could not save this conversation: \(error.localizedDescription)" }
    }

    func delete(_ conversation: LocalAIConversation) {
        guard let directory else { return }
        try? FileManager.default.removeItem(at: directory.appendingPathComponent(conversation.id.uuidString + ".json"))
        conversations.removeAll { $0.id == conversation.id }
    }

    func matching(_ query: String) -> [LocalAIConversation] {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return conversations }
        return conversations.filter { conversation in conversation.messages.contains { $0.content.localizedCaseInsensitiveContains(q) } }
    }
}

/// A live chat: the open conversation, its proposals and the running request.
/// Proposals live for the session; the transcript records what was applied.
@MainActor @Observable final class LocalAIChatSession {
    let store: LocalAIConversationStore
    private(set) var conversation = LocalAIConversation()
    /// Proposals by assistant message id.
    private(set) var proposals: [UUID: [LocalAIProposal]] = [:]
    private(set) var running = false
    private(set) var status = ""
    var draft = ""
    var error: String?
    private var work: Task<Void, Never>?

    init(store: LocalAIConversationStore) {
        self.store = store
    }

    func send(_ text: String, vault: LocalAIVaultSource, currentPath: String?) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, !running else { return }
        let history = LocalAIChat.history(turns())
        conversation.messages.append(.init(role: "user", content: text))
        let reply = LocalAIConversation.Message(role: "assistant", content: "")
        conversation.messages.append(reply)
        draft = ""
        error = nil
        running = true
        status = "Searching your notes…"
        work = Task {
            let result = await LocalAIChat.respond(text, history: history, vault: vault, currentPath: currentPath) { [weak self] message in
                self?.status = message
            }
            if let i = conversation.messages.firstIndex(where: { $0.id == reply.id }) {
                conversation.messages[i].content = Task.isCancelled ? "Stopped." : (result.markdown.isEmpty ? "No answer." : result.markdown)
            }
            if !Task.isCancelled, !result.proposals.isEmpty { proposals[reply.id] = result.proposals }
            running = false
            store.save(conversation)
        }
    }

    func stop() { work?.cancel() }

    func newConversation() {
        guard !running else { return }
        conversation = LocalAIConversation()
        proposals = [:]
        error = nil
    }

    func open(_ saved: LocalAIConversation) {
        guard !running else { return }
        conversation = saved
        proposals = [:]
        error = nil
    }

    func delete(_ saved: LocalAIConversation) {
        store.delete(saved)
        if saved.id == conversation.id { newConversation() }
    }

    /// Earlier question/answer pairs (plain text) for follow-ups.
    private func turns() -> [(question: String, answer: String)] {
        var out: [(String, String)] = []
        var question: String?
        for message in conversation.messages {
            if message.role == "user" { question = message.content }
            else if let q = question, !message.content.isEmpty { out.append((q, LocalAIChat.plain(message.content))); question = nil }
        }
        return out
    }

    func apply(_ proposal: LocalAIProposal, in message: UUID, vault: LocalAIVaultWriter) async {
        guard case .pending = proposal.state else { return }
        do {
            let written = try await LocalAIChat.apply(proposal, to: vault)
            update(proposal.id, in: message, state: .applied(written))
            record(in: message, "_Applied: \(proposal.title)_" + (proposal.path == nil ? " → " + LocalAIChat.noteLink(LocalAIChat.titleOfPath(written.path), written.path) : ""))
        } catch {
            update(proposal.id, in: message, state: .failed(error.localizedDescription))
        }
    }

    /// Applies every pending proposal of a reply in order (multi-step requests).
    func applyAll(in message: UUID, vault: LocalAIVaultWriter) async {
        for proposal in proposals[message] ?? [] {
            guard case .pending = proposal.state else { continue }
            await apply(proposal, in: message, vault: vault)
            if case .failed = proposals[message]?.first(where: { $0.id == proposal.id })?.state { break }
        }
    }

    func discard(_ proposal: LocalAIProposal, in message: UUID) {
        update(proposal.id, in: message, state: .discarded)
    }

    func undo(_ proposal: LocalAIProposal, in message: UUID, vault: LocalAIVaultWriter) async {
        guard case .applied(let written) = proposal.state else { return }
        do {
            try await LocalAIChat.undo(written, in: vault)
            update(proposal.id, in: message, state: .undone)
            record(in: message, "_Undone: \(proposal.title)_")
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func update(_ id: UUID, in message: UUID, state: LocalAIProposal.State) {
        guard let i = proposals[message]?.firstIndex(where: { $0.id == id }) else { return }
        proposals[message]?[i].state = state
    }

    private func record(in message: UUID, _ line: String) {
        guard let i = conversation.messages.firstIndex(where: { $0.id == message }) else { return }
        conversation.messages[i].content += "\n\n" + line
        store.save(conversation)
    }
}

extension LocalAIChat {
    static func titleOfPath(_ path: String) -> String {
        ((path as NSString).lastPathComponent as NSString).deletingPathExtension
    }
}
