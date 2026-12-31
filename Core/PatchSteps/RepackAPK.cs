using System;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class RepackAPK : SyncPatchStep
{
    public override string Name => "Repack APK";

    protected override bool Run(Patcher patcher)
    {
        using FileStream zipStream = new(patcher.Info.OutputBaseApkPath, FileMode.Open);
        ZipArchive archive = new(zipStream, ZipArchiveMode.Read | ZipArchiveMode.Update);

        // Handle old installer files
        var dexEntries = archive.Entries.Where(a => a.FullName.Contains("originalDex")).ToArray();
        if (dexEntries.Length > 0)
        {
            patcher.Logger.Info("Found remnants of Java patching, replacing patched dex");
            for (int i = dexEntries.Length - 1; i >= 0; i--)
            {
                ZipArchiveEntry dex = dexEntries[i];
                string path = Path.Combine(patcher.Args.TempDirectory, dex.Name);
                dex.ExtractToFile(path);
                byte[] dexData = File.ReadAllBytes(path);

                dex.Delete();
                ZipArchiveEntry realDexEntry = archive.GetEntry(Path.GetFileName(path))!;
                using Stream realDexStream = realDexEntry.Open();
                using MemoryStream dexStream = new(dexData);
                dexStream.CopyTo(realDexStream);
            }

        }

        patcher.Logger.Info("Copying MelonLoader into the APK");

        // assets/ data. Files from an earlier patch are removed first, so repatching with another build doesn't mix the two.
        RemoveFolder(archive, "assets/MelonLoader/", patcher.Logger);
        RemoveFolder(archive, "assets/dotnet/", patcher.Logger);
        CopyTo(archive, Path.Combine(patcher.Info.LemonDataDirectory, "MelonLoader"), "assets/MelonLoader");
        CopyTo(archive, Path.Combine(patcher.Info.LemonDataDirectory, "dotnet"), "assets/dotnet");
        WritePatchDate(archive);

        // libs data
        if (!patcher.Args.IsSplit)
        {
            CopyTo(archive, Path.Combine(patcher.Info.LemonDataDirectory, "native"), "lib/arm64-v8a", "*.so");
            CopyTo(archive, Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a"), "lib/arm64-v8a", "*.so");
        }
        else
        {
            using FileStream libStream = File.Open(patcher.Info.OutputLibApkPath!, FileMode.Open);
            using ZipArchive libArchive = new(libStream, ZipArchiveMode.Read | ZipArchiveMode.Update);

            CopyTo(libArchive, Path.Combine(patcher.Info.LemonDataDirectory, "native"), "lib/arm64-v8a", "*.so");
            CopyTo(libArchive, Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a"), "lib/arm64-v8a", "*.so");
        }

        patcher.Logger.Info("Writing the APK, this can take a few minutes");

        // for whatever reason ZipArchive uses disposal as the only time to save
        archive.Dispose();

        return true;
    }

    private static void RemoveFolder(ZipArchive archive, string prefix, IPatchLogger logger)
    {
        ZipArchiveEntry[] old = archive.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (old.Length == 0)
            return;

        logger.Info($"Removing {old.Length} files of a previous patch from {prefix}");
        foreach (ZipArchiveEntry entry in old)
            entry.Delete();
    }

    private static void CopyTo(ZipArchive archive, string source, string dest, string matcher = "*.*")
    {
        foreach (string file in Directory.GetFiles(source, matcher, SearchOption.AllDirectories))
        {
            string entryPath = Path.Combine(dest, Path.GetRelativePath(source, file)).Replace('\\', '/');

            // I don't think this is supposed to be needed, but I had an issue with an apk having two libmain.so files
            ZipArchiveEntry? entry = archive.GetEntry(entryPath);
            entry?.Delete();

            entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
            using FileStream sourceStream = File.Open(file, FileMode.Open);
            using Stream entryStream = entry.Open();
            sourceStream.CopyTo(entryStream);
        }
    }

    private static void WritePatchDate(ZipArchive archive)
    {
        // writing both to handle new and old versions of lemon
        string lemonEntryPath = "assets/lemon_patch_date.txt";
        string melonEntryPath = "assets/melon_patch_date.txt";
        ZipArchiveEntry? entry = archive.GetEntry(lemonEntryPath);
        entry?.Delete();

        entry = archive.GetEntry(melonEntryPath);
        entry?.Delete();

        string rfc3339 = XmlConvert.ToString(DateTime.Now, XmlDateTimeSerializationMode.Utc);
        byte[] bytes = Encoding.UTF8.GetBytes(rfc3339);

        entry = archive.CreateEntry(lemonEntryPath, CompressionLevel.Optimal);
        using Stream entryStream = entry.Open();
        entryStream.Write(bytes);

        entry = archive.CreateEntry(melonEntryPath);
        using Stream entryStream2 = entry.Open();
        entryStream2.Write(bytes);
    }
}
