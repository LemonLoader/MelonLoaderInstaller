using MelonLoader.Installer.Core;
using UnityVersion = AssetRipper.Primitives.UnityVersion;

namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Finds the Unity version of an app from wherever its APKs are (installed package, local file, ADB device).
/// The parsing itself lives in Core's <see cref="UnityVersionReader"/>.
/// </summary>
public static class UnityVersionFinder
{
    /// <param name="localApkDirectory">Directory holding local copies of the app's APKs (used for ADB sources).</param>
    public static UnityVersion ParseUnityVersion(UnityApplicationFinder.Data data, string? localApkDirectory, IPatchLogger logger)
    {
#if ANDROID
        if (data.Source == UnityApplicationFinder.Source.PackageManager)
            return FromInstalledPackage(data, logger);
#endif
        IEnumerable<string> candidates = data.Source switch
        {
            UnityApplicationFinder.Source.File => data.APKPaths.Take(1),
            // handle splits, but skip configs (libraries for the most part)
            UnityApplicationFinder.Source.ADB when localApkDirectory != null => data.APKPaths
                .Where(p => !Path.GetFileName(p).StartsWith("split_config", StringComparison.Ordinal))
                .Select(p => Path.Combine(localApkDirectory, Path.GetFileName(p))),
            _ => [],
        };

        foreach (string apk in candidates)
        {
            if (!File.Exists(apk))
            {
                logger.Warning($"Expected APK [ {apk} ] is missing");
                continue;
            }

            UnityVersion version = UnityVersionReader.FromApk(apk, logger);
            if (version != UnityVersion.MinVersion)
                return version;
        }

        return UnityVersion.MinVersion;
    }

#if ANDROID
    private static UnityVersion FromInstalledPackage(UnityApplicationFinder.Data data, IPatchLogger logger)
    {
        var pm = Android.App.Application.Context.PackageManager!;
        var packageInfo = pm.GetApplicationInfo(data.PackageName, Android.Content.PM.PackageInfoFlags.MetaData);
        var assetManager = pm.GetResourcesForApplication(packageInfo)!.Assets!;

        using Stream? ggm = TryOpen(assetManager, "bin/Data/globalgamemanagers");
        using Stream? dataUnity3d = TryOpen(assetManager, "bin/Data/data.unity3d");

        if (ggm == null && dataUnity3d == null)
        {
            // Asset splits: the data files may live in one of the split APKs instead.
            foreach (string apk in data.APKPaths)
            {
                UnityVersion version = UnityVersionReader.FromApk(apk, logger);
                if (version != UnityVersion.MinVersion)
                    return version;
            }

            return UnityVersion.MinVersion;
        }

        return UnityVersionReader.FromDataFiles(ggm, dataUnity3d, logger);
    }

    private static Stream? TryOpen(Android.Content.Res.AssetManager assets, string path)
    {
        try
        {
            return assets.Open(path);
        }
        catch (Java.IO.IOException)
        {
            return null;
        }
    }
#endif
}
