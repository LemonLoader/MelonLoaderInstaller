using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class FileMemory : IDisposable, IAsyncDisposable
    {
        public Stream Stream { get; private set; }

        public long Position
        {
            get { return Stream.Position; }
            set { Stream.Position = value; }
        }

        public FileMemory(Stream stream)
        {
            this.Stream = stream;
        }

        public void Dispose()
        {
            Stream.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            return Stream.DisposeAsync();
        }

        public long Length()
        {
            return Stream.Length;
        }

        public void WriteByte(byte value)
        {
            Stream.WriteByte(value);
        }

        public byte ReadBytes()
        {
            return (byte) Stream.ReadByte();
        }

        public void WriteBytes(byte[] bytes)
        {
            Stream.Write(bytes, 0, bytes.Length);
        }

        public byte[] ReadBytes(int count)
        {
            byte[] bytes = new byte[count];
            Stream.ReadExactly(bytes, 0, count);
            return bytes;
        }

        public short ReadShort()
        {
            return BitConverter.ToInt16(ReadBytes(2), 0);
        }

        public void WriteShort(short value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        public ushort ReadUShort()
        {
            return BitConverter.ToUInt16(ReadBytes(2), 0);
        }

        public void WriteUShort(ushort value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        /// <summary>
        /// Copies <paramref name="count"/> bytes from the current position to <paramref name="destination"/>, in chunks.
        /// </summary>
        public void CopyTo(FileMemory destination, long count)
        {
            byte[] buffer = new byte[Math.Min(count, 1024 * 1024)];
            while (count > 0)
            {
                int chunk = (int)Math.Min(count, buffer.Length);
                Stream.ReadExactly(buffer, 0, chunk);
                destination.Stream.Write(buffer, 0, chunk);
                count -= chunk;
            }
        }

        public int ReadInt()
        {
            return BitConverter.ToInt32(ReadBytes(4), 0);
        }

        public void WriteInt(int value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        public uint ReadUInt()
        {
            return BitConverter.ToUInt32(ReadBytes(4), 0);
        }

        public void WriteUInt(uint value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        public long ReadLong()
        {
            return BitConverter.ToInt64(ReadBytes(8), 0);
        }

        public void WriteLong(long value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        public ulong ReadULong()
        {
            return BitConverter.ToUInt64(ReadBytes(8), 0);
        }

        public void WriteULong(ulong value)
        {
            WriteBytes(BitConverter.GetBytes(value));
        }

        public string ReadString(int count)
        {
            return Encoding.UTF8.GetString(ReadBytes(count));
        }

        public void WriteString(string value)
        {
            WriteBytes(Encoding.UTF8.GetBytes(value));
        }

        public static int StringLength(string value)
        {
            return Encoding.UTF8.GetBytes(value).Length;
        }
    }
}
