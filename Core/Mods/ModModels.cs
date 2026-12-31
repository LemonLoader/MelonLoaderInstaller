using System;
using System.Collections.Generic;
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

    /// <summary>Dependency keys that aren't mods to install, such as MelonLoader itself.</summary>
    public List<string> IgnoreDependencies { get; set; } = [];

    /// <summary>Overrides by mod ID ("sourceId:key").</summary>
    public Dictionary<string, ModOverride> Mods { get; set; } = [];

    /// <summary>What each source contained when the index was last built, by source ID.</summary>
    public Dictionary<string, ModSourceContents> Cache { get; set; } = [];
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

    [JsonIgnore]
    public string DisplayName => Name ?? (Type == Thunderstore ? $"Thunderstore · {Community}" : Repo ?? Id);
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
