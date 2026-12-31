using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Moves a game's OBB files out of the way while it is uninstalled and reinstalled, on the device itself.
/// </summary>
/// <remarks>
/// Uninstalling an app deletes Android/obb/&lt;package&gt;. Since Android 11 other apps can't normally reach that
/// directory, but apps allowed to install packages get the "installer" storage mount, which grants read/write access
/// to every app's Android/obb (so stores can place OBBs). LemonLoader already needs that permission to install the
/// patched game, so it can park the OBBs in its own folder and put them back afterwards.
/// Android/data gets no such exception, so save data there still can't be preserved without ADB.
/// </remarks>
public sealed class ObbBackup(string packageName, IPatchLogger logger)
{
    private readonly IPatchLogger _logger = logger;

    public string ObbDirectory { get; } = Path.Combine(ObbRoot, packageName);
    public string BackupDirectory { get; } = Path.Combine(AppPaths.BaseDirectory, "obb_backup", packageName);

    private static string ObbRoot
    {
        get
        {
#if ANDROID
            return Path.Combine(Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath, "Android", "obb");
#else
            return "/sdcard/Android/obb";
#endif
        }
    }

    public bool HasBackup => Directory.Exists(BackupDirectory) && Directory.EnumerateFiles(BackupDirectory, "*", SearchOption.AllDirectories).Any();

    /// <summary>
    /// Whether this process can actually read and write Android/obb (depends on Android version and on the
    /// install-unknown-apps permission having been granted before the app started).
    /// </summary>
    public static bool IsAccessible()
    {
        try
        {
            if (!Directory.Exists(ObbRoot))
                return false;
            Directory.GetFileSystemEntries(ObbRoot);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Moves the game's OBBs into the backup folder. Returns false only if OBBs exist but couldn't be moved.
    /// </summary>
    public async Task<bool> MoveAsideAsync()
    {
        if (!Directory.Exists(ObbDirectory) || !Directory.EnumerateFiles(ObbDirectory, "*", SearchOption.AllDirectories).Any())
        {
            _logger.Info(HasBackup ? "Game has no OBB files; an earlier OBB backup will be restored" : "Game has no OBB files");
            return true;
        }

        try
        {
            var (bytes, _) = await Task.Run(() => MoveTree(ObbDirectory, BackupDirectory));
            TryDeleteEmpty(ObbDirectory);
            _logger.Info($"Moved {FormatSize(bytes)} of OBB files aside");
            _logger.Debug($"OBB backup: [ {BackupDirectory} ]");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Couldn't move the game's OBB files aside", ex);
            return false;
        }
    }

    /// <summary>
    /// Moves backed-up OBBs back into the game's OBB directory. Files already there are kept (the game may have been
    /// updated or redownloaded since); their older copies stay in the backup.
    /// </summary>
    public async Task<bool> PutBackAsync()
    {
        if (!HasBackup)
            return true;

        try
        {
            var (bytes, skipped) = await Task.Run(() => MoveTree(BackupDirectory, ObbDirectory, keepExisting: true));
            TryDeleteEmpty(BackupDirectory);
            _logger.Info(bytes > 0 ? $"Restored {FormatSize(bytes)} of OBB files" : "No OBB files needed restoring");
            if (skipped > 0)
                _logger.Warning($"{skipped} OBB file(s) were already in the game's folder and were kept; the older copies are left at [ {BackupDirectory} ]");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error($"Couldn't restore the game's OBB files. They are kept at [ {BackupDirectory} ]; copy them to [ {ObbDirectory} ] with a file manager or retry the patch.", ex);
            return false;
        }
    }

    public void DeleteBackup() => Directory.Delete(BackupDirectory, true);

    public long BackupSize => HasBackup ? Directory.EnumerateFiles(BackupDirectory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    /// <summary>
    /// Packages with OBBs still parked in the backup folder, i.e. from a patch that never finished (the device died,
    /// the installer was killed).
    /// </summary>
    public static IReadOnlyList<string> LeftoverPackages()
    {
        string root = Path.Combine(AppPaths.BaseDirectory, "obb_backup");
        try
        {
            if (!Directory.Exists(root))
                return [];
            return Directory.EnumerateDirectories(root)
                .Where(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any())
                .Select(Path.GetFileName)
                .ToList()!;
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Couldn't look for leftover OBB backups: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// Moves every file under <paramref name="source"/> into <paramref name="destination"/>, keeping the layout.
    /// File.Move renames when possible and falls back to copy+delete across file systems.
    /// </summary>
    private static (long Bytes, int Skipped) MoveTree(string source, string destination, bool keepExisting = false)
    {
        long total = 0;
        int skipped = 0;
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToArray())
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            if (keepExisting && File.Exists(target))
            {
                skipped++;
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            total += new FileInfo(file).Length;
            File.Move(file, target, true);
        }

        return (total, skipped);
    }

    private static void TryDeleteEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(directory, true);
        }
        catch (Exception)
        {
            // Leaving an empty directory behind is harmless.
        }
    }

    public static string FormatSize(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0.0} KB";
}
