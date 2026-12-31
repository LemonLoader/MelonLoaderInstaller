using AssetsTools.NET.Extra;
using System;
using System.IO;
using System.IO.Compression;
using UnityVersion = AssetRipper.Primitives.UnityVersion;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Reads the Unity version a game was built with from its APK or its data files.
/// </summary>
public static class UnityVersionReader
{
    public const string GlobalGameManagersEntry = "assets/bin/Data/globalgamemanagers";
    public const string DataUnity3dEntry = "assets/bin/Data/data.unity3d";

    /// <summary>
    /// Reads the version from an APK on disk. Returns <see cref="UnityVersion.MinVersion"/> if it cannot be found.
    /// </summary>
    public static UnityVersion FromApk(string apkPath, IPatchLogger? logger = null)
    {
        using FileStream apkStream = File.OpenRead(apkPath);
        return FromApk(apkStream, logger);
    }

    public static UnityVersion FromApk(Stream apkStream, IPatchLogger? logger = null)
    {
        using ZipArchive archive = new(apkStream, ZipArchiveMode.Read, leaveOpen: true);

        ZipArchiveEntry? ggm = archive.GetEntry(GlobalGameManagersEntry);
        ZipArchiveEntry? data = archive.GetEntry(DataUnity3dEntry);

        if (ggm == null && data == null)
        {
            logger?.Debug("APK has neither globalgamemanagers nor data.unity3d");
            return UnityVersion.MinVersion;
        }

        using Stream? ggmStream = ggm?.Open();
        using Stream? dataStream = data?.Open();
        return FromDataFiles(ggmStream, dataStream, logger);
    }

    /// <summary>
    /// Reads the version from the game's globalgamemanagers file, falling back to the data.unity3d bundle.
    /// Either stream may be null. Streams do not need to be seekable.
    /// </summary>
    public static UnityVersion FromDataFiles(Stream? globalGameManagers, Stream? dataUnity3d, IPatchLogger? logger = null)
    {
        AssetsManager assetsManager = new();

        if (globalGameManagers != null)
        {
            try
            {
                using MemoryStream ggm = ToMemory(globalGameManagers);
                AssetsFileInstance instance = assetsManager.LoadAssetsFile(ggm, "/bin/Data/globalgamemanagers", true);
                return Parse(instance.file.Metadata.UnityVersion, logger);
            }
            catch (Exception ex)
            {
                logger?.Debug($"Could not read version from globalgamemanagers: {ex.Message}");
            }
        }

        if (dataUnity3d != null)
        {
            try
            {
                using MemoryStream bundleStream = ToMemory(dataUnity3d);
                BundleFileInstance bundle = assetsManager.LoadBundleFile(bundleStream, "/bin/Data/data.unity3d");
                AssetsFileInstance instance = assetsManager.LoadAssetsFileFromBundle(bundle, "globalgamemanagers");
                return Parse(instance.file.Metadata.UnityVersion, logger);
            }
            catch (Exception ex)
            {
                logger?.Debug($"Could not read version from data.unity3d: {ex.Message}");
            }
        }

        return UnityVersion.MinVersion;
    }

    private static UnityVersion Parse(string version, IPatchLogger? logger)
    {
        try
        {
            return UnityVersion.Parse(version);
        }
        catch (Exception)
        {
            logger?.Warning($"Unparsable Unity version string \"{version}\"");
            return UnityVersion.MinVersion;
        }
    }

    private static MemoryStream ToMemory(Stream source)
    {
        MemoryStream memory = new();
        source.CopyTo(memory);
        memory.Position = 0;
        return memory;
    }
}
