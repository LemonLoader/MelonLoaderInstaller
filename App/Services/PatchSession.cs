using AdvancedSharpAdbClient.Exceptions;
using MelonLoader.Installer.Core;
using System.Diagnostics;
using System.IO.Compression;
using UnityVersion = AssetRipper.Primitives.UnityVersion;

namespace MelonLoader.Installer.App.Services;

public sealed record PatchOutcome(bool Success, string Message, string? OutputPath = null)
{
    public static PatchOutcome Failed(string message) => new(false, message);
}

/// <summary>
/// One patch or restore of one app. Holds all per-run state (paths, logger), contains no UI code, and reports
/// what it is doing through <see cref="PhaseChanged"/> and the logger. Run it off the UI thread.
/// </summary>
public sealed class PatchSession
{
    private readonly UnityApplicationFinder.Data _data;
    private readonly SessionLogger _logger;

    private readonly string _tempPath;
    private readonly string _apkOutputPath;
    private readonly string _melonDataPath;
    private readonly string _unityDepsPath;
    private readonly string _dataBackupPath;

    private string? _signingKeyId;
    private SigningKey? _storedKey;

    /// <summary>
    /// The installed copy is signed with the stored key, so the patched app installs over it and keeps its data.
    /// </summary>
    private bool _updateInPlace;

    /// <summary>
    /// Short description of the current phase, for the UI.
    /// </summary>
    public event Action<string>? PhaseChanged;

    public PatchSession(UnityApplicationFinder.Data data, SessionLogger logger)
    {
        _data = data;
        _logger = logger;

        string id = data.Source == UnityApplicationFinder.Source.File ? "LocalFile" : data.PackageName;
        _tempPath = AppPaths.PatchTempDirectory(id);
        _apkOutputPath = Path.Combine(_tempPath, "output");
        _melonDataPath = Path.Combine(_tempPath, "melondata.zip");
        _unityDepsPath = Path.Combine(_tempPath, "unity.bin");
        _dataBackupPath = Path.Combine(_tempPath, "data_backup.tar");
    }

    private void Phase(string phase)
    {
        _logger.Info($"== {phase} ==");
        PhaseChanged?.Invoke(phase);
    }

