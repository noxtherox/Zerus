# WinUI handoff — 3 December 2026

## Start here

The immediate job is to finish and verify the **sixth macOS parity audit**,
integrate its existing edits, refresh the WinUI preview, then perform the
planned seventh audit. Do not start the sixth-audit fixes over: substantial
work is already in this checkout, but it has not received a final integration
build, test run, review or commit.

This document records the state inspected on 3 December 2026. Check Git again
when resuming; the working tree is the source of truth for unfinished edits.

## Baseline and current checkout

- Workspace: `F:\Zerus`; branch: `t3/winui-foundation`.
- HEAD: `096b292` — “Close fifth-audit macOS gaps in WinUI: link following,
  collections, journaled moves”. Confirmed pushed: `origin/t3/winui-foundation`
  and draft [PR #34](https://github.com/noxtherox/Zerus/pull/34) (open) both
  point at `096b292`. None of the work below is on the remote.
- Last confirmed integrated verification, **for that commit**: build with
  0 warnings / 0 errors; 735 tests (734 passed, 1 skipped, 0 failed); release
  publish launched successfully on a scratch vault; preview folder/ZIP refreshed.
- At first handoff inspection: **104 changed paths**, comprising 83 modified tracked
  files and 21 untracked files. These include source, tests and two existing
  documentation files. `git diff --stat` omits the untracked files.
- The historical helpers were interrupted by the provider's rate limit. Their
  edits remain on disk; do not assume their work finished or that helper-local
  verification establishes an integrated pass.
- **Integrated build and tests, 3 December 2026 (14:45), on the working tree
  with 112 changed paths (89 modified, 23 untracked):** `windows:native:build` 0 warnings / 0 errors;
  `windows:native:test` 836 tests (835 passed, 1 skipped, 0 failed). `pnpm`
  was not on this shell's PATH; the equivalent `node scripts/native-windows.mjs
  build|test` was run. Passing tests do not sign off the unchecked behaviour
  below.
- **Published Native AOT build, same day (15:00–15:20):** `windows:native:publish`
  succeeded but **skipped the Windows CLI (`cargo` not installed)**, so the
  publish folder has no CLI. Driven with `ZERUS_AUTOMATION=1` on a scratch
  vault (UI Automation only, no synthetic input):
  - Failed save (read-only note + edit): status “Couldn't save – retrying”;
    New note refused with “Save blocked — draft retained”; no stray file; note
    on disk untouched; Mac-format draft written; window close held the text
    instead of discarding it.
  - Recovered draft on relaunch: “Recovered draft — Save to keep” shown; the
    file was still unchanged after 20 s (process killed, not closed); explicit
    Save wrote the draft and removed it.
  - Code sheet: Language shows `python title="a.py"`; Save code untouched
    leaves the file byte-identical.
  - Opened without crashing: Search, Search → open result, New Note sheet,
    Settings window, wiki-link follow (report: `follow Welcome → Note
    Welcome.md`), Tasks, scripted local AI.
  - **New finding:** sidebar and note-list rows expose their .NET type name as
    their UI Automation name (`Zerus.App.Models.FolderItem`,
    `Zerus.App.Models.NoteItem`), so screen readers announce that. Needs
    `AutomationProperties.Name` (or `ToString`) on those items.
  - Not yet exercised: multi-window draft ownership. The preview ZIP was not
    refreshed.
- **Second published-app pass, same day (15:20–15:40)**, after two fixes
  (Enter after `0.`/`999999999.` now follows `MacBlockPrefix.next`, with a
  test; Attach file now uses `LinkUi.PickFileAsync`, so `ZERUS_TEST_PICK_FILE`
  scripts it). 837 tests pass. Results:
  - **External files — pass:** a clean editor refreshes after an outside change;
    unsaved typing plus an outside change keeps the draft, leaves the newer
    original untouched and reports the conflict; relaunching restores the
    draft into a conflict; Export draft writes a verified copy and refuses the
    original's own path.
  - **Version history — pass:** saving a note with a `zerus-id` records
    before/after versions (notes without one get none, as documented); Restore
    reloads the editor and records a `restore` version while keeping the
    replaced text. **Open question:** opening Version History saves a
    recovered draft (the text lands in history, so nothing is lost) instead of
    the restore being refused; compare with the Mac's rule.
  - **Clipboard — mostly pass:** spreadsheet quoted line breaks become `<br>`;
    an unfinished quoted cell is refused with a message; HTML converts bold,
    links and lists; an unreachable HTML image fails visibly with the writing
    unchanged; a `data:` image is saved under `assets/`; Paste and Match Style
    escapes Markdown and continues list/quote style. **Decision needed:**
    ordinary paste of plain text is treated as Markdown (as typing is in the
    Windows source-backed editor, documented in the parity tracker); the Mac
    pastes it literally (`\# Literal text`). **Unresolved:** multi-line Paste
    and Match Style in a list item creates new items; the sixth-audit item says
    the Mac keeps it inside the item; the Mac path (`inlinePastePlan`) needs a
    proper comparison.
  - **Attachments — partial:** repeated UUID prefixes are stripped and the file
    lands in `assets/<uuid>-report.txt`. **Confirmed gap:** Attach writes the
    file and reloads the editor, so it is not undoable
    (`MainWindow.Operations.AttachFileAsync`).
  - **List editing — mostly pass:** Tab carries owned children; outdent moves
    the item after its parent's content (matches the Mac's documented rule);
    numbered markers after an insert are not rewritten; wide markers indent to
    the content column. **Confirmed gap:** Shift+Enter is handled only in
    paragraphs (`BlockRow` key handler, `BlockDocument.LineBreak`); the Mac
    inserts a hard break in list items (`MacListEditing`, U+2028).
    **Needs a Mac check:** Backspace at the start of `> > x` after `>` merges
    into `> firstx`, dropping both levels and the blank quote line.
  - **Images — pass:** opening saves unsaved main-window typing first; a note
    changed on disk between review and Confirm is refused ("I.md changed
    outside Zerus. No files were changed; reload and try again."); removal
    moves the file to `.trash`; Undo last removal survives closing and
    reopening Images and restores file and link. Not checked: Recently Deleted
    without an open note, whitespace in image addresses.
  - **Test-harness notes:** create test notes with `ZERUS_NO_STARTUP_CACHE=1`
    (otherwise `ZERUS_TEST_TABS` skips notes the cache doesn't know);
    `matchpaste` and `ZERUS_TEST_BULK=paste` use the real clipboard, so back
    it up and restore it.

Read alongside [native-windows.md](native-windows.md), the
[parity tracker](native-windows-parity.md), and [AGENTS.md](../AGENTS.md).
The parity tracker has uncommitted changes and is not an authoritative sign-off:
some rows claim completion while other rows still describe superseded gaps.

## Recommended next steps

1. Capture `git status --short` and inspect the whole diff, including untracked
   files. Preserve all existing edits. Establish what each interrupted batch
   actually completed before changing code.
2. Resolve the data-safety cases below first, especially multi-window draft
   ownership, save failures, external-file conflicts and journaled history.
3. Finish the editor/list/code gaps and remaining app wiring. The checklist
   below is an acceptance list, not a claim that every item is still absent.
4. Run `pnpm windows:native:build` and `pnpm windows:native:test`. Fix failures
   and add focused regression coverage for remaining data/format changes.
5. Run `pnpm windows:native:publish` and launch the actual published Native AOT
   executable on a scratch vault. Exercise the affected flows, including
   multi-window and failed-save scenarios. Debug success alone is insufficient.
6. Reconcile documentation with verified behavior. Commit the integrated fixes,
   push the feature branch, and refresh the preview folder and ZIP. Record the
   commit and new verification results.
7. Perform the planned seventh comparison against the production Mac sources,
   including the sixth audit's lighter/unreviewed areas listed below. Record
   concrete remaining gaps rather than assuming parity from checkmarks.

## Sixth-audit work to finish or verify

Every unchecked item requires checking the current implementation and its
behavior. Many already have partial or substantial edits; none is signed off
by this handoff.

### Recovery drafts and save safety — highest priority

Relevant edits: `MainWindow.SaveFirst.cs`, `MainWindow.DraftOwners.cs`,
`Editor/NoteSession*.cs`, `Recovery/NoteDraftQueue.cs`,
`Zerus.Core/Recovery/NoteDraftGuards.cs`, `HistoryWindow.Drafts.cs`, cleanup,
schema/relation maintenance, CLI setup, tabs and vault switching.

- [ ] Each window owns separate recovery drafts; opening a note skips drafts
  held by another live window. Two windows must not overwrite/delete each
  other's drafts or autosave each other's unsaved text.
- [ ] Open/New/Recent/Reconnect vault save first and refuse while busy, when
  saving fails, on retained conflicts, or when writing arrives during saving.
  The original vault and editor must remain coherent on refusal.
- [ ] New Note, New note here and Duplicate save first and create no stray file
  when the current note cannot be left safely.
- [ ] New Note clears/resets filters appropriately and selects the new note,
  including the shared folder-view update used by the Mac.
- [ ] Switching notes/tabs keeps the current editor alive after a failed save.
- [ ] A recovered note draft shows “Recovered draft — Save to keep” and waits
  for an explicit save or the appropriate leave/close save, without a timer
  immediately committing it.
- [ ] Folder schema edits, Repair relations, CLI metadata preparation, version
  restore and revision actions refuse relevant retained drafts; check both
  review and commit boundaries.
- [ ] Permanent note deletion, image removal/cleanup, history pruning and
  restore protect assets referenced only by note/external/task recovery drafts.
  Recheck changed/unreadable drafts before committing destructive cleanup.
- [ ] Automatic title-to-filename rename refuses while busy/closing or while
  another schema/move operation owns the vault.

New tests already present include `DraftSafetyTests.cs` and
`ManagedBulkTrashTests.cs`; review their scope rather than assuming coverage.

### Vault inventory, metadata and shared bytes

Relevant edits: `Vault.cs`, `AppleNotes.cs`, `NoteMetadata.cs`, `VaultLibrary.cs`,
`StartupCache.cs`, `FolderIconStorage.cs`, `NoteOperations*.cs`,
`CollectionFilters.cs`, `NoteSnippet.cs`, `FileSearchFormats.cs`.

- [ ] Match Mac inventory: ordinary non-hidden `.md` notes (case-insensitive),
  root `.trash` supported, hidden folders/dotfiles/nested `.trash` excluded;
  `.markdown` remains a file source rather than an ordinary scanned note.
  Keep the CLI's intentionally different inventory separate.
- [ ] Title is the first body line starting `# `, otherwise filename; malformed
  pinned/archived/ID metadata must not suppress the other keys. Preserve the
  Mac's non-UUID identity behavior and link/relation resolution.
- [ ] Excerpts, relation title display and history inventory use the correct
  note/title rules.
- [ ] CLI metadata normalization writes pinned/archived flags like the Mac.
- [ ] Default-note-folder picker and serialization match Mac: effective folder,
  no extra Automatic option, journaled writes, no-op detection and rejection
  of invisible format/control characters.
- [ ] Suggest folder icons for all newly created levels in New folder, note
  moves/bulk moves and external Copy/Move into vault; preserve existing icons.
- [ ] Relation target ordering uses Swift-compatible Unicode comparison.
- [ ] Move/rename rechecks the note inventory/identities and linked-file read
  dependencies, including files the operation does not rewrite.
- [ ] Table trimming handles Unicode whitespace as on Mac.
- [ ] File search matches the Mac's text extensions (including `.tex`/`.rst`),
  aggregate size budget and file-change rechecks.
- [ ] Watcher fallback uses the Mac's 8-second poll when watching fails.

New tests include `VaultModelParityTests.cs` and `SixthAuditTests.cs`.

### Version history and transaction integrity

Relevant edits: `MainWindow.Sync.cs`, `VaultTransaction.cs`, `NoteMoves.cs`,
`History/NoteHistory.cs`, `HistoryMaintenance.cs`, `RevisionEditing.cs`,
`LinkFiles.cs` and `SavedLinks.cs`; new `HistoryTransactionTests.cs`.

- [ ] Outside edits produce external history, including the cold-start
  baseline/identity behavior used by the Mac.
- [ ] Rename/move title rewrites retain the before/after history when the path
  changes; saved links and file notes also get automatic history.
- [ ] Make current and Move revision to Trash record the overwritten version.
- [ ] History writes, pruning, image cleanup and Restore version participate in
  the journaled change and its conflict checks. An interrupted restore must
  not leave a partially committed note/assets/history set.
- [ ] A transaction replacing an image freezes the old image bytes for the
  before version and new bytes for the after version.

### External notes, Search and document connections

Relevant edits: `ExternalNotesView*.cs`, `MainWindow.SearchExternalEditor.cs`,
`MainWindow.SearchExternal.cs`, `ExternalEditing.cs`, `ExternalProjectClipboard.cs`,
`FileHubRows.cs`, `FileHubCard.cs`, `MainWindow.DocumentPane.cs`.

- [ ] Reopening an external file loads/protects its recovery draft before new
  typing can overwrite it. Restoring a draft after outside changes enters a
  conflict and cannot overwrite the newer original.
- [ ] Open external files re-read every 8 seconds: clean editors refresh;
  dirty editors retain writing and report conflicts.
- [ ] Export draft preserves BOM where appropriate, rejects the original's
  aliases/private recovery directory, verifies the exported bytes, exports the
  selected draft rather than unrelated live text, and enables safe closure.
- [ ] Search external results open an editor over Search and return to it;
  enforce a single writer per external file across all windows/views. Existing
  standalone-editor code is present, but the parity tracker still says pending.
- [ ] Files rows show document icon, location and status. Reconcile the tracker
  row that still describes ordinary rows with the new `FileHubRows` work.
- [ ] Open file-note/saved-link status refreshes after outside file changes.
- [ ] Locate Original and location mapping promote device-only connections to
  shared vault/location metadata when possible. Recheck that the connection
  has not changed since review; preserve other devices' ability to resolve it.
- [ ] File locations count malformed/partial connections like the Mac.
- [ ] Desktop-open opens only scanned notes as vault notes; other in-vault
  Markdown files connect externally. Multiple files select the first; opening
  respects existing dialogs. Check actual launch routing as well as helpers.
- [ ] External moves hold/check other windows editing the same original.

New tests include `ExternalEditingTests.cs` and `FileHubRowsTests.cs`.

### Clipboard and attachments

- [ ] External-file image copy/paste uses the chosen project folder and its
  `assets/`; refuse adding images when no project folder is selected.
- [ ] HTML paste fails visibly without changing writing when an image cannot
  load. Embedded images count toward the budget. Verify supported formats,
  extension choice and Mac-compatible UTF-8 filename limits.
- [ ] Attachment names strip repeated UUID prefixes and obey byte/extension
  limits; copied Markdown attachments use the Mac's private attachment path.
  `zerus-attachment:` and forced note-file copies include their bytes.
- [ ] Plain text remains literal (Markdown characters escaped); multiline
  Paste and Match Style stays inside the receiving item as on Mac.
- [ ] Spreadsheet quoted line breaks become `<br>`; unfinished quoted cells
  report an error rather than silently changing paste mode.
- [ ] Code pasted with Code blocks disabled uses the Mac's space/tab entities.
- [ ] Attach file is one undoable editor action and preserves earlier undo.

### Lists, code and editing commands

Relevant edits: `BlockDocument.cs`, `MarkdownBlocks.cs`, `MarkdownTable.cs`,
`BlockDocument.QuoteEditing.cs`, `NoteEditor.Commands.cs`, clipboard code.

**Code-sheet info string — fixed after the first inspection:** the sheet
now reads `CodeInfoAt` → `Block.CodeLanguage` (the complete info string) and
saves through `BlockDocument.ReplaceCode`; its language field is a free-text
`AutoSuggestBox`. Covered by `SixthAuditTests.CodeOnlyEditsKeepTheWholeInfoStringAndOpeningFence`
and `FencesGrowAndSwitchToTildesLikeTheMac`. The toolbar's “Edit Code n · lang”
label still shows the first word by design.

- [x] (Tests pass; checked in the published app.) Code-only edits preserve the complete info string (`python title="a.py"`,
  `{r}`), opening-fence spacing and unchanged fence bytes. Match fence growth
  and switching to tildes for an info string containing backticks.
- [ ] Lifting/converting list items inserts the required blank lines; deleting
  across a paragraph/list boundary preserves the intended CommonMark structure.
- [ ] Code and tables inside lists retain their continuation indentation on
  every edited/new line; reject edits that would corrupt the parent structure.
- [ ] Tab/Shift+Tab moves all owned content, leaves later siblings under the
  correct parent and uses the parent's actual content column with extra spaces.
- [x] (Checked in the published app; `0.` and the 9-digit limit fixed with a test.) Existing numbered markers are not rewritten when another item changes.
  New markers handle `0.`, the 9-digit limit and spacing as on Mac.
- [ ] Backspace at a quote start merges with preceding text; an empty nested
  quote loses one level rather than all levels.
- [ ] Empty-selection Bold/Italic/Code/Underline changes typing state without
  leaving empty markers; inline code supports backticks and emphasis handles
  surrounding spaces correctly.
- [ ] Enter in paragraphs/headings, Shift+Enter in lists/quotes and Tab in code
  write the Mac's line-break/tab bytes; bare CR is a supported line ending.
- [ ] Table insertion can be cancelled without writing; check the whole-table
  Paste spreadsheet command and plain-text code-block menu label.
- [ ] Link completion's trailing space, rule insertion at the selection/caret
  and refusal to insert an image inside code match the Mac's commands.

### AI, properties, images and remaining UI details

- [ ] AI Edit/Summarize/Rewrite/Add work on body text only and cannot overwrite
  reserved frontmatter. Change Properties uses actual schema definitions,
  typed values/validation and refusal of relation changes.
- [ ] New Note with AI removes a duplicated title and uses the open note's
  folder. Ask follow-ups include the last two pairs, bypass routing as on Mac
  and enforce the six-turn limit; check empty-state text and summary streaming.
- [ ] Number property input matches Mac whitespace/non-finite-number rules;
  dates validate real days, display timestamps as local dates, and support the
  expected typed entry/validation. `NumericDateFormat.cs` is new and unverified.
- [ ] Images operations check unsaved writing at prepare/apply time and never
  reload over edits typed in the main window while Images is open.
- [ ] Recently Deleted images is accessible without an open note; last-removal
  Undo survives closing/reopening Images; image addresses preserve whitespace.
- [ ] HTML downloads recheck the selected destination/folder before replacing
  it; new `HtmlDownloadTarget.cs` needs checking against actual download wiring.
- [ ] Failed task list/category name changes keep the form open with the error.
- [ ] Calendar opening order and gallery cover accessibility labels match.
- [ ] Verify New Note folder-tree keyboard navigation, previously reported as
  written but untested.

## Two decisions still open

1. **Setext-title rename can delete the following line.** The previous session
   recommended refusing this rename on Windows and fixing the Mac rather than
   reproducing its data loss. No decision is recorded. Current Windows
   `MoveMarkdown.Titles.cs`, `SetextLast`, explicitly includes a nonempty line
   after the underline (mirroring the Swift end-column behaviour, per its doc
   comment), so this needs deliberate review and a regression case.
   Do not assume the recommendation was implemented or approved.
2. **Real on-device AI package registration.** The app's scripted AI flows
   exist; actual Windows-model generation remains unverified. The documented
   setup needs a signed/trusted sparse package, matching executable manifest
   identity and `systemAIModels`, plus compatible hardware/OS/model availability.
   See the exact requirements in `native-windows.md`, “On-device AI and the
   sparse package”. The previous session left registration awaiting the user;
   this handoff does not authorize changing that machine setup.

## New, untracked files at handoff

Easy to miss because `git diff` does not show them; stage them deliberately.

- App: `HistoryWindow.Drafts.cs`, `MainWindow.DraftOwners.cs`,
  `MainWindow.Images.cs` (new since the first inspection), `MainWindow.SaveFirst.cs`, `Links/ExternalNotesView.Standalone.cs`,
  `Links/MainWindow.SearchExternalEditor.cs`.
- Core: `Editing/BlockDocument.QuoteEditing.cs`,
  `Links/External/ExternalEditing.cs`,
  `Links/External/ExternalProjectClipboard.cs`, `Links/Files/FileHubRows.cs`,
  `Links/HtmlDownloadTarget.cs`, `NumericDateFormat.cs`,
  `Recovery/NoteDraftGuards.cs`, `Search/FileSearchFormats.cs`,
  `Search/NoteSnippet.cs`.
- Tests: `DraftSafetyTests.cs`, `ExternalEditingTests.cs`,
  `FileHubRowsTests.cs`, `HistoryTransactionTests.cs`,
  `ManagedBulkTrashTests.cs`, `SixthAuditTests.cs`, `VaultModelParityTests.cs`.
- Docs: this handoff.

Watcher and external-file polling already use 8 seconds
(`VaultWatcher.UnwatchedPoll`, `ExternalEditing.RefreshInterval`); verify the
behaviour around them, not only the constants.

## Verification and preview notes

Use the automation guidance and hooks in `native-windows.md`. Use scratch
vaults, a scratch `ZERUS_DEVICE_DIR` and `ZERUS_SETTINGS_PATH`, and
`ZERUS_AUTOMATION=1`. Prefer UI Automation patterns and the app's test
hooks; before sending synthetic keyboard/mouse input (computer use), ask the
user when it may run, since it shares their desktop.

The published build is under
`artifacts/native-windows/publish/Zerus.App/release_win-x64/` on this machine;
the existing preview ZIP is `artifacts/native-windows/Zerus-WinUI-preview.zip`.
Do not assume those artifacts include the uncommitted fixes. Rebuild, launch
and refresh them only after integrated verification. Check packaged CLI
presence too: the publish script can warn and continue if its Rust build fails.

Native AOT-specific checks matter: generated bindable collections, packaged
XAML resources and every newly opened view must work in the published binary.

## Seventh-audit coverage to carry forward

The earlier “file by file” summary overstated uniform depth: individual audit
reports explicitly noted lighter or incomplete comparisons. Include these:

- Full list paste/selection-replacement paths in `MacListEditing.swift`.
- Editing rules inside list items, Enter behavior and quote splitting in
  `MacHorizontalRule` (rendering was compared, editing was not fully compared).
- The second half of `NativeFolderRename`; `PropertySchema` against its C#
  counterparts; the omitted read-path `NativeInventoryCache` and
  `NativeCoordinatedRead` where relevant.
- HTML-to-Markdown conversion, export paths, task drafts, collection filters,
  search and move-link code that received only a lighter comparison.
- Per-tab editor-session retention and local-AI indexing schedule; these were
  not fully compared. Check read-cache/navigation/layout areas as needed.
- Move review's empty “Reference warnings” list: an unverified possible gap,
  potentially explained by Windows refusing uncertain moves earlier.

Cloud AI remains out of scope while disabled in shipping Mac builds. Windows
editor row virtualization and the native auto-updater remain longer-term gaps.

## Release boundary

WinUI is still an in-progress replacement. The shipping Windows app remains
Tauri/React. Do not attach this native app to a release or submit it to the
Store until the user explicitly promotes it. Native packaging/signing/update
delivery is future work; Store work requires an explicit Store request.
Review README before any eventual release. Port every Rust vault-format
change and its tests to `Zerus.Core` in the same change.

When the sixth audit is committed and verified, update this handoff (or
delete it once its remaining items live in the parity tracker) so it does not
outlive the state it describes.
