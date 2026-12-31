#if DEBUG
using MelonLoader.Installer.App.ViewModels;
using MelonLoader.Installer.Core;
using MelonLoader.Installer.App.Views;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Debug-build-only remote control for testing without tapping through the UI.
/// Android:  adb shell am broadcast -n com.lavagang.melonloader.installer/com.lavagang.melonloader.installer.DebugCommandReceiver --es cmd "patch com.some.game"
/// Windows:  MelonLoader.Installer.App.exe --lemon "device emulator-5554" --lemon "patch com.some.game"
/// Results are written to installer.log and to logcat/debug output with the tag LemonDebug.
/// </summary>
public static class DebugCommands
{
    public const string Help = """
        Commands:
          state                 permissions, busy flag, selected app, apps found, last result
          apps                  list discovered Unity apps
          tab <apps|permissions|patcher|devices>
          select <package>      select an app and open the Patcher tab
          patch <package> [melon=<latest|nightly|tag|path>] [deps=<path>] [skipsign=<true|false>]
                                without options, uses the Patcher page's advanced options
          options [melon=...] [deps=...] [perms=default|none|id,id] [skipsign=true|false]|reset   set the Patcher page's advanced options
          restore <package>
          patchfile <apkPath>   patch a local APK file
          devices               (Windows) list ADB devices
          device <serial>       (Windows) select an ADB device
          refresh               rescan apps
          mods [installed] [search]   list the selected game's mods (needs the Mods tab opened once)
          modsort <downloads|updated|name|author>   change the order of the mods
          modplugin <owner/repo>   add a plugin the mod index recommends for the selected game
          modinstall <id> | modremove <id> | modopen <id>
          modupdate             update all mods
          modsource <owner/repo>|thunderstore <community>   add a source to the selected game
          modsources            open the sources page
          modindex add|remove <url|folder> | default on|off   change the mod indexes
          modfile <path>        install a mod from a .zip or .dll
          modfake <folder> [package] [unpatched]   select a made-up game whose mods are in a local folder
          expand                open the Patcher page's advanced options and permission list
          probe <dir>           check whether the app can list/read/write a directory (storage access testing)
        """;

    private static async Task<PatchOptions?> ParsePatchOptions(string text)
    {
        PatchOptions options = PatchAppPageViewModel.Options;
        foreach (string token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == "reset")
                continue;

            string[] kv = token.Split('=', 2);
            string key = kv.Length == 2 ? kv[0].ToLowerInvariant() : "deps"; // a bare path is Unity deps, as before
            string value = kv[^1];

            if (key == "deps")
                options = options with { UnityDependenciesFile = value };
            else if (key == "skipsign")
            {
                if (!bool.TryParse(value, out bool skipSigning))
                {
                    Reply($"invalid skipsign value '{value}', expected true or false");
                    return null;
                }
                options = options with { SkipSigning = skipSigning };
            }
            else if (key == "perms")
            {
                // perms=default, perms=none, or perms=microphone,bluetooth,...
                HashSet<string> ids = value switch
                {
                    "default" => [.. MelonLoader.Installer.Core.GamePermissions.DefaultIds],
                    "none" => [],
                    _ => value.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(),
                };
                string[] unknown = ids.Where(id => MelonLoader.Installer.Core.GamePermissions.Find(id) == null).ToArray();
                if (unknown.Length > 0)
                {
                    Reply($"unknown permission(s) {string.Join(", ", unknown)}. Known: {string.Join(", ", MelonLoader.Installer.Core.GamePermissions.Optional.Select(p => p.Id))}");
                    return null;
                }
                options = options with { Permissions = ids };
            }
            else if (key == "melon")
            {
                options = options with { LatestRelease = value == "latest" };
                if (value is "latest" or "default")
                    options = options with { MelonBuild = null, MelonDataFile = null };
                else if (File.Exists(value))
                    options = options with { MelonBuild = null, MelonDataFile = value };
                else
                {
                    var builds = await PatchAppPageViewModel.GetMelonBuildsAsync();
                    MelonLoader.Installer.Core.MelonDataBuild? build = value == "nightly"
                        ? builds.FirstOrDefault(b => b.Kind == MelonLoader.Installer.Core.MelonDataKind.Nightly)
                        : builds.FirstOrDefault(b => b.Name == value);
                    if (build == null)
                    {
                        Reply($"unknown MelonLoader build '{value}'. Known: {string.Join(", ", builds.Select(b => b.DisplayName))}");
                        return null;
                    }
                    options = options with { MelonBuild = build, MelonDataFile = null };
                }
            }
            else
            {
                Reply($"unknown patch option '{key}'");
                return null;
            }
        }

