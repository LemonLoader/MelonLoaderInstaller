using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// The index's table of contents: which file describes which game.
/// </summary>
public sealed class ModIndex
{
    public List<ModIndexGame> Games { get; set; } = [];
}

public sealed class ModIndexGame
{
    public string Name { get; set; } = "";
    public List<string> Packages { get; set; } = [];

    /// <summary>Path of the game's file, relative to index.json.</summary>
    public string File { get; set; } = "";
}

/// <summary>
/// Everything the index knows about one game. The published file also has <see cref="Cache"/>, filled in by the index's build.
/// </summary>
public sealed class ModGame
{
    public string Name { get; set; } = "";
    public List<string> Packages { get; set; } = [];
    public List<ModSourceConfig> Sources { get; set; } = [];

    /// <summary>
    /// The LemonLoader version to patch in: a release tag, "nightly", or "nightly:" and a branch, #run or commit. Null for the latest release.
    /// See <see cref="MelonDataCatalog.FindAsync"/>.
    /// </summary>
    public string? LemonVersion { get; set; }

    /// <summary>Shown when the game is selected for patching.</summary>
    public List<string> PatchWarnings { get; set; } = [];

    /// <summary>Installer plugins (custom patches) to offer when patching the game.</summary>
    public List<ModPluginConfig> Plugins { get; set; } = [];

    /// <summary>Dependency keys that aren't mods to install, such as MelonLoader itself.</summary>
    public List<string> IgnoreDependencies { get; set; } = [];

    /// <summary>Overrides by mod ID ("sourceId:key").</summary>
    public Dictionary<string, ModOverride> Mods { get; set; } = [];

    /// <summary>What each source contained when the index was last built, by source ID.</summary>
    public Dictionary<string, ModSourceContents> Cache { get; set; } = [];

    /// <summary>
    /// Combines what several indexes say about a game. Where they disagree the first one wins; warnings and
    /// dependencies add up. A source more than one of them has is only used once.
    /// </summary>
    /// <param name="games">The game in each index, with the index's location.</param>
    public static ModGame Merge(IReadOnlyList<(string Index, ModGame Game)> games)
    {
        ModGame merged = new() { Name = games.Select(g => g.Game.Name).FirstOrDefault(n => n.Length > 0) ?? "" };
        foreach ((string index, ModGame game) in games)
        {
            // Installed mods are remembered by source ID, so two different sources can't share one
            Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
            List<ModSourceConfig> added = [];
            foreach (ModSourceConfig source in game.Sources)
            {
                if (merged.Sources.FirstOrDefault(s => s.IsSameAs(source)) is ModSourceConfig existing)
                {
                    ids[source.Id] = existing.Id;
                    continue;
                }
                ids[source.Id] = merged.Sources.Any(s => s.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase))
                    ? $"{source.Id}@{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(index)))[..8]}"
                    : source.Id;
                added.Add(source.WithId(ids[source.Id]));
            }
            merged.Sources.AddRange(added);

            string NewId(string id)
            {
                int colon = id.IndexOf(':');
                return colon > 0 && ids.TryGetValue(id[..colon], out string? source) ? source + id[colon..] : id;
            }

            merged.LemonVersion ??= game.LemonVersion;
            merged.PatchWarnings = merged.PatchWarnings.Union(game.PatchWarnings).ToList();
            merged.Plugins.AddRange(game.Plugins.Where(p => !merged.Plugins.Any(m => m.Repo.Equals(p.Repo, StringComparison.OrdinalIgnoreCase))));
            merged.Packages = merged.Packages.Union(game.Packages).ToList();
            merged.IgnoreDependencies = merged.IgnoreDependencies.Union(game.IgnoreDependencies, StringComparer.OrdinalIgnoreCase).ToList();
            foreach ((string source, ModSourceContents contents) in game.Cache)
                merged.Cache.TryAdd(ids.GetValueOrDefault(source, source), contents);

            foreach ((string id, ModOverride info) in game.Mods)
            {
                ModOverride first = merged.Mods.GetValueOrDefault(NewId(id)) ?? new();
                merged.Mods[NewId(id)] = new()
                {
                    Featured = first.Featured || info.Featured,
                    Hidden = first.Hidden || info.Hidden,
                    DependsOn = first.DependsOn.Union(info.DependsOn.Select(NewId), StringComparer.OrdinalIgnoreCase).ToList(),
                    ReplacedBy = first.ReplacedBy ?? (info.ReplacedBy == null ? null : NewId(info.ReplacedBy)),
                    Warnings = [.. first.Warnings, .. info.Warnings.Where(w => first.Warnings.All(f => f.Text != w.Text))],
                    Name = first.Name ?? info.Name,
                    Description = first.Description ?? info.Description,
                    Icon = first.Icon ?? info.Icon,
                    Root = first.Root ?? info.Root,
                };
            }
        }
        return merged;
    }
}

public sealed class ModSourceConfig
{
    public const string Thunderstore = "thunderstore";
    public const string GitHub = "github";

    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Name { get; set; }

    /// <summary>Thunderstore: community slug, as in thunderstore.io/c/[community].</summary>
    public string? Community { get; set; }

