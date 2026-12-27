using AssetRipper.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core;

/// <summary>
/// A place to download Unity dependencies from.
/// </summary>
/// <param name="Note">Logged as a warning if this source ends up being used, e.g. a possible final mismatch.</param>
public sealed record UnityDependencySource(string Url, string Description, string? Note = null);

/// <summary>
/// Picks where to download a Unity version's libunity.so from.
/// </summary>
/// <remarks>
/// unity.bepinex.dev keys files by version without the final suffix, so it hosts only one of e.g. 2022.3.62f1/f2/f3.
/// LemonLoader/UnityRuntimeArchive hosts the other finals (and versions BepInEx lacks) by full version, and lists
/// them in its index.json. Its workflow adds every final BepInEx doesn't host, so a version missing from the index
/// is the one BepInEx has.
/// </remarks>
public static class UnityDependencySources
{
    public const string ArchiveIndexUrl = "https://raw.githubusercontent.com/LemonLoader/UnityRuntimeArchive/main/index.json";
    public const string ArchiveUrlTemplate = "https://github.com/LemonLoader/UnityRuntimeArchive/releases/download/{0}/android-{1}.zip";

    private static readonly SemaphoreSlim _indexLock = new(1, 1);
    private static Dictionary<string, HashSet<string>>? _index;

    public static string GetArchiveUrl(UnityVersion version, string abi = "arm64-v8a") => string.Format(ArchiveUrlTemplate, version.ToString(), abi);

    /// <summary>
    /// Download sources to try in order.
    /// </summary>
    public static async Task<IReadOnlyList<UnityDependencySource>> ResolveAsync(HttpClient client, UnityVersion version, IPatchLogger logger,
        string abi = "arm64-v8a", CancellationToken cancellationToken = default)
    {
        string bepInExUrl = LemonDownloads.GetUnityDependencyUrl(version, abi);

        if (version.Type == UnityVersionType.China)
            return [new UnityDependencySource(bepInExUrl, "the LemonLoader China dependencies")];

        string bare = version.Type == UnityVersionType.Final ? version.ToStringWithoutType() : version.ToString();
        UnityDependencySource bepInEx = new(bepInExUrl, $"unity.bepinex.dev ({bare})");

        Dictionary<string, HashSet<string>>? index = await TryGetIndexAsync(client, logger, cancellationToken).ConfigureAwait(false);
        string full = version.ToString();
        string archiveDescription = $"UnityRuntimeArchive ({full})";

        if (index == null)
        {
            const string unverified = "Couldn't check UnityRuntimeArchive, so this libunity.so may be from a different final than the game's.";
            return
            [
                new UnityDependencySource(GetArchiveUrl(version, abi), archiveDescription),
                bepInEx with { Note = version.Type == UnityVersionType.Final ? unverified : null },
            ];
        }

        if (index.TryGetValue(full, out HashSet<string>? abis) && abis.Contains(abi))
        {
            return
            [
                new UnityDependencySource(GetArchiveUrl(version, abi), archiveDescription),
                bepInEx with { Note = $"UnityRuntimeArchive has {full}, but it couldn't be downloaded. unity.bepinex.dev's {bare} may be a different final." },
            ];
        }

        return [bepInEx];
    }

    /// <summary>
    /// Version → hosted ABIs, or null if the index can't be fetched. Cached once fetched; failures are retried next time.
    /// </summary>
    private static async Task<Dictionary<string, HashSet<string>>?> TryGetIndexAsync(HttpClient client, IPatchLogger logger, CancellationToken cancellationToken)
    {
        await _indexLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_index != null)
                return _index;

            string json = await client.GetStringAsync(ArchiveIndexUrl, cancellationToken).ConfigureAwait(false);
            _index = ParseIndex(json);
            logger.Debug($"UnityRuntimeArchive lists {_index.Count} versions");
            return _index;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.Warning($"Couldn't read the UnityRuntimeArchive index: {ex.Message}");
            return null;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    internal static Dictionary<string, HashSet<string>> ParseIndex(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        Dictionary<string, HashSet<string>> index = new(StringComparer.Ordinal);

        foreach (JsonProperty version in document.RootElement.GetProperty("versions").EnumerateObject())
        {
            HashSet<string> abis = version.Value.TryGetProperty("android", out JsonElement android) && android.ValueKind == JsonValueKind.Array
                ? android.EnumerateArray().Select(a => a.GetString() ?? "").ToHashSet(StringComparer.Ordinal)
                : [];
            index[version.Name] = abis;
        }

        return index;
    }

    /// <summary>
    /// Forgets the cached index (for tests, or a host that stays open for a long time).
    /// </summary>
    public static void ClearCache() => _index = null;
}
