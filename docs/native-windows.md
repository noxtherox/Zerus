# Native Windows app (WinUI 3)

`native-windows/` is the in-progress **native WinUI 3 app**, written in C# on
.NET 10 with the Windows App SDK. Like the native macOS and iOS apps, it is meant to replace the
Tauri/React app on its platform. Until it reaches parity, **Windows releases
continue to ship the Tauri installer and Store MSIX** (see `docs/WINDOWS.md`);
nothing in this folder is part of a release.

## Layout

| Path | Purpose |
| --- | --- |
| `native-windows/src/Zerus.Core` | C# port of `src-tauri/crates/zerus-core`: frontmatter, reserved `zerus-*` metadata and migrations, portable paths, vault scan/diagnostics, manifest and the CLI vault registry. No WinUI dependency. |
| `native-windows/src/Zerus.App` | The WinUI 3 app (unpackaged, self-contained Windows App SDK). |
| `native-windows/tests/Zerus.Core.Tests` | xUnit v3 tests: direct ports of every Rust `#[test]` in `zerus-core` plus Windows-specific checks. |

Build output goes to `artifacts/native-windows/` (git-ignored) via
`native-windows/Directory.Build.props`.

## Prerequisites

- Windows 10 2004 (19041) or newer, x64 or ARM64
- .NET 10 SDK, pinned by `native-windows/global.json`
  (`winget install Microsoft.DotNet.SDK.10`)
- For `windows:native:publish` only: Visual Studio 2022 Build Tools with
  **Desktop development with C++** (Native AOT needs the MSVC linker). This
  is the same workload the Tauri build already requires:
  `winget install Microsoft.VisualStudio.2022.BuildTools --override "--quiet --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"`.

Visual Studio is not needed for day-to-day work; `dotnet build` compiles the
XAML. NuGet versions: Windows App SDK 2.7.0, Windows SDK BuildTools
10.0.28000.2957, C#/WinRT projection `WindowsSdkPackageVersion` 10.0.26100.87.

## Commands

```powershell
pnpm windows:native:test                  # Zerus.Core parity tests
pnpm windows:native:build                 # Debug build
pnpm windows:native:run [vault-folder]    # build and launch, optionally on a vault
pnpm windows:native:publish               # Release Native AOT publish
```

Or open `native-windows/Zerus.Windows.slnx` in Visual Studio or Rider.

## Vault-format parity

`Zerus.Core` must read and write vault files byte-for-byte like the Rust core
and the Swift apps. It deliberately reproduces Rust semantics where .NET
differs:

- Files are strict UTF-8 and a byte-order mark stays part of the content
  (`File.ReadAllText` would strip it). CRLF/LF style is preserved on edits.
- Revisions are `sha256:` of the exact UTF-8 bytes; `NoteEdit.AtomicWrite`
  refuses to overwrite a note whose revision changed since it was read.
- `str::lines`, `split_once`, ASCII-only case folding, Rust's `f64` grammar,
  `Path::extension`/`file_stem`, and component-wise path ordering are
  reimplemented in `RustText`/`Vault`, not approximated with .NET defaults.
- Directory scans skip symbolic links and junctions but **not** cloud
  placeholders (OneDrive/iCloud files are reparse points without a link target).

When `zerus-core` changes, port the change and its tests here in the same
commit. The Rust test names are kept verbatim in `RustParityTests.cs`.

## App behaviour so far

- Opens a vault folder with the Windows App SDK folder picker, or the folder
  passed as the first command-line argument.
- **Files from Explorer** (MacDesktopFileOpen, `App.Launch.cs`): `Zerus.exe
  <file.md>` opens a note in the vault a window shows, else in the vault that
  contains it (nearest folder with `.zerus/`, or one the CLI or this app
  knows) in a new window, else as an external note. Only one instance runs:
  a later launch hands its arguments to it through Windows App SDK
  `AppInstance` redirection (works unpackaged) and exits. Settings › General
  › "Open .md files with Zerus" adds the `Zerus.WinUI.Markdown` ProgID and
  `OpenWithProgids` entries for `.md`/`.markdown` under
  `HKCU\Software\Classes` (removable there too), plus
  `Applications\Zerus.exe` so "Open with › Choose another app" can open any
  document with Zerus (an entry another program owns is left alone); Windows
  only lets the user choose the default app, so it then opens Default apps.
  Any other document opens in the Files hub as a file note that keeps its
  original connection (an existing note for the same file opens instead).
- **Search file contents**: plain-text formats and PDF text (PdfPig, a
  managed Apache-2.0 library that compiles under Native AOT without IL
  warnings; the Mac uses PDFKit). Search Everything's Refresh button re-reads
  the vault and file contents.
- **Interface zoom and text size** (Settings › Appearance, MacInterfaceZoom /
  MacInterfaceText, `InterfaceScale.cs`): zoom lays the window content out at
  the unscaled size and draws it with a render transform; the main window's
  drawn title bar stays at 100 % so its drag region matches Windows'.
  Flyouts, menus and dialogs are not zoomed. Text size overrides the
  application's font-size resources and text styles and applies live: open
  windows swap text that took an older style for the new one and re-read
  their theme resources (`InterfaceScale.Track` registers auxiliary windows).
- **On-device AI** is implemented over the Windows language model but runs
  only where Windows offers it (package identity through the sparse package,
  a Copilot+ PC or supported GPU); see "On-device AI and the sparse package".
