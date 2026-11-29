import SwiftUI

/// The default folder itself is saved in the vault (see `NativeDefaultNoteFolder`).
/// Earlier versions kept it per Mac and vault location under `key`; that value
/// is migrated into the vault once and then removed.
enum MacNewNotePreferences {
    static func key(_ root: URL) -> String { "zerus.mac.defaultNoteFolder." + NativeHistory.hash(root.resolvingSymlinksInPath().standardizedFileURL.path) }
    static func ordinary(_ path: String) -> Bool {
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        return !parts.isEmpty && path != "assets" && !path.hasPrefix("assets/") && parts.allSatisfy {
            !$0.isEmpty && !$0.hasPrefix(".") && $0.range(of: #"[:\\\x00-\x1F]"#, options: .regularExpression) == nil
        }
    }
    static func legacy(_ root: URL, folders: [String]) -> String? {
        NativeDefaultNoteFolder.legacyPreference(UserDefaults.standard.string(forKey: key(root)), folders: folders)
    }
}

extension MacWorkspace {
    var defaultNoteFolder: String {
        _ = preferenceRevision
        guard let root else { return NativeDefaultNoteFolder.fallback }
        return NativeDefaultNoteFolder.resolve(stored: NativeDefaultNoteFolder.stored(noteDefaultsBytes), legacy: MacNewNotePreferences.legacy(root, folders: folders), folders: folders)
    }
    var defaultNoteFolderOptions: [String] {
        Set(folders + [defaultNoteFolder]).filter(MacNewNotePreferences.ordinary).sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }
    func setDefaultNoteFolder(_ folder: String, workspace expected: UUID) async throws {
        guard expected == workspaceID, root != nil, !busy, !preparingToClose, let io else { throw VaultFailure(message: "The vault changed or is busy. Reopen New notes settings.") }
        let value = try NativeDefaultNoteFolder.clean(folder)
        busy = true; defer { busy = false }
        let bytes = try await io.setDefaultNoteFolder(value)
        guard expected == workspaceID, let root else { return }
        UserDefaults.standard.removeObject(forKey: MacNewNotePreferences.key(root))
        adoptNoteDefaults(bytes)
    }
    /// Writes this Mac's earlier per-vault choice into the vault file once.
    func migrateLegacyDefaultNoteFolder() async {
        guard let root, let io, !preparingToClose else { return }
        let key = MacNewNotePreferences.key(root)
        guard UserDefaults.standard.object(forKey: key) != nil else { return }
        let origin = workspaceID
        do {
            if NativeDefaultNoteFolder.stored(noteDefaultsBytes) == nil, let legacy = MacNewNotePreferences.legacy(root, folders: folders) {
                let bytes = try await io.migrateDefaultNoteFolder(legacy)
                guard origin == workspaceID else { return }
                adoptNoteDefaults(bytes)
            }
            UserDefaults.standard.removeObject(forKey: key)
        } catch { if origin == workspaceID { issue = error.localizedDescription } }
    }
    /// Keeps the default with a renamed or moved folder, or forgets a trashed one.
    func updateDefaultNoteFolder(from source: String, to destination: String?, effective: String) async {
        guard let io, let root else { return }
        let origin = workspaceID, key = MacNewNotePreferences.key(root)
        if destination == nil, let legacy = UserDefaults.standard.string(forKey: key), NativeDefaultNoteFolder.within(legacy, folder: source) { UserDefaults.standard.removeObject(forKey: key) }
        do {
            try await io.updateDefaultNoteFolder(effective: effective, from: source, to: destination)
            guard origin == workspaceID else { return }
            adoptNoteDefaults(await io.noteDefaultsBytes())
        } catch { if origin == workspaceID { issue = "The default folder for new notes could not be updated. " + error.localizedDescription } }
    }
}

struct MacNewNoteSettingsView: View {
    @Bindable var workspace: MacWorkspace
    @Environment(\.dismiss) private var dismiss
    @State private var issue: String?
    @State private var workspaceID: UUID
    @State private var newFolder = ""
    @State private var saving = false
    @Environment(\.macSettingsEmbedded) private var embedded
    init(workspace: MacWorkspace) { self.workspace = workspace; _workspaceID = State(initialValue: workspace.workspaceID) }
    private var unavailable: Bool { workspace.workspaceID != workspaceID || workspace.busy || workspace.preparingToClose || saving }
    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            if !embedded { Text("New notes").macFont(.title2.bold()) }
            Text("Choose the default folder for new notes. It is used in All Notes and other sections without a selected folder.").foregroundStyle(.secondary)
            Picker("Default folder", selection: Binding(get: { workspace.defaultNoteFolder }, set: choose)) {
                ForEach(workspace.defaultNoteFolderOptions, id: \.self) { folder in
                    Text(folder.replacingOccurrences(of: "/", with: " / ")).tag(folder)
                }
            }.disabled(unavailable)
            HStack {
                TextField("New folder", text: $newFolder, prompt: Text("Folder name, such as Notes or Work/Projects")).onSubmit { choose(newFolder) }
                Button("Use Folder") { choose(newFolder) }.disabled(unavailable || newFolder.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }.disabled(unavailable)
            Text("Saved in this vault and shared by all your devices. A folder that does not exist yet is created when a note is first saved there. When you are browsing a folder, new notes stay in that folder. Explicit destinations such as Create linked note take precedence.").macFont(.caption).foregroundStyle(.secondary)
            if workspace.workspaceID != workspaceID { Text("The vault changed. Close and reopen New notes settings.").macFont(.caption).foregroundStyle(.red) }
            if let issue { Text(issue).macFont(.caption).foregroundStyle(.red) }
            if !embedded { HStack { Spacer(); Button("Done") { dismiss() }.keyboardShortcut(.cancelAction) } }
        }.macSettingsChrome(width: 460)
    }
    private func choose(_ folder: String) {
        guard !saving else { return }
        saving = true
        Task {
            defer { saving = false }
            do { try await workspace.setDefaultNoteFolder(folder, workspace: workspaceID); issue = nil; newFolder = "" }
            catch { issue = error.localizedDescription }
        }
    }
}

