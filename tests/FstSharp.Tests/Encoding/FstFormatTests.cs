using System.Buffers.Binary;
using FstSharp.Encoding;

namespace FstSharp.Tests.Encoding;

public sealed class FstFormatTests
{
    // ReSharper disable once BadListLineBreaks
    private static byte[] BuildFile(int size, bool hasOutputs, ulong keyCount, ulong root)
    {
        byte[] file = new byte[size];
        var random = new Random(42);
        random.NextBytes(file.AsSpan(FstFormat.HeaderSize, size - FstFormat.MinFileSize));
        FstFormat.WriteHeader(file, hasOutputs);
        FstFormat.WriteFooter(file.AsSpan(size - FstFormat.FooterSize), keyCount, root, 0);
        uint crc = Crc32C.Compute(file.AsSpan(0, size - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(size - 4), crc);
        return file;
    }

    [
        Theory,
        InlineData(false, 0UL, 0UL, 28),
        InlineData(true, 5UL, 43UL, 64),
        InlineData(false, 7UL, 8UL, 64)
    ]
    // ReSharper disable once BadListLineBreaks
    public void Parse_RoundTrips(bool hasOutputs, ulong keyCount, ulong root, int size)
    {
        byte[] file = BuildFile(size, hasOutputs, keyCount, root);
        var layout = FstLayout.Parse(new FstBytes(file));
        Assert.Equal(hasOutputs, layout.HasOutputs);
        Assert.Equal(keyCount, layout.KeyCount);
        Assert.Equal(root, layout.RootAddress);
        Assert.Equal((ulong)(size - FstFormat.FooterSize), layout.BodyEnd);
        FstFormat.VerifyChecksum(new FstBytes(file));
    }

    [Fact]
    public void Parse_AcceptsEmptyRoot()
    {
        byte[] file = BuildFile(64, true, 0, FstFormat.EmptyAddress);
        Assert.Equal(FstFormat.EmptyAddress, FstLayout.Parse(new FstBytes(file)).RootAddress);
    }

    [Fact]
    public void Parse_RejectsShortFile()
    {
        byte[] file = BuildFile(28, false, 0, 0);
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file.AsSpan(0, 27))));
    }

    [Fact]
    public void Parse_RejectsBadMagic()
    {
        byte[] file = BuildFile(64, false, 0, 0);
        file[0] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file)));
    }

    [Fact]
    public void Parse_RejectsUnsupportedVersion()
    {
        byte[] file = BuildFile(64, false, 0, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 2);
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file)));
    }

    [Fact]
    public void Parse_RejectsUnknownFlagBit()
    {
        byte[] file = BuildFile(64, false, 0, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), 2);
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file)));
    }

    [
        Theory,
        InlineData(1UL),
        InlineData(7UL)
    ]
    public void Parse_RejectsRootInHeaderRange(ulong root)
    {
        byte[] file = BuildFile(64, false, 0, root);
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file)));
    }

    [
        Theory,
        InlineData(44UL),
        InlineData(45UL),
        InlineData(ulong.MaxValue)
    ]
    public void Parse_RejectsRootAtOrPastBodyEnd(ulong root)
    {
        byte[] file = BuildFile(64, false, 0, root);
        Assert.Throws<InvalidDataException>(() => FstLayout.Parse(new FstBytes(file)));
    }

    [Fact]
    public void VerifyChecksum_DetectsEverySingleBitFlip()
    {
        byte[] file = BuildFile(64, true, 3, 20);
        for (int bit = 0; bit < file.Length * 8; bit++)
        {
            file[bit / 8] ^= (byte)(1 << (bit % 8));
            Assert.Throws<InvalidDataException>(() => FstFormat.VerifyChecksum(new FstBytes(file)));
            file[bit / 8] ^= (byte)(1 << (bit % 8));
        }

        FstFormat.VerifyChecksum(new FstBytes(file));
    }
}