- At launch, reopens the last vault chosen in this app. Otherwise the welcome
  screen offers Open Vault…, New Vault…, this PC's recent vaults (icons,
  More › Change Icon…/Show in File Explorer/Remove from Recents, which never
  touches the folder; the first five, then Show All; the 12 most recent are
  kept) and the other vaults known to the CLI (`%APPDATA%\zerus\vaults.json`, read only). The
  registry's "default" can be stale, so it is never opened automatically.
- New Vault… (welcome screen and the sidebar vault menu; macOS
  `createVault()`) asks for a name (default "Notes") and a location
  (Documents; under automation none until Choose…, which uses
  `ZERUS_TEST_PICK_FOLDER`), creates only the empty folder
  (`Zerus.Core/RecentVaultList.Create`; an existing name is refused) and
  opens it.
- A recent vault whose folder is missing stays listed as "Unavailable"
  (UIA name "Reconnect <name>"); opening it offers **Reconnect this vault…**,
  whose folder picker (`ZERUS_TEST_PICK_FOLDER` under automation) opens the
  chosen folder, which replaces the missing entry and keeps its icon
  (`Models/RecentVaults.Reconnect`).
- Each window's size, position and maximized state are restored per window
  slot from `windows.json` in the device folder (`ZERUS_DEVICE_DIR` under
  automation; `MainWindow.Placement.cs`), only when the saved frame is still
  on a display. The inspector's visibility is remembered per vault
  (`inspector` in the device folder's `sidebar\<hash>.json`,
  `MainWindow.InspectorState.cs`).
- Per-device preferences live in `%LOCALAPPDATA%\Zerus\WinUI\settings.json`
  (appearance defaults to Light, like the Mac's `zerus.mac.appearance`; a
  saved choice is kept). Vault-wide choices live in the vault's `.zerus/`
  files in the Apple formats; the app writes them only when you change them.
- Sidebar: All notes, Pinned, Tasks, Links, Files and External Notes
  (each can be hidden), the folder tree with counts, icons and a device-local
  order, then Archive and Trash. Folders and smart collections show a list,
  Table, Gallery, Kanban or Calendar view with the Mac's sort and filter
  panel. Archived and trashed notes appear only in their own collections.
- Notes that are not valid UTF-8 are skipped and reported, never modified.
- **Outside changes** (other apps, iCloud/OneDrive sync, other devices): a
  `FileSystemWatcher` (debounced 500 ms), a 60 s poll and window activation
  all trigger `Vault.Reconcile`, which re-reads only notes whose modification
  time changed and reports removed paths. The list and sidebar follow;
  folders and `.zerus/type-icons.json` folder icons changed outside the app
  rebuild the sidebar, keeping the selection and folder state
  (`MainWindow.SyncFolders.cs`), and note defaults are read on every use. The
  open note reloads when it has no unsaved edits; with unsaved edits it shows
  the conflict bar instead. If the open note is moved (same `zerus-id`) it
  stays open at its new path; if it is deleted or moved while it has unsaved
  edits, those edits are written back to its original path so nothing typed
  is lost.
- Diagnostics: unexpected errors are appended to `%TEMP%\Zerus-WinUI.log`.
- UI tests: with `ZERUS_AUTOMATION=1` the window opens without activating,
  never takes text focus programmatically, and does not save settings. Drive
  it with UI Automation patterns (Invoke, Selection) rather than synthesized
  input, so a test can't type into whatever the user is using.

## Note operations

`Zerus.Core/NoteOperations` reproduces the Apple apps' file results
(`native-ios/Sources`, which the macOS app also compiles):

- **New note** (button or Ctrl+N): created in the selected folder, else
  `defaultFolder` from `.zerus/note-defaults.json`, else an existing top-level
  `Inbox` folder, else `Notes`. The file is `Untitled.md` (`Untitled 2.md`…
  when taken, never overwriting) containing a `zerus-id` header and `# Untitled`
  (LF line endings); the title is then selected for typing.
- **Pin / Archive** (note context menu, or the ⋯ menu above the note) write
  `zerus-pinned` / `zerus-archived` in place: an existing line keeps its key
  spelling and comment, a new one goes before the closing `---`, and undoing
  writes `false` instead of removing the key. Line endings and BOM are kept.
- **Move to Trash** (Delete in the note list) moves the file to
  `.trash/<original path>`; **Restore** moves it back. Both add ` 2`, ` 3`…
  when the destination is taken and write nothing into the note.
- **Rename** (F2 or the menus) changes the first `# ` title and the file name
  (`NoteOperations.SuggestedFileName`); **Move to…** picks another folder.
  `Zerus.Core/NoteMoves` ports the Apple `prepareMove`/`prepareRename`: links
  to the note elsewhere become stable `[[zerus:<id>|label]]` links (adding a
  `zerus-id` to the target when missing), and relative links inside a moved
  note are rebased. `Apply` checks every file first, creates the destination,
  rewrites other notes, and deletes the source last, so a failure can leave a
  duplicate but never lose a note.
- Relation properties are maintained like the Apple apps
  (`RelationMaintenance.cs`, port of `NativeRelationMaintenance`): incoming
  relation values are retargeted, definitions in `.zerus/properties.json` are
  created, paired or re-keyed when a note crosses a relation type folder, and
  `.zerus/tasks.json` `linkedNoteIds` follow a file rename. JSON is written in
  Apple's exact formats (`AppleJson.cs`).
- A saved link or file note can be moved (filed) out of `.zerus/links` or
  `.zerus/files`; every plan that writes a saved link carries
  `.zerus/links.json` like the Apple `includingSavedLinkIndex`. Renaming a
  saved link stays refused.