        return options;
    }

    private static string _lastResult = "none";

    static DebugCommands()
    {
        PatchCoordinator.SessionCompleted += o => _lastResult = $"{(o.Success ? "SUCCESS" : "FAILURE")}: {o.Message}";
    }

    /// <summary>
    /// Runs a command on the UI thread; the task completes when it (including any patch it started) is done.
    /// </summary>
    public static Task Run(string commandLine) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        try
        {
            await Execute(commandLine.Trim());
        }
        catch (Exception ex)
        {
            Reply($"'{commandLine}' failed: {ex}");
        }
    });

    private static async Task Execute(string commandLine)
    {
        string[] parts = commandLine.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string cmd = parts.Length > 0 ? parts[0].ToLowerInvariant() : "help";
        string arg = parts.Length > 1 ? parts[1] : "";

        Reply($"> {commandLine}");

        switch (cmd)
        {
            case "state":
                Reply($"busy={PatchCoordinator.IsBusy} permissionsOk={PermissionService.HaveRequired()} " +
                      $"permissions=[{string.Join(", ", PermissionService.GetStatuses().Select(p => $"{p.Kind}:{p.Granted}"))}] " +
                      $"obb={ObbBackup.IsAccessible()} restartForObb={PermissionService.NeedsRestartForObbAccess} " +
                      $"selected={PatchAppPageViewModel.CurrentAppData.PackageName} apps={UnityApplicationFinder.All.Count} " +
                      $"tab={Shell.Current?.CurrentItem?.CurrentItem?.Route} last={_lastResult}");
                break;

            case "apps":
                foreach (var app in UnityApplicationFinder.All)
                    Reply($"{app.PackageName} | {app.AppName} | {app.Status} | {app.Source} | {app.APKPaths.Length} apk(s){(app.HasBackup ? " | backup" : "")}");
                Reply($"{UnityApplicationFinder.All.Count} app(s)");
                break;

            case "tab":
                string route = arg.ToLowerInvariant() switch
                {
                    "permissions" => nameof(PermissionSetupPage),
                    "patcher" or "patch" => nameof(PatchAppPage),
                    "mods" => nameof(ModsPage),
                    "devices" or "adb" => nameof(SelectADBDevicePage),
                    _ => nameof(MainPage),
                };
                Shell.Current.GoToTabOnFirst(route);
                Reply($"tab -> {route}");
                break;

            case "select":
                Reply(Select(arg) ? $"selected {arg}" : $"unknown package {arg} (try 'apps')");
                break;

            case "patch":
                string[] patchArgs = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (patchArgs.Length == 0 || !Select(patchArgs[0]))
                {
                    Reply($"unknown package {arg} (try 'apps')");
                    break;
                }
                PatchOptions? options = await ParsePatchOptions(patchArgs.Length > 1 ? patchArgs[1] : "");
                if (options == null)
                    break;
                Reply($"patching with MelonLoader = {options.MelonDataDescription}; Unity dependencies = {options.UnityDependenciesDescription}");
                await PatchCoordinator.PatchAsync(PatchAppPageViewModel.CurrentAppData, options);
                Reply($"patch finished: {_lastResult}");
                break;

            case "options":
                PatchOptions? newOptions = await ParsePatchOptions(arg);
                if (newOptions != null)
                {
                    PatchAppPageViewModel.Options = arg.Trim() == "reset" ? PatchOptions.Default : newOptions;
                    Reply($"options: MelonLoader = {PatchAppPageViewModel.Options.MelonDataDescription}; Unity dependencies = {PatchAppPageViewModel.Options.UnityDependenciesDescription}; permissions = {PatchAppPageViewModel.Options.PermissionsDescription}; signing = {PatchAppPageViewModel.Options.SigningDescription}");
                }
                break;

            case "restore":
                if (!Select(arg))
                {
                    Reply($"unknown package {arg} (try 'apps')");
                    break;
                }
                await PatchCoordinator.RestoreAsync(PatchAppPageViewModel.CurrentAppData);
                Reply($"restore finished: {_lastResult}");
                break;

            case "patchfile":
                if (!File.Exists(arg))
                {
                    Reply($"no such file {arg}");
                    break;
                }
                var file = new UnityApplicationFinder.Data(Path.GetFileNameWithoutExtension(arg), "", UnityApplicationFinder.Status.Unpatched, UnityApplicationFinder.Source.File, [arg], null);
                PatchAppPageViewModel.TrySelectApp(file);
                await PatchCoordinator.PatchAsync(file, PatchAppPageViewModel.Options);
                Reply($"patchfile finished: {_lastResult}");
                break;

            case "probe":
                Reply(Probe(arg));
                break;

            case "plugin":
                Plugin[]? plugins = File.Exists(arg) ? Plugin.LoadPlugin(arg, AppLog.Logger) : null;
                DebugHooks.RefreshPlugins?.Invoke();
                Reply(plugins == null ? $"couldn't load plugins from {arg}" : $"loaded {string.Join(", ", plugins.Select(p => p.Name))}");
                break;

            case "unplugin":
                Reply(Plugin.RemovePlugin(arg) ? $"removed {arg}" : $"no plugin named {arg}");
                DebugHooks.RefreshPlugins?.Invoke();
                break;

            case "mods":
                bool installedOnly = arg.StartsWith("installed", StringComparison.Ordinal);
                DebugHooks.ShowMods?.Invoke(installedOnly, installedOnly ? "" : arg);
                if (ModManager.Current is not GameMods list)
                {
                    Reply("no mods loaded");
                    break;
                }
                Reply($"{list.App.PackageName} v{list.GameVersion} at {list.Location}: {list.Catalog.Mods.Count} mods, index={list.InIndex} {list.InstalledProblem}");
                foreach (var source in list.Sources)
                    Reply($"source {source.Config.Id}: {source.State} {source.Contents.Mods.Count} {source.Problem}");
                foreach (var mod in list.Installed.Mods)
                    Reply($"installed {mod.Id} {mod.Version} ({mod.Files.Count} files){(list.Catalog.FindUpdate(mod) is { } u ? $" -> {u.Version}" : "")}");
                foreach (string manual in list.ManualFiles)
                    Reply($"manual {manual}");
                break;

            case "modinstall":
                if (ModManager.Current?.Catalog.Find(arg) is not { } wanted)
                {
                    Reply($"no mod {arg}");
                    break;
                }
                await ModManager.InstallAsync(ModManager.Current, [wanted]);
                Reply($"modinstall: {ModManager.Job.Title} - {ModManager.Job.Detail}");
                break;

            case "modupdate":
                if (ModManager.Current is { } outdated)
                    await ModManager.InstallAsync(outdated, outdated.Updates);
                Reply($"modupdate: {ModManager.Job.Title} - {ModManager.Job.Detail}");
                break;

            case "modremove":
                if (ModManager.Current?.FindInstalled(arg) is not { } unwanted)
                {
                    Reply($"{arg} isn't installed");
                    break;
                }
                await ModManager.RemoveAsync(ModManager.Current, unwanted);
                Reply($"modremove: {ModManager.Job.Title} - {ModManager.Job.Detail}");
                break;

            case "modopen":
                await Shell.Current.Navigation.PushAsync(new ModDetailsPage(arg));
                break;

            case "modsources":
                await Shell.Current.Navigation.PushAsync(new ModSourcesPage());
                break;

            case "modsource":
                if (ModManager.Current is not GameMods target)
                {
                    Reply("no mods loaded");
                    break;
                }
                string? problem = await ModManager.AddUserSourceAsync(target, arg.StartsWith("thunderstore ", StringComparison.Ordinal)
                    ? new() { Type = "thunderstore", Community = arg[13..] }
                    : new() { Type = "github", Repo = arg });
                await ModManager.LoadAsync(target.App, false, CancellationToken.None);
                Reply($"modsource: {problem ?? "added"}");
                break;

            case "modindex":
                string[] change = arg.Split(' ', 2);
                string? indexProblem = null;
                if (change[0] == "add")
                    indexProblem = await ModManager.AddIndexAsync(change[^1]);
                else if (change[0] == "remove")
                    ModManager.RemoveIndex(change[^1]);
                else if (change[0] == "default")
                    ModManager.UsesDefaultIndex = change[^1] == "on";
                Reply($"mod indexes: {string.Join(", ", ModManager.Indexes)} {indexProblem}");
                break;

            case "modsort":
                DebugHooks.SortMods?.Invoke(Enum.Parse<Core.Mods.ModSort>(arg, true));
                Reply($"sorted by {arg}");
                break;

            case "modplugin":
                if (DebugHooks.AddRecommendedPlugin != null)
                    await DebugHooks.AddRecommendedPlugin(arg);
                Reply($"plugins: {string.Join(", ", Plugin.Loaded.Select(p => p.Name))}");
                break;

            case "modfile":
                if (ModManager.Current is { } receiver)
                    await ModManager.InstallFileAsync(receiver, arg);
                Reply($"modfile: {ModManager.Job.Title} - {ModManager.Job.Detail}");
                break;

            case "modfake":
                string[] fakeArgs = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                ModManager.DebugFolder = fakeArgs[0];
                PatchAppPageViewModel.TrySelectApp(new("Test Game", fakeArgs.ElementAtOrDefault(1) ?? "com.StressLevelZero.BONELAB",
                    fakeArgs.Contains("unpatched") ? UnityApplicationFinder.Status.Unpatched : UnityApplicationFinder.Status.Patched, UnityApplicationFinder.Source.ADB, [], null));
                Shell.Current.GoToTabOnFirst(nameof(ModsPage));
                break;

            case "expand":
                DebugHooks.ExpandOptions?.Invoke();
                Reply("expanded the patcher's options");
                break;

            case "refresh":
                DebugHooks.RefreshApps?.Invoke();
                Reply("refreshing apps");
                break;

            case "answer":
                DebugHooks.AutoAnswer = arg.ToLowerInvariant() switch { "yes" => true, "no" => false, _ => null };
                Reply($"questions are now answered: {DebugHooks.AutoAnswer?.ToString() ?? "by hand"}");
                break;

            case "request":
                PermissionKind kind = Enum.Parse<PermissionKind>(arg, true);
                await PermissionService.RequestAsync(kind);
                Reply($"requested {kind}");
                break;

#if !ANDROID
            case "devices":
                foreach (var device in ADBManager.GetDevices())
                    Reply($"{device.Serial} | {device.Model} | {device.State}");
                break;

            case "device":
                var match = ADBManager.GetDevices().FirstOrDefault(d => d.Serial == arg);
                if (match.Serial == null)
                {
                    Reply($"no device {arg} (try 'devices')");
                    break;
                }
                ADBManager.SetPrimaryDevice(match);
                Shell.Current.GoToTabOnFirst(nameof(MainPage));
                Reply($"device -> {arg}");
                break;
#endif

            default:
                Reply(Help);
                break;
        }
    }

    private static string Probe(string dir)
    {
        List<string> results = [];
        try
        {
            string[] entries = Directory.GetFileSystemEntries(dir);
            results.Add($"list OK ({entries.Length}: {string.Join(", ", entries.Take(5).Select(Path.GetFileName))})");

            string? file = Directory.GetFiles(dir).FirstOrDefault();
            if (file != null)
            {
                using FileStream stream = File.OpenRead(file);
                byte[] buffer = new byte[16];
                int read = stream.Read(buffer);
                results.Add($"read OK ({Path.GetFileName(file)}: {read} bytes)");
            }
        }
        catch (Exception ex)
        {
            results.Add($"list/read FAILED ({ex.GetType().Name}: {ex.Message})");
        }

        try
        {
            string probeFile = Path.Combine(dir, ".lemon_probe");
            File.WriteAllText(probeFile, "probe");
            File.Delete(probeFile);
            results.Add("write OK");
        }
        catch (Exception ex)
        {
            results.Add($"write FAILED ({ex.GetType().Name}: {ex.Message})");
        }

        return $"probe {dir}: {string.Join("; ", results)}";
    }

    private static bool Select(string packageName)
    {
        // The made-up game of modfake isn't in the list
        var data = UnityApplicationFinder.FromPackageName(packageName)
            ?? (PatchAppPageViewModel.CurrentAppData.PackageName == packageName ? PatchAppPageViewModel.CurrentAppData : null);
        if (data == null || !PatchAppPageViewModel.TrySelectApp(data))
            return false;

        Shell.Current.GoToTabOnFirst(nameof(PatchAppPage));
        return true;
    }

    private static void Reply(string message)
    {
#if ANDROID
        Android.Util.Log.Info("LemonDebug", message);
#endif
        AppLog.Info("[debug] " + message);
    }
}

/// <summary>
/// Hooks view models register so debug commands can reach them.
/// </summary>
public static class DebugHooks
{
    public static Action? RefreshApps { get; set; }
    public static Action? ExpandOptions { get; set; }
    public static Action<bool, string>? ShowMods { get; set; }
    public static Action? RefreshPlugins { get; set; }
    public static Action<Core.Mods.ModSort>? SortMods { get; set; }
    public static Func<string, Task>? AddRecommendedPlugin { get; set; }
    public static bool? AutoAnswer { get; set; }
}
#endif
