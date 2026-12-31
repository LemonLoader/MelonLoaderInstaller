using System;
using System.Collections.Generic;
using System.Linq;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// What warnings are checked against.
/// </summary>
/// <param name="GameVersion">Null if unknown, which makes every version warning apply.</param>
/// <param name="Platforms">Names the device goes by: "android" plus "quest" or "phone".</param>
public sealed record ModEnvironment(string? GameVersion, IReadOnlyCollection<string> Platforms)
{
    public bool Applies(ModWarning warning) =>
        (warning.Platforms.Count == 0 || warning.Platforms.Any(p => Platforms.Contains(p, StringComparer.OrdinalIgnoreCase)))
        && (warning.GameVersions == null || GameVersion == null || ModVersion.Matches(GameVersion, warning.GameVersions));
}

/// <summary>
/// One mod, combining what its source and the index say about it.
/// </summary>
public sealed class ModEntry
{
    public required string Id { get; init; }
    public required ModSourceConfig Source { get; init; }
    public required ModListing Listing { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string? Icon { get; init; }
    public bool Featured { get; init; }

    /// <summary>Not shown in the list, but other mods can still depend on it.</summary>
    public bool Hidden { get; init; }

    /// <summary>Warnings that apply to this device and game version.</summary>
    public IReadOnlyList<ModWarning> Warnings { get; init; } = [];

    /// <summary>Mod IDs. They may not exist in the catalog.</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>IDs of mods this one takes the place of.</summary>
    public IReadOnlyList<string> Replaces { get; init; } = [];
    public string? Root { get; init; }

    /// <summary>A file of the user's to install, instead of the source's download.</summary>
    public string? LocalFile { get; init; }

    public string Author => Listing.Author;
    public string Version => Listing.Version;
    public ModWarning? Blocker => Warnings.FirstOrDefault(w => w.Level == ModWarning.Block);
}

public enum ModSort
{
    Downloads,
    Updated,
    Name,
    Author,
}

/// <param name="Mods">What to install, dependencies first. Mods that are installed and up to date aren't included.</param>
/// <param name="Missing">Dependencies no source has.</param>
public sealed record ModInstallPlan(IReadOnlyList<ModEntry> Mods, IReadOnlyList<string> Missing);

/// <summary>
/// All mods of a game, from every source.
/// </summary>
public sealed class ModCatalog
{
    private const string FilePrefix = "file:";

    // The patched game already has it
    private const string LoaderPackage = "LavaGang-MelonLoader";

    private readonly Dictionary<string, ModEntry> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _replacedBy = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ignored;
    private readonly List<string> _thunderstoreIds;

    public string GameName { get; }

    /// <summary>Featured mods first, then by downloads.</summary>
    public IReadOnlyList<ModEntry> Mods { get; }

