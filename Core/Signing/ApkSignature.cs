using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Reads the signer certificates from an APK's signing block (APK Signature Scheme v2 and v3).
/// </summary>
public static class ApkSignature
{
    private const uint V2BlockId = 0x7109871a;
    private const uint V3BlockId = 0xf05368c0;
    private static readonly byte[] BlockMagic = Encoding.ASCII.GetBytes("APK Sig Block 42");

    /// <summary>
    /// DER certificates of every v2/v3 signer, or an empty list if the APK has no v2/v3 signature (e.g. v1 only).
    /// Only the end of the file is read, so this is cheap even for large APKs.
    /// </summary>
    public static IReadOnlyList<byte[]> GetSignerCertificates(string apkPath)
    {
        using FileStream stream = File.OpenRead(apkPath);
        List<byte[]> certificates = [];

        if (FindSigningBlock(stream) is not byte[] pairs)
            return certificates;

        ReadOnlySpan<byte> rest = pairs;
        while (rest.Length >= 12)
        {
            long length = BinaryPrimitives.ReadInt64LittleEndian(rest);
            if (length < 4 || length > rest.Length - 8)
                break;

            uint id = BinaryPrimitives.ReadUInt32LittleEndian(rest[8..]);
            ReadOnlySpan<byte> value = rest.Slice(12, (int)length - 4);
            if (id is V2BlockId or V3BlockId)
                ReadSigners(value, certificates);

            rest = rest[(8 + (int)length)..];
        }

        return certificates;
    }

    // signers: [len-prefixed signer]*; signer: [len-prefixed signed data] ...; signed data: [len-prefixed digests][len-prefixed certificates] ...
    // v2 and v3 share this prefix.
    private static void ReadSigners(ReadOnlySpan<byte> value, List<byte[]> certificates)
    {
        ReadOnlySpan<byte> signers = LengthPrefixed(ref value);
        while (signers.Length > 0)
        {
            ReadOnlySpan<byte> signer = LengthPrefixed(ref signers);
            ReadOnlySpan<byte> signedData = LengthPrefixed(ref signer);
            LengthPrefixed(ref signedData); // digests
            ReadOnlySpan<byte> certs = LengthPrefixed(ref signedData);
            while (certs.Length > 0)
                certificates.Add(LengthPrefixed(ref certs).ToArray());
        }
    }

    private static ReadOnlySpan<byte> LengthPrefixed(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new InvalidDataException("Truncated APK signing block.");

        int length = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (length < 0 || length > data.Length - 4)
            throw new InvalidDataException("Invalid length in APK signing block.");

        ReadOnlySpan<byte> item = data.Slice(4, length);
        data = data[(4 + length)..];
        return item;
    }

    /// <summary>
    /// The id-value pairs of the signing block, which sits right before the central directory, or null if there is none.
    /// </summary>
    private static byte[]? FindSigningBlock(FileStream stream)
    {
        // End of central directory: 22 bytes plus a comment of up to 64 KiB
        int tailLength = (int)Math.Min(stream.Length, 22 + 0xFFFF);
        byte[] tail = new byte[tailLength];
        stream.Seek(-tailLength, SeekOrigin.End);
        stream.ReadExactly(tail);

        int eocd = -1;
        for (int i = tailLength - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == 0x06054b50)
            {
                eocd = i;
                break;
            }
        }

        if (eocd < 0)
            throw new InvalidDataException("Not a zip file.");

        long centralDirectory = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 16));
        if (centralDirectory < 24 + 8)
            return null;

        // Footer: block size (8 bytes) + magic (16 bytes)
        byte[] footer = new byte[24];
        stream.Seek(centralDirectory - 24, SeekOrigin.Begin);
        stream.ReadExactly(footer);
        if (!footer.AsSpan(8).SequenceEqual(BlockMagic))
            return null;

        long blockSize = BinaryPrimitives.ReadInt64LittleEndian(footer);
        long pairsLength = blockSize - 24;
        if (pairsLength < 0 || pairsLength > 64 * 1024 * 1024 || centralDirectory - 24 - pairsLength < 8)
            throw new InvalidDataException("Invalid APK signing block size.");

        byte[] pairs = new byte[pairsLength];
        stream.Seek(centralDirectory - 24 - pairsLength, SeekOrigin.Begin);
        stream.ReadExactly(pairs);
        return pairs;
    }
}
