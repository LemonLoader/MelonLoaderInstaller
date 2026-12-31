using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// A mod in a .zip or .dll the user has, described by its Thunderstore manifest or its MelonInfo.
/// </summary>
public sealed class ModPackage
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public string Author { get; init; } = "";
    public string Version { get; init; } = "unknown";
    public string? Description { get; init; }

    /// <summary>Folder in the zip to install from, if one had to be picked.</summary>
    public string? Root { get; init; }

    /// <summary>Where its files go in the MelonLoader folder.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>"Author-Name", if the file is named the way Thunderstore names downloads.</summary>
    public string? ThunderstoreKey { get; init; }

    /// <summary>Thunderstore packages it needs, as "Author-Name".</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <exception cref="ModFolderException">The zip has several versions; pass one of them as <paramref name="root"/>.</exception>
    /// <exception cref="InvalidDataException">There's no mod in the file. The message is meant for the user.</exception>
    public static ModPackage Read(string path, string gameName, string? root = null)
    {
        string fileName = System.IO.Path.GetFileNameWithoutExtension(path);
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream dll = File.OpenRead(path);
            ModAssembly assembly = ModAssembly.Read(dll);
            return new()
            {
                Path = path,
                Name = assembly.Name ?? fileName,
                Author = assembly.Author ?? "",
                Version = assembly.Version ?? "unknown",
                Files = [$"{assembly.Folder}/{System.IO.Path.GetFileName(path)}"],
            };
        }
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Mods are .zip or .dll files.");

        using ZipArchive zip = Open(path);
        List<string> files = [];
        ModAssembly? melon = null;
        foreach (ModLayout.MappedFile file in ModLayout.Map(zip.Entries.Select(e => e.FullName), root, gameName))
        {
            string? target = file.Target;
            if (file.Entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && (target == null || melon == null))
            {
                using Stream packed = zip.GetEntry(file.Entry)!.Open();
                using MemoryStream dll = new(); // reading metadata needs to seek
                packed.CopyTo(dll);
                dll.Position = 0;
                ModAssembly assembly = ModAssembly.Read(dll);
                target ??= $"{assembly.Folder}/{file.Entry.Replace('\\', '/').Split('/')[^1]}";
                if (assembly.IsMelon)
                    melon ??= assembly;
            }
            if (target != null)
                files.Add(target);
        }

        Manifest? manifest = Manifest.Read(zip);
        if (files.Count == 0 && manifest is not { Dependencies.Count: > 0 })
            throw new InvalidDataException("There are no mod files in it.");

        // Downloads from the site are called Author-Name-1.2.3.zip
        int end = manifest == null ? -1 : fileName.IndexOf($"-{manifest.Name}-{manifest.Version}", StringComparison.OrdinalIgnoreCase);
        string? author = end > 0 ? fileName[..end] : null;
        return new()
        {
            Path = path,
            Name = manifest?.Name.Replace('_', ' ') ?? melon?.Name ?? fileName,
            Author = author ?? melon?.Author ?? "",
            Version = manifest?.Version ?? melon?.Version ?? "unknown",
            Description = manifest?.Description,
            Root = root,
            Files = files,
            ThunderstoreKey = author == null ? null : $"{author}-{manifest!.Name}",
            Dependencies = manifest?.Dependencies ?? [],
        };
    }

    private static ZipArchive Open(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("It isn't a working zip file.", ex);
        }
    }

    private sealed record Manifest(string Name, string Version, string? Description, List<string> Dependencies)
    {
        public static Manifest? Read(ZipArchive zip)
        {
            ZipArchiveEntry? entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return null;
            try
            {
                using StreamReader reader = new(entry.Open()); // also skips a byte order mark
                using JsonDocument json = JsonDocument.Parse(reader.ReadToEnd(), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                string? Text(string name) => json.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                if (Text("name") is not { Length: > 0 } name || Text("version_number") is not { Length: > 0 } version)
                    return null;

                List<string> dependencies = json.RootElement.TryGetProperty("dependencies", out JsonElement list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => ThunderstoreSource.WithoutVersion(d.GetString()!)).Where(d => d.Length > 0).ToList()
                    : [];
                return new(name, version, Text("description"), dependencies);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return null; // some other manifest.json
            }
        }
    }
}