- Moves and renames are **refused** (with a message pointing to the Mac or
  iPhone app) for link Markdown whose parsing could differ
  from swift-markdown (`MoveMarkdown.cs` reimplements the CommonMark rules
  without a parser), and for JSON shapes whose Apple serialization cannot be
  reproduced exactly (empty collections, fractional numbers, uncertain key
  order).
- Each operation saves the open note first and refuses if the file changed on
  disk since it was read.

**Folder operations:** `Zerus.Core/FolderOperations`
ports `NativeFolders`, `NativeFolderRename` and `NativeFolderTrash` with the macOS
`MacFolderMetadata` token editor: `Create`, `PrepareRename`/`ApplyRename`
(stable `zerus:` links, rebased relative links, file notes, attachments,
`.trash/<folder>` notes, re-keyed `.zerus/*.json`, tasks and default folder),
`Trash`/`ListTrashed`/`Restore`/`Purge`, and `Recover`. Writes go through
`VaultTransaction`, which uses the Apple `.zerus/native-transactions/` journal,
rename receipts and pending Trash records, so either platform finishes an
operation the other was interrupted in. No `NSFileCoordinator` equivalent
exists: every file is compared with its reviewed bytes just before writing.
The sidebar folder menu offers them (rename and move with a review sheet,
Trash, Deleted Folders), and the app recovers interrupted operations when a
vault opens.

Duplicate, Delete Permanently and Empty Trash (which also remove versions and
unused attachments after a review, `Zerus.Core/Cleanup`) are in the note and
Trash menus. Bulk moves and bulk
pin/archive/property changes (`Zerus.Core/Bulk`) write the Apple apps'
`.zerus/mac-move-history/` receipts and `.zerus/native-bulk-history.json`, and
Organization history undoes or redoes them after a review.
Structural operations (single-note rename and move, bulk moves and
pin/archive/property changes, folder renames, property-schema maintenance,
CLI metadata and organization undo/redo) apply through
`VaultTransaction.ApplyRecordingHistory`: the journaled Apple transaction
plus the Mac's automatic history rule (`includingAutomaticHistory`). Every
rewritten Markdown note whose text changed apart from `zerus-*` keys and
that has a zerus-id gets a "desktop" version through `NoteHistory.RecordSave`.
A moved or renamed note keeps its creation date (`NoteMoves`, the Mac's
`retainMacMoveCreationDate`; a failure is reported as a warning), and atomic
saves keep the replaced file's creation time.
Unsaved note text is kept as a Mac-format recovery draft in the device
folder's `Drafts` (`Zerus.Core/Recovery/NoteDrafts`) until it is saved; moves
and folder renames refuse notes that still have one.

