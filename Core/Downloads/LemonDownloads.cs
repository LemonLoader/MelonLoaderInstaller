using AssetRipper.Primitives;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Locations of everything the patcher downloads, plus helpers to fetch them. Shared by every host so the
/// app, a web front end and any tooling agree on where files come from.
/// </summary>
public static class LemonDownloads
{
    public const string MelonDataReleaseApi = "https://api.github.com/repos/LemonLoader/MelonLoader/releases/latest";

    /// <summary>
    /// Release asset names, preferred first. 0.7.5+ uses lemon_data: installers from before then download any latest
    /// melon_data, but can't patch it in correctly.
    /// </summary>
    public static readonly string[] MelonDataAssetPrefixes = ["lemon_data", "melon_data"];

    public const string UnityDependencyUrlTemplate = "https://unity.bepinex.dev/android/{0}/{1}.zip";
    public const string ChinaUnityDependencyUrlTemplate = "https://github.com/LemonLoader/MelonLoader.UnityDependencies.China/releases/download/{0}/libunity.so.{1}";

    public const string UserAgent = "MelonLoaderInstaller/2.0";

    private static readonly Lazy<HttpClient> _sharedClient = new(() => CreateClient());

    /// <summary>
    /// Default client used when a host does not provide one.
    /// </summary>
    public static HttpClient SharedClient => _sharedClient.Value;

    public static HttpClient CreateClient(HttpMessageHandler? handler = null)
    {
        HttpClient client = handler == null ? new HttpClient() : new HttpClient(handler);
        // GitHub's API rejects requests without a User-Agent. Browsers control this header themselves, so don't fail if it is refused.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        client.Timeout = TimeSpan.FromMinutes(10);
        return client;
    }

    public static string GetUnityDependencyUrl(UnityVersion version, string abi = "arm64-v8a")
    {
        string template = version.Type == UnityVersionType.China ? ChinaUnityDependencyUrlTemplate : UnityDependencyUrlTemplate;
        // BepIn's repo removes the final type from the version string but leaves the others; the China repo doesn't use them at all
        string versionString = version.Type == UnityVersionType.China || version.Type == UnityVersionType.Final ? version.ToStringWithoutType() : version.ToString();

        return string.Format(template, versionString, abi);
    }

    /// <summary>
    /// Looks up the download URL of the latest MelonLoader (Lemon) data package.
    /// </summary>
    public static async Task<(string Url, string ReleaseName)> GetLatestMelonDataAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        string releaseInfo = await client.GetStringAsync(MelonDataReleaseApi, cancellationToken).ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(releaseInfo);

        string releaseName = json.RootElement.TryGetProperty("tag_name", out JsonElement tag) ? tag.GetString() ?? "unknown" : "unknown";

        string url = FindMelonDataUrl(json.RootElement)
            ?? throw new InvalidOperationException($"The latest MelonLoader release ({releaseName}) has no {MelonDataAssetPrefixes[0]} asset.");

        return (url, releaseName);
    }

    /// <summary>
    /// Download URL of the data package in a GitHub release, or null if it has none.
    /// </summary>
    internal static string? FindMelonDataUrl(JsonElement release)
    {
        foreach (string prefix in MelonDataAssetPrefixes)
        {
            foreach (JsonElement asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString()?.StartsWith(prefix, StringComparison.Ordinal) == true)
                    return asset.GetProperty("browser_download_url").GetString();
            }
        }

        return null;
    }

    /// <summary>
    /// Downloads a MelonLoader data package to <paramref name="destinationPath"/>: <paramref name="build"/>
    /// (from <see cref="MelonDataCatalog"/>), or the latest release when it is null.
    /// </summary>
    public static async Task DownloadMelonDataAsync(HttpClient client, string destinationPath, IPatchLogger logger, MelonDataBuild? build = null, CancellationToken cancellationToken = default)
    {
        string url;
        if (build == null)
        {
            logger.Info("Looking up the latest MelonLoader release");
            (url, string release) = await GetLatestMelonDataAsync(client, cancellationToken).ConfigureAwait(false);
            logger.Info($"MelonLoader release: {release}");
        }
        else
        {
            url = build.DownloadUrl;
            logger.Info($"MelonLoader build: {build.DisplayName}");
        }

        await DownloadFileAsync(client, url, destinationPath, logger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Streams <paramref name="url"/> to <paramref name="destinationPath"/>, logging the size when done.
    /// </summary>
    public static async Task DownloadFileAsync(HttpClient client, string url, string destinationPath, IPatchLogger logger, CancellationToken cancellationToken = default)
    {
        logger.Debug($"Downloading [ {url} ]");

        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Download of {url} failed with HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);

        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (FileStream destination = File.Create(destinationPath))
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        logger.Debug($"Downloaded {new FileInfo(destinationPath).Length / 1024.0 / 1024.0:0.0} MB to [ {destinationPath} ]");
    }
}
