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
- 🟡 Recent vaults — CLI registry vaults on the welcome screen; no recents menu yet
- ⬜ Manage vaults (search, remove from recents, show in Explorer)
- ⬜ Vault icon (letters/emoji/image; device-local)
- ⬜ Warm startup cache (snapshot + background reconcile)
- ✅ Live vault watching (FileSystemWatcher + poll + activation; `Vault.Reconcile`)
- ✅ Interrupted-operation recovery on vault open (`.zerus/native-transactions/`, folder rename receipts, folder Trash records)
- ➖ Identity migration (macOS bundle rename)
- 🟡 Import desktop (Tauri) settings (Settings › General; `zerus-desktop-settings` v1: date format, width/alignment, link shortcuts, appearance, palettes, vault default folder) — ⬜ interface zoom, saved themes, folder order/kept-open

## Sidebar & navigation
- 🟡 Shortcut rows: All notes, Pinned, Tasks — ⬜ Search, Links, Files, External Notes, hiding
- ✅ Folder tree with counts (empty folders included), collapse/expand, "+" new folder
- ⬜ Folder ordering (device-local, per vault)
- ⬜ Keep folder open
- 🟡 Folder icons: shown from `.zerus/type-icons.json` (bundled Tabler catalogue, emoji) — ⬜ Change icon…
- ✅ Archive and Trash rows — 🟡 no "Deleted folders and revisions…"
- ⬜ Hideable sidebar / compact layout
- ✅ Back/forward history (Alt+Left/Right, mouse buttons)
- ✅ Middle-click or Ctrl+click opens in a new tab

## Note list & collections
- 🟡 Note list with count, active-filter count on the Filter button — not progressive
- 🟡 Quick filter field (search box filters current collection with the Apple matching rules)
- ✅ Sort & filter panel (sort, Modified, include archived, property filters with every condition, match all/any, folder filter) through `CollectionFilters`/`CollectionMembership`: folders share it in `.zerus/views.json`; smart collections and the folder filter stay on this PC (`collections.json`) — 🟡 views.json is re-read only when the collection is reopened
- ✅ Default sort setting (six macOS orders; pinned first; "Newest" uses file creation time)
- ✅ View modes per folder (`.zerus/views.json`): Table (typed columns from Properties, Name/Modified sort headers), Gallery (covers, excerpts, Group by with collapsible groups), Kanban (Group by columns, drag or ⋯ › Move to column with history and Undo, column reorder), Calendar (date property, month grid, Today/prev/next, Undated); opening a note shows the list and editor, the layout menu returns — ⬜ cell editing, multi-card moves/review sheet, `native-bulk-history.json`, views for smart collections, calendar day sheet
- ⬜ Hide subtype notes
- ✅ Saved views menu per folder (`.zerus/saved-views.json`): apply, save current view (replaces same name), rename, delete
- ⬜ Selection mode and bulk actions (`.zerus/native-bulk-history.json`)

## Editor
- ✅ Block editing that preserves untouched Markdown byte-for-byte
- ✅ Paragraph / Heading 1–6 (Ctrl+Alt+0–6, left Alt)
- ✅ Bold, italic, underline (`<u>`), link (Ctrl+K) — ⬜ inline code shortcut, rich (WYSIWYG) inline editing
- ✅ Markdown typing shortcuts
- ✅ Lists (continue, indent/outdent, exit, structural Backspace)
- ✅ Checklists — ⬜ "Toggle Checklist Item" command
- 🟡 Quotes (single-level line blocks) — ⬜ nested blocks inside quotes
- 🟡 Horizontal rule (renders) — ⬜ toolbar insert
- 🟡 Fenced code: syntax colours (MacCodeHighlight languages), language label, edit as text (Ctrl+Enter exits) — ⬜ code sheet, "Turn code block into text"
- ⬜ Indented code blocks as code
- 🟡 Tables: grid editing (click a cell, Tab/Shift+Tab, Tab past the end adds a row), insert/delete rows and columns, column alignment, Edit as Markdown; unedited tables keep their bytes (MarkdownTable port) — ⬜ column widths, table sheet, spreadsheet paste UI
- ⬜ Tables and code toolbar menu
- ⬜ Table clipboard (spreadsheet paste)
- 🟡 Paste: multi-line Markdown → blocks — ⬜ HTML/RTF paste, images, Paste and Match Style
- ⬜ Resource-aware copy/cut
- ✅ Note link completion (`@`, `[[`; stable `[[zerus:id|Title]]`; create missing note) — ⬜ link picker button
- ⬜ Heading links, hover previews
- ✅ Web links open in browser; wiki links navigate
- ✅ Find and replace in note (Ctrl+Shift+F, F3/Shift+F3; matches the displayed text; replacements that would cross formatting are skipped)
- ✅ Undo/redo
- ✅ Autosave, conflict detection, Ctrl+S — ⬜ retained-text banner
- ✅ Filename follows title (MacTitleFileSync: 600 ms after leaving an "Untitled" or title-named note)
- ✅ Word count (next to the save status)
- ⬜ Focus mode
- ⬜ Code-block toggle setting

## Properties / relations
- 🟡 Inspector (Ctrl+Alt+I): Properties, Outline, Backlinks — ⬜ Revisions, Attachments, section order (`.zerus/properties-pane.json`)
- ✅ Typed property editing (text, URL, number, date, checkbox, choice lists; add/clear) — ⬜ relation picker
- ⬜ Folder property schemas (`.zerus/properties.json`)
- ⬜ Paired relations
- ✅ Backlinks
- ✅ Outline
- ⬜ Repair relations