    public async Task<PatchOutcome> PatchAsync(PatchOptions options, CancellationToken cancellationToken = default)
    {
        if (options.SkipSigning)
        {
            // With signature verification disabled (e.g. CorePatch), update in place so the game isn't uninstalled and keeps its data/OBBs.
            _updateInPlace = _data.Source != UnityApplicationFinder.Source.File;
            _logger.Info("Skip signing enabled: original signature is not replaced, installing in place");
        }
        else
        {
            LoadSigningKey();
            if (_data.Source == UnityApplicationFinder.Source.PackageManager)
                CheckUpdateInPlace(_data.APKPaths.First());
        }

        // Checked before any work, so restarting doesn't throw away a download or a half-finished patch
        if (!_updateInPlace && _data.Source == UnityApplicationFinder.Source.PackageManager && PermissionService.NeedsRestartForObbAccess && !ObbBackup.IsAccessible())
        {
            _logger.Warning("OBB files aren't reachable yet: the install permission was granted after the installer started");
            bool restart = await PopupHelper.TwoAnswerQuestion(
                "LemonLoader has to restart before it can back up this game's OBB files (downloaded game data). Without a backup they are deleted when the game is reinstalled. Restart now? Nothing has been changed yet; patch again after the restart.",
                "Restart Required", "Restart", "Patch Without Backup");
            if (restart)
            {
                PermissionService.RestartApp();
                return PatchOutcome.Failed("Restarting the installer.");
            }
            _logger.Warning("Continuing without an OBB backup at the user's request");
        }

        Phase("Preparing");
        _logger.Debug($"Working directory: [ {_tempPath} ]");
        PrepareDirectories();

        _logger.Info($"MelonLoader: {(options.UsesGameVersion ? "Default for this game" : options.MelonDataDescription)}");
        _logger.Info($"Unity dependencies: {options.UnityDependenciesDescription}");
        _logger.Info($"Game permissions: {options.PermissionsDescription}");
        _logger.Info($"APK signing: {options.SigningDescription}");

        if (options.UnityDependenciesFile != null)
            CopyInput(options.UnityDependenciesFile, _unityDepsPath, "Unity dependencies");

        if (options.MelonDataFile != null)
            CopyInput(options.MelonDataFile, _melonDataPath, "MelonLoader data");
        else
        {
            Phase("Downloading MelonLoader");
            await DownloadMelonData(await FindMelonBuild(options, cancellationToken), cancellationToken);
        }

        if (_data.Source == UnityApplicationFinder.Source.ADB)
        {
            Phase("Copying APKs from device");
            foreach (string apk in _data.APKPaths)
            {
                _logger.Info($"Copying [ {Path.GetFileName(apk)} ]");
                await ADBManager.PullFileToPath(apk, LocalApkPath(apk), cancellationToken);
            }

            if (!options.SkipSigning)
                CheckUpdateInPlace(LocalApkPath(_data.APKPaths.First()));
        }

        Phase("Detecting Unity version");
        UnityVersion unityVersion = UnityVersionFinder.ParseUnityVersion(_data, _apkOutputPath, _logger);
        if (unityVersion == UnityVersion.MinVersion)
            return PatchOutcome.Failed("Couldn't detect the app's Unity version, so it can't be patched.");
        _logger.Info($"Unity version: {unityVersion}");

        BackupApks();

        if (!_updateInPlace)
            await BackupAppData();

        Phase("Patching");
        bool patched = await RunPatcher(unityVersion, options.EffectivePermissions, options.SkipSigning, cancellationToken);
        TryDeleteFile(_melonDataPath);
        TryDeleteFile(_unityDepsPath);
        if (!patched)
            return PatchOutcome.Failed("Patching failed. Check the log for details.");

        if (_data.Source == UnityApplicationFinder.Source.File)
            return SavePatchedFile();

        Phase("Installing patched app");
        APKInstaller installer = new(_data, _logger);
        if (!await installer.ReinstallAsync(_apkOutputPath, _updateInPlace, cancellationToken))
        {
            if (options.SkipSigning)
                return PatchOutcome.Failed("The app was patched but couldn't be installed. The installed copy wasn't changed. \"Skip APK signing\" only works on devices with signature checks turned off (e.g. with CorePatch); if this isn't one, turn it off under Advanced options and patch again.");
            if (_updateInPlace)
                return PatchOutcome.Failed("The app was patched but couldn't be installed. The installed copy wasn't changed. Check the log for details.");

            await RecoverObbsAfterFailure();
            return PatchOutcome.Failed("The app was patched but couldn't be installed. Check the log for details; the original APKs are backed up and can be restored.");
        }

        if (_updateInPlace)
            await RestoreLeftoverObbs();
        else
            await RestoreAppData();

        // The patched APKs are installed now; don't leave possibly gigabytes of copies behind.
        TryDeleteDirectory(_apkOutputPath);

        return new PatchOutcome(true, "Successfully patched the app.");
    }

