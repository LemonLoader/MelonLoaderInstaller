# [Lemon]Loader Installer
Installs MelonLoader onto APKs

## Projects
- `Core`: the patcher library. Host-agnostic (no UI or device code) and kept browser/WebAssembly-compatible, see [Core/README.md](Core/README.md).
- `App`: the .NET MAUI installer for Android (patches installed apps on the device) and Windows (patches apps on a device over ADB, or APK files).
- `NativeAppListing`: the small Java tool the Windows app runs over ADB to list installed Unity apps.

## Building
- .NET 10 SDK with the `maui-android` (and on Windows `maui-windows`) workloads.
- Android SDK platform 36. `dotnet build -t:InstallAndroidDependencies -f net10.0-android` installs it.
- Release signing uses `App/meloninstaller.keystore` with its password in `LEMON_KEYSTORE_PASS`. Without them the build is left unsigned/debug-signed.
- Distributable Windows build: `dotnet publish App -f net10.0-windows10.0.19041.0 -c Release`. The output is one self-contained exe (no .NET or Windows App SDK install needed) plus `Resources/` (adb and helpers). On first launch the exe unpacks its runtime to `%TEMP%\.net`, which makes that start a few seconds slower.

### CI
`.github/workflows/build.yml` builds the APK and a Windows zip on every push and PR (downloadable from the run's artifacts). Pushing a `v*` tag (for example `v1.2.0`) also creates a GitHub release with both files, using the tag as the display version; tags with a `-` (`v1.2.0-beta1`) are marked as prereleases.
To sign the APK with the release key, add two repository secrets: `LEMON_KEYSTORE_BASE64` (the keystore file as base64, e.g. `base64 -w0 meloninstaller.keystore`) and `LEMON_KEYSTORE_PASS`. Without them (and on PRs from forks) the APK is signed with a throwaway debug key, so it can't be installed over a release build.

## Testing with debug builds
Debug builds can be driven without tapping through the UI. Replies go to `Logs/installer.log` (and logcat tag `LemonDebug` on Android).
- Android: `tools/lemon-debug.sh <serial> <command>`, for example `tools/lemon-debug.sh localhost:5557 patch com.some.game`
- Windows: `MelonLoader.Installer.App.exe --lemon "device <serial>" --lemon "wait 15" --lemon "patch com.some.game"`

Commands: `state`, `apps`, `tab <apps|permissions|patcher|devices>`, `select <pkg>`, `patch <pkg> [melon=<latest|nightly|tag|path>] [deps=<path>]`, `options [melon=...] [deps=...] [perms=default|none|id,id]|reset` (sets the Patcher page's advanced options, also used by `patchfile`), `restore <pkg>`, `patchfile <apk>`, `refresh`, and on Windows `devices` and `device <serial>`.
The main controls also have AutomationIds (for example `PatchButton` or `GrantAllFilesAccess`), which appear as resource-ids in `uiautomator dump`.

A standalone debug APK (no Visual Studio deployment needed) is built with `dotnet build App -f net10.0-android -p:EmbedAssembliesIntoApk=true`.

## Known limitations

### Quest: "Unofficial App" prompt on patched apps
On Meta Quest (Horizon OS), a patched app shows Meta's "Unofficial App" warning on every launch (dismiss with Close). This is expected and the installer cannot remove it: patching re-signs the APK with our own certificate, and Horizon OS flags any installed app whose signing certificate does not match the one on record for that app's store entitlement. Only an unmodified, store-signed binary is treated as "official", so re-signing always triggers the warning. It is a warning, not a block — the app still runs normally.

## Advanced patch options
The Patcher page's **Advanced options** (collapsed by default) choose where a patch gets its files from:
- **MelonLoader version:** the latest release (default), a specific release, a nightly, or a local `melon_data` zip. Nightlies are the `melon_data` artifacts of the MelonLoader repo's GitHub Actions builds, downloaded through [nightly.link](https://nightly.link) because GitHub requires a login to download artifacts. Builds from pull requests made in forks are not listed.
- **Unity dependencies:** downloaded for the game's Unity version (default), or a local file, for Unity versions that aren't published.
- **Game permissions:** extra permissions mods may need: microphone (on by default, for voice chat), local network discovery, vibration, Bluetooth, camera, Quest hand tracking, and Quest eye & face tracking. Storage and internet are always added, since MelonLoader needs them. Permissions the game already declares are never removed or duplicated. The list is `GamePermissions` in Core.

Local files can have their content anywhere inside the zip, including in a nested zip (see `Core/Inputs`). The options stay set until the app is closed or **Reset to defaults** is tapped.

## Game data during patching
The first patch reinstalls the game (the patched APK has a different signature than the store copy), and Android deletes `Android/obb/<package>` and `Android/data/<package>` on uninstall.

Each game's signing key is saved in the installer's private app data (`signing_keys/<package>.pem`) and reused for later patches of that game, including patched APK files. When the installed copy is already signed with that key, repatching installs as an update: no uninstall, and the game's data and OBBs stay where they are. The keys are private on purpose (anyone with one could sign an update that takes over the game's data), so they're lost if the installer is uninstalled; the next patch then makes a new key and reinstalls the game again.

When the game has to be reinstalled:
- **On Android (no PC):** OBBs are moved to `MelonLoader.Installer.App/obb_backup` before the uninstall and moved back afterwards. This works because apps allowed to install packages get read/write access to every app's `Android/obb` on Android 11+. If a patch fails with the game still installed, they're put back right away; otherwise they stay in the backup folder until the next successful patch or restore. `Android/data` gets no such exception, so save data there can't be preserved from the device.
- **Over ADB (Windows):** `Android/data/<package>` is saved on the PC as `patch_temp/<package>/data_backup.tar` (the one before it is kept as `data_backup.previous.tar`) and put back after the install; OBBs are moved aside on the device. A tar stream is used instead of `adb pull` because pulling recreates each file on Windows, which fails on deep mod folders (paths over 260 characters) and on names Windows doesn't allow. `cache/` and Unity's `il2cpp` folders are skipped. Files the game made private to itself can't be read over ADB; if there are any, the installer lists them and asks before continuing.

## Logs
Every patch or restore writes a log with a header describing the device, installer version, target app and plugins:
- Android: `MelonLoader.Installer.App/Logs` in shared storage (or use **Share log** on the patching screen)
- Windows: `%AppData%\MelonLoader.Installer.App\Logs` (or use **Open log folder**)

`installer.log` in the same folder records app-level errors outside patching (startup, app discovery, ADB, plugins).

# Redesign Licensing/Credits
- [ReVanced Manager](https://github.com/ReVanced/revanced-manager) for design inspiration
- [Inter](https://fonts.google.com/specimen/Inter), under the [Open Font License](https://openfontlicense.org/)
- [ADB/Platform Tools](https://developer.android.com/tools/releases/platform-tools) and [AAPT2](https://developer.android.com/tools/aapt2), under the [Android Software Development Kit License Agreement](https://developer.android.com/tools/releases/platform-tools)

# Licensing/Credits
- [SAI](https://github.com/Aefyr/SAI), under the [GPL-3.0 license](https://github.com/Aefyr/SAI/blob/master/LICENSE)
- [SplitAPKInstall](https://github.com/nkalra0123/splitapkinstall), under the [Apache-2.0 license](https://github.com/nkalra0123/splitapkinstall/blob/master/LICENSE)
- [Apkifier](https://github.com/emulamer/Apkifier) under the [MIT license](https://github.com/emulamer/Apkifier/blob/master/LICENSE)
- [QuestPatcher](https://github.com/Lauriethefish/QuestPatcher) under the [zlib License](https://github.com/Lauriethefish/QuestPatcher/blob/main/LICENSE)
  - Changes (in accordance with the License; all used files are located in `Core/Utilities/Signing` and `Core/Utilities/Axml`)
    - Merged ApkSigner's V2 code into my APKSigner class
    - Changed namespace of helper classes to match other files and folder hierarchy position
    - QuestPatcher.Axml had no changes