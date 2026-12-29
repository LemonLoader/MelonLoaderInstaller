using System;
using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core.Inputs;

/// <summary>
/// Reads a melon_data package: a zip with MelonLoader/, dotnet/ and native/ folders. Those folders may sit under
/// any parent folder, and the whole thing may be wrapped in another zip (as GitHub artifact downloads are).
/// </summary>
public static class MelonDataPackage
{
    public static PackageInspection Inspect(string path, string? workDirectory = null)
    {
        try
        {
            if (!PackageArchive.IsZip(path))
                return PackageInspection.Invalid("This isn't a zip file.");

            using PackageArchive package = PackageArchive.Open(path, p => FindRoot(p) != null, workDirectory);
            string? root = FindRoot(package);
            if (root == null)
                return PackageInspection.Invalid("This zip doesn't contain MelonLoader data (MelonLoader and native folders).");

            string location = package.Location + root;
            return new PackageInspection(true, location.Length == 0 ? "MelonLoader data" : $"MelonLoader data in {location}");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return PackageInspection.Invalid($"This file can't be read as a zip ({ex.Message}).");
        }
    }

    /// <summary>
    /// Extracts the package so that <paramref name="destination"/> holds MelonLoader/, dotnet/ and native/.
    /// </summary>
    public static void Extract(string path, string destination, IPatchLogger logger, string? workDirectory = null)
    {
        using PackageArchive package = PackageArchive.Open(path, p => FindRoot(p) != null, workDirectory);
        string root = FindRoot(package)
            ?? throw new InvalidDataException("The MelonLoader data zip doesn't contain MelonLoader and native folders.");

        if (package.Location.Length + root.Length > 0)
            logger.Info($"MelonLoader data found in [ {package.Location}{root} ]");

        int files = package.ExtractFolder(root, destination);
        logger.Debug($"Extracted {files} MelonLoader files to [ {destination} ]");
    }

    /// <summary>
    /// The folder prefix ("" or "something/") that holds MelonLoader/ and native/, or null.
    /// </summary>
    private static string? FindRoot(PackageArchive package)
    {
        return package.Entries
            .Select(e => RootOf(e.Name))
            .Distinct()
            .Where(r => r != null && package.HasPrefix(r + "native/"))
            .OrderBy(r => r!.Length)
            .FirstOrDefault();
    }

    private static string? RootOf(string entryName)
    {
        const string marker = "MelonLoader/";
        int index = entryName.StartsWith(marker, StringComparison.OrdinalIgnoreCase)
            ? 0
            : entryName.IndexOf("/" + marker, StringComparison.OrdinalIgnoreCase) is int i and >= 0 ? i + 1 : -1;
        return index < 0 ? null : entryName[..index];
    }
}
