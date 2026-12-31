namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Every directory the installer reads or writes, in one place.
/// </summary>
public static class AppPaths
{
    public const string FolderName = "MelonLoader.Installer.App";

    /// <summary>
    /// Working directory for patching and logs. On Android this is in shared storage (needs all files access)
    /// because Meta blocks the package manager from reading app-specific data directories, and because it lets users
    /// find patched APKs and logs with a file manager.
    /// </summary>
    public static string BaseDirectory
    {
        get
        {
#if ANDROID
            return Path.Combine(Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath, FolderName);
#else
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);
#endif
        }
    }

    /// <summary>
    /// Where log files go. Falls back to app-private storage when the shared directory can't be written
    /// (for example before storage access has been granted) so logging never fails.
    /// </summary>
    public static string LogsDirectory
    {
        get
        {
            string shared = Path.Combine(BaseDirectory, "Logs");
            try
            {
                Directory.CreateDirectory(shared);
                return shared;
            }
            catch (Exception)
            {
                string fallback = Path.Combine(FileSystem.Current.AppDataDirectory, "Logs");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }
    }

    public static string PatchTempDirectory(string id) => Path.Combine(BaseDirectory, "patch_temp", id);

    /// <summary>
    /// Backups of original APKs, used by "Restore Unpatched APK".
    /// </summary>
    public static string BackupsDirectory
    {
        get
        {
#if ANDROID
            // App-specific external storage; kept here so backups made by older versions are still found.
            return Path.Combine(Platform.CurrentActivity?.GetExternalFilesDir(null)?.AbsolutePath ?? FileSystem.Current.AppDataDirectory, "AppBackups");
#else
            return Path.Combine(BaseDirectory, "AppBackups");
#endif
        }
    }

    public static string BackupDirectoryFor(string packageName) => Path.Combine(BackupsDirectory, packageName);

    /// <summary>
    /// Copies of the mod index and mod lists, used when they can't be reached.
    /// </summary>
    public static string ModCacheDirectory => Path.Combine(FileSystem.Current.CacheDirectory, "mod_index");

    public static string ModTempDirectory => Path.Combine(FileSystem.Current.CacheDirectory, "mod_downloads");

    /// <summary>
    /// Plugins downloaded from the repositories in the mod index.
    /// </summary>
    public static string PluginCacheDirectory => Path.Combine(FileSystem.Current.CacheDirectory, "plugins");

    /// <summary>
    /// Mod sources the user added, one file per game.
    /// </summary>
    public static string UserModSourcesFor(string packageName) =>
        Path.Combine(FileSystem.Current.AppDataDirectory, "mod_sources", string.Concat(packageName.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_')) + ".json");

    /// <summary>
    /// Cached copy of the remote package warnings, used when GitHub can't be reached.
    /// </summary>
    public static string PackageWarningsCache => Path.Combine(FileSystem.Current.AppDataDirectory, "package_warnings.json");
}
