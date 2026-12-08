# Zerus agent instructions

## Platforms

| Platform | Shipping app | Source | Docs |
| --- | --- | --- | --- |
| macOS | SwiftUI **Zerus**, `com.zerus.notes` | `native-macos/` | `docs/native-macos.md` |
| iOS | SwiftUI, `com.zerus.notes` | `native-ios/`, shared services in `packages/apple/` | `docs/native-ios.md` |
| Windows | Tauri/React NSIS installer | `src-tauri/` | `docs/WINDOWS.md` |
| Windows (in progress, not shipped) | WinUI 3, C#, .NET 10 | `native-windows/` | `docs/native-windows.md` |

Tauri is deprecated on macOS and iOS and kept there only for recovery builds.
Tag `tauri-baseline` marks the last Tauri-only state.

## Verifying changes

The React/Tauri web app is being phased out, so a web preview is not the
default. Start the Vite dev server, a browser preview, or the `verify` skill
only when the change touches the React/Tauri app itself or the user asks for
it. Verify native changes with that platform's own build and tests
(`pnpm macos:native:test`, `pnpm ios:native:test`, `pnpm windows:native:test`),
and iOS changes with the Simulator preview below.

## What a request means

| Request | Do |
| --- | --- |
| **new build**, with no platform stated in the request or established by the workspace | Ask: macOS desktop DMG or iOS App Store build? Never infer it from earlier conversation or the last platform built. |
| **native DMG**, **macOS build**, **native macOS build**, **build the DMG**, **new desktop build** | `source ~/.zprofile` (notarization credentials), then `pnpm macos:native:dmg` |
| **Tauri build**, **Tauri DMG** | `pnpm macos:tauri:build`. Recovery only; never publish it as a release. |
| **new iOS build**, **new App Store build** | `pnpm ios:new-build` |
| **push/upload the current build** | `pnpm testflight` only. Do not rebuild or increment anything. |
| **new iOS build and push it** | `pnpm ios:new-build`, then `pnpm testflight` |
| **Windows build**, **Windows release** | Tauri NSIS installer (`pnpm windows:build`; CI builds release installers) |
| **native Windows build**, **WinUI build**, **native Windows app** | `pnpm windows:native:build` (or `:run`, `:test`, `:publish`) |
| **make a new release** | See [Releases](#releases): macOS and Windows, no Store MSIX |
| **Microsoft Store version**, **Store MSIX**, **Microsoft Store notarized version** | See [Microsoft Store](#microsoft-store). Only on an explicit request. |

## Releases

1. Review `README.md` against the release's current features, supported
   platforms, setup steps, commands, dependencies, and limitations. Add what is
   new, update what changed, and remove obsolete claims.
2. `pnpm release <version>` creates the version commit and tag and pushes both
   to `main`. CI builds the Windows installer from the tag; it builds nothing
   for macOS.
3. On the tagged commit, run `pnpm macos:release` (source `~/.zprofile` first).
   It builds and notarizes the native DMG, attaches it to the versioned GitHub
   release, and publishes the signed Sparkle appcast/ZIP to the `native-macos`
   feed release.

Never attach the WinUI app or a Tauri macOS build to a release.

## Microsoft Store

A general release request never authorizes Store work. Build, submit, certify,
or publish a Store MSIX only when the user explicitly asks for a Microsoft
Store or Store MSIX version. Their **Microsoft Store notarized version** means
the MSIX certified and signed by Microsoft through Store publishing.

- Follow `docs/WINDOWS.md` for Store identity, packaging, validation,
  submission, and the app-to-MSIX version mapping.
- Build and validate the release's `_store.msix` with the production Store
  identity, submit it to the matching product in Partner Center, and complete
  certification and publication. An unsigned MSIX on a GitHub release does not
  count.
- The Store release is complete only when Microsoft's live Store package
  metadata serves the intended version.
- If Store access or credentials are missing, report the exact missing setup
  and where the prepared package is. If certification or publication is
  pending, say so. Do not call the full release complete in either case.

## macOS

- Earlier native previews used `com.zerus.notes.macos.native` ("Zerus Native");
  `MacIdentityMigration` copies their preferences once. Never use that identity
  for production builds.

## Windows

- Do not submit the WinUI app to the Store or attach it to a release until the
  user explicitly promotes it.
- `native-windows/src/Zerus.Core` ports `src-tauri/crates/zerus-core`. Port
  every vault-format change and its Rust tests to it in the same change.

## iOS

- Native inputs must not depend on `src-tauri/` paths.
- `pnpm ios:native:build`, `ios:native:test`, and `ios:native:install` target
  the production identity. Preserve user vault data on device updates.
- The native version/build record is `MARKETING_VERSION` and
  `CURRENT_PROJECT_VERSION` in `native-ios/project.yml`. `pnpm ios:new-build`
  computes the next build number from it and the latest completed archive;
  never take a build number from conversation history.
- The standalone SwiftUI app owns its lifecycle through `App`/`WindowGroup`.
  Do not add `TaoSceneDelegate` to it. `pnpm ios:native:verify` checks its
  boundaries.

### Preview after every iOS change

After every iOS implementation or change, without being asked:

1. Run `pnpm ios:preview`. It builds this checkout, creates or reuses this
   session's throwaway **Zerus Preview <id>** Simulator, boots it, installs the
   build, and prints the UDID. The Simulator starts without vault data.
2. Open that UDID with the device tools so it shows in the Device panel, open
   the affected screen, and verify the changed interaction where applicable.
3. Capture a screenshot with the device tools, show it in the response, and
   leave the Simulator available for the user.

- Never run `xcrun simctl create`, clone a Simulator, or reuse another one for
  previews.
- A preview must not advance the App Store build number or trigger an archive,
  export, or TestFlight upload.
- If the build or simulator tooling is blocked, report the exact blocker and
  mark visual verification as pending. A web preview is not a substitute.
- The Simulator is deleted automatically when the session ends. Run
  `pnpm ios:preview:release` to delete it sooner, only when the user no longer
  needs it, and close the device-tool session too. `pnpm ios:preview:status`
  lists preview Simulators; `pnpm ios:preview:cleanup` deletes stale ones.
- For Simulator tests, get the UDID with `pnpm ios:preview acquire` and run
  `pnpm ios:native:test --simulator <UDID>`.

### App Store builds

`pnpm ios:new-build` runs its own preflight before it changes the build number
(`platform:verify`, `ios:native:verify`, the selected Xcode, `devicectl`, and
build settings), then archives, checks the archived `Info.plist` and signature,
and exports the IPA. Before a direct Xcode archive, or an upload of a binary
built any other way, run those checks by hand: `pnpm platform:verify`,
`xcode-select -p`, `xcodebuild -version`,
`xcrun devicectl list devices --timeout 5`, and a build-settings command with
the selected Xcode. After archiving, confirm the archived app's own
`Info.plist` has the canonical bundle version and the right scene lifecycle,
and verify the signature before export.

- **Toolchain mismatch is a hard blocker.** A failure to load
  `DVTCoreDeviceCore`, a missing CoreDevice symbol, an out-of-date
  CoreSimulator framework, or an inability to load simulator/device support
  means Xcode and the macOS CoreDevice/CoreSimulator components do not match.
  Stop before changing version files, archiving, exporting, or uploading, and
  report that macOS/Xcode must be updated or repaired.
- **Physical launch check.** Before uploading a build produced with a newly
  selected Xcode or iOS SDK, install the exact exported release binary on a
  physical iPhone running that OS generation, confirm it stays open past
  launch, and check the device produced no new Zerus crash or Jetsam report.
  With no compatible device, report physical launch verification as pending
  and do not call the iOS release complete.
- **Upload credentials.** Uploading needs the one-time App Store Connect API
  key setup in `docs/testflight-cli.md`; building and exporting do not. If
  credentials are missing, report the exact missing setup. Do not fall back to
  the Xcode UI or computer use.

### Legacy Tauri iOS (recovery only)

Use `pnpm ios:tauri:new-build` and `pnpm ios:tauri:testflight` only when the
user explicitly asks for the legacy Tauri iOS pipeline. Read the legacy
sections of `docs/testflight-cli.md` first: they hold its build-number, scene
lifecycle, and tao pin rules. Do not remove the tao pin in
`src-tauri/Cargo.toml` or the Tauri iOS scene manifest without reading them.