/// Shown by the toolbar's New note button so the destination folder (the
/// note's type) is chosen before the file is created.
struct MacNewNoteSheet: View {
    @Bindable var workspace: MacWorkspace
    @Environment(\.dismiss) private var dismiss
    @Environment(\.macTheme) private var theme
    @State private var title = ""
    @State private var folder: String
    @State private var collapsed: Set<String>
    @State private var creating = false
    @FocusState private var focus: Field?
    private enum Field: Hashable { case title, tree }
    private let workspaceID: UUID
    init(workspace: MacWorkspace) {
        self.workspace = workspace
        workspaceID = workspace.workspaceID
        let current = workspace.folderCollection && MacNewNotePreferences.ordinary(workspace.destination) ? workspace.destination : workspace.defaultNoteFolder
        _folder = State(initialValue: current)
        // Mirror the sidebar's collapsed folders, but always reveal the
        // preselected destination.
        _collapsed = State(initialValue: workspace.collapsedFolders.filter { !MacFolderOrdering.within(current, $0) || current == $0 })
    }
    /// Every destination plus its ancestors, in the sidebar's order.
    private var tree: [String] {
        var paths = Set(workspace.defaultNoteFolderOptions + [folder])
        for path in paths {
            var parts = path.split(separator: "/").map(String.init)
            while parts.count > 1 { parts.removeLast(); paths.insert(parts.joined(separator: "/")) }
        }
        return MacFolderOrdering(folders: Array(paths), preference: workspace.orderedFolders).ordered
    }
    private var visible: [String] {
        tree.filter { path in !collapsed.contains { path.hasPrefix($0 + "/") } }
    }
    private func hasChildren(_ path: String, in all: [String]) -> Bool { all.contains { $0.hasPrefix(path + "/") } }
    private var text: Color { theme.color(.text) }
    private var accent: Color { theme.color(.accent) }
    var body: some View {
        let all = tree, rows = visible
        VStack(alignment: .leading, spacing: 14) {
            Text("New note").macFont(.title2.bold())
            TextField("Title", text: $title, prompt: Text("Untitled").foregroundStyle(text.opacity(0.4)))
                .textFieldStyle(.plain).focused($focus, equals: .title).onSubmit(create)
                .padding(.horizontal, 10).padding(.vertical, 7)
                .background(text.opacity(0.06), in: RoundedRectangle(cornerRadius: 7))
                .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(focus == .title ? accent.opacity(0.8) : text.opacity(0.15), lineWidth: focus == .title ? 2 : 1))
                .onKeyPress(.downArrow) { move(1, rows); return .handled }
                .onKeyPress(.upArrow) { move(-1, rows); return .handled }
            Text("Folder").macFont(.headline)
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 1) {
                        ForEach(rows, id: \.self) { path in row(path, expandable: hasChildren(path, in: all)).id(path) }
                    }.padding(5)
                }
                .frame(height: 260)
                .background(text.opacity(0.04), in: RoundedRectangle(cornerRadius: 8))
                .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(focus == .tree ? accent.opacity(0.6) : text.opacity(0.12)))
                .focusable().focused($focus, equals: .tree).focusEffectDisabled()
                .onKeyPress(.downArrow) { move(1, rows); return .handled }
                .onKeyPress(.upArrow) { move(-1, rows); return .handled }
                .onKeyPress(.rightArrow) { setCollapsed(folder, false, all); return .handled }
                .onKeyPress(.leftArrow) {
                    if hasChildren(folder, in: all), !collapsed.contains(folder) { collapsed.insert(folder) }
                    else if let slash = folder.lastIndex(of: "/") { folder = String(folder[..<slash]) }
                    return .handled
                }
                .onAppear { proxy.scrollTo(folder, anchor: .center) }
                .onChange(of: folder) { _, value in withAnimation(.easeOut(duration: 0.12)) { proxy.scrollTo(value) } }
            }
            if workspace.workspaceID != workspaceID { Text("The vault changed. Close and try again.").macFont(.caption).foregroundStyle(.red) }
            HStack {
                if creating { ProgressView().controlSize(.small) }
                Text(folder.replacingOccurrences(of: "/", with: " › ")).macFont(.caption).foregroundStyle(text.opacity(0.55)).lineLimit(1).truncationMode(.head)
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Create", action: create).keyboardShortcut(.defaultAction).buttonStyle(.borderedProminent).tint(accent)
                    .disabled(creating || workspace.busy || workspace.workspaceID != workspaceID)
            }
        }
        .foregroundStyle(text)
        .padding(24).frame(width: 440)
        .background(theme.color(.surface))
        .onAppear { focus = .title }
    }
    private func row(_ path: String, expandable: Bool) -> some View {
        let selected = path == folder
        let depth = path.filter { $0 == "/" }.count
        return HStack(spacing: 0) {
            Button { setCollapsed(path, !collapsed.contains(path), tree) } label: {
                Image(systemName: collapsed.contains(path) ? "chevron.right" : "chevron.down")
                    .macFont(.system(size: 9, weight: .semibold)).foregroundStyle(text.opacity(0.5))
                    .frame(width: 18).frame(maxHeight: .infinity).contentShape(Rectangle())
            }.buttonStyle(MacBoxButtonStyle()).disabled(!expandable).opacity(expandable ? 1 : 0)
                .accessibilityLabel((collapsed.contains(path) ? "Expand " : "Collapse ") + path)
            Button { folder = path } label: {
                HStack(spacing: 7) {
                    MacFolderIcon(value: workspace.folderIcon(path), size: 15).foregroundStyle(selected ? accent : text.opacity(0.6))
                    Text((path as NSString).lastPathComponent).lineLimit(1)
                    Spacer(minLength: 4)
                    if path == workspace.defaultNoteFolder { Text("Default").macFont(.caption).foregroundStyle(text.opacity(0.5)) }
                }.padding(.vertical, 5).padding(.trailing, 8).contentShape(Rectangle())
            }.buttonStyle(MacBoxButtonStyle()).accessibilityAddTraits(selected ? .isSelected : [])
                .simultaneousGesture(TapGesture(count: 2).onEnded { folder = path; create() })
        }
        .padding(.leading, CGFloat(depth) * 14)
        .background(selected ? accent.opacity(0.16) : .clear, in: RoundedRectangle(cornerRadius: 6))
    }
    private func move(_ step: Int, _ rows: [String]) {
        guard !rows.isEmpty else { return }
        let index = rows.firstIndex(of: folder) ?? (step > 0 ? -1 : rows.count)
        folder = rows[max(0, min(rows.count - 1, index + step))]
    }
    private func setCollapsed(_ path: String, _ value: Bool, _ all: [String]) {
        guard hasChildren(path, in: all) else { return }
        if value {
            collapsed.insert(path)
            if folder.hasPrefix(path + "/") { folder = path }
        } else { collapsed.remove(path) }
    }
    private func create() {
        guard !creating, workspace.workspaceID == workspaceID else { return }
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines)
        creating = true
        Task {
            let created = await workspace.createNote(title: name.isEmpty ? "Untitled" : name, folder: folder)
            creating = false
            if created != nil { dismiss() }
        }
    }
}
