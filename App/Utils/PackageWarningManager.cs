using Newtonsoft.Json;

namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Per-package warnings maintained in the repository (package_warnings.json). Fetching them is best effort:
/// if GitHub can't be reached the last downloaded copy is used, and the app keeps working either way.
/// </summary>
public static class PackageWarningManager
{
    private const string WarningsUrl = "https://raw.githubusercontent.com/LemonLoader/MelonLoaderInstaller/main/package_warnings.json";

    public static Dictionary<string, string> AvailableWarnings { get; private set; } = [];

    private static Task? _retrieveTask;

    /// <summary>
    /// Starts (once) and returns the fetch.
    /// </summary>
    public static Task Retrieve() => _retrieveTask ??= RetrieveInternal();

    private static async Task RetrieveInternal()
    {
        try
        {
            string raw = await Core.LemonDownloads.SharedClient.GetStringAsync(WarningsUrl);
            AvailableWarnings = Parse(raw);

            try { await File.WriteAllTextAsync(AppPaths.PackageWarningsCache, raw); }
            catch (Exception ex) { AppLog.Warning($"Could not cache package warnings: {ex.Message}"); }

            return;
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not download package warnings, using the cached copy if there is one: {ex.Message}");
        }

        try
        {
            if (File.Exists(AppPaths.PackageWarningsCache))
                AvailableWarnings = Parse(await File.ReadAllTextAsync(AppPaths.PackageWarningsCache));
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not read cached package warnings: {ex.Message}");
        }
    }

    private static Dictionary<string, string> Parse(string raw) => JsonConvert.DeserializeObject<Dictionary<string, string>>(raw) ?? [];
}
