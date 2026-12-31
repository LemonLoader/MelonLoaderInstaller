using System.Text.RegularExpressions;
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
    public static DeviceData? PrimaryDevice => _deviceData;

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

    public static string TryGetProp(DeviceData device, string prop)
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

    public static async Task<bool> IsPackageInstalled(string packageName) => (await GetUsersWithPackage(packageName)).Count > 0;

    /// <summary>
    /// The Android users (Quest accounts) the package is installed for. adb install and uninstall act on all of them.
    /// </summary>
    public static async Task<IReadOnlyList<int>> GetUsersWithPackage(string packageName)
    {
        ConsoleOutputReceiver receiver = new() { ParsesErrors = false };
        await Client.ExecuteRemoteCommandAsync($"dumpsys package {packageName}", RequireDevice(), receiver);

        return Regex.Matches(receiver.ToString(), @"^\s*User (\d+):.*\binstalled=true", RegexOptions.Multiline)
            .Select(m => int.Parse(m.Groups[1].Value))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Removes the package for one user only, e.g. one that didn't have it before an install that added it for everyone.
    /// </summary>
    public static async Task UninstallForUser(string packageName, int user)
    {
        ConsoleOutputReceiver receiver = new() { ParsesErrors = false };
        await Client.ExecuteRemoteCommandAsync($"pm uninstall --user {user} {packageName}", RequireDevice(), receiver);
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
    public static async Task<bool> DirectoryHasFiles(string devicePath)
    {
        ConsoleOutputReceiver receiver = new() { ParsesErrors = false };
        await Client.ExecuteRemoteCommandAsync($"find \"{devicePath}\" -type f 2>/dev/null | head -1", RequireDevice(), receiver);
        return receiver.ToString().Trim().Length > 0;
    }

    /// <summary>
    /// Result of <see cref="MoveUsingScript"/>, parsed from the script's per-file output.
    /// </summary>
    public sealed record ScriptMoveResult(bool SourceMissing, int Moved, long MovedBytes, IReadOnlyList<string> Skipped, IReadOnlyList<string> Failed, string Output);

    /// <summary>
    /// Moves a directory's files on the device by copying them (new files, mode 644) and deleting the originals.
    /// With <paramref name="keepExisting"/>, files already in the destination are left alone and their source copy is kept.
    /// </summary>
    public static async Task<ScriptMoveResult> MoveUsingScript(string source, string dest, bool keepExisting = false)
    {
        DeviceData device = RequireDevice();

        if (!_copyingToolInstalled)
        {
            PushResource("lemon_copy_util.sh", CopyScriptDevicePath);
            await Client.ExecuteRemoteCommandAsync($"chmod +x {CopyScriptDevicePath}", device);
            _copyingToolInstalled = true;
        }

        ConsoleOutputReceiver receiver = new() { ParsesErrors = false };
        await Client.ExecuteRemoteCommandAsync($"/system/bin/sh {CopyScriptDevicePath} \"{source}\" \"{dest}\"{(keepExisting ? " keep" : "")}", device, receiver);
        string output = receiver.ToString().Trim();

        bool missing = false;
        int moved = 0;
        long bytes = 0;
        List<string> skipped = [], failed = [];
        foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line == "LEMON_NOSOURCE")
                missing = true;
            else if (line.StartsWith("LEMON_MOVED "))
            {
                moved++;
                string[] parts = line.Split(' ', 3);
                if (parts.Length > 1 && long.TryParse(parts[1], out long size))
                    bytes += size;
            }
            else if (line.StartsWith("LEMON_SKIPPED "))
                skipped.Add(line["LEMON_SKIPPED ".Length..]);
            else if (line.StartsWith("LEMON_FAILED "))
                failed.Add(line["LEMON_FAILED ".Length..]);
        }

        // Anything the script doesn't recognise (a shell error, say) counts as a failure, so nothing reports success by default
        if (!missing && moved == 0 && skipped.Count == 0 && failed.Count == 0 && output.Length > 0)
            failed.Add(output);

        return new(missing, moved, bytes, skipped, failed, output);
    }

    /// <summary>
    /// Copies a file to the device. Its folder has to exist.
    /// </summary>
    public static async Task PushFile(DeviceData device, string localPath, string devicePath, CancellationToken cancellationToken = default)
    {
        try
        {
            using SyncService service = new(device);
            await using FileStream stream = File.OpenRead(localPath);
            await service.PushAsync(stream, devicePath, UnixFileStatus.AccessPermissions, DateTimeOffset.Now, null, cancellationToken: cancellationToken);
        }
        catch (AdbException ex)
        {
            throw new IOException($"Failed to copy {devicePath} to the device: {ex.Message}", ex);
        }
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

    /// <summary>
    /// Saves Android/data/&lt;package&gt; as a tar file on the PC.
    /// </summary>
    /// <remarks>
    /// A tar stream instead of adb pull: pulling recreates every file on Windows, which fails on paths over 260
    /// characters (adb isn't long-path aware; deep mod folders hit it), on names differing only in case, and on
    /// characters Windows doesn't allow. The stream goes through exec-out because adb shell on Windows mangles
    /// binary output; tar's errors and exit code go to files on the device since exec-out has no stderr.
    /// </remarks>
    /// <param name="excludes">Paths relative to Android/data, e.g. "pkg/files/il2cpp".</param>
    /// <returns>null if the app has no data directory, otherwise the files that couldn't be read (the app made them
    /// private to itself) and so aren't in the backup.</returns>
    public static async Task<IReadOnlyList<string>?> BackupAppDataToTar(string packageName, string localTarPath, IEnumerable<string> excludes, IPatchLogger? logger = null, CancellationToken cancellationToken = default)
    {
        string deviceDir = $"/sdcard/Android/data/{packageName}";
        if (await RunShell($"[ -d \"{deviceDir}\" ] && echo yes || echo no") != "yes")
        {
            logger?.Debug($"{deviceDir} does not exist, nothing to back up");
            return null;
        }

        const string status = "/data/local/tmp/lemon_tar";
        string excludeArgs = string.Concat(excludes.Select(e => $" --exclude='{e}'"));
        logger?.Debug($"Archiving [ {deviceDir} ]");

        await ExecOutToFile($"cd /sdcard/Android/data && tar -cf -{excludeArgs} '{packageName}' 2>{status}.err; echo $? >{status}.rc", localTarPath, cancellationToken);

        string exitCode = await RunShell($"cat {status}.rc", throwOnError: false);
        string errors = await RunShell($"cat {status}.err; rm -f {status}.rc {status}.err", throwOnError: false);
        // tar carries on past unreadable files; anything else is a real failure
        List<string> unreadable = [];
        foreach (string line in errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            const string prefix = "tar: can't open '", suffix = "': Permission denied";
            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.EndsWith(suffix, StringComparison.Ordinal))
                unreadable.Add(line[prefix.Length..^suffix.Length]);
            else if (line != "tar: had errors")
                throw new AdbException($"Archiving {deviceDir} failed ({exitCode.Trim()}): {errors}");
        }
        if (exitCode.Trim() != "0" && unreadable.Count == 0)
            throw new AdbException($"Archiving {deviceDir} failed ({exitCode.Trim()}): {errors}");

        logger?.Debug($"Backed up {new FileInfo(localTarPath).Length / (1024 * 1024)} MB to [ {localTarPath} ]");
        return unreadable;
    }

    /// <summary>
    /// Copies a backup made by <see cref="BackupAppDataToTar"/> back into Android/data. Throws if it can't.
    /// </summary>
    /// <remarks>
    /// The tar is pushed to plain shared storage and extracted by a shell command: adbd's own directory creation in
    /// Android/data randomly fails with "secure_mkdirs failed: Operation not permitted" (seen on Quest 3) while
    /// adb still reports success, and a shell command reports real errors.
    /// </remarks>
    public static async Task RestoreAppDataFromTar(string localTarPath, string packageName, IPatchLogger? logger = null)
    {
        const string staging = "/sdcard/MelonLoader.Installer.App/restore_staging";

        await RunShell($"rm -rf {staging} && mkdir -p {staging}", logger);
        await CallADBDirect($"push \"{localTarPath}\" \"{staging}/data.tar\"");

        try
        {
            // -o: files belong to the shell user either way; FixAppDataPermissions makes them usable by the app
            await RunShell($"mkdir -p '/sdcard/Android/data/{packageName}' && tar -xof {staging}/data.tar -C /sdcard/Android/data", logger);
        }
        finally
        {
            await RunShell($"rm -rf {staging}", logger, throwOnError: false);
        }
    }

    /// <summary>
    /// Runs <paramref name="command"/> on the device and writes its raw stdout to <paramref name="localPath"/>.
    /// </summary>
    private static async Task ExecOutToFile(string command, string localPath, CancellationToken cancellationToken)
    {
        DeviceData device = RequireDevice();
        EnsureInitialized();

        using Process proc = new()
        {
            StartInfo = new()
            {
                FileName = _adbExePath,
                Arguments = $"-s {device.Serial} exec-out \"{command}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        proc.Start();
        Task<string> stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await using (FileStream file = File.Create(localPath))
                await proc.StandardOutput.BaseStream.CopyToAsync(file, cancellationToken);
            await proc.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(); } catch (InvalidOperationException) { }
            throw;
        }

        if (proc.ExitCode != 0)
            throw new AdbException($"adb exec-out exited with {proc.ExitCode}: {(await stderr).Trim()}");
    }

    /// <summary>
    /// Whether an installed app is signed with these certificates. The device only tells a 32-bit hash of each, so this
    /// is a hint: Android checks the certificates itself when installing.
    /// </summary>
    public static async Task<bool> IsSignedWith(string packageName, IReadOnlyList<byte[]> certificates)
    {
        // signatures=PackageSignatures{5aae4cd version:3, signatures:[655f59b1], past signatures:[]}
        string output = await RunShell($"dumpsys package {packageName} | grep -m1 'signatures=PackageSignatures'", throwOnError: false);
        Match match = Regex.Match(output, @", signatures:\[([0-9a-f, ]+)\]");
        return match.Success && match.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries).All(certificates.Select(JavaHash).Contains);

        // java.util.Arrays.hashCode, in hex
        static string JavaHash(byte[] data) => data.Aggregate(1, (hash, b) => unchecked(31 * hash + (sbyte)b)).ToString("x");
    }

    /// <summary>
    /// Runs a shell command on the device (the primary one by default) and throws if it exits non-zero.
    /// </summary>
    public static async Task<string> RunShell(string command, IPatchLogger? logger = null, bool throwOnError = true, DeviceData? device = null, CancellationToken cancellationToken = default)
    {
        // The exit code decides failure; the library would otherwise throw on any output that looks like an error
        ConsoleOutputReceiver receiver = new() { ParsesErrors = false };
        await Client.ExecuteRemoteCommandAsync($"{command} 2>&1; echo \"exit=$?\"", device ?? RequireDevice(), receiver, cancellationToken);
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
        // tar's directory modes drop the setgid bit, so later files got the shell group and adb push into them failed (fchown)
        await RunShell($"find \"{devicePath}\" -mindepth 1 -user shell -exec chgrp ext_data_rw {{}} + && " +
                       $"find \"{devicePath}\" -mindepth 1 -user shell -type d -exec chmod g+s {{}} +", logger, throwOnError: false);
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

        List<string> lines = receiver.Listings;
        if (lines.Contains(LISTING_TOOL_DNS))
        {
            AppLog.Warning("App listing tool: device is not arm64");
            return [];
        }

        // stderr is mixed into the output, so anything that isn't part of an entry gets logged
        List<UnityApplicationFinder.Data> datas = [];
        List<string> noise = [];
        int i = 0;
        while (i < lines.Count)
        {
            if (lines[i] != LISTING_TOOL_SPLIT)
            {
                if (!string.IsNullOrWhiteSpace(lines[i]))
                    noise.Add(lines[i]);
                i++;
                continue;
            }

            if (i + 4 >= lines.Count)
            {
                noise.AddRange(lines.Skip(i));
                break;
            }

            string appName = lines[i + 1];
            string packageName = lines[i + 2];
            string statusLine = lines[i + 3];
            string iconLine = lines[i + 4];
            i += 5;

            List<string> apkPaths = [];
            while (i < lines.Count && lines[i] != LISTING_TOOL_SPLIT)
            {
                if (lines[i].StartsWith('/'))
                    apkPaths.Add(lines[i]);
                else if (!string.IsNullOrWhiteSpace(lines[i]))
                    noise.Add(lines[i]);
                i++;
            }

            if (!Enum.TryParse(statusLine, true, out UnityApplicationFinder.Status status) || apkPaths.Count == 0)
            {
                AppLog.Warning($"Skipping malformed app listing entry for [ {packageName} ]");
                continue;
            }

            if (packageName.IsBad())
                status = UnityApplicationFinder.Status.Unsupported;

            byte[]? iconData = null;
            if (iconLine.Length > 0)
            {
                try { iconData = Convert.FromBase64String(iconLine); }
                catch (FormatException) { AppLog.Warning($"Bad icon data for [ {packageName} ]"); }
            }

            apkPaths.Reverse(); // base apk comes last from the tool

            datas.Add(new(appName, packageName, status, UnityApplicationFinder.Source.ADB, [.. apkPaths], iconData));
        }

        if (noise.Count > 0)
            AppLog.Warning($"App listing tool output:\n{string.Join("\n", noise.Take(40))}");
        if (datas.Count == 0)
            AppLog.Warning($"App listing tool found no Unity apps ({lines.Count} lines of output)");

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