    public async Task<PatchOutcome> RestoreAsync(CancellationToken cancellationToken = default)
    {
        string? backupDir = _data.GetBackupDirectory();
        if (backupDir == null || !Directory.Exists(backupDir) || Directory.GetFiles(backupDir, "*.apk").Length == 0)
            return PatchOutcome.Failed("There is no backup of this app to restore.");

        Phase("Preparing");
        _logger.Debug($"Restoring from [ {backupDir} ]");
        Directory.CreateDirectory(_tempPath);

        APKInstaller installer = new(_data, _logger);
        if (await HasSignatureOf(backupDir))
        {
            _logger.Info("The installed copy has the original signature: restoring in place, game data is kept");
            Phase("Installing original app");
            if (await installer.ReinstallAsync(backupDir, asUpdate: true, cancellationToken))
            {
                await RestoreLeftoverObbs();
                return new PatchOutcome(true, "Successfully restored the app.");
            }

            // E.g. the game was updated since the backup was made
            if (!await PopupHelper.TwoAnswerQuestion("The original couldn't be installed over the patched game. Uninstall the game first? Save data that can't be backed up is lost.", "Couldn't Restore in Place", "Uninstall", "Stop"))
                return PatchOutcome.Failed("The app wasn't restored. The installed copy wasn't changed.");
        }

        await BackupAppData();

        Phase("Installing original app");
        if (!await installer.ReinstallAsync(backupDir, cancellationToken: cancellationToken))
        {
            await RecoverObbsAfterFailure();
            return PatchOutcome.Failed("Unable to restore the app. Check the log for details.");
        }

        await RestoreAppData();

        return new PatchOutcome(true, "Successfully restored the app.");
    }

    /// <summary>
    /// Whether the installed copy is signed like the APKs in <paramref name="backupDir"/>, so those can be installed over it.
    /// True after patching with <see cref="PatchOptions.SkipSigning"/>.
    /// </summary>
    private async Task<bool> HasSignatureOf(string backupDir)
    {
        try
        {
            string baseApk = Path.Combine(backupDir, "base.apk");
            if (!File.Exists(baseApk))
                return false;

            IReadOnlyList<byte[]> original = ApkSignature.GetSignerCertificates(baseApk);
#if ANDROID
            await Task.CompletedTask;
            IReadOnlyList<byte[]> installed = ApkSignature.GetSignerCertificates(_data.APKPaths.First());
            return installed.Count > 0 && installed.All(i => original.Any(o => o.AsSpan().SequenceEqual(i)));
#else
            return await ADBManager.IsSignedWith(_data.PackageName, original);
#endif
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or AdbException)
        {
            _logger.Warning($"Couldn't compare the installed copy's signature with the backup's: {ex.Message}");
            return false;
        }
    }

    private void LoadSigningKey()
    {
        _signingKeyId = _data.Source == UnityApplicationFinder.Source.File ? ReadPackageName(_data.APKPaths.First()) : _data.PackageName;
        if (string.IsNullOrEmpty(_signingKeyId))
            return;

        _storedKey = SigningKeyStore.Load(_signingKeyId);
        _logger.Info(_storedKey == null
            ? "No saved signing key for this app, a new one will be made"
            : "Using this app's saved signing key");
    }

