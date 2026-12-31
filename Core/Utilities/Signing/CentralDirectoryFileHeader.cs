using System;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class CentralDirectoryFileHeader
    {
        public static readonly uint SIGNATURE = 0x02014b50;

        public ushort VersionMadeBy { get; set; }
        public ushort VersionNeeded { get; set; }
        public ushort GeneralPurposeFlag { get; set; }
        public ushort CompressionMethod { get; set; }
        public ushort FileLastModificationTime { get; set; }
        public ushort FileLastModificationDate { get; set; }
        public uint CRC32 { get; set; }
        public uint CompressedSize { get; set; }
        public uint UncompressedSize { get; set; }
        public ushort DiskNumberFileStart { get; set; }
        public ushort InternalFileAttributes { get; set; }
        public uint ExternalFileAttributes { get; set; }
        public uint Offset { get; set; }
        public byte[] FileName { get; set; }
        public byte[] ExtraField { get; set; }
        public byte[] FileComment { get; set; }

        public CentralDirectoryFileHeader(FileMemory memory)
        {
            uint signature = memory.ReadUInt();
            if (signature != SIGNATURE)
                throw new InvalidOperationException("Invalid CentralDirectoryFileHeader signature " + signature.ToString("X8"));

            VersionMadeBy = memory.ReadUShort();
            VersionNeeded = memory.ReadUShort();
            GeneralPurposeFlag = memory.ReadUShort();
            CompressionMethod = memory.ReadUShort();
            FileLastModificationTime = memory.ReadUShort();
            FileLastModificationDate = memory.ReadUShort();
            CRC32 = memory.ReadUInt();
            CompressedSize = memory.ReadUInt();
            UncompressedSize = memory.ReadUInt();
            ushort fileNameLength = memory.ReadUShort();
            ushort extraFieldLength = memory.ReadUShort();
            ushort fileCommentLength = memory.ReadUShort();
            DiskNumberFileStart = memory.ReadUShort();
            InternalFileAttributes = memory.ReadUShort();
            ExternalFileAttributes = memory.ReadUInt();
            Offset = memory.ReadUInt();
            FileName = memory.ReadBytes(fileNameLength);
            ExtraField = memory.ReadBytes(extraFieldLength);
            FileComment = memory.ReadBytes(fileCommentLength);
        }

        public void Write(FileMemory memory)
        {
            memory.WriteUInt(SIGNATURE);
            memory.WriteUShort(VersionMadeBy);
            memory.WriteUShort(VersionNeeded);
            memory.WriteUShort(GeneralPurposeFlag);
            memory.WriteUShort(CompressionMethod);
            memory.WriteUShort(FileLastModificationTime);
            memory.WriteUShort(FileLastModificationDate);
            memory.WriteUInt(CRC32);
            memory.WriteUInt(CompressedSize);
            memory.WriteUInt(UncompressedSize);
            memory.WriteUShort((ushort)FileName.Length);
            memory.WriteUShort((ushort)ExtraField.Length);
            memory.WriteUShort((ushort)FileComment.Length);
            memory.WriteUShort(DiskNumberFileStart);
            memory.WriteUShort(InternalFileAttributes);
            memory.WriteUInt(ExternalFileAttributes);
            memory.WriteUInt(Offset);
            memory.WriteBytes(FileName);
            memory.WriteBytes(ExtraField);
            memory.WriteBytes(FileComment);
        }
    }
}
