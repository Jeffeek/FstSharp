using System.Buffers.Binary;
using System.Numerics;

namespace FstSharp.Tests.Io;

internal static class Relocation
{
    private const int _headerSize = 8;
    private const int _footerSize = 20;

    public static void Relocate(byte[] fst, long padding, string path)
    {
        ReadOnlySpan<byte> header = fst.AsSpan(0, _headerSize);
        ReadOnlySpan<byte> body = fst.AsSpan(_headerSize, fst.Length - _headerSize - _footerSize);
        byte[] footer = fst[^_footerSize..];
        ulong root = BinaryPrimitives.ReadUInt64LittleEndian(footer.AsSpan(8));
        if (root != 0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(8), root + (ulong)padding);
        }

        uint crc = Append(0xFFFFFFFFu, header);
        crc = AppendZeros(crc, padding);
        crc = Append(crc, body);
        crc = Append(crc, footer.AsSpan(0, _footerSize - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(_footerSize - 4), ~crc);

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(header);
        stream.SetLength(_headerSize + padding);
        stream.Position = _headerSize + padding;
        stream.Write(body);
        stream.Write(footer);
    }

    private static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = BitOperations.Crc32C(crc, b);
        }

        return crc;
    }

    private static uint AppendZeros(uint crc, long count)
    {
        for (long i = 0; i < count / 8; i++)
        {
            crc = BitOperations.Crc32C(crc, 0UL);
        }

        for (long i = 0; i < count % 8; i++)
        {
            crc = BitOperations.Crc32C(crc, 0);
        }

        return crc;
    }
}
