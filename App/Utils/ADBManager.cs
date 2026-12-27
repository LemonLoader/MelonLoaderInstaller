using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.DeviceCommands;
using AdvancedSharpAdbClient.Exceptions;
using AdvancedSharpAdbClient.Models;
using AdvancedSharpAdbClient.Receivers;
using MelonLoader.Installer.Core;
using System.Diagnostics;

namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Talks to an Android device over ADB (Windows only).
/// </summary>
internal static class ADBManager
{
    private const string ListingToolDevicePath = "/data/local/tmp/melonapplisting.dex";
    private const string CopyScriptDevicePath = "/data/local/tmp/lemon_copy_util.sh";

    public static event Action? PrimaryDeviceChanged;

    private static readonly object _initLock = new();
    private static AdbClient? _adbClient;
    private static DeviceData? _deviceData;

    private static bool _copyingToolInstalled;

    // The exe's folder: single-file builds run from an extraction folder (AppContext.BaseDirectory) without Resources/
    private static string _baseDir = (Path.GetDirectoryName(Environment.ProcessPath) is string exeDir && Directory.Exists(Path.Combine(exeDir, "Resources"))
        ? exeDir : AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    private static string? _adbExePath;

    public static bool HasPrimaryDevice => _deviceData != null;

    private static AdbClient Client
    {
        get
        {
            EnsureInitialized();
            return _adbClient!;
        }
    }

    private static void EnsureInitialized()
    {
        lock (_initLock)
        {
            if (_adbClient != null)
                return;

            // we are probably inside AppX where the resources dir isnt at
            if (!Directory.Exists(Path.Combine(_baseDir, "Resources")))
                _baseDir = Path.GetDirectoryName(_baseDir)!;

            _adbExePath = Path.Combine(_baseDir, "Resources", "platform-tools", "adb.exe");

            try
            {
                if (!AdbServer.Instance.GetStatus().IsRunning)
                {
                    StartServerResult result = new AdbServer().StartServer(_adbExePath, false);
                    AppLog.Info($"ADB server start: {result}");
                }
            }
            catch (Exception ex)
            {
                AppLog.Error($"Unable to start the ADB server from {_adbExePath}", ex);
            }

            _adbClient = new AdbClient();
        }
    }

    public static void SetPrimaryDevice(DeviceData data)
    {
        _deviceData = data;
        _copyingToolInstalled = false;
        AppLog.Info($"Primary ADB device set to {data.Model} ({data.Serial})");
        PrimaryDeviceChanged?.Invoke();
    }

    public static string DescribePrimaryDevice()
    {
        if (_deviceData is not DeviceData device)
            return "none";

        string android = TryGetProp(device, "ro.build.version.release");
        string api = TryGetProp(device, "ro.build.version.sdk");
        return $"{device.Model} ({device.Serial}), Android {android} (API {api})";
    }

    public static IEnumerable<DeviceData> GetDevices()
    {
        try
        {
            return Client.GetDevices();
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to list ADB devices", ex);
            return [];
        }
    }

    public static bool IsArm64(DeviceData deviceData) => TryGetProp(deviceData, "ro.product.cpu.abilist64").Contains("arm64-v8a");

    private static string TryGetProp(DeviceData device, string prop)
    {
        try
        {
            ConsoleOutputReceiver receiver = new();
            Client.ExecuteRemoteCommand($"getprop {prop}", device, receiver);
            return receiver.ToString().Trim();
        }
        catch (Exception ex)
        {
            AppLog.Warning($"getprop {prop} failed: {ex.Message}");
            return "unknown";
        }
    }

    private static DeviceData RequireDevice() => _deviceData ?? throw new InvalidOperationException("No ADB device selected. Pick one in the ADB Devices tab.");

    public static async Task InstallAPKs(string[] apks, bool replace = false, CancellationToken cancellationToken = default)
    {
        DeviceData device = RequireDevice();
        string[] arguments = replace ? ["-r"] : [];

        string baseApk = apks.FirstOrDefault(a => Path.GetFileName(a) == "base.apk") ?? apks[0];
        string[] splits = apks.Where(a => a != baseApk).ToArray();

        List<FileStream> streams = [];
        try
        {
            FileStream baseStream = File.OpenRead(baseApk);
            streams.Add(baseStream);

            if (splits.Length == 0)
            {
                await Client.InstallAsync(device, baseStream, null, cancellationToken, arguments);
                return;
            }

            FileStream[] splitStreams = splits.Select(File.OpenRead).ToArray();
            streams.AddRange(splitStreams);
            await Client.InstallMultipleAsync(device, baseStream, splitStreams, null, cancellationToken, arguments);
        }
        finally
        {
            foreach (FileStream stream in streams)
                await stream.DisposeAsync();
        }
    }

    public static async Task UninstallPackage(string packageName, CancellationToken cancellationToken = default)
    {
        await Client.UninstallAsync(RequireDevice(), packageName, cancellationToken);
    }

    public static async Task<bool> IsPackageInstalled(string packageName)
    {
        ConsoleOutputReceiver receiver = new();
        await Client.ExecuteRemoteCommandAsync($"pm path {packageName}", RequireDevice(), receiver);
        return receiver.ToString().Contains("package:");
    }

    private static void PushResource(string resourceName, string devicePath)
    {
        DeviceData device = RequireDevice();
        string toolPath = Path.Combine(_baseDir, "Resources", resourceName);
        using SyncService service = new(device);
        using FileStream stream = File.OpenRead(toolPath);
        service.Push(stream, devicePath, UnixFileStatus.AccessPermissions, DateTimeOffset.Now, null);
    }

    /// <summary>
    /// Moves a directory on the device using the copy script, returning its output.
    /// </summary>
    public static async Task<string> TryMoveUsingScript(string source, string dest)
    {
        DeviceData device = RequireDevice();

        if (!_copyingToolInstalled)
        {
            PushResource("lemon_copy_util.sh", CopyScriptDevicePath);
            await Client.ExecuteRemoteCommandAsync($"chmod +x {CopyScriptDevicePath}", device);
            _copyingToolInstalled = true;
        }

        ConsoleOutputReceiver receiver = new();
        await Client.ExecuteRemoteCommandAsync($"/system/bin/sh {CopyScriptDevicePath} \"{source}\" \"{dest}\"", device, receiver);
        return receiver.ToString().Trim();
    }

    /// <summary>
    /// Pulls one file. Throws if it can't, since callers rely on the file existing afterwards.
    /// </summary>
    public static async Task PullFileToPath(string devicePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        try
        {
            using SyncService service = new(RequireDevice());
            await using FileStream stream = File.Create(destinationPath);
            await service.PullAsync(devicePath, stream, null, cancellationToken: cancellationToken);
        }
        catch (AdbException ex)
        {
            throw new IOException($"Failed to pull {devicePath} from the device: {ex.Message}", ex);
        }
    }

    public static async Task PullDirectoryToPath(string deviceFolderPath, string destinationFolderPath, bool stripIl2cpp = false, IPatchLogger? logger = null)
    {
        Directory.CreateDirectory(destinationFolderPath);

        logger?.Debug($"Pulling [ {deviceFolderPath} ]");

        try
        {
            await CallADBDirect($"pull \"{deviceFolderPath}\" \"{destinationFolderPath}\"");
        }
        catch (AdbException ex) when (ex.Message.Contains("No such file or directory"))
        {
            logger?.Debug($"{deviceFolderPath} does not exist, nothing to back up");
            return;
        }

        if (stripIl2cpp)
        {
            // assumes we're working on an Android data folder
            string path = Path.Combine(destinationFolderPath, Path.GetFileName(deviceFolderPath).TrimEnd('/'));

            // unity creates a "il2cpp_tmp" folder when the il2cpp folder can't be accessed (which happens with this pull/push cycle for some reason)
            foreach (string folder in new[] { "il2cpp", "il2cpp_tmp" })
            {
                string il2Folder = Path.Combine(path, "files", folder);
                if (Directory.Exists(il2Folder))
                    Directory.Delete(il2Folder, true);
            }
        }
    }

    /// <summary>
    /// Copies a backed-up Android/data/&lt;package&gt; folder back onto the device. Throws if it can't.
    /// </summary>
    /// <remarks>
    /// Pushing straight into Android/data is unreliable: adbd's directory creation there randomly fails with
    /// "secure_mkdirs failed: Operation not permitted" (seen on Quest 3), and adb still reports the files as pushed.
    /// Pushing to a staging folder in plain shared storage always works, and a shell cp from there reports real errors.
    /// </remarks>
    public static async Task RestoreAppDataDirectory(string localPackageFolder, string packageName, IPatchLogger? logger = null)
    {
        const string staging = "/sdcard/MelonLoader.Installer.App/restore_staging";
        string target = $"/sdcard/Android/data/{packageName}";

        await RunShell($"rm -rf {staging} && mkdir -p {staging}", logger);

        logger?.Debug($"Pushing [ {localPackageFolder} ] to [ {staging} ]");
        await CallADBDirect($"push \"{localPackageFolder}\" \"{staging}/\"");

        try
        {
            await RunShell($"mkdir -p \"{target}\" && cp -R \"{staging}/{packageName}/.\" \"{target}/\"", logger);
        }
        finally
        {
            await RunShell($"rm -rf {staging}", logger, throwOnError: false);
        }
    }

    /// <summary>
    /// Runs a shell command on the device and throws if it exits non-zero.
    /// </summary>
    private static async Task<string> RunShell(string command, IPatchLogger? logger = null, bool throwOnError = true)
    {
        ConsoleOutputReceiver receiver = new();
        await Client.ExecuteRemoteCommandAsync($"{command} 2>&1; echo \"exit=$?\"", RequireDevice(), receiver);
        string output = receiver.ToString().Trim();

        int marker = output.LastIndexOf("exit=", StringComparison.Ordinal);
        string exitCode = marker >= 0 ? output[(marker + 5)..].Trim() : "?";
        string text = marker >= 0 ? output[..marker].Trim() : output;

        if (!string.IsNullOrEmpty(text))
            logger?.Debug($"$ {command}\n{text}");

        if (throwOnError && exitCode != "0")
            throw new IOException($"Device command failed ({exitCode}): {command}\n{text}");

        return text;
    }

    /// <summary>
    /// Makes a restored Android/data directory usable by its app.
    /// </summary>
    /// <remarks>
    /// Files copied in over ADB belong to the shell user, and an ordinary app is neither that user nor in the
    /// ext_data_rw group, so it needs the "other" bits: read/write on files and read/write/search on directories.
    /// Without search on shell-created directories (Saves, mod folders) the game can't open anything inside them.
    /// This doesn't expose the data to other apps, because the app-owned Android/data/&lt;package&gt; directory
    /// above it is still closed to everyone else. Verified on Quest 3 with BONELAB and its mods.
    /// </remarks>
    public static async Task FixAppDataPermissions(string devicePath, IPatchLogger? logger = null)
    {
        // Only what the shell created: folders the app (or the system, for it) made are fine and the shell can't chmod them anyway.
        await RunShell($"find \"{devicePath}\" -mindepth 1 -user shell -exec chmod a+rwX {{}} +", logger);
    }

    /// <summary>
    /// Runs adb.exe directly for operations the client library doesn't cover well (recursive pull/push).
    /// </summary>
    private static async Task CallADBDirect(string command)
    {
        DeviceData device = RequireDevice();
        EnsureInitialized();

        using Process proc = new()
        {
            StartInfo = new()
            {
                FileName = _adbExePath,
                Arguments = $"-s {device.Serial} {command}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        proc.Start();

        // Read both streams while the process runs; reading after exit deadlocks once a pipe buffer fills up.
        Task<string> stdout = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0)
            throw new AdbException($"adb {command} exited with {proc.ExitCode}: {(await stderr).Trim()} {(await stdout).Trim()}".Trim());
    }

    const string LISTING_TOOL_SPLIT = "-----------------------------------";
    const string LISTING_TOOL_DNS = "DEVICE_NOT_SUPPORTED";
    public static List<UnityApplicationFinder.Data> GetAppDatasFromListingTool()
    {
        if (_deviceData is not DeviceData device)
            return [];

        PushResource("melonapplisting.dex", ListingToolDevicePath);

        LineReceiver receiver = new();
        try
        {
            Client.ExecuteRemoteCommand($"/system/bin/app_process -Djava.class.path=\"{ListingToolDevicePath}\" /system/bin --nice-name=NativeAppListing com.melonloader.nativeapplisting.Core", device, receiver);
        }
        finally
        {
            Client.ExecuteRemoteCommand($"rm {ListingToolDevicePath}", device);
        }

        if (receiver.Listings.Count <= 0 || receiver.Listings[0] == LISTING_TOOL_DNS || receiver.Listings[0] != LISTING_TOOL_SPLIT)
        {
            AppLog.Warning($"App listing tool returned no usable output: {string.Join(" | ", receiver.Listings.Take(3))}");
            return [];
        }

        List<UnityApplicationFinder.Data> datas = [];
        for (int i = 0; i < receiver.Listings.Count; i++)
        {
            if (receiver.Listings[i] != LISTING_TOOL_SPLIT)
                continue;

            try
            {
                string appName = receiver.Listings[++i];
                string packageName = receiver.Listings[++i];

                UnityApplicationFinder.Status status = Enum.Parse<UnityApplicationFinder.Status>(receiver.Listings[++i], true);
                if (packageName.IsBad())
                    status = UnityApplicationFinder.Status.Unsupported;

                byte[] iconData = Convert.FromBase64String(receiver.Listings[++i]);

                i++; // rest are apk paths
                List<string> apkPaths = [];
                while (i < receiver.Listings.Count && receiver.Listings[i] != LISTING_TOOL_SPLIT)
                {
                    apkPaths.Add(receiver.Listings[i]);
                    i++;
                }

                apkPaths.Reverse(); // apparently the java code causes a flipped list of apks; i presume i just misunderstood the api

                datas.Add(new(appName, packageName, status, UnityApplicationFinder.Source.ADB, [.. apkPaths], iconData));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or ArgumentOutOfRangeException)
            {
                AppLog.Warning($"Skipping malformed app listing entry near line {i}: {ex.Message}");
            }

            i--; // go back so the next split marker is seen
        }

        return datas;
    }

    private class LineReceiver : MultiLineReceiver
    {
        public List<string> Listings = [];

        protected override void ProcessNewLines(IEnumerable<string> lines)
        {
            Listings.AddRange(lines);
        }
    }
}
