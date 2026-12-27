using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace MelonLoader.Installer.Core.Images;

/// <summary>
/// Minimal PNG reader and writer, so Core needs no native image library (it also runs in the browser).
/// Reads every non-interlaced PNG; writes 8-bit RGBA.
/// </summary>
internal static class Png
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length > 8 && data[..8].SequenceEqual(Signature);

    /// <summary>
    /// The value of a tEXt chunk with <paramref name="keyword"/>, or null.
    /// </summary>
    public static string? ReadText(byte[] png, string keyword)
    {
        foreach ((string type, ReadOnlyMemory<byte> data) in Chunks(png))
        {
            if (type != "tEXt")
                continue;
            int separator = data.Span.IndexOf((byte)0);
            if (separator > 0 && Encoding.Latin1.GetString(data.Span[..separator]) == keyword)
                return Encoding.Latin1.GetString(data.Span[(separator + 1)..]);
        }
        return null;
    }

    /// <exception cref="InvalidDataException">Not a PNG, or one this reader doesn't support (interlaced).</exception>
    public static RgbaImage Decode(byte[] png)
    {
        int width = 0, height = 0, bitDepth = 0, colorType = 0;
        byte[]? palette = null, transparency = null;
        using MemoryStream compressed = new();

        foreach ((string type, ReadOnlyMemory<byte> data) in Chunks(png))
        {
            ReadOnlySpan<byte> span = data.Span;
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(span);
                    height = BinaryPrimitives.ReadInt32BigEndian(span[4..]);
                    bitDepth = span[8];
                    colorType = span[9];
                    if (span[12] != 0)
                        throw new InvalidDataException("Interlaced PNGs aren't supported.");
                    break;
                case "PLTE":
                    palette = span.ToArray();
                    break;
                case "tRNS":
                    transparency = span.ToArray();
                    break;
                case "IDAT":
                    compressed.Write(span);
                    break;
            }
        }

        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
            throw new InvalidDataException("Bad PNG size.");

        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException($"Bad PNG color type {colorType}.") };
        int bitsPerPixel = channels * bitDepth;
        int stride = (width * bitsPerPixel + 7) / 8;
        int bytesPerPixel = Math.Max(1, bitsPerPixel / 8);

        byte[] raw = new byte[(stride + 1) * height];
        compressed.Position = 0;
        using (ZLibStream inflate = new(compressed, CompressionMode.Decompress))
            inflate.ReadExactly(raw);

        Unfilter(raw, stride, height, bytesPerPixel);

        RgbaImage image = new(width, height);
        byte[] output = image.Pixels;
        int maxSample = (1 << Math.Min(bitDepth, 8)) - 1;

        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1) + 1;
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                switch (colorType)
                {
                    case 0:
                    {
                        int gray = Sample(raw, row, x, bitDepth, 0, 1);
                        byte g = Scale(gray, bitDepth, maxSample);
                        output[o] = output[o + 1] = output[o + 2] = g;
                        output[o + 3] = transparency != null && transparency.Length >= 2 && gray == BinaryPrimitives.ReadUInt16BigEndian(transparency) ? (byte)0 : (byte)255;
                        break;
                    }
                    case 2:
                    {
                        int r = Sample(raw, row, x, bitDepth, 0, 3), g = Sample(raw, row, x, bitDepth, 1, 3), b = Sample(raw, row, x, bitDepth, 2, 3);
                        output[o] = Scale(r, bitDepth, maxSample);
                        output[o + 1] = Scale(g, bitDepth, maxSample);
                        output[o + 2] = Scale(b, bitDepth, maxSample);
                        bool transparent = transparency != null && transparency.Length >= 6 &&
                            r == BinaryPrimitives.ReadUInt16BigEndian(transparency) &&
                            g == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2)) &&
                            b == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4));
                        output[o + 3] = transparent ? (byte)0 : (byte)255;
                        break;
                    }
                    case 3:
                    {
                        int index = Sample(raw, row, x, bitDepth, 0, 1);
                        if (palette == null || index * 3 + 2 >= palette.Length)
                            throw new InvalidDataException("PNG palette index out of range.");
                        output[o] = palette[index * 3];
                        output[o + 1] = palette[index * 3 + 1];
                        output[o + 2] = palette[index * 3 + 2];
                        output[o + 3] = transparency != null && index < transparency.Length ? transparency[index] : (byte)255;
                        break;
                    }
                    case 4:
                    {
                        byte g = Scale(Sample(raw, row, x, bitDepth, 0, 2), bitDepth, maxSample);
                        output[o] = output[o + 1] = output[o + 2] = g;
                        output[o + 3] = Scale(Sample(raw, row, x, bitDepth, 1, 2), bitDepth, maxSample);
                        break;
                    }
                    case 6:
                        for (int c = 0; c < 4; c++)
                            output[o + c] = Scale(Sample(raw, row, x, bitDepth, c, 4), bitDepth, maxSample);
                        break;
                }
            }
        }

        return image;
    }

    /// <summary>
    /// Writes 8-bit RGBA, with optional tEXt entries.
    /// </summary>
    public static byte[] Encode(RgbaImage image, IReadOnlyDictionary<string, string>? text = null)
    {
        int stride = image.Width * 4;
        byte[] filtered = new byte[(stride + 1) * image.Height];
        for (int y = 0; y < image.Height; y++)
        {
            int row = y * (stride + 1);
            filtered[row] = 4; // Paeth
            for (int i = 0; i < stride; i++)
            {
                int p = y * stride + i;
                byte a = i >= 4 ? image.Pixels[p - 4] : (byte)0;
                byte b = y > 0 ? image.Pixels[p - stride] : (byte)0;
                byte c = i >= 4 && y > 0 ? image.Pixels[p - stride - 4] : (byte)0;
                filtered[row + 1 + i] = (byte)(image.Pixels[p] - Paeth(a, b, c));
            }
        }

        using MemoryStream idat = new();
        using (ZLibStream deflate = new(idat, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(filtered);

        using MemoryStream output = new();
        output.Write(Signature);

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR", header);

        foreach ((string keyword, string value) in text ?? new Dictionary<string, string>())
            WriteChunk(output, "tEXt", Encoding.Latin1.GetBytes(keyword + "\0" + value));

        WriteChunk(output, "IDAT", idat.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static IEnumerable<(string Type, ReadOnlyMemory<byte> Data)> Chunks(byte[] png)
    {
        if (!IsPng(png))
            throw new InvalidDataException("Not a PNG file.");

        int position = 8;
        while (position + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
            if (length < 0 || position + 12 + length > png.Length)
                throw new InvalidDataException("Truncated PNG file.");

            string type = Encoding.ASCII.GetString(png, position + 4, 4);
            yield return (type, png.AsMemory(position + 8, length));
            if (type == "IEND")
                yield break;
            position += 12 + length;
        }
    }

    private static void Unfilter(byte[] raw, int stride, int height, int bpp)
    {
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1);
            int previous = row - (stride + 1);
            byte filter = raw[row];
            for (int i = 0; i < stride; i++)
            {
                int p = row + 1 + i;
                int a = i >= bpp ? raw[p - bpp] : 0;
                int b = y > 0 ? raw[previous + 1 + i] : 0;
                int c = i >= bpp && y > 0 ? raw[previous + 1 + i - bpp] : 0;
                raw[p] = filter switch
                {
                    0 => raw[p],
                    1 => (byte)(raw[p] + a),
                    2 => (byte)(raw[p] + b),
                    3 => (byte)(raw[p] + ((a + b) >> 1)),
                    4 => (byte)(raw[p] + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"Bad PNG filter {filter}."),
                };
            }
        }
    }

    private static byte Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    /// <summary>
    /// Sample <paramref name="channel"/> of pixel <paramref name="x"/>, as its raw value (16-bit for 16-bit images).
    /// </summary>
    private static int Sample(byte[] raw, int row, int x, int bitDepth, int channel, int channels)
    {
        int index = x * channels + channel;
        switch (bitDepth)
        {
            case 8:
                return raw[row + index];
            case 16:
                return (raw[row + index * 2] << 8) | raw[row + index * 2 + 1];
            default:
                int bit = index * bitDepth;
                int shift = 8 - bitDepth - (bit & 7);
                return (raw[row + (bit >> 3)] >> shift) & ((1 << bitDepth) - 1);
        }
    }

    private static byte Scale(int value, int bitDepth, int maxSample) => bitDepth switch
    {
        8 => (byte)value,
        16 => (byte)(value >> 8),
        _ => (byte)(value * 255 / maxSample),
    };

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);

        uint crc = Crc32(Crc32(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc32(uint crc, byte[] data)
    {
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
