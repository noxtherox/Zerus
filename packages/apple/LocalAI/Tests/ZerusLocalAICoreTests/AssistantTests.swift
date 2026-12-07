import Foundation
import XCTest
@testable import ZerusLocalAICore

final class AssistantTests: XCTestCase {
    private let notes = [
        LocalAINote(path: "groceries.md", content: "---\ntitle: Weekly groceries\ntags: [shopping]\n---\n# Weekly groceries\n- [ ] Parmesan\n- [x] Eggs\n"),
        LocalAINote(path: "lyon.md", content: "---\ntitle: Week-end à Lyon\n---\nBouchon on Saturday.\n"),
        LocalAINote(path: "christmas.md", content: "---\ntitle: Christmas dinner 2026\nzerus-id: abc123\n---\n# Christmas dinner\n- 1,6 kg bacalhau\n\nRelated: [[Bacalhau com natas]]\n"),
        LocalAINote(path: "tasks.md", content: "---\ntitle: Tarefas da semana\n---\n- [ ] Ligar à avó\n"),
    ]

    func testCuesIgnoreQuotedText() {
        XCTAssertFalse(LocalAIAssistant.mentionsLinking("Na lista de tarefas, marca 'Ligar à avó' como feito"))
        XCTAssertTrue(LocalAIAssistant.mentionsLinking("Liga a nota do jantar à receita"))
        XCTAssertTrue(LocalAIAssistant.mentionsLinking("Link this note to my recipes"))
        XCTAssertTrue(LocalAIAssistant.mentionsCreating("Create a note with the action items"))
        XCTAssertTrue(LocalAIAssistant.mentionsCreating("Cria uma nota com as tarefas"))
        XCTAssertTrue(LocalAIAssistant.mentionsCreating("New note: shopping list"))
        XCTAssertFalse(LocalAIAssistant.mentionsCreating("What did I write in the note about Lyon?"))
        XCTAssertTrue(LocalAIAssistant.mentionsEditing("Add 'Toothpaste' to my groceries"))
        XCTAssertTrue(LocalAIAssistant.mentionsEditing("marca como feito"))
        XCTAssertFalse(LocalAIAssistant.mentionsEditing("When does Atlas go live?"))
        XCTAssertTrue(LocalAIAssistant.looksLikeProperties("Tag the dentist note as urgent"))
        XCTAssertTrue(LocalAIAssistant.looksLikeProperties("Set the status to done"))
        XCTAssertFalse(LocalAIAssistant.looksLikeProperties("Add 'status report' to my list"))
        XCTAssertEqual(LocalAIAssistant.firstClause("Find out when the dentist is and add it to my tasks"), "Find out when the dentist is")
    }

    func testTitleMatchingAcceptsPluralsNotStems() {
        XCTAssertEqual(LocalAIAssistant.titleScore("weekly groceries", "Weekly groceries"), 1)
        XCTAssertEqual(LocalAIAssistant.titleScore("weekly plan", "Week-end à Lyon"), 0)
        XCTAssertEqual(LocalAIAssistant.titleScore("trips", "Lisbon trip"), 1)
        XCTAssertEqual(LocalAIAssistant.namedNote(in: "Add the Christmas dinner items to my weekly groceries", notes: notes, excluding: "groceries.md")?.path, "christmas.md")
        XCTAssertNil(LocalAIAssistant.namedNote(in: "Add toothpaste", notes: notes))
    }

    func testLinksExtendRelatedLineAndSkipExisting() {
        let christmas = notes[2]
        let body = MarkdownParts.split(christmas.content).body
        let linked = LocalAILinks.inserting(["[[Risotto]]"], into: body, language: "en")
        XCTAssertTrue(linked.contains("Related: [[Bacalhau com natas]], [[Risotto]]"))
        let fresh = LocalAILinks.inserting(["[[A]]", "[[B]]"], into: "Text\n", language: "pt")
        XCTAssertEqual(fresh, "Text\n\nRelacionado: [[A]], [[B]]\n")
        XCTAssertTrue(LocalAILinks.defaultMarkers(christmas).contains("zerus:abc123|"))
        XCTAssertTrue(LocalAILinks.defaultMarkers(christmas).contains("[[christmas]]"))
    }

    func testFrontmatterRoundTripKeepsBody() throws {
        let note = notes[0]
        XCTAssertEqual(LocalAIFrontmatter.properties(note.content)["tags"], .list(["shopping"]))
        let updated = try LocalAIFrontmatter.applying([.init(kind: .set, key: "tags", values: ["shopping", "urgent"]), .init(kind: .set, key: "status", values: ["done"])], to: note.content)
        XCTAssertTrue(updated.contains("tags: [shopping, urgent]"))
        XCTAssertTrue(updated.contains("status: done"))
        XCTAssertTrue(updated.hasSuffix("# Weekly groceries\n- [ ] Parmesan\n- [x] Eggs\n"))
        XCTAssertEqual(MarkdownParts.replacingBody(of: note.content, with: "New\n"), "---\ntitle: Weekly groceries\ntags: [shopping]\n---\nNew\n")
    }

