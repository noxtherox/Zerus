import XCTest
#if os(macOS)
@testable import Zerus_Native
#else
@testable import ZerusNative
#endif

/// The vault-wide default folder for new notes (`.zerus/note-defaults.json`).
final class NativeDefaultNoteFolderTests: XCTestCase {
    private var root: URL!
    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }
    override func tearDownWithError() throws { try? FileManager.default.removeItem(at: root) }
    private func write(_ path: String, _ text: String) throws {
        let file = root.appendingPathComponent(path)
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(text.utf8).write(to: file)
    }
    private func defaultsObject() throws -> [String: Any]? {
        try JSONSerialization.jsonObject(with: Data(contentsOf: root.appendingPathComponent(NativeDefaultNoteFolder.path))) as? [String: Any]
    }

    func testResolutionPrefersTheVaultFileThenLegacyThenAnInboxFolderThenNotes() {
        let file = Data(#"{"version":1,"defaultFolder":"Projects/Research"}"#.utf8)
        let folders = ["inbox", "Work"]
        XCTAssertEqual(NativeDefaultNoteFolder.resolve(stored: NativeDefaultNoteFolder.stored(file), legacy: "Work", folders: folders), "Projects/Research")
        XCTAssertEqual(NativeDefaultNoteFolder.resolve(stored: nil, legacy: "Work", folders: folders), "Work")
        XCTAssertEqual(NativeDefaultNoteFolder.resolve(stored: nil, legacy: nil, folders: folders), "inbox", "An existing Inbox keeps its actual spelling")
        XCTAssertEqual(NativeDefaultNoteFolder.resolve(stored: nil, legacy: nil, folders: ["Work", "Work/Inbox"]), "Notes", "Only a top-level Inbox counts")
        XCTAssertEqual(NativeDefaultNoteFolder.resolve(stored: nil, legacy: nil, folders: []), NativeDefaultNoteFolder.fallback)
        XCTAssertEqual(NativeDefaultNoteFolder.fallback, "Notes")
    }

    func testInvalidFilesAndValuesAreTreatedAsAbsent() {
        for raw in ["", "not json", "[]", #"{"version":1}"#, #"{"defaultFolder":42}"#, #"{"defaultFolder":""}"#, #"{"defaultFolder":".hidden"}"#,
                    #"{"defaultFolder":"assets"}"#, #"{"defaultFolder":"assets/x"}"#, #"{"defaultFolder":"a//b"}"#, #"{"defaultFolder":"a:b"}"#,
                    #"{"defaultFolder":"a\\b"}"#, #"{"defaultFolder":"a/b/c/d/e/f/g/h/i"}"#, #"{"defaultFolder":"/Notes"}"#] {
            XCTAssertNil(NativeDefaultNoteFolder.stored(Data(raw.utf8)), raw)
        }
        XCTAssertNil(NativeDefaultNoteFolder.stored(Data(("{\"defaultFolder\":\"" + String(repeating: "x", count: 101) + "\"}").utf8)))
        XCTAssertEqual(NativeDefaultNoteFolder.stored(Data(("{\"defaultFolder\":\"" + String(repeating: "x", count: 100) + "\"}").utf8)), String(repeating: "x", count: 100))
        XCTAssertEqual(NativeDefaultNoteFolder.stored(Data(#"{"defaultFolder":"a/b/c/d/e/f/g/h"}"#.utf8)), "a/b/c/d/e/f/g/h")
        XCTAssertNil(NativeDefaultNoteFolder.stored(nil))
    }

    func testLegacyInboxMeansTheDefaultUnlessThatFolderExists() {
        XCTAssertNil(NativeDefaultNoteFolder.legacyPreference("Inbox", folders: ["Work"]), "Earlier iPhone builds saved Inbox to mean the vault root")
        XCTAssertEqual(NativeDefaultNoteFolder.legacyPreference("Inbox", folders: ["Inbox", "Work"]), "Inbox")
        XCTAssertEqual(NativeDefaultNoteFolder.legacyPreference(" Work/Sub ", folders: []), "Work/Sub")
        XCTAssertNil(NativeDefaultNoteFolder.legacyPreference("../Outside", folders: []))
        XCTAssertNil(NativeDefaultNoteFolder.legacyPreference(nil, folders: []))
    }

    func testWritingPreservesUnknownKeysSortsKeysAndRemovesOnlyTheFolder() throws {
        let original = Data(#"{"zeta":{"keep":true},"defaultFolder":"Old","alpha":[1,2]}"#.utf8)
        let written = try NativeDefaultNoteFolder.updating(original, folder: "Notes/Daily")
        let object = try XCTUnwrap(JSONSerialization.jsonObject(with: written) as? [String: Any])
        XCTAssertEqual(object["defaultFolder"] as? String, "Notes/Daily"); XCTAssertEqual(object["version"] as? Int, 1)
        XCTAssertEqual((object["zeta"] as? [String: Bool])?["keep"], true); XCTAssertEqual(object["alpha"] as? [Int], [1, 2])
        let text = String(decoding: written, as: UTF8.self)
        let order = ["alpha", "defaultFolder", "version", "zeta"].map { try! XCTUnwrap(text.range(of: "\"" + $0 + "\"")).lowerBound }
        XCTAssertEqual(order, order.sorted()); XCTAssertTrue(text.contains("Notes/Daily"), "Slashes stay readable")
        let removed = try XCTUnwrap(JSONSerialization.jsonObject(with: NativeDefaultNoteFolder.updating(written, folder: nil)) as? [String: Any])
        XCTAssertNil(removed["defaultFolder"]); XCTAssertNotNil(removed["zeta"]); XCTAssertEqual(removed["version"] as? Int, 1)
        XCTAssertThrowsError(try NativeDefaultNoteFolder.updating(nil, folder: "assets/images"))
        XCTAssertEqual(NativeDefaultNoteFolder.stored(try NativeDefaultNoteFolder.updating(Data("broken".utf8), folder: "Notes")), "Notes")
    }

    func testVaultWritesUseTheRecordedTransactionAndFollowRenamesAndTrash() async throws {
        let io = VaultFiles(root: root)
        try write(NativeDefaultNoteFolder.path, #"{"foreign":"keep","version":1}"#)
        try await io.setDefaultNoteFolder("Work/Sub")
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Work/Sub"); XCTAssertEqual(try defaultsObject()?["foreign"] as? String, "keep")
        let scanned = try await io.scan()
        XCTAssertEqual(scanned.noteDefaultsBytes.flatMap(NativeDefaultNoteFolder.stored), "Work/Sub")
        // A migration never replaces a valid shared value.
        _ = try await io.migrateDefaultNoteFolder("Other")
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Work/Sub")
        try await io.updateDefaultNoteFolder(effective: "Work/Sub", from: "Elsewhere", to: "Moved")
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Work/Sub")
        try await io.updateDefaultNoteFolder(effective: "Work/Sub", from: "Work", to: "Archive/Work")
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Archive/Work/Sub")
        try await io.updateDefaultNoteFolder(effective: "Archive/Work/Sub", from: "Archive", to: nil)
        XCTAssertNil(try defaultsObject()?["defaultFolder"]); XCTAssertEqual(try defaultsObject()?["foreign"] as? String, "keep")
        // An Inbox folder used only through the fallback follows its rename.
        try await io.updateDefaultNoteFolder(effective: "Inbox", from: "Inbox", to: "Notes")
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Notes")
    }

    func testReviewedFolderRenameMovesTheDefaultInTheSameChange() async throws {
        try write("Work/Sub/A.md", "# A\n")
        try write(NativeDefaultNoteFolder.path, #"{"defaultFolder":"Work/Sub","other":1,"version":1}"#)
        let io = VaultFiles(root: root)
        let snapshot = try await io.relationDefinitionSnapshot()
        let plan = try await io.prepareFolderRename(snapshot, source: "Work", destination: "Projects")
        XCTAssertTrue(plan.changes.contains { $0.path == NativeDefaultNoteFolder.path })
        _ = try await io.applyFolderRename(plan)
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Projects/Sub"); XCTAssertEqual(try defaultsObject()?["other"] as? Int, 1)
    }

    func testRootNotesHaveAnEmptyFolderAndARealInboxIsOrdinary() {
        XCTAssertEqual(NoteDocument(path: "Root.md", content: "# Root\n", modified: Date()).folder, "")
        XCTAssertEqual(NoteDocument(path: "Inbox/A.md", content: "# A\n", modified: Date()).folder, "Inbox")
        XCTAssertEqual(NativeVaultRoot.label(""), "Vault root"); XCTAssertEqual(NativeVaultRoot.label("Inbox"), "Inbox")
        XCTAssertTrue(NativeVaultRoot.isRoot("")); XCTAssertFalse(NativeVaultRoot.isRoot("Inbox"))
    }

    #if !os(macOS)
    @MainActor
    func testStoreMigratesALegacyDeviceChoiceOnceAndCreatesDefaultNotesInARealFolder() async throws {
        let preferences = NativeVaultPreferencesBackup(); addTeardownBlock { preferences.restore() }
        try write("Root.md", "# Root\n")
        let store = VaultStore(); await store.open(root)
        let id = try XCTUnwrap(store.activeVaultID)
        addTeardownBlock { UserDefaults.standard.removeObject(forKey: NativeNoteDefaults.key(id)) }
        XCTAssertEqual(store.defaultNoteFolder, "Notes")
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.appendingPathComponent(NativeDefaultNoteFolder.path).path), "The fallback writes nothing")
        XCTAssertFalse(store.folders.contains(""), "Root notes are not a folder")
        let created = await store.createNote(title: "Default", workspace: store.workspaceID)
        XCTAssertEqual(created?.path, "Notes/Default.md", "A default note is never created at the vault root")
        XCTAssertTrue(FileManager.default.fileExists(atPath: root.appendingPathComponent("Notes/Default.md").path))
        let rooted = await store.createNote(title: "Rooted", folder: "", workspace: store.workspaceID)
        XCTAssertEqual(rooted?.path, "Rooted.md", "An explicit empty folder is the vault root")

        UserDefaults.standard.set("Work/Projects", forKey: NativeNoteDefaults.key(id))
        XCTAssertEqual(store.defaultNoteFolder, "Work/Projects", "An unmigrated device choice still applies")
        await store.migrateLegacyDefaultNoteFolder()
        XCTAssertNil(UserDefaults.standard.object(forKey: NativeNoteDefaults.key(id)))
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Work/Projects")
        XCTAssertEqual(store.defaultNoteFolder, "Work/Projects")
        // The vault value wins over a later device value, which is then dropped.
        UserDefaults.standard.set("Other", forKey: NativeNoteDefaults.key(id))
        await store.migrateLegacyDefaultNoteFolder()
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Work/Projects")
        XCTAssertNil(UserDefaults.standard.object(forKey: NativeNoteDefaults.key(id)))

        try await store.setDefaultNoteFolder(" Journal ", workspace: store.workspaceID)
        XCTAssertEqual(store.defaultNoteFolder, "Journal"); XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Journal")
        do { try await store.setDefaultNoteFolder("assets", workspace: store.workspaceID); XCTFail("assets is not a note folder") } catch {}
    }

    @MainActor
    func testLegacyInboxMeaningTheRootIsNotMigratedButARealInboxIs() async throws {
        let preferences = NativeVaultPreferencesBackup(); addTeardownBlock { preferences.restore() }
        try write("Root.md", "# Root\n")
        let store = VaultStore(); await store.open(root)
        let id = try XCTUnwrap(store.activeVaultID)
        addTeardownBlock { UserDefaults.standard.removeObject(forKey: NativeNoteDefaults.key(id)) }
        UserDefaults.standard.set("Inbox", forKey: NativeNoteDefaults.key(id))
        XCTAssertEqual(store.defaultNoteFolder, "Notes")
        await store.migrateLegacyDefaultNoteFolder()
        XCTAssertNil(UserDefaults.standard.object(forKey: NativeNoteDefaults.key(id)))
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.appendingPathComponent(NativeDefaultNoteFolder.path).path))
        XCTAssertEqual(store.notes.first { $0.path == "Root.md" }?.folder, "")

        try write("Inbox/Kept.md", "# Kept\n"); await store.refresh()
        XCTAssertEqual(store.defaultNoteFolder, "Inbox", "An existing Inbox folder keeps older vaults unchanged")
        XCTAssertTrue(store.folders.contains("Inbox"))
        UserDefaults.standard.set("Inbox", forKey: NativeNoteDefaults.key(id))
        await store.migrateLegacyDefaultNoteFolder()
        XCTAssertEqual(try defaultsObject()?["defaultFolder"] as? String, "Inbox")
        let created = await store.createNote(title: "Filed", workspace: store.workspaceID)
        XCTAssertEqual(created?.path, "Inbox/Filed.md", "A real Inbox is an ordinary folder")
    }
    #endif
}
