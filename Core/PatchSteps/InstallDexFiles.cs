using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace MelonLoader.Installer.Core.PatchSteps;

internal partial class InstallDexFiles : SyncPatchStep
{
    public override string Name => "Install dex files";

    [GeneratedRegex(@"^classes(\d*)\.dex$")]
    private static partial Regex DexName();

    protected override bool Run(Patcher patcher)
    {
        // newer lemon versions use .NET's android-arm64 runtime, whose crypto needs Java classes from a dex
        string nativePath = Path.Combine(patcher.Info.LemonDataDirectory, "dotnet", "native");
        if (!Directory.Exists(nativePath))
        {
            patcher.Logger.Info("This MelonLoader build has no .NET dex file to install.");
            return true;
        }

        string dexPath = Path.Combine(nativePath, "libSystem.Security.Cryptography.Native.Android.dex");
        if (!File.Exists(dexPath))
        {
            patcher.Logger.Error(".NET runtime doesn't contain a required dex file, the patched app may not function!");
            return true;
        }

        byte[] dex = File.ReadAllBytes(dexPath);

        using FileStream zipStream = new(patcher.Info.OutputBaseApkPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Update);

        var dexEntries = archive.Entries.Where(e => DexName().IsMatch(e.FullName)).ToArray();

        // repatching: already added by an earlier patch
        if (dexEntries.Any(e => e.Length == dex.Length && ReadAll(e).AsSpan().SequenceEqual(dex)))
        {
            patcher.Logger.Info("The .NET dex file is already in the APK");
            return true;
        }

        // classes.dex counts as 1, then classes2.dex, classes3.dex, ...
        int next = dexEntries
            .Select(e => DexName().Match(e.FullName).Groups[1].Value)
            .Select(n => n.Length == 0 ? 1 : int.Parse(n))
            .DefaultIfEmpty(0)
            .Max() + 1;

        string name = next == 1 ? "classes.dex" : $"classes{next}.dex";
        patcher.Logger.Info($"Adding the .NET dex file to the APK as {name}");

        using (Stream entryStream = archive.CreateEntry(name, CompressionLevel.Optimal).Open())
            entryStream.Write(dex);

        return true;
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}