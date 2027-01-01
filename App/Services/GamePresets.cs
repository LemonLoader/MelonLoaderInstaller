using MelonLoader.Installer.Core;
using MelonLoader.Installer.Core.Mods;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// What the mod indexes say about patching a game.
/// </summary>
/// <param name="LemonVersion">See <see cref="ModGame.LemonVersion"/>.</param>
/// <param name="Warnings">See <see cref="ModGame.PatchWarnings"/>.</param>
/// <param name="Problem">Why an index couldn't be loaded; something may be missing then.</param>
public sealed record GamePreset(string? LemonVersion, IReadOnlyList<ModPluginConfig> Plugins, IReadOnlyList<string> Warnings, string? Problem)
{
    public static GamePreset None { get; } = new(null, [], [], null);
}

/// <summary>
/// Looks up patch presets and adds the plugins in them.
/// </summary>
public static class GamePresets
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<string, (DateTime Fetched, GamePreset Preset)> _cache = new();
    private static readonly Dictionary<string, Plugin[]> _added = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Never throws: <see cref="GamePreset.Problem"/> is set if an index can't be loaded.
    /// </summary>
    public static async Task<GamePreset> GetAsync(string packageName)
    {
        // Unknown when patching an APK file
        if (packageName.Length == 0)
            return GamePreset.None;

        string key = string.Join('\n', ModManager.Indexes.Prepend(packageName));
        if (_cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.Fetched < _lifetime)
            return cached.Preset;

        try
        {
            (ModGame game, IReadOnlyList<ModIndexResult> indexes) = await Task.Run(() => ModManager.LoadGameAsync(packageName)).WaitAsync(_timeout);
            GamePreset preset = new(game.LemonVersion, game.Plugins, game.PatchWarnings, indexes.FirstOrDefault(i => i.Problem != null)?.Problem);
            if (preset.Problem == null)
                _cache[key] = (DateTime.UtcNow, preset);
            return preset;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Couldn't load the patch presets of {packageName}", ex);
            return GamePreset.None with { Problem = ex.Message };
        }
    }

    public static bool IsAdded(ModPluginConfig config) => _added.TryGetValue(config.Repo, out Plugin[]? plugins) && plugins.Any(Plugin.Loaded.Contains);

    /// <summary>
    /// Downloads a plugin from its repository's latest release and adds it to the next patch. Call it on the UI thread.
    /// </summary>
    public static async Task<Plugin[]> AddPluginAsync(ModPluginConfig config)
    {
        (string path, string version) = await Task.Run(() => DownloadAsync(config));
        Plugin[] plugins = Plugin.LoadPlugin(path, AppLog.Logger)
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} from {config.Repo} isn't a plugin this installer can use.");
        _added[config.Repo] = plugins;
        AppLog.Info($"Added plugin(s) from {config.Repo} {version}: {string.Join(", ", plugins.Select(p => p.Name))}");
        return plugins;
    }

    private static async Task<(string Path, string Version)> DownloadAsync(ModPluginConfig config)
    {
        ModListing release = (await IModSource.Create(config.ToSource(), LemonDownloads.SharedClient).ListAsync())[0];
        string fileName = Path.GetFileName(release.FileName);
        if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{fileName} from {config.Repo} isn't a .dll.");

        // One folder per upload: a loaded assembly can't be overwritten, and loading the same path again gives the old one
        string upload = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{release.Download}|{release.Updated:O}")))[..16];
        string path = Path.Combine(AppPaths.PluginCacheDirectory, upload, fileName);
        if (!File.Exists(path))
        {
            await LemonDownloads.DownloadFileAsync(LemonDownloads.SharedClient, release.Download, path + ".tmp", AppLog.Logger);
            File.Move(path + ".tmp", path, true);
        }
        return (path, release.Version);
    }
}
