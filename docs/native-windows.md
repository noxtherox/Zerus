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
- At launch, reopens the last vault, otherwise the CLI registry's default
  (`%APPDATA%\zerus\vaults.json`). The registry is read only; the app never
  registers or edits vaults there.
- Per-device preferences live in `%LOCALAPPDATA%\Zerus\WinUI\settings.json`;
  nothing is written into the vault (no manifest is created).
- Sidebar: All notes, Pinned, and the folder tree with counts. Note list:
  pinned first, then most recently edited, with search across title, path and
  content. Archived notes and `.trash` are hidden.
- The note pane is a **read-only** plain-text view until the native editor lands.
- Notes that are not valid UTF-8 are skipped and reported, never modified.
- Diagnostics: unexpected errors are appended to `%TEMP%\Zerus-WinUI.log`.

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

## Roadmap

1. **Native editor**: block-based XAML editor (per-block text controls)
   matching the macOS/iOS behaviour, with coordinated, conflict-checked saves.
2. File watching and external-change reconciliation (`FileSystemWatcher`).
3. Note operations: create, rename/move, Trash, pin/archive, properties panel,
   tabs, quick open.
4. Settings and themes (Light/Dark/custom palettes), CLI registration review.
5. Packaging: MSIX with the Store identity in `docs/WINDOWS.md`, signing and
   updates. Then decide replacement of the Tauri Windows release.
