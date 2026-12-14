import SwiftUI

struct MacAddRelationRequest: Identifiable {
    let id: String
    let owner: String
    let workspaceID: UUID

    init?(note: NoteDocument, workspaceID: UUID) {
        guard !note.trashed, !note.path.hasPrefix(".zerus/") else { return nil }
        id = note.path
        owner = NativeRelationSnapshot.owner(note)
        self.workspaceID = workspaceID
    }

    @MainActor func review(in store: MacWorkspace, name: String, target: String, multiple: Bool, showInverse: Bool) async throws -> MacSchemaReview {
        guard workspaceID == store.workspaceID else { throw VaultFailure(message: "The vault changed. Reopen Add relation.") }
        let definition = try NativePropertyDefinition(
            name: name.trimmingCharacters(in: .whitespacesAndNewlines), type: .relation, owner: owner,
            relationTypeKey: target, relationMultiple: multiple, relationInverseHidden: !showInverse
        ).validatedRelation()
        let snapshot = try await store.schemaDefinitionSnapshot()
        guard let source = snapshot.notes.first(where: { $0.path == id }) else {
            throw VaultFailure(message: "The note moved or is unavailable. Reopen Add relation.")
        }
        guard NativeFrontmatter(source.content).entry(definition.name) == nil,
              try !snapshot.schema.effective(notePath: id).contains(where: { $0.id == definition.id }) else {
            throw VaultFailure(message: "This note already has a property named “\(definition.name)”. Choose another name.")
        }
        let review = try await store.prepareSchemaReview(snapshot, owner: owner, originalName: nil, definition: definition)
        // Converting existing values belongs in Folder properties.
        guard review.noteChanges.isEmpty else {
            throw VaultFailure(message: "Other notes already use this name. Choose another name or convert those values in Folder properties.")
        }
        return review
    }
}

struct MacAddRelationView: View {
    @Bindable var store: MacWorkspace
    let request: MacAddRelationRequest
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var target = ""
    @State private var multiple = false
    @State private var showInverse = true
    @State private var review: MacSchemaReview?
    @State private var preparing = false
    @State private var saved = false
    @State private var issue: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            VStack(alignment: .leading, spacing: 5) {
                Text("Add relation").macFont(.title2.bold())
                Text("Available to notes in " + NativeVaultRoot.label(request.owner) + ".")
                    .macFont(.callout).foregroundStyle(.secondary)
            }
            Form {
                TextField("Name", text: $name, prompt: Text("Related notes"))
                Picker("Target folder", selection: $target) {
                    Text("Any folder").tag("")
                    ForEach(store.folders, id: \.self) { folder in
                        MacFolderLabel(path: folder, icon: store.folderIcon(folder)).tag(folder)
                    }
                }
                Toggle("Allow multiple notes", isOn: $multiple)
                Toggle("Show the inverse relation on linked notes", isOn: $showInverse)
            }
            if let issue { Text(issue).macFont(.callout).foregroundStyle(.red).textSelection(.enabled) }
            HStack {
                if preparing { ProgressView().controlSize(.small) }
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Review changes") { prepare() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(24).frame(width: 460).disabled(preparing)
        .macSheet(item: $review, onDismiss: { if saved { dismiss() } }) { review in
            MacSchemaReviewView(store: store, review: review) { saved = true }
        }
    }

    private func prepare() {
        preparing = true
        issue = nil
        Task {
            defer { preparing = false }
            do { review = try await request.review(in: store, name: name, target: target, multiple: multiple, showInverse: showInverse) }
            catch { issue = error.localizedDescription }
        }
    }
}
