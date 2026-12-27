using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core;

public enum MelonDataKind
{
    Release,
    /// <summary>A GitHub Actions build (artifact) of the MelonLoader repo.</summary>
    Nightly,
}

/// <summary>
/// A downloadable melon_data package.
/// </summary>
/// <param name="Name">Release tag, or the branch for nightlies.</param>
/// <param name="Detail">Extra description: prerelease, or commit and configuration for nightlies.</param>
public sealed record MelonDataBuild(MelonDataKind Kind, string Name, string Detail, DateTimeOffset Date, string DownloadUrl, int Id = -1)
{
    public string DisplayName => Kind == MelonDataKind.Release
        ? $"{Name}{(Detail.Length > 0 ? $" ({Detail})" : "")}"
        : $"Nightly {Id}: {Name} {Detail})";
}

/// <summary>
/// Lists the MelonLoader (Lemon) builds that can be patched in: GitHub releases and recent workflow artifacts.
/// </summary>
/// <remarks>
/// GitHub only lets signed-in users download artifacts, even from public repos, so nightlies are downloaded
/// through nightly.link, which serves public artifacts without a login. Artifacts from pull requests made in forks
/// are skipped: they contain code that wasn't reviewed by the MelonLoader maintainers.
/// </remarks>
public static class MelonDataCatalog
{
    public const string Owner = "LemonLoader";
    public const string Repository = "MelonLoader";
    public const string ArtifactPrefix = "melon_data";

    private const string Api = $"https://api.github.com/repos/{Owner}/{Repository}";

    public static string NightlyDownloadUrl(long runId, string artifactName) =>
        $"https://nightly.link/{Owner}/{Repository}/actions/runs/{runId}/{artifactName}.zip";

    /// <summary>
    /// Releases that have a melon_data asset, newest first.
    /// </summary>
    public static async Task<IReadOnlyList<MelonDataBuild>> GetReleasesAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        string json = await client.GetStringAsync($"{Api}/releases?per_page=30", cancellationToken).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(json);

        List<MelonDataBuild> builds = [];
        foreach (JsonElement release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean())
                continue;

            JsonElement asset = release.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString()?.StartsWith(LemonDownloads.MelonDataAssetPrefix, StringComparison.Ordinal) == true);
            if (asset.ValueKind == JsonValueKind.Undefined)
                continue;

            builds.Add(new MelonDataBuild(
                MelonDataKind.Release,
                release.GetProperty("tag_name").GetString() ?? "unknown",
                release.GetProperty("prerelease").GetBoolean() ? "prerelease" : "",
                release.TryGetProperty("published_at", out JsonElement date) && date.ValueKind == JsonValueKind.String ? date.GetDateTimeOffset() : default,
                asset.GetProperty("browser_download_url").GetString()!));
        }

        return builds;
    }

    /// <summary>
    /// Unexpired melon_data artifacts built from the MelonLoader repo itself, newest first.
    /// </summary>
    public static async Task<IReadOnlyList<MelonDataBuild>> GetNightliesAsync(HttpClient client, int max = 20, CancellationToken cancellationToken = default)
    {
        string json = await client.GetStringAsync($"{Api}/actions/artifacts?per_page=100", cancellationToken).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(json);

        List<MelonDataBuild> builds = [];
        foreach (JsonElement artifact in document.RootElement.GetProperty("artifacts").EnumerateArray())
        {
            string name = artifact.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith(ArtifactPrefix, StringComparison.Ordinal) || artifact.GetProperty("expired").GetBoolean())
                continue;

            if (!artifact.TryGetProperty("workflow_run", out JsonElement run) || run.ValueKind != JsonValueKind.Object)
                continue;

            if (run.GetProperty("head_repository_id").GetInt64() != run.GetProperty("repository_id").GetInt64())
                continue;

            string sha = run.GetProperty("head_sha").GetString() ?? "";
            string configuration = name.Length > ArtifactPrefix.Length ? name[ArtifactPrefix.Length..].TrimStart('_') : "";

            builds.Add(new MelonDataBuild(
                MelonDataKind.Nightly,
                run.GetProperty("head_branch").GetString() ?? "unknown",
                sha[..Math.Min(7, sha.Length)] + (configuration.Length > 0 ? $" {configuration}" : ""),
                artifact.GetProperty("created_at").GetDateTimeOffset(),
                NightlyDownloadUrl(run.GetProperty("id").GetInt64(), name),
                (int)artifact.GetProperty("id").GetInt64()));
        }

        return builds.OrderByDescending(b => b.Date).Take(max).ToList();
    }
}