    /// <summary>Thunderstore: only list packages with one of these categories.</summary>
    public List<string> IncludeCategories { get; set; } = [];
    public List<string> ExcludeCategories { get; set; } = [];

    /// <summary>GitHub: "owner/repo".</summary>
    public string? Repo { get; set; }

    /// <summary>GitHub: regex for the release asset to install. The first .zip or .dll without it.</summary>
    public string? Asset { get; set; }
    public bool Prerelease { get; set; }

    /// <summary>
    /// Whether both list the same mods from the same place. Categories only filter them, so they don't count.
    /// </summary>
    public bool IsSameAs(ModSourceConfig other) =>
        Type == other.Type
        && string.Equals(Community, other.Community, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Repo, other.Repo, StringComparison.OrdinalIgnoreCase)
        && Asset == other.Asset
        && Prerelease == other.Prerelease
        && (Community != null || Repo != null || Id == other.Id);

    public ModSourceConfig WithId(string id)
    {
        ModSourceConfig copy = (ModSourceConfig)MemberwiseClone();
        copy.Id = id;
        return copy;
    }

    [JsonIgnore]
    public string DisplayName => Name ?? (Type == Thunderstore ? $"Thunderstore · {Community}" : Repo ?? Id);
}

/// <summary>
/// A GitHub repository with an installer plugin in its releases.
/// </summary>
public sealed class ModPluginConfig
{
    /// <summary>"owner/repo".</summary>
    public string Repo { get; set; } = "";
    public string? Name { get; set; }
    public string? Description { get; set; }

    /// <summary>Regex for the release's .dll. The first one without it.</summary>
    public string? Asset { get; set; }
    public bool Prerelease { get; set; }

    [JsonIgnore]
    public string DisplayName => Name ?? Repo[(Repo.IndexOf('/') + 1)..];

    /// <summary>The same repository as a source, to look up its latest release.</summary>
    public ModSourceConfig ToSource() => new()
    {
        Id = Repo,
        Type = ModSourceConfig.GitHub,
        Name = Name,
        Repo = Repo,
        Asset = Asset ?? @"\.dll$",
        Prerelease = Prerelease,
    };
}

/// <summary>
/// Hand-written additions to one mod.
/// </summary>
public sealed class ModOverride
{
    public bool Featured { get; set; }
    public bool Hidden { get; set; }

    /// <summary>Extra dependencies, as mod IDs. They can be from other sources.</summary>
    public List<string> DependsOn { get; set; } = [];

    /// <summary>ID of the mod to use instead, e.g. when a library moved to another author.</summary>
    public string? ReplacedBy { get; set; }
    public List<ModWarning> Warnings { get; set; } = [];

    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Icon { get; set; }

    /// <summary>Folder inside the download to install from, for downloads made for several games.</summary>
    public string? Root { get; set; }
}

public sealed class ModWarning
{
    public const string Block = "block";

    /// <summary>"info", "warning" (asks before installing) or "block" (can't be installed).</summary>
    public string Level { get; set; } = "warning";
    public string Text { get; set; } = "";

    /// <summary>Only for these game versions, e.g. "&gt;=1.4" or "&gt;=1.2 &lt;1.4".</summary>
    public string? GameVersions { get; set; }

    /// <summary>Only on these platforms: "android", "quest", "phone".</summary>
    public List<string> Platforms { get; set; } = [];
}

/// <summary>
/// The mods found in a source at some point.
/// </summary>
public sealed class ModSourceContents
{
    public DateTimeOffset Fetched { get; set; }
    public List<ModListing> Mods { get; set; } = [];
}

/// <summary>
/// The latest version of one mod, as described by its source.
/// </summary>
public sealed class ModListing
{
    /// <summary>Unique within the source: "Author-Name" on Thunderstore, "owner/repo" on GitHub.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string? Description { get; set; }
    public string? Icon { get; set; }
    public string? Page { get; set; }
    public string Version { get; set; } = "";
    public string Download { get; set; } = "";

    /// <summary>Name of the downloaded file, which tells a .dll from a .zip.</summary>
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public long Downloads { get; set; }
    public DateTimeOffset? Updated { get; set; }

    /// <summary>Keys in the same source.</summary>
    public List<string> Dependencies { get; set; } = [];

    /// <summary>Deprecated or filtered out: only installed when another mod needs it.</summary>
    public bool Unlisted { get; set; }
}

/// <summary>
/// installed.json, kept on the device so every installer that manages the game sees the same mods.
/// </summary>
public sealed class InstalledMods
{
    public int Format { get; set; } = 1;
    public List<InstalledMod> Mods { get; set; } = [];
}

public sealed class InstalledMod
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTimeOffset Installed { get; set; }
    public List<string> Dependencies { get; set; } = [];

    /// <summary>Installed files (relative to the game's MelonLoader folder) and their SHA-256.</summary>
    public Dictionary<string, string> Files { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ModIndex))]
[JsonSerializable(typeof(ModGame))]
[JsonSerializable(typeof(ModSourceContents))]
[JsonSerializable(typeof(InstalledMods))]
[JsonSerializable(typeof(List<ModSourceConfig>))]
public sealed partial class ModJson : JsonSerializerContext;