    func testAdditionsMustKeepLinesAndUnticksAreDropped() {
        XCTAssertTrue(LocalAIAssistant.keepsLines(of: "- a\n- b\n", in: "- a\n- b\n- c\n"))
        XCTAssertFalse(LocalAIAssistant.keepsLines(of: "- a\n- b\n", in: "- a\n- c\n"))
        let edits = [LocalAIFindReplace(find: "- [x] Interview", replace: "- [ ] Interview"), LocalAIFindReplace(find: "- [ ] Prototype", replace: "- [x] Prototype")]
        XCTAssertEqual(LocalAIPipelines.droppingUnrequestedUnticks(edits, instruction: "Mark both as done"), [edits[1]])
        XCTAssertEqual(LocalAIPipelines.droppingUnrequestedUnticks(edits, instruction: "Untick the interview"), edits)
    }

    private func vault(current: String? = nil) async throws -> LocalAIVaultSnapshot {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("assistant-\(UUID().uuidString).sqlite")
        let index = try LocalAISearchIndex(url: url, embeddingModelID: "fake")
        await index.setNotes(notes)
        return LocalAIVaultSnapshot(notes: notes, index: index, embedder: nil, currentPath: current)
    }

    func testPlanCorrectionsOverruleMisreadIntents() async throws {
        // The planner saw a link in "Ligar à avó"; the quoted task is content.
        let model = ScriptedModel([
            #"{"steps":[{"action":"link","note":"tarefas","instruction":"x"}]}"#,
        ])
        let assistant = LocalAIAssistant(pipelines: LocalAIPipelines(model: model))
        let steps = try await assistant.plan("Na lista de tarefas, marca 'Ligar à avó' como feito")
        XCTAssertEqual(steps.map(\.action), [.update])
        XCTAssertEqual(steps[0].instruction, "Na lista de tarefas, marca 'Ligar à avó' como feito")

        // "Create a note…" creates, even when the planner chose to edit.
        let creating = LocalAIAssistant(pipelines: LocalAIPipelines(model: ScriptedModel([#"{"steps":[{"action":"update","note":"atlas","instruction":"x"}]}"#])))
        let created = try await creating.plan("Create a note with the action items from the Atlas kickoff")
        XCTAssertEqual(created.map(\.action), [.create])

        // Reading a note right before changing it adds nothing.
        let redundant = LocalAIAssistant(pipelines: LocalAIPipelines(model: ScriptedModel([
            #"{"steps":[{"action":"answer","note":"christmas dinner","instruction":"What is on the list?"},{"action":"update","note":"christmas dinner","instruction":"Add flowers"}]}"#,
        ])))
        let trimmed = try await redundant.plan("Add 'flowers' to the to-do list in my Christmas dinner note")
        XCTAssertEqual(trimmed.map(\.action), [.update])

        // "@new" before any create step means nothing.
        let stray = LocalAIAssistant(pipelines: LocalAIPipelines(model: ScriptedModel([
            #"{"steps":[{"action":"link","note":"@new","instruction":"Lisbon trips"}]}"#,
        ])))
        let linking = try await stray.plan("Link my Lisbon trip notes from the offsite note")
        XCTAssertEqual(linking.map(\.action), [.link])
        XCTAssertEqual(linking[0].note, "")
    }

    func testUpdateProposesChangeWithoutWriting() async throws {
        let model = ScriptedModel([
            #"{"steps":[{"action":"update","note":"weekly groceries","instruction":"x"}]}"#,
            #"{"kind":"add"}"#,
            #"{"edits":[{"find":"- [x] Eggs","replace":"- [x] Eggs\n- [ ] Toothpaste"}]}"#,
        ])
        let assistant = LocalAIAssistant(pipelines: LocalAIPipelines(model: model))
        let steps = try await assistant.respond("Add 'Toothpaste' to my weekly groceries", in: try await vault())
        guard case .change(let change) = steps.first?.outcome else { return XCTFail("\(steps)") }
        XCTAssertEqual(change.path, "groceries.md")
        XCTAssertEqual(change.before, notes[0].content)
        XCTAssertTrue(change.after.hasSuffix("- [x] Eggs\n- [ ] Toothpaste\n"))
        XCTAssertTrue(change.after.hasPrefix("---\ntitle: Weekly groceries\n"))
    }

    func testUserWordsBeatPlannerParaphraseForTarget() async throws {
        let assistant = LocalAIAssistant(pipelines: LocalAIPipelines(model: ScriptedModel([])))
        XCTAssertEqual(LocalAIAssistant.namedNote(in: LocalAIAssistant.unquoted("Na lista de tarefas da semana, marca 'Ligar à avó' como feito"), notes: notes)?.path, "tasks.md")
        let targets = try await assistant.resolve("weekly plan", in: try await vault(), created: nil, preferCurrent: true,
                                                  request: "Na lista de tarefas da semana, marca 'Ligar à avó' como feito")
        XCTAssertEqual(targets.first?.note.path, "tasks.md")
    }

    func testLinkStepAddsOnlyMissingLinks() async throws {
        let model = ScriptedModel([
            #"{"steps":[{"action":"link","note":"this note","instruction":"groceries"}]}"#,
            #"{"ids":["weekly-groceries"]}"#,
        ])
        let assistant = LocalAIAssistant(pipelines: LocalAIPipelines(model: model))
        let steps = try await assistant.respond("Link this note to my groceries", in: try await vault(current: "christmas.md"))
        guard case .change(let change) = steps.first?.outcome else { return XCTFail("\(steps)") }
        XCTAssertEqual(change.kind, .link)
        XCTAssertEqual(change.linked, ["Weekly groceries"])
        XCTAssertTrue(change.after.contains("Related: [[Bacalhau com natas]], [[Weekly groceries]]"))
    }
}
