import SwiftUI

enum NativeDateFormat: String, CaseIterable, Identifiable {
    case dayFirst = "DD/MM/YYYY", monthFirst = "MM/DD/YYYY", iso = "YYYY-MM-DD", dotted = "DD.MM.YYYY"
    static let key = "zerus.native.dateFormat"
    var id: String { rawValue }

    func string(day: String) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        guard NativeTask.parseDay(day, calendar: calendar) != nil else { return day }
        let parts = day.split(separator: "-").map(String.init)
        return rawValue.replacingOccurrences(of: "YYYY", with: parts[0])
            .replacingOccurrences(of: "MM", with: parts[1]).replacingOccurrences(of: "DD", with: parts[2])
    }
    func string(date: Date, calendar: Calendar = .current, time: Bool = false) -> String {
        let day = string(day: NativeTask.day(date, calendar: calendar))
        return time ? day + " · " + date.formatted(date: .omitted, time: .shortened) : day
    }
}

/// Display preferences never change the ISO calendar days kept in vault files.
struct NativeDateText: View {
    @AppStorage(NativeDateFormat.key) private var format = NativeDateFormat.dayFirst.rawValue
    private let day: String?
    private let date: Date?
    private let time: Bool
    init(day: String) { self.day = day; date = nil; time = false }
    init(_ date: Date, time: Bool = false) { day = nil; self.date = date; self.time = time }
    var body: some View {
        let choice = NativeDateFormat(rawValue: format) ?? .dayFirst
        Text(day.map { choice.string(day: $0) } ?? choice.string(date: date!, time: time))
    }
}

/// Before the vault file (`NativeDefaultNoteFolder`), this device saved the
/// default folder per vault. The value is migrated into the vault once.
enum NativeNoteDefaults {
    static func key(_ vault: UUID) -> String { "zerus.native.defaultNoteFolder." + vault.uuidString.lowercased() }
    static func legacy(_ vault: UUID?, folders: [String]) -> String? {
        guard let vault else { return nil }
        return NativeDefaultNoteFolder.legacyPreference(UserDefaults.standard.string(forKey: key(vault)), folders: folders)
    }
}

struct NativeGeneralSettingsView: View {
    @Environment(VaultStore.self) private var vault
    @AppStorage(NativeDateFormat.key) private var dateFormat = NativeDateFormat.dayFirst.rawValue
    @AppStorage("zerus.native.noteLinkShortcuts") private var noteLinkShortcuts = true
    @AppStorage("zerus.native.codeBlocks") private var codeBlocks = false
    @AppStorage(NativeNoteSort.preferenceKey) private var defaultSort = NativeNoteSort.fallback.rawValue
    let vaultID: UUID
    let workspaceID: UUID
    init(vaultID: UUID, workspaceID: UUID) { self.vaultID = vaultID; self.workspaceID = workspaceID }
    private var active: Bool { vault.activeVaultID == vaultID && vault.workspaceID == workspaceID && !vault.switchingVault }
    var body: some View {
        Form {
            Section {
                Toggle("Note link shortcuts", isOn: $noteLinkShortcuts).accessibilityIdentifier("settings.noteLinkShortcuts")
                Toggle("Code blocks", isOn: $codeBlocks).accessibilityIdentifier("settings.codeBlocks")
            } header: { Text("Editor") } footer: { Text("Type @ or [[ to find and link a note. Code blocks enables toolbar insertion, typing ``` followed by Return, and pasting fenced code. When off, pasted fences stay text and existing blocks remain editable. Markdown source always keeps its exact syntax.") }
            Section {
                Picker("Date format", selection: $dateFormat) {
                    ForEach(NativeDateFormat.allCases) { Text($0.rawValue).tag($0.rawValue) }
                }.accessibilityIdentifier("settings.dateFormat")
                LabeledContent("Example") { NativeDateText(day: "2026-12-31").accessibilityIdentifier("settings.dateExample") }
            } header: { Text("Dates") } footer: {
                Text("Used for date properties, task dates and completion dates on this device. Calendar dates in your files keep their original format. System date pickers follow your iPhone’s region settings.")
            }
            Section {
                NavigationLink {
                    NativeDefaultFolderView(selection: vault.defaultNoteFolder, folders: vault.folders) { folder in
                        try await vault.setDefaultNoteFolder(folder, workspace: workspaceID)
                    }.disabled(!active)
                } label: { LabeledContent("Default folder", value: vault.defaultNoteFolder) }
                    .accessibilityIdentifier("settings.defaultFolder")
            } header: { Text("New notes") } footer: {
                Text("Used when creating a note from All notes. Saved in this vault and shared by all your devices. A folder that does not exist yet is created when a note is first saved there.")
            }
            Section {
                Picker("Default sort", selection: Binding(get: { NativeNoteSort(rawValue: defaultSort)?.rawValue ?? NativeNoteSort.fallback.rawValue }, set: { defaultSort = $0 })) {
                    ForEach(NativeNoteSort.allCases) { Text($0.rawValue).tag($0.rawValue) }
                }.accessibilityIdentifier("settings.defaultSort")
            } header: { Text("Note lists") } footer: {
                Text("Note lists open with this order on this device. You can still change the sort for a list from its filters; Clear all filters returns to this order.")
            }
        }.navigationTitle("General").navigationBarTitleDisplayMode(.inline).disabled(!active)
    }
}

private struct NativeDefaultFolderView: View {
    @Environment(\.dismiss) private var dismiss
    let selection: String
    let folders: [String]
    let choose: (String) async throws -> Void
    @State private var path = ""
    @State private var issue: String?
    @State private var saving = false
    private var choices: [String] {
        Array(Set([selection] + folders)).filter { NativeDefaultNoteFolder.validated($0) != nil }.sorted()
    }
    private func use(_ folder: String) {
        guard !saving else { return }
        saving = true
        Task {
            defer { saving = false }
            do { try await choose(folder); dismiss() } catch { issue = error.localizedDescription }
        }
    }
    var body: some View {
        Form {
            Section("Choose a folder") {
                ForEach(choices, id: \.self) { folder in
                    Button { use(folder) } label: {
                        HStack { Label(folder, systemImage: "folder"); Spacer(); if selection == folder { Image(systemName: "checkmark") } }
                    }.accessibilityIdentifier("settings.folder." + folder)
                }
            }
            Section {
                TextField("Work/Projects", text: $path).textInputAutocapitalization(.never).autocorrectionDisabled()
                    .accessibilityLabel("New default folder path").accessibilityIdentifier("settings.folder.path")
                if let issue { Text(issue).font(.caption).foregroundStyle(.red).accessibilityIdentifier("settings.folder.error") }
                Button("Use this folder") {
                    do { use(try NativeDefaultNoteFolder.clean(path)) }
                    catch { issue = error.localizedDescription }
                }.disabled(saving || path.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty).accessibilityIdentifier("settings.folder.use")
            } header: { Text("Another folder") } footer: { Text("Separate nested folder names with /. Your notes stay where they are.") }
        }.navigationTitle("Default folder").navigationBarTitleDisplayMode(.inline)
    }
}
