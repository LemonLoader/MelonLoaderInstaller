using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// The key each game was last signed with, so patching it again can install as an update and keep its data.
/// </summary>
/// <remarks>
/// Kept in the installer's private app data, not shared storage: anyone with a game's key could sign an update that
/// takes over the patched game's data. The keys are lost if the installer is uninstalled; the next patch then makes a
/// new key and reinstalls the game, as before.
/// </remarks>
public static class SigningKeyStore
{
    private static string Directory => Path.Combine(FileSystem.Current.AppDataDirectory, "signing_keys");

    private static string PathFor(string packageName)
    {
        // Package names from a picked APK file are untrusted; keep them from escaping the directory.
        if (!System.Text.RegularExpressions.Regex.IsMatch(packageName, @"^[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*$"))
            throw new ArgumentException($"Not a valid package name: {packageName}");
        return Path.Combine(Directory, packageName + ".pem");
    }

    public static SigningKey? Load(string packageName)
    {
        string path;
        try
        {
            path = PathFor(packageName);
        }
        catch (ArgumentException ex)
        {
            AppLog.Warning(ex.Message);
            return null;
        }

        if (!File.Exists(path))
            return null;

        try
        {
            return SigningKey.FromPem(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Error($"Stored signing key for {packageName} is unreadable, a new one will be made", ex);
            return null;
        }
    }

    public static void Save(string packageName, SigningKey key)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string path = PathFor(packageName);
        string temp = path + ".tmp";
        File.WriteAllText(temp, key.Pem);
        File.Move(temp, path, true);
    }
}
