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