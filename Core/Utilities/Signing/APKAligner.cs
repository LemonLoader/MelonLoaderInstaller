using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class APKAligner
    {
        /// <summary>
        /// Pads stored (uncompressed) entries so their data starts on a 4-byte boundary. Streams through a temporary
        /// file next to the APK, so memory use doesn't grow with the APK's size.
        /// </summary>
        public static void AlignApk(string path)
        {
            string tempPath = path + ".aligning";
            try
            {
                using (FileMemory memory = new(new FileStream(path, FileMode.Open, FileAccess.Read)))
                using (FileMemory outMemory = new(new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite)))
                {
                    Align(memory, outMemory);
                }

                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        private static void Align(FileMemory memory, FileMemory outMemory)
        {
            EndOfCentralDirectory eocd = EndOfCentralDirectory.Find(memory, out _);
            List<CentralDirectoryFileHeader> cDs = [];

            memory.Position = eocd.OffsetOfCD;
            for (int i = 0; i < eocd.NumberOfCDsOnDisk; i++)
            {
                CentralDirectoryFileHeader cd = new(memory);
                long nextCD = memory.Position;

                memory.Position = cd.Offset;
                LocalFileHeader lfh = new(memory);
                if (lfh.CompressionMethod == 0)
                {
                    long dataStart = outMemory.Position + LocalFileHeader.FixedSize + lfh.FileName.Length + lfh.ExtraField.Length;
                    int padding = (int)(dataStart % 4);
                    if (padding > 0)
                        lfh.ExtraField = lfh.ExtraField.Concat(new byte[4 - padding]).ToArray();
                }

                cd.Offset = ToZipOffset(outMemory.Position);
                lfh.Write(outMemory);
                memory.CopyTo(outMemory, cd.CompressedSize);
                if ((lfh.GeneralPurposeFlag & 0x08) != 0)
                    new DataDescriptor(memory).Write(outMemory);

                cDs.Add(cd);
                memory.Position = nextCD;
            }

            eocd.OffsetOfCD = ToZipOffset(outMemory.Position);
            foreach (CentralDirectoryFileHeader cd in cDs)
                cd.Write(outMemory);

            eocd.NumberOfCDs = (ushort)cDs.Count;
            eocd.NumberOfCDsOnDisk = (ushort)cDs.Count;
            eocd.SizeOfCD = (uint)(outMemory.Position - eocd.OffsetOfCD);
            eocd.Write(outMemory);
        }

        /// <summary>
        /// Zip offsets are 32-bit; Android can't install APKs that would need ZIP64 anyway.
        /// </summary>
        internal static uint ToZipOffset(long position) => position <= uint.MaxValue
            ? (uint)position
            : throw new IOException("The APK is larger than 4 GB, which Android can't install.");
    }
}
