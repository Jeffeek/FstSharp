using System.Buffers.Binary;

namespace FstSharp.Encoding;

internal static class FstFormat
{
    public const ushort Version = 1;
    public const int HeaderSize = 8;
    public const int FooterSize = 20;
    public const int MinFileSize = HeaderSize + FooterSize;
    public const ulong EmptyAddress = 0;
    public const ushort HasOutputsFlag = 1;
    private const ulong _maxChecksumChunk = 1UL << 30;

    public static ReadOnlySpan<byte> Magic => "FSTS"u8;

    public static void WriteHeader(Span<byte> destination, bool hasOutputs)
    {
        Magic.CopyTo(destination);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[6..], hasOutputs ? HasOutputsFlag : (ushort)0);
    }

    // ReSharper disable once BadListLineBreaks
    public static void WriteFooter(Span<byte> destination, ulong keyCount, ulong root, uint crc)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination, keyCount);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], root);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], crc);
    }

    public static void VerifyChecksum(FstBytes file)
    {
        if (file.Length < MinFileSize)
        {
            throw new InvalidDataException("File is too short.");
        }

        ulong end = file.Length - 4;
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(end, 4));
        uint state = 0xFFFFFFFFu;
        ulong offset = 0;
        while (offset < end)
        {
            int chunk = (int)Math.Min(end - offset, _maxChecksumChunk);
            state = Crc32C.Append(state, file.Slice(offset, chunk));
            offset += (ulong)chunk;
        }

        if (~state != stored)
        {
            throw new InvalidDataException("Checksum mismatch.");
        }
    }
}

internal readonly struct FstLayout
{
    // ReSharper disable once BadListLineBreaks
    private FstLayout(bool hasOutputs, ulong keyCount, ulong rootAddress, ulong bodyEnd)
    {
        HasOutputs = hasOutputs;
        KeyCount = keyCount;
        RootAddress = rootAddress;
        BodyEnd = bodyEnd;
    }

    public bool HasOutputs { get; }

    public ulong KeyCount { get; }

    public ulong RootAddress { get; }

    public ulong BodyEnd { get; }

    public static FstLayout Parse(FstBytes file)
    {
        if (file.Length < FstFormat.MinFileSize)
        {
            throw new InvalidDataException("File is too short.");
        }

        if (!file.Slice(0, 4).SequenceEqual(FstFormat.Magic))
        {
            throw new InvalidDataException("Bad magic.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(4, 2)) != FstFormat.Version)
        {
            throw new InvalidDataException("Unsupported version.");
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(6, 2));
        if ((flags & ~FstFormat.HasOutputsFlag) != 0)
        {
            throw new InvalidDataException("Unknown flags.");
        }

        ulong bodyEnd = file.Length - FstFormat.FooterSize;
        ReadOnlySpan<byte> footer = file.Slice(bodyEnd, FstFormat.FooterSize);
        ulong keyCount = BinaryPrimitives.ReadUInt64LittleEndian(footer);
        ulong root = BinaryPrimitives.ReadUInt64LittleEndian(footer[8..]);
        if (root != FstFormat.EmptyAddress && (root < FstFormat.HeaderSize || root >= bodyEnd))
        {
            throw new InvalidDataException("Root address is out of range.");
        }

        return new FstLayout((flags & FstFormat.HasOutputsFlag) != 0, keyCount, root, bodyEnd);
    }
}
