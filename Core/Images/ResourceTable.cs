using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MelonLoader.Installer.Core.Images;

/// <summary>
/// Just enough of a resources.arsc reader to find the files a resource id points to (e.g. every density of an icon).
/// </summary>
internal sealed class ResourceTable
{
    private const ushort StringPoolType = 0x0001, TableType = 0x0002, PackageType = 0x0200, TypeType = 0x0201;
    private const byte ValueReference = 0x01, ValueString = 0x03;

    private readonly byte[] _data;
    private readonly string[] _strings = [];
    private readonly List<int> _packages = [];

    public ResourceTable(byte[] arsc)
    {
        _data = arsc;
        if (arsc.Length < 12 || U16(0) != TableType)
            throw new InvalidDataException("Not a resource table.");

        int position = U16(2);
        while (position + 8 <= arsc.Length)
        {
            ushort type = U16(position);
            int size = (int)U32(position + 4);
            if (size < 8 || position + size > arsc.Length)
                throw new InvalidDataException("Truncated resource table.");

            if (type == StringPoolType && _strings.Length == 0)
                _strings = ReadStringPool(position);
            else if (type == PackageType)
                _packages.Add(position);
            position += size;
        }
    }

    /// <summary>
    /// File paths (e.g. res/mipmap-xxxhdpi-v4/app_icon.png) for <paramref name="resourceId"/> across all configurations,
    /// following references to other resources.
    /// </summary>
    public IReadOnlyList<string> FindFiles(int resourceId)
    {
        HashSet<string> files = [];
        Collect(resourceId, files, depth: 0);
        return files.ToArray();
    }

    private void Collect(int resourceId, HashSet<string> files, int depth)
    {
        if (depth > 8)
            return;

        int packageId = (resourceId >> 24) & 0xFF, typeId = (resourceId >> 16) & 0xFF, entryId = resourceId & 0xFFFF;
        foreach (int package in _packages)
        {
            if (U32(package + 8) != packageId)
                continue;

            int end = package + (int)U32(package + 4);
            for (int chunk = package + U16(package + 2); chunk + 8 <= end; chunk += (int)U32(chunk + 4))
            {
                if (U32(chunk + 4) < 8)
                    break;
                if (U16(chunk) != TypeType || _data[chunk + 8] != typeId)
                    continue;

                if (FindEntry(chunk, entryId) is not int entry)
                    continue;

                ushort flags = U16(entry + 2);
                if ((flags & 0x0001) != 0) // complex (bag) entry
                    continue;

                byte dataType;
                uint value;
                if ((flags & 0x0008) != 0) // compact entry
                {
                    dataType = (byte)(flags >> 8);
                    value = U32(entry + 4);
                }
                else
                {
                    dataType = _data[entry + 8 + 3];
                    value = U32(entry + 8 + 4);
                }

                if (dataType == ValueString && value < _strings.Length)
                    files.Add(_strings[value]);
                else if (dataType == ValueReference && value != 0)
                    Collect((int)value, files, depth + 1);
            }
        }
    }

    /// <returns>The offset of the entry in this type chunk, or null if this configuration doesn't have it.</returns>
    private int? FindEntry(int chunk, int entryId)
    {
        byte flags = _data[chunk + 9];
        int entryCount = (int)U32(chunk + 12);
        int entriesStart = chunk + (int)U32(chunk + 16);
        int offsets = chunk + U16(chunk + 2);

        if ((flags & 0x01) != 0) // sparse: sorted (index, offset / 4) pairs
        {
            for (int i = 0; i < entryCount; i++)
            {
                if (U16(offsets + i * 4) == entryId)
                    return entriesStart + U16(offsets + i * 4 + 2) * 4;
            }
            return null;
        }

        if (entryId >= entryCount)
            return null;

        if ((flags & 0x02) != 0) // 16-bit offsets, divided by 4
        {
            ushort offset16 = U16(offsets + entryId * 2);
            return offset16 == 0xFFFF ? null : entriesStart + offset16 * 4;
        }

        uint offset = U32(offsets + entryId * 4);
        return offset == 0xFFFFFFFF ? null : entriesStart + (int)offset;
    }

    private string[] ReadStringPool(int chunk)
    {
        int count = (int)U32(chunk + 8);
        bool utf8 = (U32(chunk + 16) & (1 << 8)) != 0;
        int stringsStart = chunk + (int)U32(chunk + 20);
        int offsets = chunk + U16(chunk + 2);

        string[] strings = new string[count];
        for (int i = 0; i < count; i++)
        {
            int position = stringsStart + (int)U32(offsets + i * 4);
            if (utf8)
            {
                SkipLength8(ref position); // length in UTF-16 units
                int length = ReadLength8(ref position);
                strings[i] = Encoding.UTF8.GetString(_data, position, length);
            }
            else
            {
                int length = U16(position);
                position += 2;
                if ((length & 0x8000) != 0)
                {
                    length = ((length & 0x7FFF) << 16) | U16(position);
                    position += 2;
                }
                strings[i] = Encoding.Unicode.GetString(_data, position, length * 2);
            }
        }
        return strings;
    }

    private void SkipLength8(ref int position) => ReadLength8(ref position);

    private int ReadLength8(ref int position)
    {
        int length = _data[position++];
        if ((length & 0x80) != 0)
            length = ((length & 0x7F) << 8) | _data[position++];
        return length;
    }

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset));
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset));
}