**Saved links, Files hub and external notes:** Links and Files are note
collections in the main list (their `.zerus/links` and `.zerus/files` notes are
read by `Zerus.Core/Links/ManagedNotes`, outside All notes and the folder tree);
opening a saved link shows `Zerus.App/Links/SavedLinkBar` and a note with a
linked document shows `Links/FileHubCard` above the main editor
(`Links/MainWindow.DocumentPane.cs`). The External Notes row shows
`ExternalNotesView` with its own note editor. The PDF reader
(`Links/PdfReader.cs`) shows WebView2's PDF viewer with the Mac's find bar
above it (Match case over PdfPig's page text, `Zerus.Core/Search/PdfFind`)
and, for an encrypted PDF, the Mac's unlock panel; the unlocked pages are
rendered with Windows.Data.Pdf, the password kept in memory only. WebView2's
viewer can't be told to highlight, so while Find in PDF has matches an
unencrypted PDF switches to the Windows.Data.Pdf page view ("Showing
highlighted matches…") and returns to the viewer when the query is cleared;
`Zerus.Core/Search/PdfHighlights` aligns each match with PdfPig's letters
and boxes it per line in displayed-page fractions (after /Rotate), drawn
yellow with the current match orange. If the page text changed since the
search, or letters can't be aligned, nothing is highlighted rather than the
wrong text. Other document types (fonts, Office, RTF…) open in the Preview
Window through Windows preview handlers (`IPreviewHandler`, the shellex
`{8895b1c6-b41f-4c1c-a562-0d564250836f}` handler, `Links/ShellPreview.cs`):
only out-of-process handlers are used (a CLSID with an AppID, i.e. the
prevhost surrogate, or a LocalServer32, created with `CLSCTX_LOCAL_SERVER`),
so a crashing or hostile handler can't take Zerus down or run in its
process; the file is handed over as a read-only, deny-write stream
(`IInitializeWithStream`), falling back to `IInitializeWithFile`/`Item`
read-only. The handler draws into a child HWND, so it is hosted only in the
Preview Window (not inline in the Files hub, where an HWND would cover
XAML flyouts); the inline hub keeps the shell thumbnail card and Open
externally, which stays the fallback for types with no isolated handler. Text previews must be valid UTF-8 (BOM dropped), else
"Text preview unavailable" (`Zerus.Core/Links/TextPreview`). The live page
and HTML preview use WebView2 with private (InPrivate) data in
`%LOCALAPPDATA%\Zerus\WinUI\WebView2`; HTML previews follow the Mac's Only
link / Safe / Full review (`Zerus.Core/Links/HtmlPreview.cs`). Device-local
data (file mappings, external notes list, recovery drafts, pending moves,
preview choices) lives in `%LOCALAPPDATA%\Zerus\WinUI`; under automation it
is `ZERUS_DEVICE_DIR` (else a folder beside `ZERUS_SETTINGS_PATH`); per-vault
tab state (`navigation\<hash>.json`) is kept there too, and not at all under
automation without `ZERUS_DEVICE_DIR`. `ZERUS_TEST_PICK_FILE` /
`ZERUS_TEST_PICK_FOLDER` / `ZERUS_TEST_SAVE_FILE`
(`|`-separated, used in order) replace the file pickers.
`Zerus.Core/Links` ports `NativeSavedLinks`, `NativeFileHubs`/`NativeFileMappings`
and `NativeExternalNotes`/`NativeExternalTransfer`/`NativeExternalMoveJournal`:

- `SavedLinks`: `Create` (deduplicated by the Mac's browser address identity,
  `WebAddress`, a WHATWG URL subset that refuses IDNA/IPv6 hosts), `UpdateAddress`
  (moves the managed `<url>` card; `WithUrl`/`WithoutUrl`), `Trash`/`Restore`,
  all keeping `.zerus/links.json` in the same transaction. The card is found
  by reading CommonMark block structure; ambiguous Markdown is refused.
- `Links.Files`: `FileHub` (`zerus-file-*` keys), `FileHubs.Prepare`/`Apply`
  (copy into `.zerus/attachments/<uuid>/`, keep original, original + backup,
  replace, detach), `FileLocations` (`.zerus/file-locations.json`, foreign
  fields kept) and `FileMappings`, this device's located files and location
  folders under `%LOCALAPPDATA%\Zerus\WinUI\Files\<vault hash>\mappings.json`
  (plain paths; Apple bookmarks are not readable here).
- `Links.External`: `ExternalNotes` (device list `files.json`, recovery drafts,
  project folders; saves compare exact bytes), `ExternalTransfer` (copy/move into
  a vault with `assets/` rebasing) and `ExternalMoveStore` (pending moves that
  can be resumed or finished without touching a recreated original).
  File identity (`fileResourceIdentifier`) has no Windows equivalent here, so
  a file replaced with identical bytes is treated as unchanged.

## Editor

The note pane is a native block editor (`Zerus.App/Editor`) over
`Zerus.Core.Editing`, which has no UI dependency and is unit-tested.

- **Model:** `MarkdownBlocks` splits the body into line blocks (paragraph,
  heading, bullet/ordered/task item, quote, rule, blank) plus fenced code and
  pipe tables. Every block keeps its exact source; only edited blocks are
  rebuilt. `BlockDocument` keeps the BOM/frontmatter header untouched, uses
  the note's own line endings for new lines, and preserves a missing final
  newline. A randomized test checks that 3,000 generated notes round-trip
  byte-for-byte.
- **Rows:** idle blocks show formatted inline Markdown (`InlineMarkdown`:
  bold, italic, code, strikethrough, links, `[[wiki links]]`, images as
  labels); clicking one edits it in place like the Mac's text view
  (`EditBox`, a RichEditBox holding the formatted text without its Markdown
  syntax, laid out exactly like the idle block so nothing moves; edits map
  back onto the Markdown through `Zerus.Core/Editing/InlineEditing`). Text
  blocks draw through a *face* (`NoteEditor.Faces`): a non-interactive text
  box over the idle text, which stays laid out (it sizes the row, hit-tests
  and hosts highlights) but is drawn transparent. Clicking makes the face the
  editor and ending the edit makes the editor the face, so the pixels never
  change: RichEdit places second and later lines on whole pixels, a pixel
  off the idle text. Faces cost about twelve idle blocks each (~7 ms,
  ~0.4 MB), so the visible rows get theirs before a note's first frame (and
  before a jump's, from `ViewChanging`) and the rest follow nearest first
  within ~8 ms per frame; a long note keeps
  200 at most, the farthest off screen giving theirs up as the view moves.
  Undo and redo hand existing rows to the restored blocks (same text first,
  then changed text blocks in order), so the open text box and the faces
  stay. A text box that is not a face yet (a block just split off) is laid
  out and styled at once and shown in its first frame; if it can't be, it
  stays hidden under the idle text until it is styled and aligned to its
  baseline and height, a block's
  style change while typed (`# `, Backspace into a paragraph) realigns it
  against the idle text laid out unseen in the new style, the box takes a
  new height at once (RichEditBox would ease into it over ~16 frames) and
  resizes its text when the font size changes, and image previews are kept
  rather than reloaded when editing ends. Tasks have real checkboxes, tables
  render as a grid, and code blocks use a monospace box. Indented (4-space)
  code after a blank line, heading or rule is a code block too
  (`Block.CodeIndent`); inside lists it stays list text.
- **Toolbar** (above the note, MacWorkspaceView): undo/redo, the Paragraph
  menu (styles, quote, numbered list, indent/outdent, continue after code,
  turn code into text, toggle checklist item), bold/italic/underline/inline
  code, bullet list, checklist, rule, link, image, attach, "Tables and code"
  (insert/edit tables and code blocks), Find and Focus mode. Buttons don't
  take focus; menus act on the last caret position. Editors embedded
  elsewhere hide attach/find/focus unless their host handles them.
- **Tables:** the web editor's `<!-- zerus-table-widths: … -->` comment (and
  blank lines up to the table) belongs to the table block; widths size the
  grid's columns and the Column Width menu rewrites them (80–720).
- **Images:** `![caption](path)` shows the picture (natural size, never
  upscaled, at most 640 px tall); a block that is only images hides the
  Markdown label. Paths resolve like the Apple apps
  (`VaultFiles.ResourceCandidates`): relative to the note's folder, then the
  vault root, with `assets/` and `.zerus/` trying the root first; URLs with a
  scheme and paths leaving the vault are not loaded. Files over 50 MB or slower
  than 15 s to read show "Image unavailable". Sized images (`![a|300](…)` or
  `<img … width height>`, `ImageMarkup`) show at that size; Edit Image… on an
  image and the toolbar's Insert image write `ImageMarkup.Markdown`.
- **Keys:** Enter continues lists (next number, unchecked task) and starts a
  new paragraph after a blank line; Enter on an empty item outdents, then
  leaves the list. Backspace at the start unwraps a heading/list/quote, then
  joins the previous block. Tab/Shift+Tab nest list items. Typing `# `,
  `- `, `1. `, `> `, `- [ ] ` (or `[ ] ` in a bullet) converts the block once
  the space is typed; ```` ```lang ```` + Enter opens a code block
  (Ctrl+Enter leaves it) when Settings › Editor › Code blocks is on (off by
  default, like the Mac). Ctrl+B/Ctrl+I/Ctrl+U/Ctrl+E wrap the selection
  (Ctrl+E: inline code); Ctrl+Shift+Enter toggles a checklist item. Arrow
  keys move between blocks at the edges; Up/Down keep the caret's x (the
  goal column) like lines of one text view; Home/End stay in the block and
  never scroll the note (RichEdit doesn't always mark them handled), and
  Ctrl+Home/End go to the note's first and last text (the Mac's Cmd+Up/Down),
  scrolled in the same frame; the first text is always shown with the space
  above it (the top of the note).
  Enter at the start of a line opens a paragraph above and keeps the caret
  with the text, as a newline does on the Mac. An edit that moves the caret's
  block out of view (Enter, a heading typed, a wrapped line) scrolls in the
  frame that shows it (`KeepInView`); a text box's bring-into-view request is
  kept to its own bounds, so nothing scrolls a few pixels more a frame later. A drag
  that starts in a block not yet being edited selects within it, and keeps
  extending into the next blocks after the text box closes (only the rows'
  own capture loss ends a drag).
- **Undo:** Ctrl+Z, Ctrl+Y / Ctrl+Shift+Z cover the whole note, including
  Enter, joins, paste and delete. A run of typing in one block is one step,
  however long it pauses, until the caret moves (a click, an arrow, Home/End,
  Page Up/Down) or another change, as in the Mac's text view. Undo re-parses
  the earlier text, so it restores exact
  bytes.
- **Block selection:** Shift+Up/Down past a block's edge, Ctrl+A twice, or
  Shift+click selects whole blocks; Ctrl+C copies their exact Markdown,
  Ctrl+X cuts, Delete/Backspace removes them, Esc/arrows return to editing.
- **Paste:** in order of preference: a Zerus fragment (block selections copy
  `com.zerus.notes.markdown-fragment` JSON with their local images, which are
  copied to `assets/` when pasted into another folder or vault); clipboard
  HTML converted by `HtmlClipboard` (a port of NativeHTMLClipboard; parsed as
  data, never rendered; embedded and http(s) images saved to `assets/`, no
  cookies, 15 s per image, 50 MB in all; unsupported HTML falls back to text
  with a message); tab-separated spreadsheet cells as a table (into a table
  cell they fill the grid from that cell); else text, multi-line text being
  parsed into blocks. Ctrl+Shift+Alt+V (Paste and Match Style) pastes the
  plain text only. RTF without HTML pastes as text.
- **Links:** `[[Note#Heading]]`, `[x](Note.md#heading)` and `[[#Heading]]`
  open the note and scroll to the heading (`HeadingLinks`, MacHeadings
  anchors). Resting the pointer on a note link for 450 ms shows a preview
  card (title, path, the note's beginning or the linked section).
- **Saving:** 700 ms after the last edit, on switching notes, and before the
  window closes, through `NoteEdit.AtomicWrite` with the revision the note was
  read at. If the file changed on disk meanwhile (or was replaced, moved,
  removed or became unreadable) while the editor had unsaved text, nothing is
  written and there is no overwrite: the text stays in the editor as retained
  text (MacRetainedNoteBanner/MacNoteDiskChange), with a recovery draft, and
  **Export text…** saves it to a Markdown file outside the vault. Only after
  that export does **Use saved version** (or **Close retained note**) open the
  saved note. A failed save keeps retrying. Closing the window
  (MacWorkspace.prepareToCloseWindow, `MainWindow.WindowClose.cs`) saves the
  open note, the Links/Files note panes and the External Notes editor first,
  and the window stays open (with the reason) while an operation is running,
  a save fails, retained text isn't exported, or an external draft can't be
  kept; recovery drafts are flushed before it closes. Close Tab only closes
  the open note's tab after it saved. Each note tab keeps its editor
  session (undo history, scroll, caret) across tab switches.
  Links open in the browser; wiki links open the matching note.
- **Focus mode** (toolbar or the ⋯ menu) hides the sidebar, note list and
  inspector; the title-bar sidebar button leaves it.

Also supported: text selection across blocks (`NoteEditor.TextRange`),
whole-note source mode, the code sheet (`NoteEditor.CodeSheet`; tables are
edited in their grid, which covers the Mac's table sheet), lists, code and
tables nested in quotes (their own blocks inside the quote bar, unedited bytes
kept), and remote http(s) image previews (`RemoteImages`, in memory only, the
Mac's MacRemoteImageStore limits). See the parity tracker for details.

Not yet: row virtualization for very long notes (every block has its own row).

## Native AOT

`dotnet publish` (`pnpm windows:native:publish`) produces a Native AOT,
trimmed, self-contained build in
`artifacts/native-windows/publish/Zerus.App/release_win-<arch>/` (about 6 MB
executable plus the Windows App SDK runtime). Debug builds do not set
`PublishAot`, so they keep C#/WinRT's dynamic interop. Rules that keep the AOT
build working, both verified by launching the published app:

- **Lists:** pass `Models/BindableItems` (or another non-generic `partial`
  class declared in this project that implements `IList`) to
  `ItemsControl.ItemsSource`. With dynamic code disabled, C#/WinRT 2.x only
  marshals collections whose interop tables its generator emitted, and it does
  not emit them for `List<T>`/`ObservableCollection<T>` boxed to `object` or
  for classes deriving from them; the assignment then fails with
  `E_INVALIDARG` ("The parameter is incorrect").
- **XAML resources:** unpackaged publish omits `*.xbf` and `Zerus.pri`;
  the `ZerusPublishXamlResources` target in `Zerus.App.csproj` adds them.
  Without it the app exits at launch with "XAML parsing failed".
- **Linker:** Native AOT links through `vcvarsall.bat`, which runs
  `vswhere.exe` by name. `scripts/native-windows.mjs` puts the Visual Studio
  Installer folder on `PATH`; plain `dotnet publish` needs it there too.

Always launch the published build after adding XAML features; Debug builds
cannot reveal these failures.

The bundled CLI version shown in Settings › CLI & agents comes from
`src-tauri/crates/zerus-cli/Cargo.toml`, recorded in the build as
`AssemblyMetadata("ZerusCliVersion")`; `zerus.exe` is never run to ask it.

## Feature parity with macOS

The macOS app is the reference. Feature-by-feature status lives in
[`docs/native-windows-parity.md`](native-windows-parity.md); keep it current
as features land. Work in progress between sessions (the sixth-audit state,
open decisions and next steps) is in
[`docs/native-windows-handoff.md`](native-windows-handoff.md). Highlights so far: tabs and back/forward, Search Everything,
the inspector (typed properties, outline, backlinks), Tasks, version history
(shared with Mac and iPhone), folder operations, rename/move with link and
relation maintenance, settings (appearance, palettes, typography, default
folder, CLI and agent skills, on-device AI), note link completion, find and replace, code
highlighting, image paste/attach/zoom, and live updates from sync.

Shared vault data is written byte-for-byte like the Apple apps (JSON through
`Zerus.Core/AppleJson.cs`, multi-file changes through the Apple-format
journals in `VaultTransaction.cs`), so either platform can read, continue or
recover the other's work.

## UI testing

Synthetic keyboard or mouse input (computer use, `SendInput`) shares the
desktop with the user, who may be typing or clicking at the same time. Before
sending any, ask the user when it may run and wait for that window; never
start it unannounced. Prefer the hands-off route where it covers the check:
launch the app with `ZERUS_AUTOMATION=1` (window shown without
activation, no programmatic text focus, settings not saved unless
`ZERUS_SETTINGS_PATH` points at a scratch file) on a scratch vault, drive it
with UI Automation patterns (Invoke, Selection, Toggle, Value), and capture
with `PrintWindow`. Layout of content made visible after startup may not run
in a window that was never activated; check state through UI Automation and
the files on disk, or open views at startup for screenshots
(`ZERUS_TEST_SEARCH=<query>` opens Search Everything; adding
`ZERUS_TEST_SEARCH_OPEN=<target or title>`, such as `External`, then opens
the first matching result through the click path; `Ask` picks the Ask row;
`ZERUS_TEST_SEARCH_PREVIEW=<title>` instead clicks that result once, which
previews it, and `<title>|again` clicks it twice, which opens it; `<title>|esc`
and `<title>|esc2` then press Esc once (hides the preview) or twice (closes
search); `ZERUS_TEST_SEARCH_OPEN_DELAY=<seconds>` waits before opening, so
the note can be moved or deleted first to check that results follow their
stable id or report "This result changed"). `ZERUS_TEST_EDITOR=follow|<target>`
follows a wiki link and `followmd|<destination>` a Markdown link from the
note the editor hook targets (`ZERUS_TEST_EDITOR_NOTE`, also External
Notes); each outcome is appended to `ZERUS_TEST_EDITOR_REPORT` as
`follow <target> → <action> <note path#heading or value>`. Under automation the
app is multi-instance unless `ZERUS_SINGLE_INSTANCE_KEY` names a test-only
instance key, and the file association writes only below
`HKCU\<ZERUS_TEST_REGISTRY_ROOT>`, which must start with
`Software\ZerusTest\` (never `Software\Classes`; otherwise nothing is
written). `ZERUS_TEST_IMPORT_FILE` replaces the picker for Import Desktop
Settings, `ZERUS_TEST_GOOGLE_DRIVE` stands in for Google Drive for
desktop's folder, and `ZERUS_TEST_HTML_DOWNLOAD="<data: URL>|<name>"`
starts that download from a loaded Full HTML preview (its web content is
not reachable through UIA; http(s) URLs load in a child frame).
`ZERUS_TEST_LOCAL_AI=ready` swaps the Windows language model for a scripted
one (any other state name, such as `NotInstalled`, forces that state), and
`ZERUS_TEST_CLI_HOME` (default `%TEMP%\zerus-test-cli-home`) receives CLI and
agent-skill installs; the user PATH is never changed under automation.
CLI vault registration (and its status) uses `ZERUS_TEST_VAULTS_FILE`, else
`vaults.json` in that scratch CLI home, never the real
`%APPDATA%\zerus\vaults.json`. Registration first writes `.zerus/vault.json`
in the Mac format through a transaction (`CliMetadata.RegistrationManifest`),
then rewrites the registry like the Mac (`Zerus.Core/VaultRegistryFile`:
unknown keys kept, rows sorted by name, JSONSerialization bytes). CLI setup
and Settings › CLI metadata changes first save the open note and refuse while
an External Notes draft for a file in the vault is unsaved or unreadable
(`Zerus.Core/Links/External/ExternalSetupGuard`, MacCLISetup).
Inspector URL properties never launch a browser under automation; set
`ZERUS_TEST_OPENED_URLS=<file>` to record each opened address there instead.
`ZERUS_TEST_PROPERTY_MENU=<property name>` opens that inspector row's
context menu ("Edit property…") once at startup, since UI Automation has no
right-click.
Ctrl+W can't be pressed without synthetic input, so
`ZERUS_TEST_TAB_COMMANDS=pin|close|wait:<seconds>|busy:<seconds>|menu|…` runs
tab commands once the vault is shown (`close` is Ctrl+W; the sequence stops
once it closes the window; `busy` holds the window busy, as a running vault
operation does, without pausing the sequence, so Close Tab and window close
refusals can be checked; `menu` opens the active tab's context menu, since UI
Automation can't right-click), and `ZERUS_TEST_BEEPS=<file>` appends a line for
each alert sound. UI Automation's WindowPattern.Close goes through the same
close checks as the title bar's Close button.
`ZERUS_TEST_SIDEBAR=search-menu` and `=vault-menu` open the Search button's
right-click menu and the vault menu at startup.
Ctrl+N and Ctrl+, are window-wide accelerators on the content root (they work
with the sidebar or note list hidden); `ZERUS_TEST_SIDEBAR=shortcut-new-note`
and `=shortcut-settings` run the same handlers once the vault is shown;
`=new-note-sheet` opens the New Note… sheet (Ctrl+Alt+N).
An unreadable `settings.json` (also the `ZERUS_SETTINGS_PATH` scratch file) is
copied to `settings.json.unreadable-<yyyyMMdd-HHmmss>` beside it and reported
in the main window; if it can't be copied (for example, locked), defaults are
used and nothing is saved that session. Stored values are clamped to the
Mac's choices on load (writing width, note and interface sizes, typography,
date format, default sort).
To test CLI metadata setup's save-first rule, make a note read-only, then use
`ZERUS_TEST_TABS=note:<path>` with `ZERUS_TEST_EDIT=<needle>|<text>`:
autosave fails and keeps the draft, and an outside write while it is unsaved
produces a conflict. The same setup tests Settings › Version history, whose
reviews (settings, unused image cleanup, clearing a note's or all history)
first save every open vault note in the vault's windows and refuse with the
Mac's "Save the note or reopen history settings in its original vault." when
one can't be saved; history images named by this PC's note, external note
or task recovery drafts (`Drafts`, `ExternalNotes\Drafts`, `TaskDrafts` in
the device folder) stay, and applying is refused when those drafts changed
after the review. Automatic checkpoint-limit pruning during saves reads the
same drafts: images they name are kept, and an unreadable draft keeps every
history image. `ZERUS_TEST_SAVE_DELAY=<seconds>` lengthens autosave so an
edit stays unsaved.
The same read-only note tests the save-first rules: with its autosave failed,
choosing another note or tab (UI Automation selection), New note, Duplicate,
New note here and switching vaults are refused and the note stays open with
its draft. A recovery draft is tested by writing one into the scratch
`ZERUS_DEVICE_DIR`'s `Drafts` folder (the Mac format, with a `windowID` no
live window uses) before opening its note with `ZERUS_TEST_TABS=note:<path>`:
the status reads "Recovered draft — Save to keep" and the file stays
unchanged until `ZERUS_TEST_FILE_COMMANDS=wait:<seconds>|save`. The same
draft refuses Version History's restore and revision actions, folder property
changes, Repair relations and Prepare note metadata, and keeps the files it
names when Trash is emptied or an image is removed.
Editor actions: `ZERUS_TEST_EDITOR=<verb>|<args>` runs one action
`ZERUS_TEST_EDITOR_DELAY` seconds (default 1.5) after the note named by
`ZERUS_TEST_EDITOR_NOTE` (a vault path, optional) opens, and appends its
results to `ZERUS_TEST_EDITOR_REPORT` (`Editor/NoteEditor.TestEdit.cs`,
`Editor/NoteEditor.SourceHooks.cs`; CR and LF are written as `
`/`
`).
Source mode, typed shortcuts and the pickers have their own verbs, none of
which touch the clipboard: `source|<command>[,<command>…]|<needle>[|caret]`
turns on source mode, selects the needle (or puts the caret after it) and
runs toolbar commands by their Mac action names (`bold`, `h2`, `quote`,
`checklist`, `rule`, `table`, `link`…), reporting the note's file text and
the selection; `sourcetype|<needle>|<text>` types text after the needle in
source (`
` is a line break); `sourcefind|<query>[|<replacement>]` finds
(and replaces all) in source; `typed|<needle>|<text>` types one character at
a time after the needle in rich text (`^<needle>`: at the start of its
block; `
` is Enter), reporting the file, block kinds and caret;
`continue|<needle>` is Ctrl+Enter (Continue After Code or Table) in the code
block or table containing the needle; `notelink|<needle>[|source]` opens the
note link picker for the selected needle and reports its search text,
choices and empty state, also after searching for a missing title;
`codesheet[|<needle>]` and `codesheet|source|<needle>` open the empty Code
block sheet (fill Language and Code and invoke Save code through UI
Automation) and report the note when it closes.
`frames|<needle>|<step>,<step>…` checks for flicker: from the block
containing the needle it runs `edit` (caret after the needle), `home`,
`split`, `back`, `up`, `down`, `end`, `undo`, `redo`, `type:<text>`,
`lines` (reports the tops of the block's lines in the text box or the
display), `realign`/`realignnow`, or `scroll:<pixels>` (the block straddles
the bottom edge by that much) and
reports the scroll offset and every rendered frame whose rows changed: per
row `d` (idle text), `f` (a face; `F!` unformatted, `+d` with the idle
text still drawn), `b` (text box, with its extent, size, margin and
shift) or `!` (a text box drawn without its formatting), then its first
baseline, top and height. Nothing may move between frames except what the
step changes.
`watch|<seconds>` is for tests driven by real input (asked for first, see
above): it reports each row's bounds in window DIPs and the rasterization
scale, so a script can aim clicks, then logs the same frames plus each key,
press, scroller view change and bring-into-view request, with millisecond
times, without driving anything. Make the input process per-monitor DPI
aware, map absolute moves to the monitor the window is on, and check that
the point is over the test window before every press.
Ctrl+S, Ctrl+Shift+F, F3 and Ctrl+P act on the shown document: the open
external file in External Notes, the note pane in Links and Files, else the
editor's note; Print is unavailable in External Notes, Tasks and folder
layouts, as on the Mac. Since shortcuts can't be pressed,
`ZERUS_TEST_FILE_COMMANDS=save|find:<text>|next|print|wait:<seconds>|…` runs
the same handlers once the vault is shown, and
`ZERUS_TEST_FILE_COMMANDS_REPORT=<file>` appends each command, the document
it acted on and the find state. `print` opens only the print preview window;
nothing is sent to a printer.
An unexpected failure while printing or exporting is logged and shown in the
status bar ("Could not prepare note: …" / "Could not export note: …", the
Mac's wording) instead of ending the app; `ZERUS_TEST_EXPORT_FAULT=1` makes
preparing a print fail that way.

## On-device AI and the sparse package

On-device AI (Ask Your Notes: Ctrl+J or the menu opens Search Everything,
whose Ask row or Ctrl+Enter asks, as on the Mac; Summarize, Rewrite, Edit, Add to Note, Change Properties, New Note with AI)
ports the Mac's prompts, pipelines and semantic index (`Zerus.Core/LocalAI`;
the index lives in `%LOCALAPPDATA%\Zerus\WinUI\LocalAI\Index`, embeddings from
`LanguageModel.GenerateEmbeddingVectors`, a word-hashing embedder under
`ZERUS_TEST_LOCAL_AI`). The Mac runs
downloaded MLX models; Windows uses the system language model from the Windows
AI APIs (`Microsoft.Windows.AI.Text.LanguageModel`, in Windows App SDK 2.7;
no Limited Access Feature token is needed with this SDK). Everything is gated
on `OnDeviceAI.Check()`; when it isn't Ready, the toolbar menu and Settings ›
On-device AI show the reason instead.

The model needs all of:

- package identity with the `systemAIModels` capability. This app is
  unpackaged, so it needs the sparse package in
  `native-windows/packaging/sparse/AppxManifest.xml`, registered with
  `Add-AppxPackage -Path <signed .msix> -ExternalLocation <folder with Zerus.exe>`,
  plus a matching `<msix xmlns="urn:schemas-microsoft-com:msix.v1"
  publisher="CN=..." packageName="Zerus.Notes.Native" applicationId="Zerus" />`
  element in `src/Zerus.App/app.manifest`. The sparse package must be signed
  with a certificate the PC trusts. Neither step has been taken on the
  development PC: registering it needs the user's approval;
- a Copilot+ PC (NPU), or a supported GPU with the IHV driver (GPU support
  currently needs Developer Mode and an Insider build); not offered in China;
- the model installed (Settings › On-device AI › Download Model…, through
  Windows Update) and not turned off in Windows privacy settings.

Settings › On-device AI mirrors MacLocalAISettingsPane where Windows allows:
the Models list (language model and text embeddings with their state), the
download's progress (`EnsureReadyAsync` progress) and Cancel Download, and
Delete Search Indexes… (every vault's index in the device folder). Windows
owns the model, so removing it (Settings › System › AI components) and
"Download on any network" (Windows Update's metered-connection option) are
explained and linked instead. Under `ZERUS_TEST_LOCAL_AI=NotInstalled`,
Download Model… runs a scripted eight-second download that leaves the model
ready, so progress and Cancel Download can be tested.

Without identity the app reports "On-device AI isn't available in this copy
of Zerus…" and keyword search keeps working. Generation through the real model
has not been verified yet; UI flows are verified with the scripted model.

## Roadmap

1. Close the remaining items in `docs/native-windows-parity.md` (on-device AI
   needs the sparse package registered and supported hardware to run here).
2. Packaging: MSIX with the Store identity in `docs/WINDOWS.md`, signing and
   updates; bundle the Windows `zerus.exe` CLI. Then decide replacement of the
   Tauri Windows release (only when the user promotes it).
