using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Adds dex files to an APK under the next free classesN.dex name.
/// </summary>
/// <remarks>
/// Android loads classes.dex, classes2.dex, classes3.dex, ... and stops at the first missing number, so a dex is
/// added at the first gap. Classes in an added dex are on the app's class loader from startup, so they can be used
/// as activities, services and receivers in the manifest.
/// <code>
/// public override bool Run(Patcher patcher)
/// {
///     patcher.AddDex(File.ReadAllBytes("MyMod.dex"));
///     return true;
/// }
/// </code>
/// </remarks>
public static partial class ApkDex
{
    [GeneratedRegex(@"^classes(\d*)\.dex$")]
    private static partial Regex DexName();

    /// <summary>
    /// Adds <paramref name="dex"/> to the APK at <paramref name="apkPath"/>.
    /// </summary>
    /// <returns>The entry name it was added as, or the name of an identical dex already in the APK (e.g. when repatching).</returns>
    public static string Add(string apkPath, byte[] dex)
    {
        using FileStream zipStream = new(apkPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Update);
        return Add(archive, dex);
    }

    /// <inheritdoc cref="Add(string, byte[])"/>
    public static string Add(ZipArchive apk, byte[] dex)
    {
        if (dex.Length < 8 || dex[0] != 'd' || dex[1] != 'e' || dex[2] != 'x' || dex[3] != '\n')
            throw new ArgumentException("Not a dex file (missing the \"dex\\n\" header).", nameof(dex));

        Dictionary<int, ZipArchiveEntry> existing = Entries(apk);

        foreach ((int index, ZipArchiveEntry entry) in existing)
        {
            if (entry.Length == dex.Length && ReadAll(entry).AsSpan().SequenceEqual(dex))
                return NameFor(index);
        }

        int next = 1;
        while (existing.ContainsKey(next))
            next++;

        string name = NameFor(next);
        using Stream stream = apk.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(dex);
        return name;
    }

    /// <summary>
    /// Names of the APK's dex files, in load order.
    /// </summary>
    public static IReadOnlyList<string> List(ZipArchive apk) =>
        Entries(apk).Keys.Order().Select(NameFor).ToArray();

    /// <summary>
    /// classes.dex is number 1, then classes2.dex, classes3.dex, ...
    /// </summary>
    private static string NameFor(int index) => index == 1 ? "classes.dex" : $"classes{index}.dex";

    private static Dictionary<int, ZipArchiveEntry> Entries(ZipArchive apk)
    {
        Dictionary<int, ZipArchiveEntry> entries = [];
        foreach (ZipArchiveEntry entry in apk.Entries)
        {
            Match match = DexName().Match(entry.FullName);
            if (!match.Success)
                continue;

            string number = match.Groups[1].Value;
            if (number.Length == 0)
                entries[1] = entry;
            else if (int.TryParse(number, out int index) && index >= 2 && number[0] != '0')
                entries[index] = entry;
        }
        return entries;
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
