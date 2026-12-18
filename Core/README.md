# MelonLoader.Installer.Core

The host-agnostic patcher. It takes an APK (plus split APKs), injects MelonLoader, patches the manifest and re-signs
the result. It has no UI, device or OS code, so the same library backs every front end:

- **The MAUI app** (`../App`), on Android (PackageManager) and Windows (ADB).
- **A web front end** in the style of ModsBeforeFriday: .NET WebAssembly in the browser, with the device reached
  over WebUSB ADB.
- CLIs, tests and tools.

## Using it

```csharp
var args = new PatchArguments(
    targetApkPath: "/work/in/base.apk",
    libraryApkPath: "",                 // arm64 split, if the app is split
    extraSplitApkPaths: [],
    outputApkDirectory: "/work/out",
    tempDirectory: "/work/tmp",
    melonDataPath: "/work/tmp/melondata.zip",
    unityDependenciesPath: "/work/tmp/unity.bin", // optional local deps; downloaded if missing
    unityVersion: null,                 // detected from the APK if null
    packageName: "com.example.game",
    isSplit: false);

await LemonDownloads.DownloadMelonDataAsync(http, args.MelonDataPath, logger);

var patcher = new Patcher(args, logger, http);
patcher.StepStarted += p => Console.WriteLine($"{p.StepIndex + 1}/{p.StepCount} {p.StepName}");
bool ok = await patcher.RunAsync(cancellationToken);
```

`IPatchLogger` receives levelled messages (`Debug`/`Info`/`Warning`/`Error`). Loggers that only implement
`Log(string)` (older plugins) still work; levels are then prefixed to the text.

## Rules that keep it browser-compatible

The project declares `browser` as a supported platform, so the platform analyzer (CA1416) warns when an API that
doesn't exist in WebAssembly is used. Keep the build free of those warnings, and also:

- **Never block on async work** (`.Wait()`, `.Result`, `GetAwaiter().GetResult()`). WebAssembly runs on one thread,
  so blocking deadlocks. Steps implement `IPatchStep.RunAsync`; purely synchronous steps derive from `SyncPatchStep`.
- **All network access goes through `Patcher.Http`** (or the `LemonDownloads` helpers, which take an `HttpClient`).
  GitHub release downloads don't send CORS headers, so a browser host passes an `HttpClient` whose handler routes
  requests through a proxy, or pre-downloads the files and points `PatchArguments` at them.
- **Files are plain paths.** In the browser they live in the runtime's in-memory file system: write the input APKs
  there (for example after pulling them over WebUSB), run the patcher, then read the outputs back.
- Keep crypto in BouncyCastle (it's managed code); `System.Security.Cryptography` RSA isn't available in browsers.
- Plugin loading from DLLs (`Plugin.LoadPlugin`) isn't available in the browser; hosts there call `Plugin.AddPlugin`.

## What a web host still has to provide

Core covers patching. A browser front end additionally needs, outside this library:

1. Device access over WebUSB ADB (a JS ADB library, called through JS interop) to list apps, pull APKs, uninstall,
   install and move OBBs, which are the jobs `ADBManager` and `APKInstaller` do in the app.
2. A download route around CORS for GitHub release assets.
3. A UI. Running the patcher in a Web Worker keeps it from freezing the page, since steps such as repacking and
   signing are CPU-heavy.
