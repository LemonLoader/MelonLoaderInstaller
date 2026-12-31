using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core.Inputs;

/// <summary>
/// Reads Unity dependencies (the game's Unity version's arm64 libunity.so, plus any other engine libraries next to it).
/// </summary>
/// <remarks>
/// Accepted layouts: a bare libunity.so; or a zip with libunity.so at its root (unity.bepinex.dev), in arm64-v8a/ or
/// Libs/arm64-v8a/ (UDGB), or in a Unity install's Variations/&lt;backend&gt;/&lt;config&gt;/Libs/arm64-v8a/. Anything may
/// sit under extra folders or in a nested zip. When there are several, Release beats Development and il2cpp beats mono.
/// </remarks>
public static class UnityDependencyPackage
{
    private const string LibUnity = "libunity.so";

    // Replaced by MelonLoader's own (libmain) or specific to each game (libil2cpp), so never taken from here.
    private static readonly HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase) { "libmain.so", "libil2cpp.so" };

    private static readonly string[] _otherAbis = ["armeabi-v7a", "armeabi", "x86", "x86_64"];

    public static PackageInspection Inspect(string path, string? workDirectory = null)
    {
        try
        {
            if (!PackageArchive.IsZip(path))
            {
                return IsArm64Elf(path)
                    ? new PackageInspection(true, "a single arm64 libunity.so")
                    : PackageInspection.Invalid("This is neither a zip nor an arm64 libunity.so.");
            }

            using PackageArchive package = PackageArchive.Open(path, p => FindFolder(p) != null, workDirectory);
            string? folder = FindFolder(package);
            if (folder == null)
            {
                return package.Entries.Any(e => IsLibUnity(e.Name))
                    ? PackageInspection.Invalid("This zip has libunity.so, but not an arm64-v8a one.")
                    : PackageInspection.Invalid("This zip doesn't contain libunity.so.");
            }

            int extra = Libraries(package, folder).Count() - 1;
            string location = package.Location + folder;
            return new PackageInspection(true, (location.Length == 0 ? "libunity.so" : $"libunity.so from {location.TrimEnd('/')}")
                + (extra > 0 ? $" (+{extra} more {(extra == 1 ? "library" : "libraries")})" : ""));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return PackageInspection.Invalid($"This file can't be read ({ex.Message}).");
        }
    }

    /// <summary>
    /// Puts the libraries into <paramref name="arm64Destination"/> (the folder whose contents go to lib/arm64-v8a).
    /// </summary>
    public static void Extract(string path, string arm64Destination, IPatchLogger logger, string? workDirectory = null)
    {
        Directory.CreateDirectory(arm64Destination);

        if (!PackageArchive.IsZip(path))
        {
            if (!IsArm64Elf(path))
                throw new InvalidDataException("The Unity dependencies are neither a zip nor an arm64 libunity.so.");

            File.Copy(path, Path.Combine(arm64Destination, LibUnity), true);
            logger.Info("Using a single libunity.so");
            return;
        }

        using PackageArchive package = PackageArchive.Open(path, p => FindFolder(p) != null, workDirectory);
        string folder = FindFolder(package)
            ?? throw new InvalidDataException("The Unity dependencies zip doesn't contain an arm64-v8a libunity.so.");

        HashSet<string> names = Libraries(package, folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        package.ExtractFolder(folder, arm64Destination, relative => names.Contains(relative));

        string where = package.Location + folder;
        logger.Info($"Unity libraries{(where.Length > 0 ? $" from [ {where.TrimEnd('/')} ]" : "")}: {string.Join(", ", names.Order())}");
    }

    /// <summary>
    /// The folder prefix holding the arm64 libunity.so to use, or null if there isn't one.
    /// </summary>
    private static string? FindFolder(PackageArchive package)
    {
        return package.Entries
            .Where(e => IsLibUnity(e.Name))
            .Select(e => e.Name[..^LibUnity.Length])
            .Where(IsArm64Folder)
            .OrderByDescending(Score)
            .ThenBy(f => f.Count(c => c == '/'))
            .FirstOrDefault();
    }

    /// <summary>
    /// .so files directly in <paramref name="folder"/>, minus the excluded ones.
    /// </summary>
    private static IEnumerable<string> Libraries(PackageArchive package, string folder)
    {
        foreach ((string name, _) in package.Entries)
        {
            if (!name.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                continue;

            string relative = name[folder.Length..];
            if (!relative.Contains('/') && relative.EndsWith(".so", StringComparison.OrdinalIgnoreCase) && !_excluded.Contains(relative))
                yield return relative;
        }
    }

    private static bool IsLibUnity(string name) =>
        name.Equals(LibUnity, StringComparison.OrdinalIgnoreCase) || name.EndsWith("/" + LibUnity, StringComparison.OrdinalIgnoreCase);

    // A folder without any ABI name counts as arm64: unity.bepinex.dev zips hold just libunity.so for the requested ABI.
    private static bool IsArm64Folder(string folder)
    {
        string[] parts = folder.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("arm64-v8a") || !parts.Any(p => _otherAbis.Contains(p));
    }

    private static int Score(string folder)
    {
        string lower = folder.ToLowerInvariant();
        int score = 0;
        if (lower.Contains("arm64-v8a")) score += 4;
        if (lower.Contains("release")) score += 2;
        if (lower.Contains("development")) score -= 2;
        if (lower.Contains("il2cpp")) score += 1;
        return score;
    }

    private static bool IsArm64Elf(string path)
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[20];
        if (stream.Read(header) < 20)
            return false;

        // ELF magic, 64-bit, little endian, e_machine == EM_AARCH64 (183)
        return header[0] == 0x7F && header[1] == 'E' && header[2] == 'L' && header[3] == 'F'
            && header[4] == 2 && header[5] == 1 && BitConverter.ToUInt16(header[18..20]) == 183;
    }
}
