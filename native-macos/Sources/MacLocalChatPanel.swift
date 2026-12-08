import SwiftUI
import ZerusLocalAICore

/// Chat sessions per vault, so a conversation survives hiding the panel.
@MainActor final class MacLocalChatSessions {
    static let shared = MacLocalChatSessions()
    private var sessions: [String: LocalAIChatSession] = [:]

    func session(for root: URL?) -> LocalAIChatSession {
        let key = root?.standardizedFileURL.path ?? ""
        if let existing = sessions[key] { return existing }
        let created = LocalAIChatSession(store: LocalAIConversationStore(vaultRoot: root))
        sessions[key] = created
        return created
    }
}

/// The on-device Ask panel beside the note (⌘J). It stays open while you
/// read and edit, uses the open note as context ("this note"), and keeps
/// earlier conversations for this vault on this Mac. Changes are proposals:
/// nothing is written until you apply them.
struct MacLocalChatPanel: View {
    let store: MacWorkspace
    @State private var showHistory = false
    @State private var historyQuery = ""
    @State private var reviewing: Review?
    @FocusState private var focused: Bool
    private var ai: MacLocalAI { .shared }
    private var chat: LocalAIChatSession { MacLocalChatSessions.shared.session(for: store.root) }

    struct Review: Identifiable {
        let id = UUID()
        let proposal: LocalAIProposal
        let message: UUID
    }