    public ModCatalog(ModGame game, IEnumerable<ModSourceResult> sources, ModEnvironment environment)
    {
        GameName = game.Name;

        _ignored = new([LoaderPackage, .. game.IgnoreDependencies], StringComparer.OrdinalIgnoreCase);
        sources = sources.ToList();
        _thunderstoreIds = sources.Where(s => s.Config.Type == ModSourceConfig.Thunderstore).Select(s => s.Config.Id).ToList();

        foreach ((string id, ModOverride info) in game.Mods)
        {
            if (info.ReplacedBy != null)
                _replacedBy[id] = info.ReplacedBy;
        }

        foreach (ModSourceResult source in sources)
        {
            foreach (ModListing listing in source.Contents.Mods)
            {
                string id = $"{source.Config.Id}:{listing.Key}";
                ModOverride info = game.Mods.GetValueOrDefault(id) ?? new();
                _byId[id] = new ModEntry
                {
                    Id = id,
                    Source = source.Config,
                    Listing = listing,
                    Name = info.Name ?? listing.Name,
                    Description = info.Description ?? listing.Description,
                    Icon = info.Icon ?? listing.Icon,
                    Featured = info.Featured,
                    Hidden = info.Hidden || listing.Unlisted || info.ReplacedBy != null || _ignored.Contains(listing.Key),
                    Warnings = info.Warnings.Where(environment.Applies).ToList(),
                    Dependencies = listing.Dependencies
                        .Where(d => !_ignored.Contains(d))
                        .Select(d => $"{source.Config.Id}:{d}")
                        .Concat(info.DependsOn)
                        .Select(Current)
                        .Where(d => !d.Equals(id, StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Replaces = _replacedBy.Where(r => r.Value.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(r => r.Key).ToList(),
                    Root = info.Root,
                };
            }
        }

        Mods = Sort(_byId.Values.Where(m => !m.Hidden), ModSort.Downloads).ToList();
    }

    /// <summary>
    /// Orders mods for a list. Featured ones always come first.
    /// </summary>
    public static IEnumerable<ModEntry> Sort(IEnumerable<ModEntry> mods, ModSort sort)
    {
        IOrderedEnumerable<ModEntry> featured = mods.OrderByDescending(m => m.Featured);
        IOrderedEnumerable<ModEntry> sorted = sort switch
        {
            ModSort.Updated => featured.ThenByDescending(m => m.Listing.Updated), // unknown dates go last
            ModSort.Name => featured,
            ModSort.Author => featured.ThenBy(m => m.Author, StringComparer.OrdinalIgnoreCase),
            _ => featured.ThenByDescending(m => m.Listing.Downloads),
        };
        return sorted.ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Looks a mod up by ID, including hidden ones. A replaced mod gives its replacement.
    /// </summary>
    public ModEntry? Find(string id) => _byId.GetValueOrDefault(Current(id));

    /// <summary>
    /// Whether a mod was installed from a file no source knows.
    /// </summary>
    public static bool IsFromFile(string id) => id.StartsWith(FilePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Makes a file installable. It counts as the source's mod if it is one, and takes the place of an installed mod
    /// with the same .dll (named in <see cref="ModEntry.Replaces"/>).
    /// </summary>
    public ModEntry FromFile(ModPackage package, InstalledMods installed)
    {
        List<InstalledMod> same = installed.Mods.Where(m => m.Files.Keys.Any(f => IsMelonPath(f) && package.Files.Contains(f, StringComparer.OrdinalIgnoreCase))).ToList();
        // One that contains several installed mods would remove parts of them, so the installer refuses it
        InstalledMod? replaced = same.Count == 1 ? same[0] : null;

        ModEntry? listed = package.ThunderstoreKey == null ? null : FindOnThunderstore(package.ThunderstoreKey);
        string id = listed?.Id ?? replaced?.Id ?? FilePrefix + package.Name;
        listed ??= _byId.GetValueOrDefault(id);

        return new ModEntry
        {
            Id = id,
            Source = new() { Id = "file", Type = "file", Name = "a file" },
            Listing = new()
            {
                Key = package.Name,
                Name = package.Name,
                Author = package.Author,
                Version = package.Version,
                FileName = System.IO.Path.GetFileName(package.Path),
            },
            Name = package.Name,
            Description = package.Description,
            LocalFile = package.Path,
            Root = package.Root,
            // The file can be a version that does work, so nothing is blocked
            Warnings = listed?.Warnings.Select(w => w.Level == ModWarning.Block ? new ModWarning { Text = w.Text } : w).ToList() ?? [],
            Dependencies = package.Dependencies.Where(d => !_ignored.Contains(d))
                .Select(d => FindOnThunderstore(d)?.Id ?? $"{ModSourceConfig.Thunderstore}:{d}")
                // A .dll can't say what it needs
                .Concat(package.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && replaced != null ? replaced.Dependencies : [])
                .Select(Current)
                .Where(d => !d.Equals(id, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Replaces = replaced == null ? [] : [replaced.Id],
        };
    }

    private ModEntry? FindOnThunderstore(string key) => _thunderstoreIds.Select(id => _byId.GetValueOrDefault($"{id}:{key}")).FirstOrDefault(m => m != null);

    private static bool IsMelonPath(string path) =>
        path.StartsWith(ModLayout.ModsFolder + "/", StringComparison.OrdinalIgnoreCase) || path.StartsWith(ModLayout.PluginsFolder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The newer version of an installed mod, or null if it is up to date or no source has it.
    /// </summary>
    public ModEntry? FindUpdate(InstalledMod installed)
    {
        ModEntry? entry = Find(installed.Id);
        if (entry == null || entry.Blocker != null)
            return null;
        bool replaced = !entry.Id.Equals(installed.Id, StringComparison.OrdinalIgnoreCase);
        return replaced || ModVersion.Compare(entry.Version, installed.Version) > 0 ? entry : null;
    }

    /// <summary>
    /// Works out everything needed to install or update <paramref name="mods"/>.
    /// </summary>
    public ModInstallPlan Plan(IEnumerable<ModEntry> mods, InstalledMods installed)
    {
        List<ModEntry> order = [];
        List<string> missing = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (ModEntry mod in mods)
            Visit(mod, requested: true);
        return new(order, missing);

        // seen also stops dependency loops
        void Visit(ModEntry mod, bool requested)
        {
            if (!seen.Add(mod.Id))
                return;

            foreach (string id in mod.Dependencies)
            {
                if (Find(id) is ModEntry dependency)
                    Visit(dependency, requested: false);
                else if (seen.Add(id))
                    missing.Add(id[(id.IndexOf(':') + 1)..]);
            }

            InstalledMod? current = installed.Mods.FirstOrDefault(m => m.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
            if (requested || current == null || ModVersion.Compare(mod.Version, current.Version) > 0)
                order.Add(mod);
        }
    }

    private string Current(string id)
    {
        // Bounded, in case two mods name each other
        for (int i = 0; i < 5 && _replacedBy.TryGetValue(id, out string? next); i++)
            id = next;
        return id;
    }
}
