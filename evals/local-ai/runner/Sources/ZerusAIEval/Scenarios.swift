import Foundation
import MLX
import ZerusLocalAI
import ZerusLocalAICore

// End-to-end chat scenarios (`tasks/scenarios.jsonl`): the production
// `LocalAIAssistant` plans and runs each request over the fixtures with the
// real search index and models. Proposed changes are applied as if the user
// accepted them, then graded. `--only id1,id2` runs a subset.

func runScenarios(_ llm: LLM, _ f: Fixtures) async throws -> [TaskResult] {
    let spec = LocalAIModelSpec.embeddingGemma300M
    let embedder = try await MLXEmbedder(spec: spec, directory: try await productionDirectory(spec))
    let notes = f.orderedNotes.map { LocalAINote(path: $0.id, content: $0.raw) }
    let indexURL = FileManager.default.temporaryDirectory.appendingPathComponent("zerus-scenarios-\(UUID().uuidString).sqlite")
    defer { for suffix in ["", "-wal", "-shm"] { try? FileManager.default.removeItem(atPath: indexURL.path + suffix) } }
    let index = try LocalAISearchIndex(url: indexURL, embeddingModelID: embedder.modelID)
    await index.setNotes(notes)
    try await index.update(embedder: embedder)
    let assistant = LocalAIAssistant(pipelines: llm.pipelines)
    let only = option("--only").map { Set($0.split(separator: ",").map(String.init)) }

    var results: [TaskResult] = []
    for t in try f.tasks("scenarios") {
        let id = t["id"] as! String
        if let only, !only.contains(id), !only.contains(t["category"] as! String) { continue }
        let request = t["request"] as! String
        let vault = LocalAIVaultSnapshot(notes: notes, index: index, embedder: embedder, currentPath: t["current"] as? String)
        let expect = t["expect"] as? JSON ?? [:]
        var reasons: [String] = []
        var trace: [JSON] = []
        let started = Date()
        var final = Dictionary(uniqueKeysWithValues: notes.map { ($0.path, $0.content) })
        var answerText = ""
        var sources: [String] = []
        var found: Bool?
        var created: LocalAINewNote?
        do {
            let steps = try await assistant.respond(request, in: vault)
            for s in steps {
                var entry: JSON = ["action": s.step.action.rawValue, "note": s.step.note, "instruction": s.step.instruction]
                switch s.outcome {
                case .answer(let a):
                    answerText += a.answer + "\n"
                    sources += a.sources
                    found = (found ?? false) || a.found
                    entry["answer"] = a.answer; entry["found"] = a.found; entry["sources"] = a.sources; entry["evidence"] = a.evidence
                case .summary(let text, let path, _):
                    answerText += text + "\n"
                    sources.append(path)
                    found = true
                    entry["summary"] = text; entry["path"] = path
                case .change(let change):
                    final[change.path] = change.after
                    entry["change"] = ["path": change.path, "kind": change.kind.rawValue, "diff": diff(change.before, change.after)]
                case .properties(let path, _, let ops, _):
                    if let current = final[path] { final[path] = try LocalAIFrontmatter.applying(ops, to: current) }
                    entry["properties"] = ["path": path, "ops": ops.map { "\($0.kind.rawValue) \($0.key)=\($0.values)" }]
                case .newNote(let note):
                    created = note
                    entry["new_note"] = ["title": note.title, "body": note.body, "sources": note.sources]
                case .unchanged(let message):
                    entry["unchanged"] = message
                case .failed(let message):
                    entry["failed"] = message
                    reasons.append("step failed: \(message)")
                }
                if !s.alternatives.isEmpty { entry["alternatives"] = s.alternatives.map(\.path) }
                trace.append(entry)
            }
        } catch {
            reasons.append("error: \(error.localizedDescription)")
        }

        // Grading.
        reasons += failedGroups(answerText, expect["answer_contains"]).map { "answer missing: \($0)" }
        for source in expect["sources"] as? [String] ?? [] where !sources.contains(source) {
            reasons.append("not cited: \(source)")
        }
        if let wantFound = expect["found"] as? Bool, (found ?? false) != wantFound {
            reasons.append(wantFound ? "said not found" : "claimed an answer")
        }
        for (path, spec) in expect["notes"] as? [String: JSON] ?? [:] {
            let text = final[path] ?? ""
            if text == f.notes[path]?.raw { reasons.append("\(path) unchanged"); continue }
            reasons += failedGroups(text, spec["contains"]).map { "\(path) missing: \($0)" }
            reasons += presentForbidden(text, spec["not_contains"]).map { "\(path) still has: \($0)" }
            for p in spec["preserve"] as? [String] ?? [] where !text.contains(p) { reasons.append("\(path) lost: \(p)") }
        }
        if let spec = expect["created"] as? JSON {
            if let created {
                reasons += failedGroups(created.title, spec["title_contains"]).map { "title missing: \($0)" }
                reasons += failedGroups(created.body, spec["contains"]).map { "new note missing: \($0)" }
                reasons += presentForbidden(created.body, spec["not_contains"]).map { "new note has: \($0)" }
            } else {
                reasons.append("no note created")
            }
        }
        func links(_ text: String, to id: String) -> Int {
            guard let target = notes.first(where: { $0.path == id }) else { return 0 }
            return LocalAILinks.defaultMarkers(target).reduce(0) { $0 + text.components(separatedBy: $1).count - 1 }
        }
        for (path, targets) in expect["links"] as? [String: [String]] ?? [:] {
            for target in targets where links(final[path] ?? "", to: target) == 0 { reasons.append("\(path) doesn't link \(target)") }
        }
        for (path, targets) in expect["no_links"] as? [String: [String]] ?? [:] {
            for target in targets where links(final[path] ?? "", to: target) > links(f.notes[path]?.raw ?? "", to: target) {
                reasons.append("\(path) wrongly links \(target)")
            }
        }
        for (path, limits) in expect["max_link_count"] as? [String: [String: Int]] ?? [:] {
            for (target, limit) in limits where links(final[path] ?? "", to: target) > limit { reasons.append("\(path) links \(target) more than \(limit)×") }
        }
        for target in expect["links_to_created"] as? [String] ?? [] {
            guard let created else { reasons.append("no note created to link"); break }
            let forward = links(created.body, to: target) > 0
            let backward = (final[target] ?? "").contains("[[\(created.title)]]")
            if !forward && !backward { reasons.append("created note not linked with \(target)") }
        }

        let pass = reasons.isEmpty
        log("  \(pass ? "PASS" : "FAIL") \(id) (\(String(format: "%.1f", Date().timeIntervalSince(started))) s) \(reasons.joined(separator: "; "))")
        results.append(TaskResult(id: id, kind: t["category"] as! String, lang: t["lang"] as? String ?? "?", pass: pass, reasons: reasons,
                                  output: ["seconds": Date().timeIntervalSince(started), "steps": trace] as JSON))
    }
    return results
}

/// Changed lines only ("- old" / "+ new").
func diff(_ a: String, _ b: String) -> [String] {
    let old = a.components(separatedBy: "\n"), new = b.components(separatedBy: "\n")
    let d = new.difference(from: old)
    return d.map { change in
        switch change {
        case .remove(_, let line, _): "- " + line
        case .insert(_, let line, _): "+ " + line
        }
    }
}
