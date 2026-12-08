import Foundation

// The chat assistant on top of the fixed pipelines: one planner call turns a
// request into 1–3 steps (answer, summarize, update, create, link), each step
// runs a constrained pipeline, and a step's result feeds the next. There is
// no open-ended agent loop: a ≤2B model plans one short sequence up front.
// Every change is a proposal; the app shows it for review before writing.

public struct LocalAIPlanStep: Sendable, Equatable {
    public enum Action: String, Sendable, CaseIterable { case answer, summarize, update, create, link }
    public var action: Action
    /// The note the step works on, in the user's words ("" = none or search
    /// all notes, "this note" = the open note, "@new" = the note created by
    /// an earlier step).
    public var note: String
    public var instruction: String

    public init(action: Action, note: String, instruction: String) {
        self.action = action
        self.note = note
        self.instruction = instruction
    }
}

/// What the assistant reads: the vault's notes, its search index and the
/// open note. Built by the app for each request.
public struct LocalAIVaultSnapshot: Sendable {
    public let notes: [LocalAINote]
    public let index: LocalAISearchIndex
    public let embedder: LocalAIEmbedding?
    public let currentPath: String?
    /// Markdown for a link to a note (the apps use stable `zerus:` ids).
    public let linkText: @Sendable (LocalAINote) -> String
    /// Strings that mean `note` is already linked from a text.
    public let linkMarkers: @Sendable (LocalAINote) -> [String]

    public init(
        notes: [LocalAINote], index: LocalAISearchIndex, embedder: LocalAIEmbedding?, currentPath: String? = nil,
        linkText: @escaping @Sendable (LocalAINote) -> String = { "[[\($0.title)]]" },
        linkMarkers: @escaping @Sendable (LocalAINote) -> [String] = LocalAILinks.defaultMarkers
    ) {
        self.notes = notes
        self.index = index
        self.embedder = embedder
        self.currentPath = currentPath
        self.linkText = linkText
        self.linkMarkers = linkMarkers
    }

    public func note(at path: String) -> LocalAINote? { notes.first { $0.path == path } }
}

/// A proposed new version of an existing note.
public struct LocalAINoteChange: Sendable, Equatable {
    public enum Kind: String, Sendable { case edit, append, link }
    public let path: String
    public let title: String
    public let kind: Kind
    /// Whole note (frontmatter included) before and after.
    public let before: String
    public let after: String
    /// Titles of the notes a link step added.
    public let linked: [String]

    public init(path: String, title: String, kind: Kind, before: String, after: String, linked: [String]) {
        self.path = path
        self.title = title
        self.kind = kind
        self.before = before
        self.after = after
        self.linked = linked
    }
}

public struct LocalAINewNote: Sendable, Equatable {
    public var title: String
    public var body: String
    /// Paths of the notes it was written from.
    public var sources: [String]

    public init(title: String, body: String, sources: [String]) {
        self.title = title
        self.body = body
        self.sources = sources
    }
}

public enum LocalAIStepOutcome: Sendable {
    case answer(LocalAIAnswer)
    case summary(String, path: String, title: String)
    case change(LocalAINoteChange)
    case properties(path: String, title: String, ops: [LocalAIPropertyOperation], before: [String: LocalAIPropertyValue])
    case newNote(LocalAINewNote)
    /// Nothing to change (e.g. the links already exist).
    case unchanged(String)
    case failed(String)
}

public struct LocalAIAssistantStep: Sendable {
    public let step: LocalAIPlanStep
    public let outcome: LocalAIStepOutcome
    /// Other likely target notes (the UI offers them when the guess is wrong).
    public let alternatives: [LocalAISearchHit]
}

public struct LocalAIAssistant: Sendable {
    public let pipelines: LocalAIPipelines

    public init(pipelines: LocalAIPipelines) {
        self.pipelines = pipelines
    }

    // MARK: Plan

