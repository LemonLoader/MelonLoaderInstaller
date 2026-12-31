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
    unityDependenciesPath: "/work/in/unity.zip", // optional local deps; downloaded if missing
    unityVersion: null,                 // detected from the APK if null
    packageName: "com.example.game",
    isSplit: false);

// latest release; or pass a build from MelonDataCatalog.GetReleasesAsync / GetNightliesAsync
await LemonDownloads.DownloadMelonDataAsync(http, args.MelonDataPath, logger);

var patcher = new Patcher(args, logger, http);
patcher.StepStarted += p => Console.WriteLine($"{p.StepIndex + 1}/{p.StepCount} {p.StepName}");
bool ok = await patcher.RunAsync(cancellationToken);
```

Input files (the APKs, melon data and Unity dependencies) are never deleted; only files the patcher creates are cleaned up.

## Input files

`Inputs/` reads the two kinds of input zips without caring how they were packed:
- `MelonDataPackage`: finds the folder holding `MelonLoader/` and `native/` (plus `dotnet/`), at any depth.
- `UnityDependencyPackage`: finds the arm64 `libunity.so` (and the engine libraries next to it): at the root
  (unity.bepinex.dev), in `arm64-v8a/` or `Libs/arm64-v8a/` (UDGB), or in a Unity install's
  `Variations/<backend>/<config>/Libs/arm64-v8a/`, preferring Release and il2cpp. A bare `libunity.so` works too.

Both also look inside a single nested zip, which is how GitHub artifact downloads wrap their content. `Inspect` checks
a file without extracting it, so a front end can reject a bad file when it's picked rather than mid-patch.

`MelonDataCatalog` lists releases with a lemon_data (0.7.5+) or melon_data asset and recent melon_data workflow artifacts (nightlies).

`IPatchLogger` receives levelled messages (`Debug`/`Info`/`Warning`/`Error`). Loggers that only implement
`Log(string)` (older plugins) still work; levels are then prefixed to the text.

## Plugins

A plugin derives from `Plugin` and lists the packages it supports. `Run` is called during the "Run plugins" step,
after MelonLoader's files are extracted and before the APK is repacked. To change the manifest, override
`PatchManifest` instead of opening the APK yourself: it gets the base APK's manifest after the installer's own changes,
and it is saved afterwards.

```csharp
public class MyPlugin : Plugin
{
    public override string Name => "My mod's requirements";
    public override string[] CompatiblePackages => ["com.example.game"];
    public override bool Run(Patcher patcher) => true;

    public override void PatchManifest(Patcher patcher, AndroidManifest manifest)
    {
        manifest.AddPermission("android.permission.BLUETOOTH_CONNECT");
        manifest.AddPermission("android.permission.BLUETOOTH", maxSdkVersion: 30);
        manifest.AddFeature("oculus.software.handtracking");          // not required by default
        manifest.SetMetaData("com.oculus.handtracking.version", "V2.0");
        manifest.AddQueryIntent("android.intent.action.VIEW", dataScheme: "https");   // <queries>: open links (Android 11+)
        manifest.AddQueryPackage("com.oculus.browser");
        AndroidManifest.SetAttribute(manifest.Application, "usesCleartextTraffic", true);
        AndroidManifest.SetAttribute(manifest.LauncherActivity!, "screenOrientation", 0);
    }
}
```

To add Java code, call `patcher.AddDex(bytes)` or `patcher.AddDex(path)` from `Run`. It adds the dex to the base APK
under the next free `classesN.dex` name and returns that name. Android stops loading at the first missing number, so
gaps are filled first. A dex that is already in the APK (e.g. when repatching) isn't added twice. Classes in it are
on the app's class loader from startup, unlike a dex loaded at runtime, so they can be declared in the manifest.
To update your dex on a repatch, pass one of its classes: `patcher.AddDex(bytes, "Lcom/example/MyMod;")` overwrites the
dex that defines it instead of adding a second copy (Android would use the old one, since it loads first).
`ApkDex.Add(apkPath, bytes)` does the same for any APK.

Activities, services and receivers can be added too. The classes have to exist in the APK's code, for example in a
dex your plugin adds:

```csharp
AxmlElement splash = manifest.AddActivity(".MySplash", exported: true,
    ("theme", AndroidManifest.Reference(0x01030010)),   // @android:style/Theme.Translucent.NoTitleBar
    ("configChanges", 0x40003fff));
manifest.SetLauncherActivity(splash);   // moves the launcher intent filter (and Quest's VR category) to it

AxmlElement settings = manifest.AddActivity("com.example.mod.Settings",
    attributes: ("theme", AndroidManifest.GetAttribute(manifest.Application, "theme")!));   // reuse the game's theme
AndroidManifest.AddIntentFilter(settings, ["android.intent.action.VIEW"],
    ["android.intent.category.DEFAULT", "android.intent.category.BROWSABLE"], dataSchemes: ["mymod"]);

manifest.AddService("com.example.mod.SyncService");
manifest.AddReceiver(".BootReceiver", exported: true);
```

`manifest.AddIntentFilter(".MySplash", [...])` does the same by component name. Adding an intent filter the component
already has (same actions, categories and schemes, in any order) returns the existing one. Adding a component that is
already declared returns the existing element. Names can be full or `.Relative` to the
package, in `FindComponent` and `RemoveComponent` as well.

`AndroidManifest` also has `Queries` (the `<queries>` element), `VrActivities` and `IsQuestVrApp` (activities with Quest's VR category), `Permissions`, `Features`, `Remove*`, `GetMetaData`, `Activities`, `LauncherActivity`,
`GetAttribute`, `SetAttributeIfMissing` and `AddChild`, and `Root` gives the whole element tree. android: attributes
are set by name: their resource ids come from `AndroidAttributes`, generated from the Android SDK, and an unknown name
throws. Values can be string, bool, int, or `AndroidManifest.Reference(id)` for resources like themes. To edit a manifest at another time, use
`AndroidManifest.Edit(apkPath, manifest => ...)`.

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

## Mods

`Core/Mods` lists and installs mods for patched games:

- `ModIndexClient` reads the [mod index](https://github.com/LemonLoader/ModIndex), which says where each game's mods come from.
  Several indexes can be combined with `ModGame.Merge`.
- `IModSource` is a place mods come from. Thunderstore and GitHub are built in; add others in `IModSource.Create`.
- `ModCatalog` combines a game's sources with the index's extras (warnings, dependencies, replacements) and plans installs.
- `ModPackage` describes a .zip or .dll the user has; `ModCatalog.FromFile` makes it installable like any other mod.
- `ModInstaller` changes a game's `MelonLoader` folder through `IModStorage` and records what it installed in
  `ModManager/installed.json` there.
