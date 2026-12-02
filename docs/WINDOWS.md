# Windows desktop development

Zerus ships the React interface and Tauri/Rust backend on Windows. Windows
builds produce a per-user NSIS installer and do not require Administrator
access. A native WinUI 3 replacement is in progress; see
[native-windows.md](native-windows.md).

## Prerequisites

- Windows 10 or 11
- Node.js and pnpm
- Rust with the stable MSVC toolchain
- Visual Studio 2022 Build Tools with **Desktop development with C++**
- Microsoft Edge WebView2 Runtime

## Run locally

```powershell
pnpm install
pnpm windows:dev
```

## Build a local installer

```powershell
pnpm windows:build
```

The installer is written below
`src-tauri\target\release\bundle\nsis\`. The current Windows configuration
deliberately disables updater artifacts so a local build does not need the
release signing key. Code signing and Windows updater publication are separate
release tasks.

## Windows icons

`src-tauri/icons/windows-icon.svg` contains the rounded Windows icon with
transparent corners. To regenerate the executable/taskbar ICO and Store PNGs:

```sh
node scripts/generate-windows-icons.mjs
```

The generator updates only Windows resources, preserving the macOS and mobile
icons. Rebuild the Windows app to embed the updated icon.

The macOS, iOS and Android icons come from the full-bleed
`src-tauri/icons/app-icon.svg` (`tauri icon src-tauri/icons/app-icon.svg
--ios-color "#1E2023"`). Copy the generated `icon.icns`, PNGs and
`ios/AppIcon-*.png` over `src-tauri/icons/` and both iOS `AppIcon.appiconset`
folders. Keep `windows-icon.svg`, `app-icon.svg` and `public/zerus-logo*.svg` in
sync so every platform uses the same mark.

## Microsoft Store MSIX

Production Store releases use the manually dispatched **Windows desktop build**
workflow with `store_release=true`. It builds an unsigned x64 MSIX from the
selected release tag using the configured Store identity. The regular tagged
desktop workflow separately publishes the unsigned NSIS EXE as the direct-download installer.
The MSIX is an input to Microsoft Store certification: it cannot be installed
normally from GitHub while unsigned. Microsoft signs it during Store publishing;
this workflow does not submit or publish the app in Partner Center.

### One-time Store identity setup

Reserve Zerus in Microsoft Partner Center, then copy the exact values from
**Product management → Product identity** into these GitHub repository
**Actions variables** (they are public package metadata, not signing secrets):

| Repository variable | Partner Center field |
| --- | --- |
| `MS_STORE_IDENTITY_NAME` | Package/Identity/Name |
| `MS_STORE_PUBLISHER` | Package/Identity/Publisher (including `CN=`) |
| `MS_STORE_PUBLISHER_DISPLAY_NAME` | Package/Properties/PublisherDisplayName |

All three are required for production Store packaging. Partial identity
configuration fails the workflow instead of publishing a package under an invented identity.
No certificate, signing password, or Store API credential is needed to build.

### Build and validate

Install the Windows 10/11 SDK (including `MakeAppx.exe`) in addition to the
prerequisites above. On x64 Windows, set those three environment variables to
the Partner Center values and run:

```powershell
pnpm windows:msix:test
pnpm windows:build
pnpm windows:msix
```

The MSIX command rebuilds the app with Microsoft Store update checks (instead
of the direct-download updater), stages the
native executable, DLLs, bundled CLI, and Store icons, then runs Windows SDK
manifest validation and checks the unpacked payload against the source files.
Output: `src-tauri/target/release/bundle/msix/Zerus_<version>_x64_store.msix`.
The existing EXE remains in `bundle/nsis/`. MSIX versions use `(app major + 1).minor.patch.0`: app `0.3.17` becomes
package `1.3.17.0`, and app `1.0.0` becomes package `2.0.0.0`. This keeps the
Store-required major component nonzero and preserves upgrade ordering. The
fourth component stays zero for the Store.

For packaging checks before reserving the Store identity:

```powershell
pnpm windows:msix --development
```

This explicitly permits a development identity and labels the artifact
`_development.msix`. The manual Windows workflow uses this mode when its `build_msix` input is enabled;
normal manual and pull-request builds produce only the EXE. The manual Windows
workflow can also build a production package with `store_release=true`, using
the repository Store identity variables. Production mode takes precedence over
the development MSIX option. Development packages must not be submitted to the Store.

### Certification and runtime checks

The MSIX targets Windows 10 version 2004 or newer and Windows 11, x64. It uses
the installed **Microsoft Edge WebView2 Runtime**; unlike the EXE installer,
the MSIX does not bootstrap WebView2. Ensure the runtime is installed on the
test machine. Runtime provisioning on a clean supported Windows installation
must be checked before Store submission.

After packaging, test a locally signed copy (using a trusted development
certificate) on Windows: launch, choose a vault, edit and save a note, export,
install/run the CLI, and uninstall. Packaging validation alone does not verify
these runtime operations. This initial manifest registers the Start menu app;
it does not yet register Windows file associations. The full-trust capability
is required for Zerus's native filesystem and CLI access and needs a capability
justification during Store submission. Store approval is not automatic.

Download the `_store.msix` workflow artifact, upload it to the matching Partner
Center product, complete the listing and certification requirements, then
publish there. Store updates are managed by Microsoft Store; the EXE continues
to use manual installer downloads.

### In-app Store update checks

Production Store builds check Microsoft's package update API on launch and every
six hours, including when returning to the app after that interval. Available
updates show an **Update** / **Remind me later** prompt; reminders are deferred
for 24 hours. Zerus saves pending notes before asking Microsoft Store to download
and install. Failed saves or unresolved note conflicts block installation.
Windows can display its own confirmation and close the app during installation.
Canceling or a failed installation leaves the prompt available to retry.

These calls require a Store-installed MSIX with package identity, working Store
services, and network access. They do not run in the web preview or development
frontend. Store failures never fall back to the direct-download updater. Microsoft
Store's own automatic updates continue to work independently.

Before publishing this integration, test on Windows with an older Store-installed
build containing it and a newer package available to that account (a Store flight
can be used). Verify discovery, deferral, save/conflict handling, Windows consent
and cancellation, successful installation, and offline/Store-service errors.
A development MSIX or a browser mock cannot verify Store delivery.

References: [Microsoft's MSIX packaging guide](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-manual-conversion)
and [Tauri apps with MSIX](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/guides/tauri).