    /// Splits `request` into 1–3 steps. `history` holds earlier "Q/A" lines.
    public func plan(_ request: String, history: [String] = [], currentTitle: String? = nil) async throws -> [LocalAIPlanStep] {
        var user = ""
        if let currentTitle { user += "Open note: \(currentTitle)\n" }
        if !history.isEmpty { user += "Earlier in this conversation:\n\(history.suffix(4).joined(separator: "\n"))\n" }
        user += "Request: \(request)"
        let out = try await pipelines.json(system: LocalAIPrompts.plan, user: user, schema: LocalAISchemas.plan, maxTokens: 300)
        var steps: [LocalAIPlanStep] = (out["steps"] as? [[String: Any]] ?? []).compactMap { raw in
            guard let action = (raw["action"] as? String).flatMap(LocalAIPlanStep.Action.init(rawValue:)) else { return nil }
            let note = (raw["note"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let instruction = (raw["instruction"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            return LocalAIPlanStep(action: action, note: note, instruction: instruction.isEmpty ? request : instruction)
        }
        if steps.isEmpty { steps = [LocalAIPlanStep(action: .answer, note: "", instruction: request)] }
        steps = Array(steps.prefix(3))
        // "@new" only means something after a create step.
        var createdYet = false
        for i in steps.indices {
            if steps[i].note == "@new", !createdYet { steps[i].note = "" }
            if steps[i].action == .create { createdYet = true }
        }
        steps = try await checked(steps, request: request)
        // One step: the user's own words lose nothing in a paraphrase.
        if steps.count == 1 { steps[0].instruction = request }
        return steps
    }

    /// Small models misread intents; cheap language cues overrule clear mistakes.
    func checked(_ planned: [LocalAIPlanStep], request: String) async throws -> [LocalAIPlanStep] {
        var steps = planned
        let linking = Self.mentionsLinking(request)
        let creating = Self.mentionsCreating(request)
        // Links only when asked for.
        if !linking {
            for i in steps.indices where steps[i].action == .link { steps[i].action = .update }
        } else if !steps.contains(where: { $0.action == .link }) {
            let note = steps.first { !$0.note.isEmpty && $0.note != "@new" }?.note ?? ""
            return creating
                ? [LocalAIPlanStep(action: .create, note: "", instruction: request), LocalAIPlanStep(action: .link, note: "@new", instruction: note.isEmpty ? request : note)]
                : [LocalAIPlanStep(action: .link, note: note, instruction: request)]
        }
        // "Create a note…" makes a note, even when the planner chose to edit one.
        if creating, !steps.contains(where: { $0.action == .create }) {
            steps = [LocalAIPlanStep(action: .create, note: "", instruction: request)] + steps.filter { $0.action == .link }
        }
        // Reading a note before changing that same note adds nothing.
        steps = steps.enumerated().filter { index, step in
            guard step.action == .answer || step.action == .summarize, !step.note.isEmpty else { return true }
            let reference = LocalAIText.normalize(step.note)
            return !steps[(index + 1)...].contains { ($0.action == .update || $0.action == .link) && LocalAIText.normalize($0.note) == reference }
                || step.action == .summarize
        }.map(\.element)
        if steps.isEmpty { steps = [LocalAIPlanStep(action: .answer, note: "", instruction: request)] }
        let writes = steps.contains { $0.action == .update || $0.action == .create || $0.action == .link }
        if !writes, !request.trimmingCharacters(in: .whitespaces).hasSuffix("?"), Self.mentionsEditing(request) {
            // "Find X and add it to Y": keep the lookup, then change the named note.
            if steps.count == 1, steps[0].action == .answer, !steps[0].note.isEmpty, Self.titleScore(steps[0].note, request) > 0, request.contains(" ") {
                let target = steps[0].note
                steps = [LocalAIPlanStep(action: .answer, note: "", instruction: Self.firstClause(request)), LocalAIPlanStep(action: .update, note: target, instruction: request)]
                if Self.looksLikeLookupAndChange(request) { return steps }
                steps = [LocalAIPlanStep(action: .update, note: target, instruction: request)]
            } else if steps.count == 1 {
                steps[0].action = .update
            }
        }
        // A lone answer step for something that isn't a question: the
        // router (more reliable on short requests) gets a second opinion.
        if steps.count == 1, steps[0].action == .answer, !request.contains("?") {
            switch try await pipelines.route(request) {
            case .edit: steps[0].action = .update
            case .summarize: steps[0].action = .summarize
            case .ask: break
            }
        }
        return steps
    }

    // MARK: Run

    /// Plans and runs `request`. `progress` reports each step as it starts.
    public func respond(
        _ request: String, history: [String] = [], in vault: LocalAIVaultSnapshot,
        progress: (@Sendable (LocalAIPlanStep) -> Void)? = nil
    ) async throws -> [LocalAIAssistantStep] {
        let current = vault.currentPath.flatMap(vault.note(at:))
        let steps = try await plan(request, history: history, currentTitle: current?.title)
        return try await run(steps, request: request, history: history, in: vault, progress: progress)
    }

    public func run(
        _ steps: [LocalAIPlanStep], request: String, history: [String] = [], in vault: LocalAIVaultSnapshot,
        progress: (@Sendable (LocalAIPlanStep) -> Void)? = nil
    ) async throws -> [LocalAIAssistantStep] {
        var state = RunState(vault: vault, language: LocalAILanguage.detect(request), history: history)
        state.request = request
        var results: [LocalAIAssistantStep] = []
        for step in steps {
            try Task.checkCancellation()
            progress?(step)
            let result: LocalAIAssistantStep
            do {
                result = try await run(step, state: &state)
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                result = LocalAIAssistantStep(step: step, outcome: .failed(error.localizedDescription), alternatives: [])
            }
            results.append(result)
            // Later steps can't use a result that doesn't exist.
            if case .failed = result.outcome { break }
        }
        return results
    }

    /// Notes changed or created by earlier steps of the same request.
    struct RunState {
        let vault: LocalAIVaultSnapshot
        let language: String
        let history: [String]
        var request = ""
        /// Notes earlier steps read from (not targets for later changes).
        var used: Set<String> = []
        var overlay: [String: String] = [:]
        var created: LocalAINewNote?
        /// The previous step's result, passed to the next step.
        var carry: String?

        func content(_ note: LocalAINote) -> String { overlay[note.path] ?? note.content }
        func current(_ note: LocalAINote) -> LocalAINote { LocalAINote(path: note.path, content: content(note)) }
    }

    private func run(_ step: LocalAIPlanStep, state: inout RunState) async throws -> LocalAIAssistantStep {
        let vault = state.vault
        var instruction = step.instruction
        if let carry = state.carry, step.action != .answer || !step.note.isEmpty {
            instruction += "\n\nInformation from the previous step:\n\(carry)"
        }
        switch step.action {
        case .answer:
            let targets = step.note.isEmpty ? [] : try await resolve(step.note, in: vault, created: state.created)
            var question = step.instruction
            if !state.history.isEmpty { question = "Earlier in this conversation:\n\(state.history.suffix(4).joined(separator: "\n"))\n\nQuestion: \(question)" }
            if let carry = state.carry { question += "\n\nInformation from the previous step:\n\(carry)" }
            var answer: LocalAIAnswer?
            if let target = targets.first, let source = await source(for: state.current(target.note), query: step.instruction, index: vault) {
                answer = try await pipelines.ask(question, sources: [source], language: state.language)
            }
            // A named note without the answer, or no note: search the vault
            // (the open note goes first).
            if answer?.found != true {
                let retrieval = ([step.instruction] + state.history.suffix(2).map { String($0.prefix(300)) }).joined(separator: "\n")
                var sources = try await searchSources(for: retrieval, in: vault, state: state)
                if let current = vault.currentPath.flatMap(vault.note(at:)), !sources.contains(where: { $0.path == current.path }),
                   let open = await source(for: state.current(current), query: step.instruction, index: vault) {
                    sources.insert(open, at: 0)
                    sources = Array(sources.prefix(4))
                }
                if !sources.isEmpty {
                    answer = try await pipelines.ask(question, sources: sources, language: state.language)
                }
                // Not found although the question names a note: ask that note alone.
                if answer?.found == false, targets.isEmpty, let named = Self.namedNote(in: step.instruction, notes: vault.notes),
                   let source = await source(for: state.current(named), query: step.instruction, index: vault) {
                    let retry = try await pipelines.ask(question, sources: [source], language: state.language)
                    if retry.found { answer = retry }
                }
            }
            guard let answer else { return LocalAIAssistantStep(step: step, outcome: .failed("No notes to answer from yet."), alternatives: []) }
            state.carry = ([answer.answer] + answer.evidence).joined(separator: "\n")
            state.used.formUnion(answer.sources)
            return LocalAIAssistantStep(step: step, outcome: .answer(answer), alternatives: targets.dropFirst().map(\.hit))

        case .summarize:
            let targets = try await resolve(step.note.isEmpty ? step.instruction : step.note, in: vault, created: state.created, preferCurrent: true)
            guard let target = targets.first else { return LocalAIAssistantStep(step: step, outcome: .failed("No matching note to summarize."), alternatives: []) }
            let body = MarkdownParts.split(state.content(target.note)).body
            let summary = try await pipelines.summarize(body, language: state.language)
            state.carry = summary
            state.used.insert(target.note.path)
            return LocalAIAssistantStep(step: step, outcome: .summary(summary, path: target.note.path, title: target.note.title),
                                        alternatives: targets.dropFirst().map(\.hit))

        case .update:
            if step.note == "@new", var created = state.created {
                let edited = try await pipelines.edit(created.body, instruction: instruction).result
                created.body = edited
                state.created = created
                return LocalAIAssistantStep(step: step, outcome: .newNote(created), alternatives: [])
            }
            let targets = try await resolve(step.note.isEmpty ? step.instruction : step.note, in: vault, created: nil, preferCurrent: true,
                                            request: state.request, avoid: state.used)
            guard let target = targets.first else { return LocalAIAssistantStep(step: step, outcome: .failed("No matching note to change."), alternatives: []) }
            let alternatives = targets.dropFirst().map(\.hit)
            let note = state.current(target.note)
            let outcome = try await update(note, instruction: instruction, state: &state)
            return LocalAIAssistantStep(step: step, outcome: outcome, alternatives: alternatives)

        case .create:
            var references: [LocalAIAskSource] = []
            // A note named in the request is the source; then the planner's
            // note when it names one clearly; otherwise the best matches.
            if let named = Self.namedNote(in: Self.unquoted(step.instruction), notes: vault.notes),
               let s = await source(for: state.current(named), query: step.instruction, index: vault, maxCharacters: 5000, properties: false) {
                references = [s]
            } else if !step.note.isEmpty, step.note != "@new", let named = Self.titleMatches(step.note, in: vault.notes).first,
                      Self.titleScore(step.note, named.title) >= 0.5,
                      let s = await source(for: state.current(named), query: step.instruction, index: vault, maxCharacters: 5000, properties: false) {
                references = [s]
            }
            if references.isEmpty, state.carry == nil {
                references = try await searchSources(for: step.instruction, in: vault, state: state, notes: 3)
            }
            // "What's left": finished tasks would only be copied over.
            if Self.mentionsOpenItems(step.instruction) {
                references = references.map { source in
                    let open = source.content.components(separatedBy: "\n").filter { line in
                        let t = line.trimmingCharacters(in: .whitespaces)
                        return !(t.hasPrefix("- [x]") || t.hasPrefix("- [X]") || t.hasPrefix("* [x]"))
                    }.joined(separator: "\n")
                    return LocalAIAskSource(id: source.id, path: source.path, content: open)
                }
            }
            let created = try await pipelines.create(instruction: instruction, references: references, language: state.language)
            let note = LocalAINewNote(title: created.title, body: created.body, sources: references.map(\.path))
            state.created = note
            state.carry = "New note \"\(note.title)\":\n\(String(note.body.prefix(800)))"
            return LocalAIAssistantStep(step: step, outcome: .newNote(note), alternatives: [])

        case .link:
            return try await link(step, state: &state)
        }
    }

    // MARK: Update

    private func update(_ note: LocalAINote, instruction: String, state: inout RunState) async throws -> LocalAIStepOutcome {
        var instruction = instruction
        // "Add the X items to Y" without an earlier lookup: read X first.
        let named = Self.unquoted(instruction)
        if state.carry == nil, let reference = Self.namedNote(in: named, notes: state.vault.notes, excluding: note.path),
           let source = await source(for: state.current(reference), query: instruction, index: state.vault) {
            let facts = try await pipelines.ask(instruction, sources: [source], language: state.language)
            // Verbatim quotes, not the model's paraphrase (which may translate).
            if facts.found { instruction += "\n\nInformation from “\(reference.title)”:\n" + (facts.evidence.isEmpty ? [facts.answer] : facts.evidence).joined(separator: "\n") }
        }
        let kind = Self.looksLikeProperties(instruction) ? .properties : try await pipelines.updateKind(instruction, title: note.title)
        if kind == .properties {
            let before = LocalAIFrontmatter.properties(note.content)
            let ops = try await pipelines.properties(before, instruction: instruction).filter { !$0.key.lowercased().hasPrefix("zerus-") }
            guard !ops.isEmpty else { throw LocalAIPipelineError.invalidOutput }
            if let updated = try? LocalAIFrontmatter.applying(ops, to: note.content) { state.overlay[note.path] = updated }
            return .properties(path: note.path, title: note.title, ops: ops, before: before)
        }
        let body = MarkdownParts.split(note.content).body
        var newBody: String
        var changeKind = LocalAINoteChange.Kind.edit
        do {
            newBody = try await pipelines.edit(body, instruction: instruction).result
            // An addition keeps every existing line.
            if kind == .add, !Self.keepsLines(of: body, in: newBody) { throw LocalAIPipelineError.editNotApplicable("the edit removed existing lines") }
        } catch let error as LocalAIPipelineError {
            // Additions that can't be placed go at the end.
            guard kind == .add || Self.mentionsAdding(instruction) else { throw error }
            let addition = try await pipelines.append(to: note.content, instruction: instruction)
            newBody = LocalAIPipelines.appending(addition, to: body)
            changeKind = .append
        }
        let after = MarkdownParts.replacingBody(of: note.content, with: newBody)
        state.overlay[note.path] = after
        return .change(LocalAINoteChange(path: note.path, title: note.title, kind: changeKind, before: note.content, after: after, linked: []))
    }

    // MARK: Link

    private func link(_ step: LocalAIPlanStep, state: inout RunState) async throws -> LocalAIAssistantStep {
        let vault = state.vault
        let mentionsNew = step.instruction.contains("@new")
        // Links go into the new note when either side is the new note
        // (backlinks show the link in the other note too).
        if let created = state.created, step.note == "@new" || mentionsNew {
            let description = step.note == "@new" ? step.instruction : step.note
            let targets = try await linkTargets(description, excluding: [], in: vault, state: state,
                                                preferred: created.sources.compactMap(vault.note(at:)), context: created.title)
            var updated = created
            let notes = targets.filter { target in !vault.linkMarkers(target).contains { updated.body.contains($0) } }
            guard !notes.isEmpty else { return LocalAIAssistantStep(step: step, outcome: .unchanged("No matching notes to link."), alternatives: []) }
            updated.body = LocalAILinks.inserting(notes.map(vault.linkText), into: updated.body, language: state.language)
            state.created = updated
            state.carry = "Linked: " + notes.map(\.title).joined(separator: ", ")
            return LocalAIAssistantStep(step: step, outcome: .newNote(updated), alternatives: [])
        }
        let reference = !step.note.isEmpty ? step.note : (vault.currentPath != nil ? "this note" : step.instruction)
        let sources = try await resolve(reference, in: vault, created: nil, preferCurrent: true, request: state.request, avoid: state.used)
        guard let source = sources.first else { return LocalAIAssistantStep(step: step, outcome: .failed("No matching note to add links to."), alternatives: []) }
        let note = state.current(source.note)
        let description = step.instruction
        let targets = try await linkTargets(description, excluding: [note.path], in: vault, state: state, context: note.title)
        guard !targets.isEmpty else {
            return LocalAIAssistantStep(step: step, outcome: .unchanged("No notes match “\(description)”."), alternatives: sources.dropFirst().map(\.hit))
        }
        let body = MarkdownParts.split(note.content).body
        let missing = targets.filter { target in !vault.linkMarkers(target).contains { body.contains($0) } }
        guard !missing.isEmpty else {
            return LocalAIAssistantStep(step: step, outcome: .unchanged("\(note.title) already links to " + targets.map(\.title).joined(separator: ", ") + "."),
                                        alternatives: sources.dropFirst().map(\.hit))
        }
        let after = MarkdownParts.replacingBody(of: note.content, with: LocalAILinks.inserting(missing.map(vault.linkText), into: body, language: LocalAILanguage.detect(body)))
        state.overlay[note.path] = after
        state.carry = "Linked from \(note.title): " + missing.map(\.title).joined(separator: ", ")
        return LocalAIAssistantStep(
            step: step,
            outcome: .change(LocalAINoteChange(path: note.path, title: note.title, kind: .link, before: note.content, after: after, linked: missing.map(\.title))),
            alternatives: sources.dropFirst().map(\.hit))
    }

    /// Notes matching `description`: search candidates, then the model keeps
    /// the ones that fit.
    private func linkTargets(_ description: String, excluding: Set<String>, in vault: LocalAIVaultSnapshot, state: RunState,
                             preferred: [LocalAINote] = [], context: String = "") async throws -> [LocalAINote] {
        let query = description.components(separatedBy: "\n\nInformation from the previous step:").first ?? description
        var candidates: [LocalAINote] = preferred.filter { !excluding.contains($0.path) }
        for match in Self.titleMatches(query, in: vault.notes).prefix(4) where !excluding.contains(match.path) { candidates.append(match) }
        for hit in try await vault.index.search(query, embedder: vault.embedder, limit: 8) where !excluding.contains(hit.path) {
            if let note = vault.note(at: hit.path), !candidates.contains(where: { $0.path == note.path }) { candidates.append(note) }
        }
        candidates = Array(candidates.prefix(8))
        guard !candidates.isEmpty else { return [] }
        let chosen = Set(try await pipelines.selectNotes(context.isEmpty ? query : "\(query) (to link from “\(context)”)", candidates: candidates.map { state.current($0) }))
        // Notes whose title shares a rare word with the description ("Atlas",
        // "Lisbon") belong too, even when the model kept only one.
        let distinctive = Self.distinctiveWords(query + " " + context, in: vault.notes)
        return candidates.filter { note in
            chosen.contains(note.path) || Self.keyTokens(note.title).contains { word in distinctive.contains(word) }
        }
    }

    // MARK: Notes

    struct Target {
        let note: LocalAINote
        var hit: LocalAISearchHit { LocalAISearchHit(path: note.path, title: note.title, score: 0, passage: "", exactMatch: false) }
    }

    /// Likely notes for a reference such as "kitchen renovation" or
    /// "this note", best first (up to 3).
    func resolve(_ reference: String, in vault: LocalAIVaultSnapshot, created: LocalAINewNote?, preferCurrent: Bool = false,
                 request: String = "", avoid: Set<String> = []) async throws -> [Target] {
        let current = vault.currentPath.flatMap(vault.note(at:))
        let trimmed = reference.trimmingCharacters(in: .whitespacesAndNewlines)
        if let current, Self.refersToOpenNote(trimmed) { return [Target(note: current)] }
        var out: [Target] = []
        func add(_ note: LocalAINote) { if !out.contains(where: { $0.note.path == note.path }) { out.append(Target(note: note)) } }
        let titleMatches = Self.titleMatches(trimmed, in: vault.notes)
        let best = titleMatches.first.flatMap { Self.titleScore(trimmed, $0.title) >= 0.67 ? $0 : nil }
        // The user's own words name the note better than the planner's
        // paraphrase, unless that paraphrase spells out a whole title.
        if best.map({ Self.titleCoverage(trimmed, $0.title) < 1 }) ?? true,
           let named = Self.namedNote(in: Self.unquoted(request), notes: vault.notes.filter { !avoid.contains($0.path) }) { add(named) }
        if let best { add(best) }
        for hit in try await vault.index.search(trimmed, embedder: vault.embedder, limit: 4) {
            if let note = vault.note(at: hit.path) { add(note) }
        }
        for note in titleMatches.prefix(2) { add(note) }
        // The open note wins ties for vague references ("the to-do list").
        if preferCurrent, let current, let i = out.firstIndex(where: { $0.note.path == current.path }), i > 0, i < 3,
           Self.titleScore(trimmed, out[0].note.title) < 0.67 {
            out.insert(out.remove(at: i), at: 0)
        }
        return Array(out.prefix(3))
    }

    /// Tags, status and other frontmatter fields, in the supported languages.
    static func looksLikeProperties(_ instruction: String) -> Bool {
        let text = " " + LocalAIText.normalize(unquoted(instruction.components(separatedBy: "\n\nInformation from the previous step:").first ?? instruction)) + " "
        let cues = [" tag ", " tags ", " tagged", " untag", " status ", " property", " properties", " due date", " frontmatter",
                    " etiqueta", " estado ", " propriedade", " propiedad", " etiquette", " statut", " propriete", " schlagwort", " eigenschaft",
                    " stato ", " proprieta", " tagga", " tague", " taguea", "标签", "タグ", "ステータス", "状态"]
        return cues.contains { text.contains($0) }
    }

    /// The request without quoted text ('Ligar à avó' is content, not a command).
    static func unquoted(_ request: String) -> String {
        var out = request
        for (open, close) in [("\"", "\""), ("'", "'"), ("“", "”"), ("‘", "’"), ("«", "»"), ("「", "」")] {
            while let start = out.range(of: open), let end = out.range(of: close, range: start.upperBound ..< out.endIndex) {
                out.replaceSubrange(start.lowerBound ..< end.upperBound, with: " ")
            }
        }
        return out
    }

    static func mentionsLinking(_ request: String) -> Bool {
        let request = unquoted(request)
        let words = LocalAIText.tokens(request)
        let stems = ["link", "liga", "ligar", "ligue", "vincul", "enlaz", "enlac", "lier", "lien", "verlink", "verknupf", "colleg", "backlink"]
        return words.contains { word in stems.contains { word.hasPrefix($0) } } || request.contains("链接") || request.contains("リンク")
    }

    static func mentionsCreating(_ request: String) -> Bool {
        let request = unquoted(request)
        let text = " " + LocalAIText.normalize(request) + " "
        let phrases = [" new note", " a note ", " a note:", " note with", " note listing", " note about", " nova nota", " uma nota", " nueva nota", " una nota",
                       " nouvelle note", " une note", " neue notiz", " eine notiz", " nuova nota", "新建", "新しいノート", "ノートを作"]
        let verbs = ["creat", "cria", "crea", "cree", "erstell", "make", "write", "draft", "faz", "escreve", "redige", "haz", "escribe", "ecris", "schreib", "scrivi"]
        let words = LocalAIText.tokens(request)
        // "What did I write in…" is a question, not a request.
        let questions: Set<String> = ["what", "when", "where", "which", "who", "how", "why", "did", "do", "does", "is", "was", "o", "quando", "onde", "qual",
                                      "quem", "como", "que", "porque", "cuando", "donde", "quien", "quoi", "quand", "ou", "qui", "was", "wann", "wo", "wer", "wie", "cosa", "chi"]
        if let first = words.first, questions.contains(first) { return false }
        let verb = words.prefix(4).contains { word in verbs.contains { word.hasPrefix($0) } }
        return (verb && phrases.contains { text.contains($0) }) || text.hasPrefix(" new note") || text.hasPrefix(" nova nota") || text.hasPrefix(" create a note")
    }

    /// Imperatives that change a note ("add", "mark", "marca", "ajoute"…).
    static func mentionsEditing(_ request: String) -> Bool {
        let stems = ["add", "put", "mark", "tick", "set", "change", "updat", "remov", "delet", "renam", "replac", "insert", "append", "tag",
                     "adicion", "acrescent", "marca", "poe", "coloca", "altera", "muda", "atualiz", "apaga", "risca", "insere",
                     "anad", "agrega", "pon", "cambi", "actualiz", "elimin", "borra", "ajout", "marqu", "mets", "modifi", "supprim", "coch",
                     "fug", "hinzu", "markier", "setz", "ander", "aktualis", "losch", "entfern", "aggiung", "segna", "metti", "aggiorn", "rimuov"]
        return LocalAIText.tokens(unquoted(request)).contains { word in stems.contains { word == $0 || (word.hasPrefix($0) && $0.count >= 4) } }
    }

    /// Requests that add something (a failed in-place edit can append instead).
    static func mentionsAdding(_ request: String) -> Bool {
        let stems = ["add", "put", "insert", "append", "include", "adicion", "acrescent", "inclu", "insere", "poe", "coloca", "anad", "agrega",
                     "ajout", "hinzu", "fug", "aggiung", "inserisc"]
        return LocalAIText.tokens(unquoted(request)).contains { word in stems.contains { word == $0 || (word.hasPrefix($0) && $0.count >= 4) } }
    }

    /// Asks for what is still open ("what's left", "tarefas que faltam").
    static func mentionsOpenItems(_ request: String) -> Bool {
        let text = " " + LocalAIText.normalize(unquoted(request)) + " "
        return [" left", " remaining", " open ", " pending", " unfinished", " outstanding", " to do", " todo", " faltam", " falta ", " pendente",
                " por fazer", " em aberto", " quedan", " pendiente", " restant", " reste", " offen", " ausstehend", " rimast", " da fare"].contains { text.contains($0) }
    }

    /// "Find out when X is" from "Find out when X is and add it to Y".
    static func firstClause(_ request: String) -> String {
        for separator in [" and then ", ", then ", " then ", " and ", " e depois ", " e ", " y luego ", " y ", " puis ", " et ", " und dann ", " und ", " e poi ", ", "] {
            if let range = request.range(of: separator, options: .caseInsensitive), range.lowerBound > request.startIndex {
                return String(request[..<range.lowerBound]).trimmingCharacters(in: .whitespaces)
            }
        }
        return request
    }

    /// "Find out X and add it to Y" (a lookup joined to a change).
    static func looksLikeLookupAndChange(_ request: String) -> Bool {
        let text = " " + LocalAIText.normalize(request) + " "
        return [" and ", " then ", " e ", " y ", " et ", " und ", " poi ", ", "].contains { text.contains($0) }
    }

    static func refersToOpenNote(_ reference: String) -> Bool {
        let r = LocalAIText.normalize(reference).trimmingCharacters(in: .punctuationCharacters)
        if r.isEmpty { return true }
        let phrases = ["this note", "this", "it", "current note", "the open note", "open note", "this page", "esta nota", "nesta nota", "nota atual",
                       "nota aberta", "cette note", "diese notiz", "questa nota", "このノート", "这个笔记", "当前笔记"]
        return phrases.contains(r)
    }

    static let stopwords: Set<String> = [
        "my", "the", "a", "an", "note", "notes", "of", "for", "to", "in", "on", "about", "with", "from", "and", "plan", "page",
        "minha", "meu", "minhas", "meus", "nota", "notas", "da", "do", "de", "das", "dos", "para", "a", "o", "as", "os", "e",
        "mi", "mis", "la", "el", "las", "los", "ma", "mon", "mes", "le", "les", "des", "du", "meine", "mein", "die", "der", "das", "notiz",
    ]

    static func keyTokens(_ s: String) -> [String] {
        LocalAIText.tokens(s).filter { !stopwords.contains($0) }
    }

    /// Share of the reference's words found in the title (prefix match for
    /// plurals and stems).
    static func titleScore(_ reference: String, _ title: String) -> Double {
        let ref = keyTokens(reference), words = keyTokens(title)
        guard !ref.isEmpty, !words.isEmpty else { return 0 }
        // Plurals only ("trip"/"trips"), not "week"/"weekly".
        func match(_ a: String, _ b: String) -> Bool {
            a == b || (min(a.count, b.count) >= 4 && abs(a.count - b.count) == 1 && (a.hasPrefix(b) || b.hasPrefix(a)))
        }
        let hits = ref.filter { r in words.contains { match(r, $0) } }.count
        return Double(hits) / Double(ref.count)
    }

    /// Words of `text` that appear in only a few note titles (names, places, projects).
    static func distinctiveWords(_ text: String, in notes: [LocalAINote]) -> Set<String> {
        let words = Set(keyTokens(text).filter { $0.count >= 4 && !$0.allSatisfy(\.isNumber) })
        guard !words.isEmpty else { return [] }
        var frequency: [String: Int] = [:]
        for note in notes { for word in Set(keyTokens(note.title)) where words.contains(word) { frequency[word, default: 0] += 1 } }
        let limit = max(3, notes.count / 50)
        return Set(frequency.filter { $0.value <= limit }.keys)
    }

    static func keepsLines(of before: String, in after: String) -> Bool {
        var remaining = after.components(separatedBy: "\n").reduce(into: [String: Int]()) { $0[$1, default: 0] += 1 }
        for line in before.components(separatedBy: "\n") where !line.trimmingCharacters(in: .whitespaces).isEmpty {
            guard let n = remaining[line], n > 0 else { return false }
            remaining[line] = n - 1
        }
        return true
    }

    /// The note whose title is mostly spelled out in `text` ("the Christmas dinner").
    static func namedNote(in text: String, notes: [LocalAINote], excluding: String? = nil) -> LocalAINote? {
        let scored = notes.filter { $0.path != excluding }.map { ($0, titleCoverage(text, $0.title)) }.filter { $0.1 >= 0.6 }
        return scored.max { $0.1 != $1.1 ? $0.1 < $1.1 : keyTokens($0.0.title).count < keyTokens($1.0.title).count }?.0
    }

    /// Share of the title's words found in `text` (a note named inside a longer request).
    static func titleCoverage(_ text: String, _ title: String) -> Double {
        titleScore(title, text)
    }

    static func titleMatches(_ reference: String, in notes: [LocalAINote]) -> [LocalAINote] {
        let scored: [(note: LocalAINote, score: Double)] = notes.map { ($0, titleScore(reference, $0.title)) }
        let sorted = scored.filter { $0.score > 0 }.sorted { (a, b) -> Bool in
            if a.score != b.score { return a.score > b.score }
            return a.note.title.count < b.note.title.count
        }
        return sorted.map(\.note)
    }

    /// Ask context for one note: its properties and either the whole body or
    /// its most relevant passages.
    func source(for note: LocalAINote, query: String, index vault: LocalAIVaultSnapshot, maxCharacters: Int = 6000, properties withProperties: Bool = true) async -> LocalAIAskSource? {
        let properties = withProperties ? note.properties : ""
        let body = note.parts.body
        var text = body
        if body.count > maxCharacters {
            let parts = (try? await vault.index.passages(of: note.path, for: query, embedder: vault.embedder, limit: 5)) ?? []
            text = parts.filter { !$0.hasPrefix("Properties:\n") }.joined(separator: "\n…\n")
            if text.isEmpty { text = String(body.prefix(maxCharacters)) }
        }
        let header = "# \(note.title)\n\n" + (properties.isEmpty ? "" : "Properties:\n\(properties)\n\n")
        return LocalAIAskSource(id: Self.slug(note.title), path: note.path, content: header + text)
    }

    /// The best notes for `query` with their most relevant passages.
    func searchSources(for query: String, in vault: LocalAIVaultSnapshot, state: RunState, notes: Int = 4, passages: Int = 3) async throws -> [LocalAIAskSource] {
        var sources: [LocalAIAskSource] = []
        var ids = Set<String>()
        for hit in try await vault.index.search(query, embedder: vault.embedder, limit: notes) {
            guard let note = vault.note(at: hit.path) else { continue }
            let current = state.current(note)
            let parts: [String]
            if state.overlay[note.path] != nil || current.parts.body.count <= 2500 {
                parts = [current.parts.body]
            } else {
                parts = try await vault.index.passages(of: hit.path, for: query, embedder: vault.embedder, limit: passages + 1)
                    .filter { !$0.hasPrefix("Properties:\n") }.prefix(passages).map { $0 }
            }
            var id = Self.slug(hit.title)
            var n = 2
            while !ids.insert(id).inserted { id = Self.slug(hit.title) + "-\(n)"; n += 1 }
            let properties = current.properties
            let header = "# \(hit.title)\n\n" + (properties.isEmpty ? "" : "Properties:\n\(properties)\n\n")
            sources.append(LocalAIAskSource(id: id, path: hit.path, content: header + parts.joined(separator: "\n…\n")))
        }
        return sources
    }

    public static func slug(_ title: String) -> String {
        let folded = title.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: nil)
        let words = folded.split { !$0.isLetter && !$0.isNumber }.prefix(4)
        return words.isEmpty ? "note" : words.joined(separator: "-")
    }
}

// MARK: - Links

public enum LocalAILinks {
    /// `[[file-name]]`, `[[Title]]`, `[[Title|…` and `zerus:<id>|`.
    public static func defaultMarkers(_ note: LocalAINote) -> [String] {
        let file = ((note.path as NSString).lastPathComponent as NSString).deletingPathExtension
        var markers = ["[[\(file)]]", "[[\(file)|", "[[\(note.title)]]", "[[\(note.title)|"]
        if let id = LocalAIFrontmatter.scalar("zerus-id", in: note.content), !id.isEmpty { markers.append("zerus:\(id)|") }
        return markers
    }

    static func label(_ language: String) -> String {
        switch language {
        case "pt", "es": "Relacionado:"
        case "fr": "Voir aussi :"
        case "de": "Siehe auch:"
        case "it": "Vedi anche:"
        default: "Related:"
        }
    }

    /// Adds links to an existing "Related:"/"See also" line, or a new one at the end.
    public static func inserting(_ links: [String], into body: String, language: String) -> String {
        guard !links.isEmpty else { return body }
        var lines = body.components(separatedBy: "\n")
        let prefixes = ["related:", "see also", "relacionad", "ver tambem", "voir aussi", "siehe auch", "vedi anche", "links:"]
        if let i = lines.lastIndex(where: { line in
            let n = LocalAIText.normalize(line.trimmingCharacters(in: .whitespaces))
            return prefixes.contains { n.hasPrefix($0) } && line.contains("[[")
        }) {
            lines[i] = lines[i].trimmingCharacters(in: .whitespaces) + ", " + links.joined(separator: ", ")
            return lines.joined(separator: "\n")
        }
        var text = body
        while text.hasSuffix("\n") { text.removeLast() }
        return text + "\n\n" + label(language) + " " + links.joined(separator: ", ") + "\n"
    }
}

// MARK: - Frontmatter (plain YAML subset; the apps use their typed writers)

public enum LocalAIFrontmatter {
    /// Top-level properties: `key: value`, `key: [a, b]` and `key:` + `- item` lists.
    public static func properties(_ content: String) -> [String: LocalAIPropertyValue] {
        var out: [String: LocalAIPropertyValue] = [:]
        var listKey: String?
        for raw in MarkdownParts.split(content).frontmatter.components(separatedBy: "\n") {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("- "), let key = listKey {
                if case .list(let items) = out[key] { out[key] = .list(items + [unquote(String(line.dropFirst(2)))]) }
                continue
            }
            guard raw.first?.isWhitespace != true, let colon = line.firstIndex(of: ":") else { continue }
            let key = String(line[..<colon]).trimmingCharacters(in: .whitespaces)
            let value = String(line[line.index(after: colon)...]).trimmingCharacters(in: .whitespaces)
            guard !key.isEmpty, !key.lowercased().hasPrefix("zerus-") else { listKey = nil; continue }
            if value.isEmpty { out[key] = .list([]); listKey = key }
            else if value.hasPrefix("["), value.hasSuffix("]") {
                out[key] = .list(value.dropFirst().dropLast().split(separator: ",").map { unquote($0.trimmingCharacters(in: .whitespaces)) }.filter { !$0.isEmpty })
                listKey = nil
            } else { out[key] = .text(unquote(value)); listKey = nil }
        }
        return out
    }

    public static func scalar(_ key: String, in content: String) -> String? {
        for raw in MarkdownParts.split(content).frontmatter.components(separatedBy: "\n") where raw.hasPrefix(key + ":") {
            return unquote(String(raw.dropFirst(key.count + 1)).trimmingCharacters(in: .whitespaces))
        }
        return nil
    }

    static func unquote(_ s: String) -> String { s.trimmingCharacters(in: CharacterSet(charactersIn: "\"'")) }

    /// `content` with the operations applied (other keys keep their lines).
    public static func applying(_ ops: [LocalAIPropertyOperation], to content: String) throws -> String {
        let (frontmatter, body) = MarkdownParts.split(content)
        let updated = LocalAIPipelines.applying(ops, to: properties(content))
        var lines = frontmatter.isEmpty ? [] : frontmatter.components(separatedBy: "\n")
        for key in Set(ops.map(\.key)) {
            // Drop the key's existing line and list items.
            if let start = lines.firstIndex(where: { $0.hasPrefix(key + ":") }) {
                var end = start + 1
                while end < lines.count, lines[end].first?.isWhitespace == true || lines[end].hasPrefix("- ") { end += 1 }
                lines.removeSubrange(start ..< end)
                if let value = updated[key] { lines.insert(render(key, value), at: start) }
            } else if let value = updated[key] {
                lines.append(render(key, value))
            }
        }
        return MarkdownParts.join(lines.joined(separator: "\n"), body)
    }

    static func render(_ key: String, _ value: LocalAIPropertyValue) -> String {
        switch value {
        case .text(let s): "\(key): \(s)"
        case .list(let l): "\(key): [\(l.joined(separator: ", "))]"
        }
    }
}

extension MarkdownParts {
    /// `content` with its body replaced; the frontmatter keeps its exact bytes.
    public static func replacingBody(of content: String, with body: String) -> String {
        let old = split(content)
        if content.hasSuffix(old.body) { return String(content.dropLast(old.body.count)) + body }
        return join(old.frontmatter, body)
    }

    /// Inverse of `split`.
    public static func join(_ frontmatter: String, _ body: String) -> String {
        frontmatter.isEmpty ? body : "---\n\(frontmatter)\n---\n\(body)"
    }
}
