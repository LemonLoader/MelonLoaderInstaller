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
                if (value == "latest")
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
        var data = UnityApplicationFinder.FromPackageName(packageName);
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
    public static Action? RefreshPlugins { get; set; }
    public static bool? AutoAnswer { get; set; }
}
#endif