## Search
- ✅ Search Everything (Ctrl+F or the list header button): ranked, typo-tolerant search over notes with highlights, snippets and preview — 🟡 tasks, saved links and file contents not indexed yet
- 🟡 Search filters: kind, folder, modified date, include archived — ⬜ property, task status/priority
- ✅ Results preview, ↑↓/Enter, recent results (per vault, device-local) — ⬜ "Ask your notes", refresh index command

## Tasks (`.zerus/tasks.json`)
- ✅ Tasks view (All/Today/Completed, list, sort, search), task editor (title, due, priority, list, category, delete, supporting notes), lists (create/rename/delete, rename default) — ⬜ categories management, drafts recovery UI, linking notes from the editor

## Links, files, images, PDF, HTML
- 🟡 Saved links (`.zerus/links/`, `links.json`): core create/edit address/Trash/restore/filing (`Zerus.Core/Links`) — ⬜ Links view in the app
- 🟡 Files hub (`.zerus/files/`, `file-locations.json`): core link (copy/original/backup), replace, detach, locations, device mappings — ⬜ app UI, Google Drive folders
- ✅ Attach a file (note menu; copies to `assets/<uuid>-name`, appends an image or file link)
- 🟡 Images: inline previews, paste a clipboard image (`assets/<uuid>-Image.png`), zoom viewer (double-click; Ctrl+=/−/9/0) — ⬜ insert from URL, size/alt/title, resize
- 🟡 Images manager (note menu › Images…): images in this note (remove with review), recently deleted (restore/re-attach, delete permanently), undo last removal — ⬜ vault image files list
- ⬜ PDF reader (Windows: WebView2 or Windows.Data.Pdf)
- ⬜ HTML preview (Windows: WebView2)

## External notes
- 🟡 Core: open/edit Markdown outside the vault in place, recovery drafts, copy/move into the vault with attachments, pending-move recovery (`Zerus.Core/Links/External`) — ⬜ app UI, new external file, draft export

## History / revisions / recovery / trash
- ✅ Version history: saves record Apple-format history (`.zerus/history/`); Version History window (versions + revisions, changes/full text, Restore, Keep this version) — ⬜ create/promote revisions
- ⬜ History settings (`.zerus/history-settings.json`)
- ⬜ Note recovery drafts (device-local)
- ✅ Trash: move/restore, Delete Permanently (trashed note menu) and Empty Trash (Trash row menu), removing versions and unused attachments after a review (Zerus.Core.Cleanup)
- ⬜ Deleted folders and revisions
- ⬜ Organization history (undo/redo bulk changes)
- ✅ Guarded close (saves before closing)

## Note operations
- ✅ New note (Ctrl+N) in selected/default folder, default-folder setting — ⬜ new-note sheet with folder choice
- ✅ Pin / Archive
- ✅ Rename, Move to folder with link and relation maintenance (`.zerus/properties.json`, `tasks.json`), Duplicate
- ⬜ Reviewed bulk moves
- ✅ Copy note link, Open in new tab — ⬜ Link document
- ✅ Show in File Explorer (Windows equivalent of Reveal in Finder)
- ✅ Move to Trash / Restore

## Folder operations
- ✅ Create folder (sidebar "+" or folder menu), New note here — ⬜ Change icon, Folder properties, Move up/down
- ✅ Rename or move folder (rewrites links, relations and `.zerus/*` settings) — ⬜ review sheet before applying
- ✅ Move folder to Trash; Deleted Folders: restore, delete permanently (`.zerus/native-folder-trash/`)
- ✅ Show folder in File Explorer

## Tabs & windows
- 🟡 Tabs: note tabs, pin/unpin, close (Ctrl+W, middle-click), reorder, Close Other Tabs, restored per vault — ⬜ folder/collection tabs, overflow search menu
- ✅ Tab switching (Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1–8, Ctrl+9 last)
- ✅ Multiple windows (Ctrl+Shift+N new window on the vault, Ctrl+Shift+W close)
- ⬜ Inspector toggle / compact drawers
- ⬜ Open .md from Explorer (file association)
- ✅ Print (Ctrl+P or note menu; WebView2 print and Save as PDF, with the Mac warnings)

## Settings
- 🟡 General: date format (stored, not yet used by property fields), default sort, version
- 🟡 Appearance: System/Light/Dark, light/dark palettes with the 11 presets — ⬜ custom colour editing, saved themes, interface zoom/text size, sidebar items
- 🟡 Editor: font (System/Serif/Rounded→Segoe UI Variable Display), line height, paragraph spacing, note size, writing width, column alignment — ⬜ spacing presets, justify, hyphenation, first-line indent, heading spacing, tight lists, note-link shortcuts, code-blocks toggle
- 🟡 Vault panes: New notes (default folder, `.zerus/note-defaults.json`) — ⬜ Properties pane, Version history, Maintenance

## AI
- ⬜ On-device AI (macOS uses Apple's on-device models; Windows equivalent: Windows AI APIs / Phi Silica where available)
- ➖ Cloud AI chat, providers, agents — disabled in shipping macOS builds

## CLI
- 🟡 CLI & agents settings: install the Zerus skill for Codex, Claude and Hermes; install `zerus.exe` to `%LOCALAPPDATA%\Programs\Zerus\bin` + user PATH when bundled (publish bundles it if cargo is available — not in current builds)
- ✅ Set up this vault for CLI use (`.zerus/vault.json` identity + `%APPDATA%\zerus\vaults.json`, default vault) — ⬜ metadata migration review

## Export
- ✅ Export note to PDF / Word / HTML, optionally with properties (note menu; Zerus.Core.Export)
- ⬜ Recovery text export

## Updates
- ➖ Sparkle updates (Windows: MSIX/Store or an updater, decided at packaging time)
