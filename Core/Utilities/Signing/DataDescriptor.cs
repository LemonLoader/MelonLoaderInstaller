namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class DataDescriptor
    {
        public static readonly uint SIGNATURE = 0x08074b50;

        /// <summary>
        /// The signature is optional in the zip format; written back only if it was there.
        /// </summary>
        public bool HasSignature { get; set; }
        public uint CRC32 { get; set; }
        public uint CompressedSize { get; set; }
        public uint UncompressedSize { get; set; }

        public DataDescriptor(FileMemory memory)
        {
            uint first = memory.ReadUInt();
            HasSignature = first == SIGNATURE;
            CRC32 = HasSignature ? memory.ReadUInt() : first;
            CompressedSize = memory.ReadUInt();
            UncompressedSize = memory.ReadUInt();
        }

        public void Write(FileMemory memory)
        {
            if (HasSignature)
                memory.WriteUInt(SIGNATURE);
            memory.WriteUInt(CRC32);
            memory.WriteUInt(CompressedSize);
            memory.WriteUInt(UncompressedSize);
        }
    }
}