    private string? ReadPackageName(string apkPath)
    {
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(apkPath);
            ZipArchiveEntry entry = archive.GetEntry("AndroidManifest.xml") ?? throw new InvalidDataException("No AndroidManifest.xml");
            using MemoryStream manifest = new();
            using (Stream stream = entry.Open())
                stream.CopyTo(manifest);
            manifest.Position = 0;
            return AndroidManifest.Load(manifest).PackageName;
        }
        catch (Exception ex)
        {
            _logger.Warning($"Couldn't read the package name, the APK will be signed with a new key: {ex.Message}");
            return null;
        }
    }

    private void CheckUpdateInPlace(string installedBaseApk)
    {
        if (_storedKey == null)
            return;

        try
        {
            _updateInPlace = _storedKey.Signed(installedBaseApk);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.Warning($"Couldn't read the installed copy's signature: {ex.Message}");
            _updateInPlace = false;
        }

        if (_updateInPlace)
            _logger.Info("The installed copy is signed with the same key: updating in place, game data is kept");
        else
            _logger.Info("The installed copy is signed with a different key, so it has to be reinstalled");
    }

    private void SaveSigningKey(SigningKey? key)
    {
        if (_storedKey != null || key == null || string.IsNullOrEmpty(_signingKeyId))
            return;

        try
        {
            SigningKeyStore.Save(_signingKeyId, key);
            _storedKey = key;
            _logger.Debug("Saved the signing key for future patches");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.Warning($"Couldn't save the signing key; the next patch will need a reinstall: {ex.Message}");
        }
    }

    private string PreviousDataBackupPath => Path.Combine(_tempPath, "data_backup.previous.tar");

    /// <summary>
    /// Folder backups from installers before the tar backup. Never deleted: they may be the only copy of someone's saves.
    /// </summary>
    private bool IsLegacyDataBackup(string path) => Path.GetFileName(path) is "data_backup" or "data_backup.previous";

    private string LocalApkPath(string deviceApkPath) => Path.Combine(_apkOutputPath, Path.GetFileName(deviceApkPath));

    private void PrepareDirectories()
    {
        if (Directory.Exists(_tempPath))
        {
            // Keep a previous data backup (it may be the only copy of the user's saves); clear everything else.
            foreach (string entry in Directory.EnumerateFileSystemEntries(_tempPath))
            {
                if (entry == _dataBackupPath || entry == PreviousDataBackupPath || IsLegacyDataBackup(entry))
                    continue;

                if (Directory.Exists(entry))
                    Directory.Delete(entry, true);
                else
                    File.Delete(entry);
            }
        }

        Directory.CreateDirectory(_tempPath);
        Directory.CreateDirectory(_apkOutputPath);
    }

    private void CopyInput(string source, string destination, string what)
    {
        if (!File.Exists(source))
            throw new PatchStepException($"The selected {what} file no longer exists: {source}");

        _logger.Info($"Using local {what} [ {source} ]");
        File.Copy(source, destination, true);
    }

    /// <returns>The build to download, or null for the latest release.</returns>
    private async Task<MelonDataBuild?> FindMelonBuild(PatchOptions options, CancellationToken cancellationToken)
    {
        if (!options.UsesGameVersion)
            return options.MelonBuild;

        GamePreset preset = await GamePresets.GetAsync(_data.PackageName);
        if (preset.LemonVersion == null)
        {
            if (preset.Problem == null)
                return null;

            _logger.Warning($"Couldn't check the mod index for this game's MelonLoader version: {preset.Problem}");
            if (!await PopupHelper.TwoAnswerQuestion("LemonLoader couldn't check whether this game needs a specific MelonLoader version. Patch it with the latest release?", "Couldn't Check Version", "Continue", "Stop"))
                throw new PatchStepException("Stopped before patching. Nothing has been changed.");
            return null;
        }

        string version = MelonDataCatalog.Describe(preset.LemonVersion);
        _logger.Info($"MelonLoader version set for this game: {version}");
        try
        {
            return await MelonDataCatalog.FindAsync(LemonDownloads.SharedClient, preset.LemonVersion, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new PatchStepException($"Couldn't get the MelonLoader version set for this game ({version}). {ex.Message} Try again, or pick another version under Advanced options.", ex);
        }
    }

    private async Task DownloadMelonData(MelonDataBuild? build, CancellationToken cancellationToken)
    {
        try
        {
            await LemonDownloads.DownloadMelonDataAsync(LemonDownloads.SharedClient, _melonDataPath, _logger, build, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new PatchStepException("Couldn't download MelonLoader. Check your internet connection and try again.", ex);
        }
    }

    private void BackupApks()
    {
        if (_data.Source == UnityApplicationFinder.Source.File)
            return;

        string baseApk = _data.Source == UnityApplicationFinder.Source.ADB ? LocalApkPath(_data.APKPaths.First()) : _data.APKPaths.First();

        // Status can be stale (e.g. patching again right after a patch), so also look for the patch marker in the APK
        // itself; backing up patched APKs would overwrite the only copy of the original.
        if (_data.Status == UnityApplicationFinder.Status.Patched || IsPatchedApk(baseApk))
        {
            _logger.Info("App was previously patched, keeping the existing backup of the original");
            return;
        }

        Phase("Backing up original APKs");

        string backupDir = _data.GetBackupDirectory()!;
        Directory.CreateDirectory(backupDir);

        foreach (string apk in _data.APKPaths)
        {
            // ADB APKs were already pulled to the output directory, before patching touches them.
            string source = _data.Source == UnityApplicationFinder.Source.ADB ? LocalApkPath(apk) : apk;
            string backupPath = Path.Combine(backupDir, Path.GetFileName(apk));

            _logger.Info($"Backing up [ {Path.GetFileName(apk)} ]");
            File.Copy(source, backupPath, true);
        }

        _logger.Debug($"Backups saved to [ {backupDir} ]");
    }

    private bool IsPatchedApk(string apkPath)
    {
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(apkPath);
            return (archive.GetEntry("assets/lemon_patch_date.txt") ?? archive.GetEntry("assets/melon_patch_date.txt")) != null;
        }
        catch (Exception ex)
        {
            _logger.Debug($"Could not check [ {apkPath} ] for a previous patch: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> RunPatcher(UnityVersion unityVersion, IReadOnlySet<string> permissions, bool skipSigning, CancellationToken cancellationToken)
    {
        string targetApkPath;
        string libraryApkPath;
        string[] extraSplits;

        static bool IsArm64Split(string path) => path.Contains("arm64");

        if (_data.Source is UnityApplicationFinder.Source.PackageManager or UnityApplicationFinder.Source.File)
        {
            targetApkPath = _data.APKPaths.First();
            libraryApkPath = _data.APKPaths.FirstOrDefault(IsArm64Split) ?? "";
            extraSplits = _data.APKPaths.Skip(1).Where(p => !IsArm64Split(p)).ToArray();
        }
        else
        {
            string? arm64Split = _data.APKPaths.FirstOrDefault(IsArm64Split);

            targetApkPath = LocalApkPath(_data.APKPaths.First());
            libraryApkPath = arm64Split == null ? "" : LocalApkPath(arm64Split);
            extraSplits = _data.APKPaths.Skip(1).Where(p => !IsArm64Split(p)).Select(LocalApkPath).ToArray();
        }

        PatchArguments arguments = new(targetApkPath, libraryApkPath, extraSplits, _apkOutputPath, _tempPath, _melonDataPath, _unityDepsPath,
            unityVersion, _data.PackageName, _data.APKPaths.Length > 1)
        {
            Permissions = permissions,
            SigningKeyPem = skipSigning ? null : _storedKey?.Pem,
            SkipSigning = skipSigning,
        };

        Patcher patcher = new(arguments, _logger);
        patcher.StepStarted += progress => PhaseChanged?.Invoke($"Patching ({progress.StepIndex + 1}/{progress.StepCount}): {progress.StepName}");

        if (!await patcher.RunAsync(cancellationToken))
            return false;

        SaveSigningKey(patcher.Info.SigningKey);
        return true;
    }

    private PatchOutcome SavePatchedFile()
    {
        string originalPath = _data.APKPaths.First();
        string patchedApk = Path.Combine(_apkOutputPath, "base.apk");
        string fileName = Path.GetFileNameWithoutExtension(originalPath) + "_patched.apk";

#if WINDOWS
        string destination = Path.Combine(Path.GetDirectoryName(originalPath)!, fileName);
#else
        // FilePicker paths on Android point into the app cache, so save somewhere the user can find with a file manager.
        string patchedDirectory = Path.Combine(AppPaths.BaseDirectory, "Patched");
        Directory.CreateDirectory(patchedDirectory);
        string destination = Path.Combine(patchedDirectory, fileName);
#endif

        File.Move(patchedApk, destination, true);
        _logger.Info($"Patched APK saved to [ {destination} ]");

#if WINDOWS
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{destination}\"") { UseShellExecute = true });
#endif

        return new PatchOutcome(true, $"Patched APK saved to:\n{destination}", destination);
    }

    private async Task BackupAppData()
    {
        if (_data.Source == UnityApplicationFinder.Source.PackageManager)
        {
            await BackupObbsOnDevice();
            return;
        }

        // backing up files on-device on most recent android versions is a massive pain, if not impossible
        if (_data.Source != UnityApplicationFinder.Source.ADB)
            return;

        Phase("Backing up app data");

        IReadOnlyList<int> otherUsers = (await ADBManager.GetUsersWithPackage(_data.PackageName)).Where(u => u != 0).ToList();
        if (otherUsers.Count > 0)
        {
            _logger.Warning($"The app is also installed for other accounts (users {string.Join(", ", otherUsers)}); their save data can't be backed up over ADB");
            bool continueAnyway = await PopupHelper.TwoAnswerQuestion(
                $"This game is installed on {otherUsers.Count} account(s) besides the device's main one. It has to be reinstalled for each of them, and only the main account's save data can be backed up over ADB. Save data on the other accounts will be lost. Continue?",
                "Other Accounts", "Continue", "Stop");
            if (!continueAnyway)
                throw new PatchStepException("Stopped because the game is installed on other accounts.");
        }

        _logger.Info("This can take a while for large games");

        try
        {
            // Written next to the old backup first, which is only replaced (and kept as .previous) once this one is complete
            string partial = _dataBackupPath + ".partial";
            TryDeleteFile(partial);

            // Unity recreates il2cpp (or il2cpp_tmp, when il2cpp can't be accessed after a restore) itself, and cache is
            // disposable (Android clears it whenever it likes)
            string[] excludes = [$"{_data.PackageName}/files/il2cpp", $"{_data.PackageName}/files/il2cpp_tmp", $"{_data.PackageName}/cache"];
            IReadOnlyList<string>? unreadable = await ADBManager.BackupAppDataToTar(_data.PackageName, partial, excludes, _logger);
            if (unreadable != null)
            {
                if (File.Exists(_dataBackupPath))
                    File.Move(_dataBackupPath, PreviousDataBackupPath, true);
                File.Move(partial, _dataBackupPath);
            }

            if (unreadable is { Count: > 0 })
            {
                _logger.Warning($"{unreadable.Count} file(s) are private to the game and couldn't be backed up:\n{string.Join("\n", unreadable)}");
                string shown = string.Join("\n", unreadable.Take(5)) + (unreadable.Count > 5 ? $"\n...and {unreadable.Count - 5} more (see the log)" : "");
                bool continueAnyway = await PopupHelper.TwoAnswerQuestion(
                    $"These files are private to the game, so they couldn't be backed up and will be lost when it's reinstalled:\n\n{shown}\n\nEverything else is backed up. Continue?",
                    "Some Files Not Backed Up", "Continue", "Stop");
                if (!continueAnyway)
                    throw new PatchStepException("Stopped because some of the app's data couldn't be backed up.");
                _logger.Warning("Continuing without those files at the user's request");
            }
        }
        catch (Exception ex) when (ex is AdbException or IOException)
        {
            _logger.Error("Failed to back up the app's data directory", ex);
            bool continueAnyway = await PopupHelper.TwoAnswerQuestion("Backing up game data failed, you may lose any save data or additional game data if the patching continues. Do you want to continue anyway?", "Unable to Back Up Data", "Yes", "No");
            if (!continueAnyway)
                throw new PatchStepException("Stopped because the app's data couldn't be backed up.", ex);

            _logger.Warning("Continuing without a data backup at the user's request");
        }

        _logger.Info("Moving app assets (OBBs) aside");
        var moved = await ADBManager.MoveUsingScript(ObbPath, AdbObbBackupPath);
        if (moved.Moved > 0)
            _logger.Info($"Moved {moved.Moved} OBB file(s) ({FormatSize(moved.MovedBytes)}) aside");
        else if (moved.Failed.Count == 0)
            _logger.Info("Game has no OBB files");

        if (moved.Failed.Count > 0)
        {
            _logger.Warning($"Couldn't move {moved.Failed.Count} OBB file(s) aside:\n{string.Join("\n", moved.Failed)}");
            bool continueAnyway = await PopupHelper.TwoAnswerQuestion("Some of the game's OBB files couldn't be backed up and would be deleted when the game is reinstalled. Continue anyway?", "Unable to Back Up OBBs", "Continue", "Stop");
            if (!continueAnyway)
                throw new PatchStepException("Stopped because the game's OBB files couldn't be backed up.");
        }

        if (await ADBManager.DirectoryHasFiles(DeviceObbBackupPath))
            _logger.Info("Found OBBs left on the device by an interrupted on-device patch; they'll be put back after installing");
    }

    private string ObbPath => $"/sdcard/Android/obb/{_data.PackageName}";
    private string AdbObbBackupPath => $"/sdcard/Android/{_data.PackageName}.obb.lemon";
    // Where the installer on the device parks OBBs (ObbBackup); a patch interrupted there leaves them behind
    private string DeviceObbBackupPath => $"/sdcard/{AppPaths.FolderName}/obb_backup/{_data.PackageName}";

    /// <summary>
    /// Puts back OBBs from this patch's backup and from one left by an interrupted on-device patch. Never
    /// overwrites files already in the game's folder (it may have been updated or redownloaded since).
    /// </summary>
    private async Task RestoreObbsOverAdb()
    {
        int moved = 0;
        long bytes = 0;
        foreach (string backup in new[] { AdbObbBackupPath, DeviceObbBackupPath })
        {
            var result = await ADBManager.MoveUsingScript(backup, ObbPath, keepExisting: true);
            moved += result.Moved;
            bytes += result.MovedBytes;

            if (result.Skipped.Count > 0)
                _logger.Warning($"{result.Skipped.Count} OBB file(s) were already in the game's folder and were kept; the older copies are left at [ {backup} ]");
            if (result.Failed.Count > 0)
                _logger.Error($"Couldn't restore {result.Failed.Count} OBB file(s). They are kept at [ {backup} ]; copy them to [ {ObbPath} ] or retry the patch.\n{string.Join("\n", result.Failed)}");
        }

        _logger.Info(moved > 0 ? $"Restored {moved} OBB file(s) ({FormatSize(bytes)})" : "No OBB files to restore");
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0.0} KB";

    /// <summary>
    /// After an in-place install, which leaves the data alone: puts back OBBs a failed earlier patch may have left in the backup.
    /// </summary>
    private async Task RestoreLeftoverObbs()
    {
        if (_data.Source == UnityApplicationFinder.Source.PackageManager)
            await RestoreAppData();
        else if (_data.Source == UnityApplicationFinder.Source.ADB)
        {
            Phase("Restoring app assets");
            await RestoreObbsOverAdb();
        }
    }

    private async Task RestoreAppData()
    {
        if (_data.Source == UnityApplicationFinder.Source.PackageManager)
        {
            if (new ObbBackup(_data.PackageName, _logger).HasBackup)
            {
                Phase("Restoring app assets");
                await new ObbBackup(_data.PackageName, _logger).PutBackAsync();
            }
            return;
        }

        if (_data.Source != UnityApplicationFinder.Source.ADB)
            return;

        Phase("Restoring app assets");

        // Restoring /sdcard/Android/data over ADB always ended in permission problems, so only OBBs are restored
        // automatically and the user is pointed at the data backup.
        await RestoreObbsOverAdb();

        string dataBackupPath = _dataBackupPath;
        if (!File.Exists(dataBackupPath))
            return;

        Phase("Restoring app data");
        _logger.Info("This can take a while for large games");

        string deviceDataPath = $"/sdcard/Android/data/{_data.PackageName}";
        try
        {
            await ADBManager.RestoreAppDataFromTar(dataBackupPath, _data.PackageName, _logger);
            await ADBManager.FixAppDataPermissions(deviceDataPath, _logger);
            _logger.Info("App data restored");
            _logger.Debug($"The backup is kept at [ {dataBackupPath} ]");
        }
        catch (Exception ex) when (ex is AdbException or IOException)
        {
            _logger.Error($"App data could not be restored automatically. The backup is kept at [ {dataBackupPath} ]", ex);

#if WINDOWS
            bool open = await PopupHelper.TwoAnswerQuestion("Lemon couldn't restore the app's data. Do you want to open the folder containing the backup now? It will not be deleted. The backup is a .tar file, which Windows and 7-Zip can open.", "Unable to Restore", "Yes", "No");
            if (open)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dataBackupPath}\"") { UseShellExecute = true });
#endif
        }
    }

    /// <summary>
    /// On-device (Android) OBB backup; see <see cref="ObbBackup"/> for why this works without ADB.
    /// </summary>
    private async Task BackupObbsOnDevice()
    {
        Phase("Backing up app assets");

        if (!ObbBackup.IsAccessible())
        {
            _logger.Warning("This device doesn't let the installer reach OBB files, so they can't be backed up. " +
                "If the game downloads extra data, it will need to download it again.");
            return;
        }

        if (!await new ObbBackup(_data.PackageName, _logger).MoveAsideAsync())
        {
            bool continueAnyway = await PopupHelper.TwoAnswerQuestion("The game's OBB files couldn't be backed up and would be deleted when the game is reinstalled. Continue anyway?", "Unable to Back Up OBBs", "Continue", "Stop");
            if (!continueAnyway)
                throw new PatchStepException("Stopped because the game's OBB files couldn't be backed up.");
            _logger.Warning("Continuing without an OBB backup at the user's request");
        }

        _logger.Warning("Save data in Android/data can't be backed up on this device without a PC and will be lost.");
    }

    /// <summary>
    /// After a failed (re)install: if the game is still installed (e.g. the uninstall was cancelled), give it its
    /// OBBs back now. Otherwise they stay in the backup and the next successful patch or restore puts them back.
    /// </summary>
    private async Task RecoverObbsAfterFailure()
    {
#if ANDROID
        if (_data.Source != UnityApplicationFinder.Source.PackageManager)
            return;

        ObbBackup obbs = new(_data.PackageName, _logger);
        if (!obbs.HasBackup)
            return;

        bool installed;
        try
        {
            Android.App.Application.Context.PackageManager!.GetPackageInfo(_data.PackageName, 0);
            installed = true;
        }
        catch (Android.Content.PM.PackageManager.NameNotFoundException)
        {
            installed = false;
        }

        if (installed)
            await obbs.PutBackAsync();
        else
            _logger.Warning($"The game's OBB files are kept at [ {obbs.BackupDirectory} ] and will be restored by the next successful patch or restore.");
#else
        if (_data.Source != UnityApplicationFinder.Source.ADB)
            return;

        try
        {
            if (await ADBManager.IsPackageInstalled(_data.PackageName))
                await RestoreObbsOverAdb();
            else if (await ADBManager.DirectoryHasFiles(AdbObbBackupPath))
                _logger.Warning($"The game's OBB files are kept at [ {AdbObbBackupPath} ] on the device and will be restored by the next successful patch or restore.");
        }
        catch (Exception ex) when (ex is AdbException or IOException)
        {
            _logger.Error($"Couldn't check the game's OBB backup. If the game is missing data, its OBBs may be at [ {AdbObbBackupPath} ] on the device.", ex);
        }
#endif
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger.Debug($"Could not delete [ {path} ]: {ex.Message}");
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch (Exception ex)
        {
            _logger.Debug($"Could not delete [ {path} ]: {ex.Message}");
        }
    }
}

/// <summary>
/// A failure with a message meant for the user; the inner exception goes to the log.
/// </summary>
public sealed class PatchStepException(string userMessage, Exception? inner = null) : Exception(userMessage, inner);
