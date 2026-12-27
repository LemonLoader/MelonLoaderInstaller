namespace MelonLoader.Installer.App.Services;

/// <summary>
/// On the device: offers to put back OBBs that a patch parked in the backup folder but never restored, because the
/// patch was interrupted (the device died, the installer was killed).
/// </summary>
public static class LeftoverObbRecovery
{
    private static bool _checked;

    public static bool IsRunning { get; private set; }

    public static async Task CheckOnceAsync()
    {
#if ANDROID
        if (_checked || PatchCoordinator.IsBusy)
            return;
        _checked = true;

        IReadOnlyList<string> packages = ObbBackup.LeftoverPackages();
        if (packages.Count == 0)
            return;

        AppLog.Info($"Leftover OBB backups found for: {string.Join(", ", packages)}");
        if (!ObbBackup.IsAccessible())
        {
            AppLog.Warning("Can't reach Android/obb yet (install permission missing or restart needed); leftover OBBs will be offered on a later start");
            _checked = false;
            return;
        }

        List<string> notInstalled = [];
        foreach (string package in packages)
        {
            ObbBackup backup = new(package, AppLog.Logger);
            string? name = GetAppName(package);
            if (name == null)
            {
                notInstalled.Add(package);
                continue;
            }

            // An action sheet cuts its title off after two lines, so the explanation goes in a normal dialog
            string size = ObbBackup.FormatSize(backup.BackupSize);
            if (await PopupHelper.TwoAnswerQuestion(
                $"{size} of OBB files (downloaded game data) for {name} were left behind by a patch that didn't finish. Put them back into the game's folder now? Files already in the game's folder are kept.",
                "Leftover OBB Files", "Put them back", "Other options"))
            {
                await PutBack(backup, name);
            }
            else if (await PopupHelper.Choose($"OBB backup for {name} ({size})", ["Delete them"], "Not now") == 0
                && await PopupHelper.TwoAnswerQuestion($"Delete {ObbBackup.FormatSize(backup.BackupSize)} of OBB files for {name}? The game may need to download them again.", "Delete OBB Backup", "Delete", "Keep"))
            {
                backup.DeleteBackup();
                AppLog.Info($"Deleted the leftover OBB backup for {package}");
            }
        }

        if (notInstalled.Count > 0)
        {
            await PopupHelper.Alert(
                $"LemonLoader is keeping OBB files (downloaded game data) for {string.Join(", ", notInstalled)}, which isn't installed right now. They'll be put back when you patch or restore it. They are in {Path.Combine(AppPaths.BaseDirectory, "obb_backup")}.",
                "OBB Backup Kept");
        }
#else
        await Task.CompletedTask;
#endif
    }

#if ANDROID
    private static async Task PutBack(ObbBackup backup, string name)
    {
        IsRunning = true;
        try
        {
            await PopupHelper.Toast($"Putting back the OBB files for {name}...");
            bool ok = await backup.PutBackAsync();

            string message = !ok ? $"Some OBB files couldn't be put back. They are kept in {backup.BackupDirectory}; see the log."
                : backup.HasBackup ? $"Done. Some files were already in the game's folder and were kept; the older copies are still in {backup.BackupDirectory}."
                : "Done. The OBB files are back in the game's folder.";
            await PopupHelper.Alert(message, "OBB Restore");
        }
        finally
        {
            IsRunning = false;
        }
    }

    private static string? GetAppName(string package)
    {
        try
        {
            var pm = Android.App.Application.Context.PackageManager!;
            var info = pm.GetApplicationInfo(package, 0);
            return pm.GetApplicationLabel(info)?.ToString() ?? package;
        }
        catch (Android.Content.PM.PackageManager.NameNotFoundException)
        {
            return null;
        }
    }
#endif
}
