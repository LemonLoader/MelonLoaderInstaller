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

    /// <summary>
    /// Adds <paramref name="dex"/> to the APK at <paramref name="apkPath"/>, replacing any dex that defines
    /// <paramref name="replacingClass"/> (e.g. an older version of the same library from an earlier patch).
    /// </summary>
    /// <param name="replacingClass">A class descriptor such as <c>Lcom/example/Foo;</c>. Android uses the first
    /// definition of a class it finds, so an older copy left in the APK would win over the new one.</param>
    /// <returns>The entry name the dex ended up as.</returns>
    public static string Add(string apkPath, byte[] dex, string? replacingClass)
    {
        using FileStream zipStream = new(apkPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Update);
        return Add(archive, dex, replacingClass);
    }

    /// <inheritdoc cref="Add(string, byte[])"/>
    public static string Add(ZipArchive apk, byte[] dex) => Add(apk, dex, null);

    /// <inheritdoc cref="Add(string, byte[], string?)"/>
    public static string Add(ZipArchive apk, byte[] dex, string? replacingClass)
    {
        if (!IsDex(dex))
            throw new ArgumentException("Not a dex file (missing the \"dex\\n\" header).", nameof(dex));

        Dictionary<int, ZipArchiveEntry> existing = Entries(apk);

        foreach ((int index, ZipArchiveEntry entry) in existing)
        {
            if (entry.Length == dex.Length && ReadAll(entry).AsSpan().SequenceEqual(dex))
                return NameFor(index);
        }

        if (replacingClass != null)
        {
            int[] stale = existing.Where(e => Defines(ReadAll(e.Value), replacingClass)).Select(e => e.Key).Order().ToArray();
            if (stale.Length > 0)
            {
                Overwrite(existing[stale[0]], dex);
                // Normally there is only one; drop any others and close the gaps they leave
                foreach (int index in stale.Skip(1).Reverse())
                    RemoveAndCompact(apk, index);
                return NameFor(stale[0]);
            }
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
    /// Whether <paramref name="dex"/> defines the class <paramref name="descriptor"/> (e.g. <c>Lcom/example/Foo;</c>).
    /// </summary>
    public static bool Defines(byte[] dex, string descriptor) => DefinedClasses(dex).Contains(descriptor);

    /// <summary>
    /// Descriptors of the classes defined in <paramref name="dex"/>, e.g. <c>Lcom/example/Foo;</c>.
    /// </summary>
    public static IEnumerable<string> DefinedClasses(byte[] dex)
    {
        if (!IsDex(dex) || dex.Length < 0x70)
            yield break;

        uint stringIdsOff = U32(dex, 0x3C);
        uint typeIdsSize = U32(dex, 0x40), typeIdsOff = U32(dex, 0x44);
        uint classDefsSize = U32(dex, 0x60), classDefsOff = U32(dex, 0x64);

        for (uint i = 0; i < classDefsSize; i++)
        {
            uint typeIndex = U32(dex, classDefsOff + i * 32);
            if (typeIndex >= typeIdsSize)
                continue;
            uint stringIndex = U32(dex, typeIdsOff + typeIndex * 4);
            yield return ReadDexString(dex, U32(dex, stringIdsOff + stringIndex * 4));
        }
    }

    private static bool IsDex(byte[] data) => data.Length >= 8 && data[0] == 'd' && data[1] == 'e' && data[2] == 'x' && data[3] == '\n';

    private static uint U32(byte[] data, uint offset) => offset + 4 <= data.Length
        ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset))
        : throw new InvalidDataException("Truncated dex file.");

    private static string ReadDexString(byte[] dex, uint offset)
    {
        int position = (int)offset;
        while (position < dex.Length && (dex[position++] & 0x80) != 0) { } // skip the uleb128 UTF-16 length
        int end = Array.IndexOf(dex, (byte)0, position);
        if (end < 0)
            throw new InvalidDataException("Truncated dex file.");
        // MUTF-8; class names are ASCII in practice
        return System.Text.Encoding.UTF8.GetString(dex, position, end - position);
    }

    private static void Overwrite(ZipArchiveEntry entry, byte[] data)
    {
        using Stream stream = entry.Open();
        stream.SetLength(0);
        stream.Write(data);
    }

    private static void RemoveAndCompact(ZipArchive apk, int index)
    {
        Dictionary<int, ZipArchiveEntry> entries = Entries(apk);
        entries[index].Delete();
        for (int next = index + 1; entries.TryGetValue(next, out ZipArchiveEntry? entry); next++)
        {
            byte[] data = ReadAll(entry);
            entry.Delete();
            using Stream stream = apk.CreateEntry(NameFor(next - 1), CompressionLevel.Optimal).Open();
            stream.Write(data);
        }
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
