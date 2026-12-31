using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// A place mods come from. To add one, implement this and add it to <see cref="Create"/>.
/// </summary>
public interface IModSource
{
    /// <summary>
    /// Everything in the source, with the latest version of each mod.
    /// </summary>
    Task<List<ModListing>> ListAsync(CancellationToken cancellationToken = default);

    /// <exception cref="NotSupportedException">This version of the installer doesn't know the source's type.</exception>
    static IModSource Create(ModSourceConfig config, HttpClient client) => config.Type switch
    {
        ModSourceConfig.Thunderstore => new ThunderstoreSource(config, client),
        ModSourceConfig.GitHub => new GitHubSource(config, client),
        _ => throw new NotSupportedException($"This installer doesn't support \"{config.Type}\" sources. There may be an update."),
    };
}

public sealed class ThunderstoreSource(ModSourceConfig config, HttpClient client) : IModSource
{
    public async Task<List<ModListing>> ListAsync(CancellationToken cancellationToken = default)
    {
        string community = Uri.EscapeDataString(config.Community ?? throw new InvalidDataException($"Source \"{config.Id}\" has no community."));
        using HttpResponseMessage response = await client.GetAsync($"https://thunderstore.io/c/{community}/api/v1/package/", HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Thunderstore has no mod list for \"{config.Community}\" (HTTP {(int)response.StatusCode}).", null, response.StatusCode);

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return json.RootElement.EnumerateArray().Select(Parse).OfType<ModListing>().ToList();
    }

    private ModListing? Parse(JsonElement package)
    {
        // Newest first
        JsonElement version = package.GetProperty("versions").EnumerateArray().FirstOrDefault(v => v.GetProperty("is_active").GetBoolean());
        if (version.ValueKind != JsonValueKind.Object)
            return null;

        List<string> categories = Strings(package.GetProperty("categories"));
        string key = package.GetProperty("full_name").GetString()!;

        return new ModListing
        {
            Key = key,
            Name = package.GetProperty("name").GetString()!.Replace('_', ' '),
            Author = package.GetProperty("owner").GetString()!,
            Description = version.GetProperty("description").GetString(),
            Icon = version.GetProperty("icon").GetString(),
            Page = package.GetProperty("package_url").GetString(),
            Version = version.GetProperty("version_number").GetString()!,
            Download = version.GetProperty("download_url").GetString()!,
            FileName = key + ".zip",
            Size = version.GetProperty("file_size").GetInt64(),
            Downloads = package.GetProperty("versions").EnumerateArray().Sum(v => v.GetProperty("downloads").GetInt64()),
            Updated = version.GetProperty("date_created").GetDateTimeOffset(),
            // "Author-Name-1.2.3": the version is dropped, the latest is always used
            Dependencies = Strings(version.GetProperty("dependencies")).Select(WithoutVersion).Where(d => d.Length > 0).ToList(),
            Unlisted = package.GetProperty("is_deprecated").GetBoolean()
                || package.GetProperty("has_nsfw_content").GetBoolean()
                || categories.Any(c => config.ExcludeCategories.Contains(c, StringComparer.OrdinalIgnoreCase))
                || config.IncludeCategories.Count > 0 && !categories.Any(c => config.IncludeCategories.Contains(c, StringComparer.OrdinalIgnoreCase)),
        };
    }

    /// <summary>"Author-Name-1.2.3" to "Author-Name".</summary>
    internal static string WithoutVersion(string dependency) => dependency[..Math.Max(dependency.LastIndexOf('-'), 0)];

    private static List<string> Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToList();
}

/// <summary>
/// One mod from a repository's latest release.
/// </summary>
public sealed partial class GitHubSource(ModSourceConfig config, HttpClient client) : IModSource
{
    public async Task<List<ModListing>> ListAsync(CancellationToken cancellationToken = default)
    {
        string repo = ParseRepo(config.Repo) ?? throw new InvalidDataException($"Source \"{config.Id}\" has no valid GitHub repository.");
        string api = $"https://api.github.com/repos/{repo}";

        using JsonDocument releases = await GetAsync(config.Prerelease ? $"{api}/releases?per_page=10" : $"{api}/releases/latest", repo, cancellationToken).ConfigureAwait(false);
        JsonElement release = config.Prerelease
            ? releases.RootElement.EnumerateArray().FirstOrDefault(r => !r.GetProperty("draft").GetBoolean())
            : releases.RootElement;
        if (release.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{repo} has no releases.");

        JsonElement asset = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => IsWanted(a.GetProperty("name").GetString()!));
        if (asset.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"The latest release of {repo} has no {(config.Asset == null ? ".zip or .dll file" : $"file matching {config.Asset}")}.");

        string? description = null;
        try
        {
            using JsonDocument info = await GetAsync(api, repo, cancellationToken).ConfigureAwait(false);
            description = info.RootElement.GetProperty("description").GetString();
        }
        catch (HttpRequestException)
        {
            // Only the description is lost
        }

        return
        [
            new ModListing
            {
                Key = repo,
                Name = config.Name ?? repo[(repo.IndexOf('/') + 1)..],
                Author = repo[..repo.IndexOf('/')],
                Description = description,
                Page = $"https://github.com/{repo}",
                Version = release.GetProperty("tag_name").GetString()!,
                Download = asset.GetProperty("browser_download_url").GetString()!,
                FileName = asset.GetProperty("name").GetString()!,
                Size = asset.GetProperty("size").GetInt64(),
                Downloads = asset.GetProperty("download_count").GetInt64(),
                Updated = asset.GetProperty("updated_at").GetDateTimeOffset(),
            },
        ];
    }

    /// <returns>"owner/repo" from that or a GitHub URL, or null if it's neither.</returns>
    public static string? ParseRepo(string? text)
    {
        Match match = RepoRegex().Match(text?.Trim() ?? "");
        return match.Success ? $"{match.Groups[1].Value}/{match.Groups[2].Value}" : null;
    }

    private bool IsWanted(string name) => config.Asset != null
        ? Regex.IsMatch(name, config.Asset, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))
        : name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    private async Task<JsonDocument> GetAsync(string url, string repo, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string problem = response.StatusCode switch
            {
                HttpStatusCode.NotFound => $"{repo} doesn't exist or has no releases.",
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub's request limit is reached, try again in an hour.",
                _ => $"GitHub answered with HTTP {(int)response.StatusCode} for {repo}.",
            };
            throw new HttpRequestException(problem, null, response.StatusCode);
        }

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?(?:github\.com/)?([A-Za-z0-9-]+)/([A-Za-z0-9._-]+?)(?:\.git)?(?:/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex RepoRegex();
}
