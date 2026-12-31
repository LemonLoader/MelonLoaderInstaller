using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Mods;

public enum ModSourceState
{
    Ok,
    /// <summary>The source couldn't be reached; an older copy is used.</summary>
    Outdated,
    Failed,
}

public sealed record ModSourceResult(ModSourceConfig Config, ModSourceContents Contents, ModSourceState State, string? Problem);

/// <summary>
/// Fetches the mod index and source contents, keeping copies in <paramref name="cacheDirectory"/> for when they can't be reached.
/// </summary>
/// <param name="location">URL or local folder with index.json.</param>
public sealed class ModIndexClient(HttpClient client, string cacheDirectory, string location, IPatchLogger? logger = null)
{
    public const string DefaultLocation = "https://lemonloader.github.io/ModIndex/";

    // The index is rebuilt every few hours. Past this its schedule has stopped, so sources are asked directly.
    private static readonly TimeSpan _publishedLifetime = TimeSpan.FromDays(2);
    private static readonly TimeSpan _liveLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Tidies up an address or folder the user entered.
    /// </summary>
    /// <returns>Null if it's neither an https address nor a folder that exists.</returns>
    public static string? ParseLocation(string? text)
    {
        text = text?.Trim().Trim('"') ?? "";
        if (text.EndsWith("/index.json", StringComparison.OrdinalIgnoreCase) || text.EndsWith("\\index.json", StringComparison.OrdinalIgnoreCase))
            text = text[..^"index.json".Length];
        if (Path.IsPathFullyQualified(text))
            return Directory.Exists(text) ? text : null;
        if (!text.Contains("://"))
            text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps && url.Host.Contains('.')
            ? url.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" : null;
    }

    /// <returns>How many games the index has. Throws if there is no index at the location.</returns>
    public async Task<int> CountGamesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return (await GetAsync("index.json", ModJson.Default.ModIndex, cancellationToken).ConfigureAwait(false)).Games.Count;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("There's no mod index there.", ex);
        }
    }

    /// <returns>The game's entry, or null if the index doesn't have it.</returns>
    public async Task<ModGame?> GetGameAsync(string packageName, CancellationToken cancellationToken = default)
    {
        ModIndex index = await GetAsync("index.json", ModJson.Default.ModIndex, cancellationToken).ConfigureAwait(false);
        ModIndexGame? game = index.Games.FirstOrDefault(g => g.Packages.Contains(packageName));
        return game == null ? null : await GetAsync(game.File, ModJson.Default.ModGame, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// What's in a source: from the index if it has that, otherwise from the source itself. Never throws for a source that fails.
    /// </summary>
    /// <param name="refresh">Ask the source even if it was asked recently.</param>
    public async Task<ModSourceResult> GetSourceAsync(ModSourceConfig config, ModSourceContents? published, bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (published != null && Age(published) < _publishedLifetime)
            return new(config, published, ModSourceState.Ok, null);

        string cachePath = CachePath($"{config.Type}|{config.Community}|{config.Repo}|{config.Asset}|{config.Prerelease}|{string.Join(',', config.IncludeCategories)}|{string.Join(',', config.ExcludeCategories)}");
        ModSourceContents? cached = ReadCache(cachePath, ModJson.Default.ModSourceContents);
        if (cached != null && !refresh && Age(cached) < _liveLifetime)
            return new(config, cached, ModSourceState.Ok, null);

        try
        {
            ModSourceContents contents = new()
            {
                Mods = await IModSource.Create(config, client).ListAsync(cancellationToken).ConfigureAwait(false),
                Fetched = DateTimeOffset.UtcNow,
            };
            WriteCache(cachePath, JsonSerializer.Serialize(contents, ModJson.Default.ModSourceContents));
            return new(config, contents, ModSourceState.Ok, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.Warning($"Mod source {config.DisplayName} failed: {ex.Message}");
            ModSourceContents? old = cached == null || published?.Fetched > cached.Fetched ? published : cached;
            return new(config, old ?? new(), old == null ? ModSourceState.Failed : ModSourceState.Outdated, ex.Message);
        }
    }

    private static TimeSpan Age(ModSourceContents contents) => DateTimeOffset.UtcNow - contents.Fetched;

    private async Task<T> GetAsync<T>(string file, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(location.TrimEnd('/') + "/", UriKind.Absolute, out Uri? root) || root.IsFile)
            return Parse(await File.ReadAllTextAsync(Path.Combine(location, file), cancellationToken).ConfigureAwait(false), type);

        Uri url = new(root, file);
        string cachePath = CachePath(url.AbsoluteUri), etagPath = cachePath + ".etag";
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            if (File.Exists(cachePath) && File.Exists(etagPath) && EntityTagHeaderValue.TryParse(await File.ReadAllTextAsync(etagPath, cancellationToken).ConfigureAwait(false), out EntityTagHeaderValue? etag))
                request.Headers.IfNoneMatch.Add(etag);

            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return Parse(await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false), type);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{url.Host} answered with HTTP {(int)response.StatusCode}.", null, response.StatusCode);

            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            T value = Parse(text, type);
            // The old tag goes first: it must never describe a newer or half-written copy
            if (File.Exists(etagPath))
                File.Delete(etagPath);
            if (WriteCache(cachePath, text) && response.Headers.ETag != null)
                WriteCache(etagPath, response.Headers.ETag.ToString());
            return value;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            T? cached = ReadCache(cachePath, type);
            if (cached == null)
                throw;
            logger?.Warning($"Couldn't get {url}, using the saved copy: {ex.Message}");
            return cached;
        }
    }

    private static T Parse<T>(string text, JsonTypeInfo<T> type) => JsonSerializer.Deserialize(text, type) ?? throw new InvalidDataException("The mod index is empty.");

    private string CachePath(string key) => Path.Combine(cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".json");

    private static T? ReadCache<T>(string path, JsonTypeInfo<T> type)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path), type) : default;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private bool WriteCache(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.Warning($"Couldn't save {path}: {ex.Message}");
            return false;
        }
    }
}
