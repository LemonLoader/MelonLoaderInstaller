using System.IO;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class EndOfCentralDirectory
    {
        public static readonly uint SIGNATURE = 0x06054b50;

        private const int FixedSize = 22;

        public ushort NumberOfDisk { get; set; }
        public ushort CDStartDisk { get; set; }
        public ushort NumberOfCDsOnDisk { get; set; }
        public ushort NumberOfCDs { get; set; }
        public uint SizeOfCD { get; set; }
        public uint OffsetOfCD { get; set; }
        public byte[] Comment { get; set; }

        public EndOfCentralDirectory(FileMemory memory)
        {
            uint signature = memory.ReadUInt();
            if (signature != SIGNATURE)
                throw new InvalidDataException("Invalid EndOfCentralDirectory signature " + signature.ToString("X8"));

            NumberOfDisk = memory.ReadUShort();
            CDStartDisk = memory.ReadUShort();
            NumberOfCDsOnDisk = memory.ReadUShort();
            NumberOfCDs = memory.ReadUShort();
            SizeOfCD = memory.ReadUInt();
            OffsetOfCD = memory.ReadUInt();
            ushort commentLength = memory.ReadUShort();
            Comment = memory.ReadBytes(commentLength);
        }

        /// <summary>
        /// Finds and reads the end of central directory record, searching back over a possible comment.
        /// </summary>
        public static EndOfCentralDirectory Find(FileMemory memory, out long position)
        {
            long lowest = System.Math.Max(0, memory.Length() - FixedSize - ushort.MaxValue);
            for (position = memory.Length() - FixedSize; position >= lowest; position--)
            {
                memory.Position = position;
                if (memory.ReadUInt() == SIGNATURE)
                {
                    memory.Position = position;
                    return new EndOfCentralDirectory(memory);
                }
            }

            throw new InvalidDataException("Not a valid APK: no end of central directory record was found.");
        }

        public void Write(FileMemory memory)
        {
            memory.WriteUInt(SIGNATURE);
            memory.WriteUShort(NumberOfDisk);
            memory.WriteUShort(CDStartDisk);
            memory.WriteUShort(NumberOfCDsOnDisk);
            memory.WriteUShort(NumberOfCDs);
            memory.WriteUInt(SizeOfCD);
            memory.WriteUInt(OffsetOfCD);
            memory.WriteUShort((ushort)Comment.Length);
            memory.WriteBytes(Comment);
        }
    }
}
