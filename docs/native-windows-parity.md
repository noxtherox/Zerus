# WinUI ↔ macOS feature parity tracker

Goal: the native Windows app (`native-windows/`) reaches feature parity with
the production macOS app (`native-macos/`, which also compiles shared code
from `native-ios/Sources`). This list was taken from the macOS sources; keep
it current as features land. Vault formats under `.zerus/` must stay
byte-compatible with the Apple apps.

Legend: ✅ done · 🟡 partial · ⬜ not started · ➖ not applicable on Windows
(platform-specific; the Windows equivalent is noted).

Notes: cloud AI (chat, providers, agents) is disabled in shipping macOS
builds (`CloudAIFeature.enabled = false`), so it is out of scope until it
ships there. There is no telemetry.

## Vault & startup
- ✅ Open vault (Ctrl+O equivalent: Open another vault…), remembered per device
- ✅ Recent vaults (vault menu at the top of the sidebar; device-local `RecentVaults`)
- ✅ Manage vaults (search, remove from recents, show in Explorer)
- ✅ Vault icon (letters/emoji/image; device-local)
- ✅ Warm startup cache (snapshot + background reconcile; `StartupCache`)
- ✅ Live vault watching (FileSystemWatcher + poll + activation; `Vault.Reconcile`)
- ✅ Interrupted-operation recovery on vault open (`.zerus/native-transactions/`, folder rename receipts, folder Trash records)
- ➖ Identity migration (macOS bundle rename)
- ✅ Import desktop (Tauri) settings (Settings › General; `zerus-desktop-settings` v1: date format, interface zoom, width/alignment, link shortcuts, appearance, palettes, saved themes merged by name; for the open vault its default folder, folder order, kept-open folders and Hide Subtype Notes in this PC's sidebar state — absent folders skipped and listed)

## Sidebar & navigation
- ✅ Shortcut rows: All notes, Pinned, Tasks, Links, Files, External Notes; hiding (Settings › Appearance › sidebar items)
- ✅ Folder tree with counts (empty folders included), collapse/expand, "+" new folder
- ✅ Folder ordering (device-local, per vault; Move up/down, drag)
- ✅ Keep folder open
- ✅ Folder icons: `.zerus/type-icons.json` (bundled Tabler catalogue, emoji), Change icon… edits it in place like MacFolderIconStorage
- ✅ Archive and Trash rows, Deleted Folders and Deleted Revisions from the Trash row menu
- ✅ Hideable sidebar / compact layout (drawer below 900 px)
- ✅ Back/forward history (Alt+Left/Right, mouse buttons)
- ✅ Middle-click or Ctrl+click opens in a new tab

## Note list & collections
- ✅ Note list with count, active-filter count on the Filter button; the Mac's progressive list (40 rows per page) is a virtualized ListView with excerpts built lazily per visible row
- ✅ Quick filter field (MacNoteSearchField): Apple matching rules; filters after a 150 ms pause, clearing or Enter applies at once; a new query ends selection; each collection keeps its query on this PC (`collections.json`) and gets it back when chosen in the sidebar; "No Results for …" when nothing matches; layouts show the same field in their header
- ✅ Sort & filter panel (sort, Modified, include archived, property filters with every condition, match all/any, folder filter) through `CollectionFilters`/`CollectionMembership`: folders share it in `.zerus/views.json`; smart collections and the folder filter stay on this PC (`collections.json`); `views.json`/`saved-views.json` are re-read live when they change on disk (watcher, plus the poll)
- ✅ Default sort setting (six macOS orders; pinned first; "Newest" uses file creation time)
- ✅ View modes per folder (`.zerus/views.json`): Table (typed columns from Properties, Name/Modified sort headers), Gallery (covers, excerpts, Group by with collapsible groups), Kanban (Group by columns, drag or ⋯ › Move to column with history and Undo, column reorder), Calendar (date property, month grid, Today/prev/next, Undated); opening a note shows the list and editor, the layout menu returns
- ✅ Table cell editing (property and relation editors, writing front matter at the note's revision); Select / Ctrl-click / table checkboxes select notes in every layout with the bulk bar over the layout
- ✅ Kanban multi-card moves: drag or Move to column carries the selection, through the bulk planner; several cards or any issue open the review sheet; Apple-format `.zerus/native-bulk-history.json` with Undo
- ✅ View modes for smart collections (All notes, Pinned, Archive, Trash), kept on this PC in `collections.json` like the Mac's device state
- ✅ Calendar day sheet (day number / "N notes"): the day's notes with Open and Edit date…; Edit date… also in the entry menu
- ✅ Hide subtype notes
- ✅ Saved views menu per folder (`.zerus/saved-views.json`): apply, save current view (replaces same name), rename, delete
- ✅ Selection mode and bulk actions (`Bulk/MainWindow.Bulk.cs` over `Zerus.Core/Bulk`): Select, Ctrl/Shift-click, Select all, Done/Esc; Pin, Unpin, Archive, Unarchive, Move to folder…, Edit properties… with a review step; Apple-format `.zerus/native-bulk-history.json` (last 10 within 90 days); bulk relation properties are refused, as on the Mac and iPhone

## Editor
- ✅ Block editing that preserves untouched Markdown byte-for-byte
- ✅ Paragraph / Heading 1–6 (Ctrl+Alt+0–6, left Alt)
- ✅ Formatting toolbar above the note (MacWorkspaceView formatToolbar): undo/redo, Paragraph menu (indent/outdent, continue after code or table, turn code into text, toggle checklist item, paragraph, H1–6, quote, numbered list), bold/italic/underline/inline code, bullet list, checklist, horizontal rule, link menu (link, note link suggestions), insert image, attach, Tables and code menu, Find, Focus mode; buttons keep the caret
- ✅ Bold, italic, underline (`<u>`), inline code (toolbar; Ctrl+E — the Mac has no shortcut); while a block is edited it is a live preview (`Editor/EditBox.cs`, a plain-text RichEditBox over the exact source): bold, italic, strikethrough, underline, code, links and note links are drawn as you type and their Markdown syntax (`**`, `*`, `_`, `~~`, backticks, `<u>`, link targets, escapes) is hidden with RichEdit's hidden character format, except in the formatted stretch the caret or selection touches, where it shows dimmed; the hidden characters stay in the text, so saved bytes, caret offsets and Copy/Cut (always the Markdown source) are unchanged
- ✅ Markdown typing shortcuts
- ✅ Lists (continue, indent/outdent, exit, structural Backspace)
- ✅ Checklists, "Toggle Checklist Item" (Paragraph menu; Ctrl+Shift+Enter)
- ✅ Quotes (line blocks, any `>` depth); lists, fenced code and tables nested in quotes (MacQuotedCards/MacQuoteEditing) are their own blocks inside the quote bar (`Block.Quote`): list Enter/Tab/Shift+Tab/Backspace and toggles act inside the quote, typing `- `/`1. ` in quoted text starts a quoted list, ```` ``` ```` + Enter starts quoted code, code and tables are edited in place and written back with the quote on every line (unedited blocks keep their bytes)
- ✅ Horizontal rule (renders; toolbar inserts `***` separated by blank lines)
- ✅ Fenced code: syntax colours (MacCodeHighlight languages), language label, edit as text (Ctrl+Enter exits), "Turn code block into text" (lines become text, Markdown markers escaped); the code sheet (MacCodeEditor) is covered in place: the block menu has Edit Code, Language… (sets the fence's info string; indented code becomes fenced) and Copy Code
- ✅ Indented code blocks as code (MacIndentedCode: after a blank line/heading/rule, not inside lists; edits re-indent, a blank-edged body becomes fenced; unedited bytes kept)
- ✅ Tables: grid editing (click a cell, Tab/Shift+Tab, Tab past the end adds a row), insert/delete/move rows and columns, column alignment, column widths (`<!-- zerus-table-widths -->` comment read, shown and written like MarkdownTable.swift; Column Width menu), Edit as Markdown, Copy Markdown, spreadsheet paste into a cell; unedited tables keep their bytes. The table sheet (MacTableEditor) is covered by the in-place grid: add/insert/move/remove rows and columns, alignment, widths, Paste spreadsheet and Copy Markdown
- ✅ Tables and code toolbar menu (insert table, edit table N, insert code block when enabled, edit code N · language)
- ✅ Table clipboard: spreadsheet (tab-separated) paste fills cells from the edited cell, growing the table (10,000-cell limit); pasted into text it becomes a table
- ✅ Paste: multi-line Markdown → blocks; HTML (browsers, Word) → Markdown with headings, lists, checklists, quotes, code, tables, links and inline styles (NativeHTMLClipboard port, parsed as data), its images saved to `assets/` (embedded or downloaded http(s), no cookies); Paste and Match Style (Ctrl+Shift+Alt+V, plain text); RTF-only clipboards (WordPad, mail) → Markdown paragraphs, lists, links and inline styles (`Zerus.Core/Editing/RtfClipboard`, parsed as data)
- ✅ Insert or Edit Link… (MacInlineLinkEditView; Ctrl+K, toolbar › Link, and the text menu): Web URL or Vault note (search by title or path, 50 results), display text, and for an existing link Remove link and Copy link; edits the link at the caret or selection, else links the selection; web addresses must be http(s) (MacWebAddress rules), a note must be chosen; an unchanged label keeps its formatting; one undo step (`Editor/NoteEditor.Links.cs`, `Editor/LinkDialog.cs`, `Zerus.Core/Editing/InlineLinks.cs`). Right-clicking a link shows Edit Link…, Remove Link and Copy Link (Copy only in read-only notes). The last Web/Vault choice is remembered across launches (`AppSettings.LinkOption`, the Mac's `zerus.mac.editor.linkOption`)
- ✅ Clicking a note link that names no note (a plain title, not `zerus:`/path/heading) asks "Create linked note?" with Create and open (MacMissingNoteLinkView; in the current note's folder, else the default note folder; errors stay in the dialog). Stable `[[zerus:id|…]]` links resolve by note id
- 🟡 Text selection across blocks (`Editor/NoteEditor.TextRange.cs`, `BlockDocument.CopyText/DeleteText`): dragging from one block into another (autoscrolling while the pointer is above or below the editor, faster further out), Shift+click on another block while editing, or Shift+Up/Down on a block's first/last line selects from a position in one block to a position in another (partial ends highlighted, blocks between whole). Shift+Up/Down move the moving end by visual line at a kept x, crossing into the next block's edge line only at a block's edge (NSTextView moveUp/DownAndModifySelection); Shift+Left/Right by character. Copy, Cut, Delete/Backspace, Paste and typing replace it as one undo step, keeping untouched blocks' bytes. Ends can be inside text or code: a partly selected code block copies as a code block of the selected lines with its fence and language, and deleting keeps its other lines as code (MacMarkdown serializedMarkdown over MacRichCode); rules and blank lines have no text and are whole, as on the Mac. Remaining difference: a range cannot end inside a table — the Mac's text view can select part of a table's cells (copied as their text, MacClipboard.selection), but Windows tables are grids of cell controls, so a table at a range end is taken whole. A range starting inside a link or formatting copies that partial Markdown. Drag and autoscroll are verified through test hooks (no synthetic input); Shift+Up/Down, code ends, copy, cut, delete and typing through hooks and screenshots
- ✅ Resource-aware copy/cut: block selections carry the `com.zerus.notes.markdown-fragment` JSON with their local images; pasting into another folder or vault copies them to `assets/` (same-vault `assets/` files are reused)
- ✅ Note link completion (`@`, `[[`; stable `[[zerus:id|Title]]`; a "Create …" row when no title matches exactly creates the note in the current note's folder and inserts its link); link picker (toolbar › Link › Note Link Suggestions: suggestions for the selected text, shown even with the shortcuts off; choosing replaces the selection)
- ✅ Heading links (`[[Note#Heading]]`, `[x](Note.md#heading)`, `[[#Heading]]`; MacHeadings anchors) and hover previews of linked notes (450 ms; title, path, beginning or the linked section; Open note)
- ✅ Web links open in browser; wiki links navigate
- ✅ Find and replace in note (Ctrl+Shift+F, F3/Shift+F3; matches the displayed text; replacements that would cross formatting are skipped)
- ✅ Undo/redo
- ✅ Autosave, conflict detection, Ctrl+S, retained text: when a save conflicts or fails the editor keeps the text and the banner offers Export text… (outside the vault), Reload, Keep my version
- ✅ Filename follows title (MacTitleFileSync: 600 ms after leaving an "Untitled" or title-named note)
- ✅ Word count (next to the save status)
- ✅ Focus mode (toolbar or ⋯ menu; hides sidebar, note list and inspector; the sidebar button leaves it)
- ✅ Code-blocks setting (Settings › Editor › Writing, off by default like the Mac; imported from desktop settings)

## Properties / relations
- ✅ Inspector (Ctrl+Alt+I; `MainWindow.Inspector.cs`): Properties, Revisions (current revision, count, Browse revisions), Relations (relation values, Backlinks), Outline, Attachments (local images/files, Add file, Images); click a heading to collapse, ⋯ to move up/down or reset — stored byte-compatibly in `.zerus/properties-pane.json` (`Zerus.Core/Properties/PropertiesPane`)
- ✅ Typed property editing (text, URL, number, date, checkbox, choice lists; add/clear); relation picker (search the target folder's notes, check/uncheck, review then "Save paired links"), remove a relation value with confirmation and Undo
- ✅ Folder property schemas (folder menu › Folder Properties…; `Properties/FolderPropertiesWindow.cs` over `Zerus.Core/Properties/SchemaMaintenance`): create, edit, rename, remove definitions (text/number/date/checkbox/list/relation, choices, multiple, hide relation/inverse) with the Mac review step; inherited definitions and child-folder overrides kept; `.zerus/properties.json` and front-matter renames written through `VaultTransaction`
- ✅ Paired relations (`RelationSession`/`RelationPlanner`): two-sided writes, pair ids, hidden inverse side
- ✅ Backlinks
- ✅ Outline
- ✅ Repair relations (Settings › Maintenance; `RelationRepair`): review, then apply unambiguous repairs

## Search
- ✅ Search Everything (Ctrl+F or the list header button): ranked, typo-tolerant search over notes with highlights, snippets and preview; tasks, saved links and file notes (`.zerus/links`, `.zerus/files`), External notes (NativeExternalSearch: the kept recovery draft when the original changed, issue previews for unreadable or missing originals; a result opens the entry in the External Notes view) and other vault files (names; text of plain-text formats, MacFileSearchIndex limits) are indexed; link and file results open their view, PDF/HTML/images the preview window; PDF text (by extension or `%PDF-`) through PdfPig — managed, Apache-2.0, checked under Native AOT without IL warnings — with the Mac limits (2 MB of text, 12 s, locked or damaged PDFs filename-only)
- ✅ Search filters: kind (including External notes), folder, Modified (Any time, Last 7 days, Last 30 days, Last year), include archived, property with exact value, task status and priority (shown with Tasks, as on the Mac)
- ✅ Results preview, ↑↓/Enter, recent results (per vault, device-local), Refresh search index (re-reads the vault and file contents; "Content indexed in N files · M filename only.")
- 🟡 "Ask your notes" (MacSearchView `localAsk`): an Ask row in Search Everything and Ctrl+Enter, shown only when on-device AI can generate — see AI below

## Tasks (`.zerus/tasks.json`)
- ✅ Tasks view (`TasksView.cs`, MacTasksView: list cards with pending counts, All/Today/Completed, search, sort, category and priority filters, Show older completed, collapsible Completed group, pending/completed totals), task form (`TasksView.Form.cs`, MacTaskForm: title, Completed, priority, list, category picker (None, the vault's categories, a removed one shown as "(unavailable)"), Scheduled, due date, supporting notes, Export draft…, Discard draft…, Reload…, Save as new… with a staged copy identity, Delete… with confirmation), lists (create/rename/delete, rename default), categories management (Lists & categories…), task drafts recovery (Drafts, open/export/discard), linking supporting notes from the editor

## Links, files, images, PDF, HTML
- ✅ Saved links (`.zerus/links/`, `links.json`; `Zerus.App/Links/LinksView.cs`): list (filed and Trash included), New link, Open bar (Open, Edit URL, Copy URL, Open in browser, Move to Trash/Restore), notes in the editor, live page in WebView2 (private data, http(s) only, scripts off until allowed, remembered per link on this PC), Move to folder (vault root, any folder or New folder…; an ordinary note move that drops the path from `links.json`, numbers taken names and keeps the link in Saved links)
- ✅ Files hub (`.zerus/files/`, `file-locations.json`; `Links/FilesView.cs`): file notes, Add document… (copy into vault / keep original / keep a backup; one note per physical file), preview above the notes (PDF reader, HTML, images, text; Office/other files open externally), Open, Locate, Replace, Copy into Vault, Use Folder Mapping Again, backups, Detach, Trash/Restore, Show in File Explorer; File locations (add, rename, choose folder, disconnect on this PC, remove unused); device mappings in `%LOCALAPPDATA%\Zerus\WinUI` (`ZERUS_DEVICE_DIR` under automation), local connections promoted when mapped; "Open in <default app>" and Open With (Windows' recommended apps via `SHAssocEnumHandlers`, plus Choose another app…); shell icon in the header and, for documents without a built-in preview, the shell thumbnail card (≤320×360) with Open externally; Google Drive for desktop folders (streaming drive, mirror or Backup and Sync folder) labelled "Google Drive · name" and offered by Choose in Google Drive — like the Mac, ordinary file locations with no Drive API
- ✅ Attach a file (note menu; copies to `assets/<uuid>-name`, appends an image or file link)
- ✅ Images: inline previews, paste a clipboard image (`assets/<uuid>-Image.png`), zoom viewer (double-click or Expand Image; Ctrl+=/−/9/0), insert image (address or file → `assets/`), image menu (MacMarkdown: Expand Image, Edit Image…, Remove Image… with confirmation, keeping the file; read-only notes show only Expand); Edit Image… (address, description, title, width/height written as `<img>` like NativeImageMarkup, Keep aspect ratio (on unless a height was set: height disabled and saved as automatic), Automatic size; sized images shown at that size); drag resize (bottom-right handle, keeps the aspect ratio, at most the editor width, 1000 high and 8192 wide; writes `<img width>`, the height only when one was set); remote http(s) previews (`Editor/RemoteImages.cs`, MacRemoteImageStore rules: in memory only, no cookies or credentials, 15 s/30 s, 50 MB, Cache-Control max-age up to 300 s, 64 images/64 MB; failures kept until Retry)
- ✅ Images manager (note menu › Images…): images in this note (remove with review), recently deleted (restore/re-attach, delete permanently), undo last removal; in this vault: every visible image file with the notes that show it, unused files flagged, Show in File Explorer, move unused (one or all) to Recently deleted with review and Apple-compatible rows (`Zerus.Core/Cleanup/ImageInventory`; Windows-only, the Apple apps list one note's images)
- ✅ PDF reader (WebView2's viewer: pages, zoom, search, rotate, print; Go to page) in the Files hub and a preview window (`Links/WebSurfaces.cs`, `DocumentPreview.cs`)
- ✅ HTML preview (`Zerus.Core/Links/HtmlPreview.cs` port of MacHTMLPreviewDocument + WebView2): Only link / Safe (no scripts or external loads) / Full (sandboxed frame, requests limited to reviewed origins; approval tied to the file's fingerprint), chosen per document on this PC; relative `.html`/`.pdf` links in notes open the preview window; downloads (MacHTMLDownloads: Full preview only, `blob:`/`data:` or reviewed origins, at most 16 at once and one destination prompt at a time, every destination chosen by the user, "HTML downloads" window with progress, Cancel and the last 30 transfers; a closed preview's web view lives until its downloads finish); a quit warning (MacHTMLDownloads.prepareToQuit wording: "HTML downloads are still active", Keep downloading / Quit and cancel downloads) when the last main window closes, and a close warning for the window whose preview started them; pending transfers are staged in the device folder through a separate preview profile, never the Downloads folder

## External notes
- ✅ External notes view (`Links/ExternalNotesView.cs` over `Zerus.Core/Links/External`): Connect Markdown…, New Markdown file…, edit in place with the note editor (saves compare exact bytes; recovery draft kept before every save), Restore/Export/Discard recovery draft, Reload original, Locate original, Stop tracking, project folder, Copy/Move into vault with a review, pending moves (MacExternalMoveRecovery sheet, `ExternalMoveRecovery.cs`: Open destination vault, review the original's removal or keep both, Save original recovery copy…, view the retained original Markdown, Discard recovery record… with a confirmation; every open External notes view refreshes its pending rows); a file inside the open vault opens as a vault note; editor toolbar shows the project folder name and Choose/Change project folder…; local images preview only through the project folder (confined to it), remote images as in notes; Insert image and pasted images go to the project folder's `assets/` (referenced relative to the file; refused without a project folder)

## History / revisions / recovery / trash
- ✅ Version history: saves record Apple-format history (`.zerus/history/`); Version History window (MacRecoveryView: versions + revisions rendered as formatted pages with their saved image/file snapshots, never today's files; Show Markdown & properties; Compare with parent (Show internal properties); Keep version + Version label with Save label & keep, which also un-keeps or clears the label; History settings… opens Settings › Version history; Review restore… shows Current note beside Result after confirmation with the staged `assets/restored-…` snapshots before restoring); deliberate revisions: New revision…, Make current…, Move revision to Trash… with a review, freezing linked files and writing the Apple index/commit token through the journal (`Zerus.Core/History/RevisionEditing.cs`); saved images load 8 per page with Previous images / Next images and Reload saved images; a revision's Saved files buttons open a read-only copy of each frozen file (`HistorySavedFiles.cs`)
- ✅ History settings (Settings › Version history: `.zerus/history-settings.json` enabled/checkpoint limit, clear note or vault history, remove unused images, all reviewed)
- ✅ Note recovery drafts (`Zerus.Core/Recovery/NoteDrafts`, `Recovery/`): unsaved text kept in the device folder's `Drafts` in the Mac format (`<sha256(vault/path)>-<window>.json`), removed after a save, resumed when a note opens, kept for review when a reload discards it; vault menu › Note Recovery Drafts… (retained text / original baseline preview, Export text…, Discard…); note moves and folder renames refuse notes with retained drafts
- ✅ Trash: move/restore, Delete Permanently (trashed note menu) and Empty Trash (Trash row menu), removing versions and unused attachments after a review (Zerus.Core.Cleanup)
- ✅ Deleted folders and revisions (Trash row menu › Deleted Revisions…: restore, delete all permanently after a review)
- ✅ Organization history (More bulk actions › Organization history…: move receipts in `.zerus/mac-move-history/` and bulk records, reviewed Undo/Redo)
- ✅ Guarded close (saves before closing)

## Note operations
- ✅ New note (Ctrl+N) in selected/default folder, default-folder setting, New Note… sheet with folder choice (New note button context menu, Ctrl+Alt+N)
- ✅ Pin / Archive
- ✅ Rename, Move to folder with link and relation maintenance (`.zerus/properties.json`, `tasks.json`), Duplicate
- ✅ Reviewed bulk moves (choose folder → review with collision numbering → results with Review Undo / Open destination)
- ✅ Copy note link, Open in new tab, Link Document… / Replace Document… (note menu)
- ✅ Show in File Explorer (Windows equivalent of Reveal in Finder)
- ✅ Move to Trash / Restore

## Folder operations
- ✅ Create folder (sidebar "+" or folder menu), New note here, Folder properties, Change icon, Move up/down
- ✅ Rename or move folder (rewrites links, relations and `.zerus/*` settings) with a review sheet before applying (`Bulk/FolderRenameDialog`: destination, files and folders, updated notes and settings)
- ✅ Move folder to Trash; Deleted Folders: restore, delete permanently (`.zerus/native-folder-trash/`)
- ✅ Show folder in File Explorer

## Tabs & windows
- ✅ Tabs (MacTabBar/MacNavigation): note, folder and collection tabs (choosing a sidebar row or note replaces the unpinned active tab; Ctrl/middle-click or "Open in New Tab" on notes and sidebar rows adds one; notes picked inside a folder/collection tab stay in it), pin/unpin, close (Ctrl+W, middle-click), drag or Move Tab Left/Right, Close Other Tabs, MacTabBarMetrics widths with the "+N" overflow menu (filter, open, close), restored per vault
- ✅ Tab switching (Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1–8, Ctrl+9 last)
- ✅ Multiple windows (Ctrl+Shift+N new window on the vault, Ctrl+Shift+W close)
- ✅ Inspector toggle (Ctrl+Alt+I) / compact sidebar drawer
- ✅ Open .md from Explorer (MacDesktopFileOpen): `Zerus.exe <file|folder>`; a note in an open vault opens there, in another vault (`.zerus/` folder or CLI-known) a window opens on it, else an external note; one running instance (Windows App SDK `AppInstance` redirection, unpackaged) receives later launches; Settings › General registers "Open .md files with Zerus" under HKCU (Open with list; Windows confirms the default; also `Applications\Zerus.exe` so any document can be opened with Zerus); any other document opens in the Files hub as a file note that keeps its original connection (title from the file name, default note folder; an existing note for the same file opens instead)
- ✅ Print (Ctrl+P or note menu; WebView2 print and Save as PDF, with the Mac warnings)

## Settings
- ✅ General: date format (`Models/DateDisplay`: note list, inspector and filter date fields, tasks, collection tables, history, deleted folders, recovery drafts), default sort, file association, version
- ✅ Appearance: System/Light/Dark, light/dark palettes with the 11 presets, custom colours per role (colour picker or validated #RGB/#RRGGBB, Use Windows defaults; loading a preset or theme picks its appearance), saved themes (save/update, load, delete; device-local), interface zoom (window content scaled below the drawn title bar, Settings window too; flyouts and dialogs are not), interface text size (applies live to open windows), sidebar items
- ✅ Editor: spacing presets (Compact/Comfortable/Spacious/Custom), font (System/Serif/Rounded→Segoe UI Variable Display), line height, paragraph spacing, advanced typography (justified text, first-line indent of root paragraphs, space above headings, tight lists, Reset typography), note size, writing width, column alignment, note-link shortcuts, code blocks — ➖ hyphenation (WinUI/DirectWrite text has no automatic hyphenation)
- ✅ Vault panes: New notes (default folder, `.zerus/note-defaults.json`; pick a folder or type one that doesn't exist yet, such as Work/Projects, validated like the Mac), Properties pane (section order/collapse/reset), Maintenance (Repair relations), Version history

## AI
- 🟡 On-device AI (MacLocalAIMenu, MacLocalAISettingsPane, Ask Your Notes): implemented over the Windows language model (`Microsoft.Windows.AI.Text.LanguageModel`, Windows App SDK 2.7) with the Mac's prompts and pipelines (`Zerus.Core/LocalAI`): toolbar menu with Ask Your Notes… (Ctrl+J; routes to answer with quoted evidence and source notes, summarize, or edit a chosen note), Summarize Note, Rewrite Selection…, Edit Note… (find/replace edits, one retry), Add to Note…, Change Properties…, New Note with AI…; every change is reviewed before saving, with Undo; Settings › On-device AI shows readiness, Download Model (Windows Update, with consent), requirements. Gated on availability: when the model can't run, the menu shows the reason disabled and the Ask row is hidden. **Blocker for real use:** the model needs package identity with `systemAIModels`; this unpackaged app gets it only once the sparse package (`native-windows/packaging/sparse`, see docs/native-windows.md) is signed and registered, which needs the user's approval, plus a Copilot+ PC or supported GPU. Verified here with the unavailable state and a scripted model; real-model generation is unverified
- ➖ Cloud AI chat, providers, agents — disabled in shipping macOS builds

## CLI
- ✅ CLI & agents settings: install the Zerus skill for Codex, Claude and Hermes, Export skill… (save the skill Markdown anywhere); every install shows a review first (destination, creates or replaces the existing file; Install/Update/Reinstall by state); install `zerus.exe` to `%LOCALAPPDATA%\Programs\Zerus\bin` + user PATH (the publish step bundles `zerus-cli` when Rust/cargo is installed on the build machine; otherwise the pane explains the CLI is absent)
- ✅ Set up this vault for CLI use (`.zerus/vault.json` identity + `%APPDATA%\zerus\vaults.json`, default vault), Prepare note metadata (`Zerus.Core/CliMetadata` over the Rust-port planner: stable IDs, legacy `grimoire-*` keys, duplicate/noncanonical IDs block; review dialog with per-note diffs; one journaled transaction that refuses outside changes; marks `vault.json` `metadataVersion` 1 / `idsRequired`)

## Export
- ✅ Export note to PDF / Word / HTML, optionally with properties (note menu; Zerus.Core.Export)
- ✅ Recovery text export (conflict bar Export text…, drafts browser Export text…: outside the vault and drafts folder, verified)

## Updates
- ➖ Sparkle updates (Windows: MSIX/Store or an updater, decided at packaging time)
