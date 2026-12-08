# TestFlight command-line upload

The default release is the SwiftUI app (`com.zerus.notes`), with versions in
`native-ios/project.yml`. `pnpm ios:new-build` runs toolchain preflight, advances
the native build above completed legacy/native archives, verifies SwiftUI scene
lifecycle and signing, then exports the IPA. Tauri-specific notes below apply
only to the explicit `ios:tauri:*` legacy commands.

The repository can export, validate, and upload a signed iOS archive without
opening Xcode or using UI automation:

```sh
pnpm testflight
```

Create the next build first when the request says **new build**:

```sh
pnpm ios:new-build
```

That command advances the last completed build to the next number, or retries
an already-prepared build number if its archive did not finish. It then creates
the signed archive, verifies the embedded app's build number, scene lifecycle,
and signature, and exports the IPA without uploading it. Use
`pnpm ios:new-build -- --dry-run` to inspect the next action without changing
or building anything.

`pnpm testflight` selects the newest `.xcarchive` in `artifacts/native-ios/archives`,
exports a signed IPA to `artifacts/testflight/<version>-<build>`, validates it,
then uploads it to App Store Connect. Failed uploads can be retried without
rebuilding; the exported IPA is reused. Before exporting, it refuses archives
whose metadata, embedded app, or configured release version/build disagree.

The iOS Rust build uses `scripts/ios-toolchain/swift` to select SwiftPM's
`native` build engine. The current `swift-rs` dependency relies on its iOS SDK
flag handling and artifact paths; Xcode 27's default `swiftbuild` engine is not
compatible with those invocations. This setting applies only to the iOS build
phase and does not change the system toolchain.

## One-time App Store Connect setup

1. In App Store Connect, open **Users and Access > Integrations > App Store
   Connect API > Team Keys**.
2. Generate a key with the **Developer** role (or a stronger role only if the
   rest of the release automation needs it). Download the `.p8` file; Apple
   only offers it once.
3. Put the key in Apple's standard private-key directory:

   ```sh
   mkdir -p ~/.appstoreconnect/private_keys
   mv ~/Downloads/AuthKey_YOUR_KEY_ID.p8 ~/.appstoreconnect/private_keys/
   chmod 600 ~/.appstoreconnect/private_keys/AuthKey_YOUR_KEY_ID.p8
   ```

4. Create `.appstoreconnect.local` in the repository root:

   ```dotenv
   ASC_KEY_ID=YOUR_KEY_ID
   ASC_ISSUER_ID=YOUR_ISSUER_ID
   ```

`.appstoreconnect.local`, `artifacts/`, and the private key are not committed.
Never place the `.p8` key in the repository.

## Useful commands

Export and inspect the newest archive without contacting Apple:

```sh
pnpm testflight -- --export-only
```

Upload a particular archive or retry a particular IPA:

```sh
pnpm testflight -- --archive path/to/App.xcarchive
pnpm testflight -- --ipa artifacts/testflight/0.3.3-33/Zerus.ipa
```

Run `pnpm testflight -- --help` for all options.

## Legacy Tauri iOS: scene lifecycle and tao pin

These rules apply only to the Tauri iOS target. The SwiftUI app owns its
lifecycle through `App`/`WindowGroup` and must not use `TaoSceneDelegate`.

Apps built with the iOS 27 SDK must adopt the scene lifecycle. Keep
`UIApplicationSceneManifest`, `UIApplicationSupportsMultipleScenes = true`, the
`UIWindowSceneSessionRoleApplication` configuration, and
`UISceneDelegateClassName = TaoSceneDelegate` in both the canonical iOS plist
and the generated Xcode project. `pnpm platform:verify` must fail if any part
is missing. After archiving, confirm the archived app's own `Info.plist`
carries that manifest.

While Tauri 2.11 resolves tao `0.35.x`, keep the pinned upstream tao scene
ownership fix in `src-tauri/Cargo.toml` and `Cargo.lock`. Do not remove the pin
until the resolved Tauri runtime accepts tao `>= 0.36.0`: a scene manifest
without that fix replaces the iOS 27 launch trap with an `EXC_BAD_ACCESS`
during scene connection.

## Legacy Tauri iOS: build number

Tauri's `tauri ios build --build-number` value is appended to the configured
build number; it does not replace `CFBundleVersion`. Do not use that flag for
an absolute App Store build number.

The legacy Tauri build record is `bundle.iOS.bundleVersion` in
`src-tauri/tauri.conf.json`. Advance that value before creating a new App Store
build (build 19 should be followed by 20), then build with `--archive-only` and
without `--build-number`. The generated `project.yml`, archive metadata,
embedded app, and exported IPA must all match; this script checks them before
uploading.
