using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace MelonLoader.Installer.Core.Inputs;

/// <summary>
/// Result of checking a package file without extracting it.
/// </summary>
public sealed record PackageInspection(bool IsValid, string Summary)
{
    public static PackageInspection Invalid(string problem) => new(false, problem);
}

/// <summary>
/// A zip opened for reading, where the content may sit under extra folders or inside a nested zip
/// (GitHub artifact downloads wrap whatever was uploaded in another zip).
/// </summary>
internal sealed class PackageArchive : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly List<string> _tempFiles = [];

    public ZipArchive Archive { get; private set; }

    /// <summary>
    /// Entry names with '\' normalized to '/', in the same order as <see cref="ZipArchive.Entries"/>.
    /// </summary>
    public IReadOnlyList<(string Name, ZipArchiveEntry Entry)> Entries { get; private set; }

    /// <summary>
    /// Where the content was found, for logs ("" when at the top of the file).
    /// </summary>
    public string Location { get; private set; } = "";

    private PackageArchive(ZipArchive archive)
    {
        Archive = archive;
        Entries = Normalize(archive);
    }

    public static bool IsZip(string path)
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 && magic[0] == 'P' && magic[1] == 'K' && magic[2] == 3 && magic[3] == 4;
    }

    /// <summary>
    /// Opens <paramref name="path"/>. If <paramref name="hasContent"/> doesn't match at the top level, a single
    /// nested zip is unwrapped (once) into <paramref name="workDirectory"/> and checked instead.
    /// </summary>
    public static PackageArchive Open(string path, Func<PackageArchive, bool> hasContent, string? workDirectory = null)
    {
        FileStream stream = File.OpenRead(path);
        PackageArchive package;
        try
        {
            package = new PackageArchive(new ZipArchive(stream, ZipArchiveMode.Read));
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        package._owned.Add(stream);
        package._owned.Add(package.Archive);

        if (hasContent(package))
            return package;

        var nested = package.Entries.Where(e => e.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (nested.Length != 1)
            return package;

        string inner = Path.Combine(workDirectory ?? Path.GetTempPath(), $"nested_{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(inner)!);
        nested[0].Entry.ExtractToFile(inner, true);
        package._tempFiles.Add(inner);

        FileStream innerStream = File.OpenRead(inner);
        package._owned.Add(innerStream);
        package.Archive = new ZipArchive(innerStream, ZipArchiveMode.Read);
        package._owned.Add(package.Archive);
        package.Entries = Normalize(package.Archive);
        package.Location = nested[0].Name + "!/";
        return package;
    }

    public bool HasPrefix(string prefix) => Entries.Any(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Extracts the files under <paramref name="prefix"/> into <paramref name="destination"/>, without the prefix.
    /// </summary>
    public int ExtractFolder(string prefix, string destination, Func<string, bool>? include = null)
    {
        string root = Path.GetFullPath(destination);
        int count = 0;

        foreach ((string name, ZipArchiveEntry entry) in Entries)
        {
            if (name.EndsWith('/') || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string relative = name[prefix.Length..];
            if (include != null && !include(relative))
                continue;

            string target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Zip entry {name} points outside the extraction folder.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
            count++;
        }

        return count;
    }

    private static List<(string, ZipArchiveEntry)> Normalize(ZipArchive archive) =>
        archive.Entries.Select(e => (e.FullName.Replace('\\', '/'), e)).ToList();

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
            _owned[i].Dispose();

        foreach (string file in _tempFiles)
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }
}
