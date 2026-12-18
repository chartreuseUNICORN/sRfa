using System;
using System.IO;
using System.IO.Compression;

namespace sRvt.Serialization;

/// <summary>
/// Checks that a gzip file is one complete member before its text is trusted.
/// </summary>
/// <remarks>
/// <see cref="GZipStream"/> does not do this. A file cut short yields the data so far and no error,
/// and for several members joined together net48 stops after the first one, again with no error,
/// while net8 reads them all. So the member is walked here with <see cref="DeflateStream"/>, which
/// stops at the end of the first member on both. The CRC is left to <see cref="GZipStream"/>, which
/// does check it once it gets that far.
/// </remarks>
internal static class GzipFile
{
    private const int Id1 = 0x1F;
    private const int Id2 = 0x8B;

    /// <summary>The CRC-32 and the length, four bytes each.</summary>
    private const int TrailerBytes = 8;

    /// <summary>True when <paramref name="file"/> starts with the gzip identification bytes. Rewinds it.</summary>
    public static bool IsGzip(FileStream file)
    {
        file.Position = 0;
        var isGzip = file.ReadByte() == Id1 && file.ReadByte() == Id2;
        file.Position = 0;
        return isGzip;
    }

    /// <summary>Decompress once, keeping nothing, and check how the file ends. Rewinds it.</summary>
    /// <exception cref="InvalidDataException">The file is truncated or corrupt.</exception>
    /// <exception cref="IOException">The file holds several members.</exception>
    public static void RequireOneCompleteMember(FileStream file)
    {
        SkipHeader(file);

        uint length = 0;
        var compressed = new ByteByByteAtTheEndStream(file);
        using (var deflate = new DeflateStream(compressed, CompressionMode.Decompress))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                length = unchecked(length + (uint)read);
        }

        // The end of the compressed data is within the last read. In a sound file that is one byte,
        // and net48 may have looked a byte or two past the end, into the trailer.
        var remaining = file.Length - file.Position;
        if (remaining > TrailerBytes && AnotherMemberFollows(file, compressed.LastRead))
        {
            throw new IOException(
                $"The file holds several gzip members joined together, which is not supported. Decompress it, or compress it again as one: {file.Name}");
        }

        if (remaining <= 0 || remaining > TrailerBytes || StatedLength(file) != length)
            throw new InvalidDataException("The gzip data does not end where the file does, or not with its own length.");

        file.Position = 0;
    }

    private static void SkipHeader(FileStream file)
    {
        const int headerCrc = 2, extra = 4, name = 8, comment = 16;

        file.Position = 3;
        var flags = Next(file);
        file.Position = 10;

        if ((flags & extra) != 0)
        {
            var extraLength = Next(file) | (Next(file) << 8);
            file.Position += extraLength;
        }

        if ((flags & name) != 0)
            SkipText(file);
        if ((flags & comment) != 0)
            SkipText(file);
        if ((flags & headerCrc) != 0)
            file.Position += 2;
    }

    private static void SkipText(FileStream file)
    {
        while (Next(file) != 0)
        {
        }
    }

    private static int Next(FileStream file)
    {
        var value = file.ReadByte();
        return value >= 0 ? value : throw new InvalidDataException("The file ends inside the gzip header.");
    }

    /// <summary>Looks for the start of a member where one could follow the trailer. Only picks the message.</summary>
    private static bool AnotherMemberFollows(FileStream file, int lastRead)
    {
        const int deflateMethod = 8;

        var position = file.Position;
        var window = new byte[lastRead + TrailerBytes + 3];
        file.Position = position - lastRead;
        var count = 0;
        int read;
        while (count < window.Length && (read = file.Read(window, count, window.Length - count)) > 0)
            count += read;
        file.Position = position;

        for (var i = 0; i + 2 < count; i++)
        {
            if (window[i] == Id1 && window[i + 1] == Id2 && window[i + 2] == deflateMethod)
                return true;
        }

        return false;
    }

    private static uint StatedLength(FileStream file)
    {
        file.Seek(-4, SeekOrigin.End);
        uint stated = 0;
        for (var i = 0; i < 4; i++)
            stated |= (uint)file.ReadByte() << (8 * i);
        return stated;
    }

    /// <summary>
    /// Reads a file in blocks until shortly before its end, then one byte at a time, so that the
    /// file's position after decompressing says where the compressed data ended.
    /// </summary>
    private sealed class ByteByByteAtTheEndStream(FileStream file) : Stream
    {
        private const int SingleBytes = 64;

        public int LastRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var block = Math.Max(1, file.Length - file.Position - SingleBytes);
            var read = file.Read(buffer, offset, (int)Math.Min(count, block));
            if (read > 0)
                LastRead = read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
