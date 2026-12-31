using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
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
/// <param name="RunNumber">Nightlies: the workflow run's number, as shown on GitHub. Null if unknown.</param>
public sealed record MelonDataBuild(MelonDataKind Kind, string Name, string Detail, DateTimeOffset Date, string DownloadUrl, int? RunNumber = null)
{
    public string DisplayName => Kind == MelonDataKind.Release
        ? $"{Name}{(Detail.Length > 0 ? $" ({Detail})" : "")}"
        : $"Nightly{(RunNumber == null ? "" : $" #{RunNumber}")}: {Name} ({Detail})";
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

    private const string NightlyVersion = "nightly";

    // Each page is a request, and GitHub only allows 60 an hour
    private const int MaxRunPages = 5;

    private const string Api = $"https://api.github.com/repos/{Owner}/{Repository}";

    public static string NightlyDownloadUrl(long runId, string artifactName) =>
        $"https://nightly.link/{Owner}/{Repository}/actions/runs/{runId}/{artifactName}.zip";

    /// <summary>
    /// Releases that have a lemon_data or melon_data asset, newest first.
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

            if (ParseRelease(release) is MelonDataBuild build)
                builds.Add(build);
        }

        return builds;
    }

    private static MelonDataBuild? ParseRelease(JsonElement release)
    {
        string? url = LemonDownloads.FindMelonDataUrl(release);
        return url == null ? null : new MelonDataBuild(
            MelonDataKind.Release,
            release.GetProperty("tag_name").GetString() ?? "unknown",
            release.GetProperty("prerelease").GetBoolean() ? "prerelease" : "",
            release.TryGetProperty("published_at", out JsonElement date) && date.ValueKind == JsonValueKind.String ? date.GetDateTimeOffset() : default,
            url);
    }

    /// <summary>
    /// Finds the build for a version set in the mod index: a release tag, "nightly" for the newest nightly,
    /// "nightly:branch" for the newest one of a branch, or "nightly:#12" or "nightly:ad14b70" for the one of a workflow
    /// run or commit.
    /// </summary>
    /// <exception cref="InvalidDataException">There is no such build.</exception>
    public static async Task<MelonDataBuild> FindAsync(HttpClient client, string version, CancellationToken cancellationToken = default)
    {
        if (IsNightly(version, out string? branch))
        {
            if (branch != null && IsPinned(branch))
                return await FindPinnedNightlyAsync(client, branch, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<MelonDataBuild> nightlies = await GetNightliesAsync(client, max: 100, cancellationToken).ConfigureAwait(false);
            return nightlies.FirstOrDefault(b => branch == null || b.Name == branch)
                ?? throw new InvalidDataException($"There are no nightly builds{(branch == null ? "" : $" of {branch}")} right now.");
        }

        string json;
        try
        {
            json = await client.GetStringAsync($"{Api}/releases/tags/{Uri.EscapeDataString(version)}", cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidDataException($"There is no release {version}.", ex);
        }

        using JsonDocument document = JsonDocument.Parse(json);
        return ParseRelease(document.RootElement)
            ?? throw new InvalidDataException($"Release {version} has no {LemonDownloads.MelonDataAssetPrefixes[0]} asset.");
    }

    /// <summary>A version for <see cref="FindAsync"/>, as shown to the user.</summary>
    public static string Describe(string version) =>
        !IsNightly(version, out string? target) ? version
        : target == null ? "Latest nightly"
        : !IsPinned(target) ? $"Latest nightly of {target}"
        : target[0] == '#' ? $"Nightly {target}" : $"Nightly {target[..7]}";

    // A run ("#12") or a commit; anything else is a branch
    private static bool IsPinned(string target) =>
        target.StartsWith('#') || target.Length is >= 7 and <= 40 && target.All(char.IsAsciiHexDigit);

    private static bool IsNightly(string version, out string? target)
    {
        target = version.StartsWith(NightlyVersion + ":", StringComparison.Ordinal) ? version[(NightlyVersion.Length + 1)..] : null;
        return target != null || version == NightlyVersion;
    }

    /// <summary>
    /// Unexpired melon_data artifacts built from the MelonLoader repo itself, newest first.
    /// </summary>
    public static async Task<IReadOnlyList<MelonDataBuild>> GetNightliesAsync(HttpClient client, int max = 20, CancellationToken cancellationToken = default)
    {
        Task<string> artifactsJson = client.GetStringAsync($"{Api}/actions/artifacts?per_page=100", cancellationToken);
        Task<string> runsJson = client.GetStringAsync($"{Api}/actions/runs?per_page=100", cancellationToken);
        await Task.WhenAll(artifactsJson, runsJson).ConfigureAwait(false);
        using JsonDocument artifacts = JsonDocument.Parse(await artifactsJson.ConfigureAwait(false));
        using JsonDocument runs = JsonDocument.Parse(await runsJson.ConfigureAwait(false));

        // Artifacts don't say their run's number
        Dictionary<long, int> numbers = runs.RootElement.GetProperty("workflow_runs").EnumerateArray()
            .ToDictionary(r => r.GetProperty("id").GetInt64(), r => r.GetProperty("run_number").GetInt32());

        return artifacts.RootElement.GetProperty("artifacts").EnumerateArray()
            .Select(a => ParseNightly(a, numbers))
            .OfType<MelonDataBuild>()
            .OrderByDescending(b => b.Date)
            .Take(max)
            .ToList();
    }

    /// <summary>
    /// The nightly of one workflow run, given as "#number" (or "#id", as in the run's address) or a commit.
    /// </summary>
    private static async Task<MelonDataBuild> FindPinnedNightlyAsync(HttpClient client, string target, CancellationToken cancellationToken)
    {
        bool runExists = false;
        for (int page = 1; page <= MaxRunPages; page++)
        {
            string json = await client.GetStringAsync($"{Api}/actions/runs?per_page=100&page={page}", cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement runs = document.RootElement.GetProperty("workflow_runs");

            foreach (JsonElement run in runs.EnumerateArray())
            {
                long id = run.GetProperty("id").GetInt64();
                int number = run.GetProperty("run_number").GetInt32();
                bool matches = target[0] == '#'
                    ? target[1..] == number.ToString(CultureInfo.InvariantCulture) || target[1..] == id.ToString(CultureInfo.InvariantCulture)
                    : run.GetProperty("head_sha").GetString()?.StartsWith(target, StringComparison.OrdinalIgnoreCase) == true;
                if (!matches)
                    continue;

                // Other workflows have runs with the same number or commit, but no melon_data
                runExists = true;
                string artifactsJson = await client.GetStringAsync($"{Api}/actions/runs/{id}/artifacts?per_page=100", cancellationToken).ConfigureAwait(false);
                using JsonDocument artifacts = JsonDocument.Parse(artifactsJson);
                Dictionary<long, int> numbers = new() { [id] = number };
                MelonDataBuild? build = artifacts.RootElement.GetProperty("artifacts").EnumerateArray().Select(a => ParseNightly(a, numbers)).FirstOrDefault(b => b != null);
                if (build != null)
                    return build;
            }

            if (runs.GetArrayLength() < 100)
                break;
        }

        throw new InvalidDataException(runExists
            ? $"Nightly {target} can't be downloaded: it failed to build, or GitHub deleted it because it's too old."
            : $"There is no nightly {target}.");
    }

    /// <returns>Null if it isn't melon_data, is expired or was built from a fork.</returns>
    private static MelonDataBuild? ParseNightly(JsonElement artifact, IReadOnlyDictionary<long, int> runNumbers)
    {
        string name = artifact.GetProperty("name").GetString() ?? "";
        if (!name.StartsWith(ArtifactPrefix, StringComparison.Ordinal) || artifact.GetProperty("expired").GetBoolean())
            return null;

        if (!artifact.TryGetProperty("workflow_run", out JsonElement run) || run.ValueKind != JsonValueKind.Object)
            return null;

        if (run.GetProperty("head_repository_id").GetInt64() != run.GetProperty("repository_id").GetInt64())
            return null;

        long runId = run.GetProperty("id").GetInt64();
        string sha = run.GetProperty("head_sha").GetString() ?? "";
        string configuration = name.Length > ArtifactPrefix.Length ? name[ArtifactPrefix.Length..].TrimStart('_') : "";

        return new MelonDataBuild(
            MelonDataKind.Nightly,
            run.GetProperty("head_branch").GetString() ?? "unknown",
            sha[..Math.Min(7, sha.Length)] + (configuration.Length > 0 ? $" {configuration}" : ""),
            artifact.GetProperty("created_at").GetDateTimeOffset(),
            NightlyDownloadUrl(runId, name),
            runNumbers.TryGetValue(runId, out int number) ? number : null);
    }
}
