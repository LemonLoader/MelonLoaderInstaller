using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// Decides where a mod's files go in the game's MelonLoader folder.
/// </summary>
public static class ModLayout
{
    public const string ModsFolder = "Mods";
    public const string PluginsFolder = "Plugins";
    public const string LibrariesFolder = "UserLibs";
    public const string UserDataFolder = "UserData";

    private static readonly string[] _folders = [ModsFolder, PluginsFolder, LibrariesFolder, UserDataFolder];

    /// <param name="Target">Path in the MelonLoader folder, or null for a loose .dll whose kind decides (<see cref="FolderFor"/>).</param>
    public sealed record MappedFile(string Entry, string? Target);

    /// <summary>
    /// Maps the files of a zip. Mods, Plugins, UserLibs and UserData folders are found at any depth, and anything
    /// outside them that isn't a .dll (readmes, icons) is left out. Empty if there is nothing to install.
    /// </summary>
    /// <param name="root">Folder to install from, if the index names one.</param>
    /// <param name="gameName">Picks the right folder when a download has one per game.</param>
    /// <exception cref="InvalidDataException">It isn't clear what to install.</exception>
    public static List<MappedFile> Map(IEnumerable<string> entries, string? root, string gameName)
    {
        List<(string Prefix, MappedFile File)> files = [];
        foreach (string entry in entries)
        {
            string[] parts = entry.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || entry.EndsWith('/') || entry.EndsWith('\\') || parts[^1].Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                continue;
            if (parts.Any(p => p is "." or ".." || p.Contains(':') || p.Any(char.IsControl)))
                throw new InvalidDataException($"The download contains an unsafe path: {entry}");

            int index = Array.FindIndex(parts, 0, parts.Length - 1, p => _folders.Contains(p, StringComparer.OrdinalIgnoreCase));
            if (index >= 0)
            {
                parts[index] = _folders.First(f => f.Equals(parts[index], StringComparison.OrdinalIgnoreCase));
                files.Add((string.Join('/', parts[..index]), new(entry, string.Join('/', parts[index..]))));
            }
            else if (parts[^1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                files.Add((string.Join('/', parts[..^1]), new(entry, null)));
        }

        string[] prefixes = files.Select(f => f.Prefix).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (prefixes.Length == 0)
            return [];

        string? prefix;
        if (root != null)
            prefix = prefixes.FirstOrDefault(p => p.Equals(root.Trim('/'), StringComparison.OrdinalIgnoreCase));
        else if (prefixes.Length == 1)
            prefix = prefixes[0];
        else
        {
            string[] named = prefixes.Where(p => gameName.Length > 0 && Simplify(p).Contains(Simplify(gameName))).ToArray();
            prefix = named.Length == 1 ? named[0] : prefixes.FirstOrDefault(p => p.Length == 0);
        }

        if (prefix == null)
            throw new InvalidDataException($"The download has several versions of the mod and it isn't clear which one is for this game: {string.Join(", ", prefixes)}");
        return files.Where(f => f.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase)).Select(f => f.File).ToList();
    }

    private static string Simplify(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>
    /// The folder a loose .dll belongs in: Plugins for a MelonPlugin, UserLibs for one that isn't a melon, otherwise Mods.
    /// </summary>
    public static string FolderFor(Stream dll)
    {
        try
        {
            using PEReader pe = new(dll, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata)
                return LibrariesFolder;
            MetadataReader reader = pe.GetMetadataReader();

            foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference)
                    continue;
                EntityHandle parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference)
                    continue;

                string name = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name);
                if (name == "MelonPluginInfoAttribute")
                    return PluginsFolder;
                if (name == "MelonModInfoAttribute")
                    return ModsFolder;
                if (name != "MelonInfoAttribute")
                    continue;

                // The first argument is the melon's type, stored by name
                BlobReader blob = reader.GetBlobReader(attribute.Value);
                blob.ReadUInt16();
                string typeName = (blob.ReadSerializedString() ?? "").Split(',')[0];
                return IsPlugin(reader, typeName) ? PluginsFolder : ModsFolder;
            }

            return LibrariesFolder;
        }
        catch (BadImageFormatException)
        {
            return LibrariesFolder; // native library
        }
    }

    private static bool IsPlugin(MetadataReader reader, string typeName)
    {
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            string ns = reader.GetString(type.Namespace), name = reader.GetString(type.Name);
            if ((ns.Length == 0 ? name : $"{ns}.{name}") != typeName || type.BaseType.Kind != HandleKind.TypeReference)
                continue;
            return reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type.BaseType).Name) == "MelonPlugin";
        }
        return false;
    }
}