    var body: some View {
        let chat = chat
        VStack(spacing: 0) {
            header(chat)
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 18) {
                        if chat.conversation.messages.isEmpty { empty(chat) }
                        ForEach(chat.conversation.messages) { message in row(message, chat: chat) }
                        if let error = chat.error ?? chat.store.issue {
                            Label(error, systemImage: "exclamationmark.triangle").macFont(.caption).foregroundStyle(.orange)
                        }
                        Color.clear.frame(height: 1).id("bottom")
                    }.padding(14)
                }
                .onChange(of: chat.conversation.messages.last?.content) { proxy.scrollTo("bottom", anchor: .bottom) }
                .onChange(of: chat.conversation.messages.count) { proxy.scrollTo("bottom", anchor: .bottom) }
            }
            Divider()
            composer(chat)
        }
        .environment(\.openURL, OpenURLAction { url in open(url) })
        .sheet(item: $reviewing) { review in reviewSheet(review, chat: chat) }
        .onAppear { consumeQuestion(chat); focused = true }
        .onChange(of: store.localChatQuestion) { consumeQuestion(chat) }
        .accessibilityIdentifier("localChat.panel")
    }

    // MARK: Header

    private func header(_ chat: LocalAIChatSession) -> some View {
        HStack(spacing: 8) {
            Label("Ask", systemImage: "sparkles").macFont(.headline)
            Spacer()
            Button { showHistory.toggle() } label: { Image(systemName: "clock.arrow.circlepath") }
                .buttonStyle(.borderless).help("Previous conversations").disabled(chat.running)
                .popover(isPresented: $showHistory, arrowEdge: .bottom) { history(chat) }
            Button { chat.newConversation(); focused = true } label: { Image(systemName: "square.and.pencil") }
                .buttonStyle(.borderless).help("New conversation").disabled(chat.running || chat.conversation.messages.isEmpty)
                .accessibilityIdentifier("localChat.new")
            Button { store.showLocalChat = false } label: { Image(systemName: "xmark") }.buttonStyle(.borderless).help("Hide (⌘J)")
        }.padding(.horizontal, 14).padding(.vertical, 10)
    }

    private func history(_ chat: LocalAIChatSession) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            TextField("Search conversations", text: $historyQuery).textFieldStyle(.roundedBorder)
            let matches = chat.store.matching(historyQuery)
            if matches.isEmpty {
                Text(chat.store.conversations.isEmpty ? "No saved conversations yet." : "No matches.").foregroundStyle(.secondary).padding(.vertical, 20)
                    .frame(maxWidth: .infinity)
            } else {
                List(matches) { conversation in
                    Button { chat.open(conversation); showHistory = false } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(conversation.title).lineLimit(2)
                            Text(conversation.modified, format: .relative(presentation: .named)).macFont(.caption).foregroundStyle(.secondary)
                        }.frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .contextMenu { Button("Delete Conversation", role: .destructive) { chat.delete(conversation) } }
                }.listStyle(.plain).frame(minHeight: 220)
            }
            Text("Saved on this Mac only, per vault.").macFont(.caption).foregroundStyle(.secondary)
        }.padding(12).frame(width: 340, height: 380)
    }

    // MARK: Messages

    private func empty(_ chat: LocalAIChatSession) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Ask your notes").macFont(.title3.bold())
            if ai.canGenerate {
                Text("Answers come from your notes, with links. You can also ask for changes, links and new notes — you review each one before it's saved. Everything runs on this Mac.")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                let examples = store.current == nil
                    ? ["What did I decide about the trip?", "Create a note with my open tasks for the move", "Add milk to my shopping list"]
                    : ["Summarize this note", "What's still open in this note?", "Link this note to related notes"]
                ForEach(examples, id: \.self) { example in
                    Button { chat.draft = example; focused = true } label: {
                        Text(example).frame(maxWidth: .infinity, alignment: .leading).padding(8)
                            .background(.quaternary.opacity(0.35), in: RoundedRectangle(cornerRadius: 7))
                    }.buttonStyle(.plain)
                }
            } else {
                Text(ai.installed ? (ai.capabilities.limitation ?? "Preparing on-device AI…") : "Download the on-device models in Settings → On-device AI to chat with your notes. Nothing is sent to a server.")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder private func row(_ message: LocalAIConversation.Message, chat: LocalAIChatSession) -> some View {
        if message.role == "user" {
            Text(message.content).textSelection(.enabled).padding(10).frame(maxWidth: .infinity, alignment: .leading)
                .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 10))
        } else if message.content.isEmpty {
            HStack(spacing: 8) { ProgressView().controlSize(.small); Text(chat.status).foregroundStyle(.secondary) }
                .accessibilityIdentifier("localChat.thinking")
        } else {
            VStack(alignment: .leading, spacing: 10) {
                Text(Self.markdown(message.content)).textSelection(.enabled).lineSpacing(3).frame(maxWidth: .infinity, alignment: .leading)
                let proposals = chat.proposals[message.id] ?? []
                ForEach(proposals) { proposal in card(proposal, message: message.id, chat: chat) }
                if proposals.filter({ $0.state == .pending }).count > 1 {
                    Button("Apply All") { Task { await chat.applyAll(in: message.id, vault: store) } }.controlSize(.small)
                }
                HStack(spacing: 12) {
                    Button("Copy") { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(LocalAIChat.plain(message.content), forType: .string) }
                }.buttonStyle(.borderless).macFont(.caption).foregroundStyle(.secondary)
            }
        }
    }

    static func markdown(_ text: String) -> AttributedString {
        (try? AttributedString(markdown: text, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(text)
    }

    // MARK: Proposals

    private func card(_ proposal: LocalAIProposal, message: UUID, chat: LocalAIChatSession) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Label(proposal.title, systemImage: proposal.icon).macFont(.callout.bold()).lineLimit(2)
            preview(proposal)
            switch proposal.state {
            case .pending:
                HStack {
                    if !proposal.alternatives.isEmpty, let request = request(for: message, chat: chat) {
                        Menu("Other note") {
                            ForEach(proposal.alternatives, id: \.path) { hit in
                                Button(hit.title) { chat.discard(proposal, in: message); chat.send("\(request) (in the note “\(hit.title)”)", vault: store, currentPath: store.current?.path) }
                            }
                        }.menuStyle(.borderlessButton).fixedSize().help("The change is for a different note")
                    }
                    Spacer()
                    Button("Review…") { reviewing = Review(proposal: proposal, message: message) }
                    Button("Discard") { chat.discard(proposal, in: message) }
                    Button("Apply") { Task { await chat.apply(proposal, in: message, vault: store) } }.buttonStyle(.borderedProminent)
                }.controlSize(.small)
            case .applied(let written):
                HStack {
                    Label("Applied", systemImage: "checkmark.circle.fill").foregroundStyle(.green)
                    Spacer()
                    Button("Open") { Task { await store.openNote(written.path) } }
                    if written.before != nil { Button("Undo") { Task { await chat.undo(proposal, in: message, vault: store) } } }
                }.controlSize(.small).macFont(.caption)
            case .discarded:
                Text("Discarded").macFont(.caption).foregroundStyle(.secondary)
            case .undone:
                Text("Undone").macFont(.caption).foregroundStyle(.secondary)
            case .failed(let reason):
                Label(reason, systemImage: "exclamationmark.triangle").macFont(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.quaternary.opacity(0.3), in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(.quaternary))
    }

    @ViewBuilder private func preview(_ proposal: LocalAIProposal) -> some View {
        switch proposal.kind {
        case .change(let change):
            let lines = Self.changedLines(before: change.before, after: change.after)
            VStack(alignment: .leading, spacing: 1) {
                ForEach(Array(lines.prefix(8).enumerated()), id: \.offset) { _, line in
                    Text((line.added ? "+ " : "− ") + line.text).lineLimit(2)
                        .macFont(.system(size: 11, design: .monospaced))
                        .foregroundStyle(line.added ? Color.green : Color.red)
                }
                if lines.count > 8 { Text("\(lines.count - 8) more lines…").macFont(.caption).foregroundStyle(.secondary) }
            }
        case .properties(_, _, let ops, let before):
            let after = LocalAIPipelines.applying(ops, to: before)
            ForEach(Array(Set(ops.map(\.key))).sorted(), id: \.self) { key in
                Text("\(key): \(Self.display(before[key])) → \(after[key].map(Self.display) ?? "removed")").macFont(.caption)
            }
        case .newNote(let note):
            Text(note.body).lineLimit(6).macFont(.caption).foregroundStyle(.secondary)
        }
    }

    static func display(_ value: LocalAIPropertyValue?) -> String {
        switch value {
        case .text(let s): s
        case .list(let l): l.isEmpty ? "—" : l.joined(separator: ", ")
        case nil: "—"
        }
    }

    static func changedLines(before: String, after: String) -> [(added: Bool, text: String)] {
        let old = before.components(separatedBy: "\n"), new = after.components(separatedBy: "\n")
        return new.difference(from: old).map { change in
            switch change {
            case .remove(_, let line, _): (false, line)
            case .insert(_, let line, _): (true, line)
            }
        }.sorted { _, _ in false }
    }

    private func request(for message: UUID, chat: LocalAIChatSession) -> String? {
        let messages = chat.conversation.messages
        guard let i = messages.firstIndex(where: { $0.id == message }), i > 0, messages[i - 1].role == "user" else { return nil }
        return messages[i - 1].content
    }

    private func reviewSheet(_ review: Review, chat: LocalAIChatSession) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            Label(review.proposal.title, systemImage: review.proposal.icon).macFont(.title3.bold())
            switch review.proposal.kind {
            case .change(let change):
                MacHistoryDifferenceView(before: change.before, after: change.after).frame(minHeight: 300, maxHeight: 520)
            case .properties:
                preview(review.proposal)
            case .newNote(let note):
                Text(note.title).macFont(.headline)
                ScrollView { Text(note.body).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading) }.frame(minHeight: 200, maxHeight: 460)
            }
            HStack {
                Spacer()
                Button("Close") { reviewing = nil }.keyboardShortcut(.cancelAction)
                Button("Discard") { chat.discard(review.proposal, in: review.message); reviewing = nil }
                Button("Apply") { reviewing = nil; Task { await chat.apply(review.proposal, in: review.message, vault: store) } }
                    .keyboardShortcut(.defaultAction)
            }
        }.padding(20).frame(width: 680)
    }

    // MARK: Composer

    private func composer(_ chat: LocalAIChatSession) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            if let note = store.current {
                Label("Using “\(note.title)” as context", systemImage: "doc.text").macFont(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
            HStack(alignment: .bottom, spacing: 8) {
                TextField(ai.canGenerate ? "Ask about your notes…" : "Set up on-device AI to ask", text: Binding(get: { chat.draft }, set: { chat.draft = $0 }), axis: .vertical)
                    .textFieldStyle(.plain).lineLimit(1...6).focused($focused).disabled(!ai.canGenerate)
                    .onSubmit { send(chat) }
                    .accessibilityIdentifier("localChat.prompt")
                if chat.running {
                    Button { chat.stop() } label: { Image(systemName: "stop.circle.fill").font(.title2) }.buttonStyle(.borderless).help("Stop")
                } else {
                    Button { send(chat) } label: { Image(systemName: "arrow.up.circle.fill").font(.title2) }.buttonStyle(.borderless)
                        .disabled(!ai.canGenerate || chat.draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                        .keyboardShortcut(.return, modifiers: .command).help("Send (⌘↩)")
                        .accessibilityIdentifier("localChat.send")
                }
            }
            .padding(10).background(.quaternary.opacity(0.35), in: RoundedRectangle(cornerRadius: 10))
        }.padding(12)
    }

    private func send(_ chat: LocalAIChatSession) {
        guard ai.canGenerate else { return }
        chat.send(chat.draft, vault: store, currentPath: store.current?.path)
    }

    private func consumeQuestion(_ chat: LocalAIChatSession) {
        guard let question = store.localChatQuestion, ai.canGenerate, !chat.running else { return }
        store.localChatQuestion = nil
        chat.send(question, vault: store, currentPath: store.current?.path)
    }

    private func open(_ url: URL) -> OpenURLAction.Result {
        guard let path = LocalAIChat.path(from: url) else { return .systemAction }
        guard store.notes.contains(where: { $0.path == path && !$0.trashed }) else {
            chat.error = "That note is no longer in this vault."
            return .handled
        }
        Task { await store.openNote(path) }
        return .handled
    }
}
