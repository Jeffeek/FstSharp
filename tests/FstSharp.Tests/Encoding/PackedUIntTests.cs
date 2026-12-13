using FstSharp.Encoding;

namespace FstSharp.Tests.Encoding;

public sealed class PackedUIntTests
{
    [
        Theory,
        InlineData(0UL, 1),
        InlineData(1UL, 1),
        InlineData(255UL, 1),
        InlineData(256UL, 2),
        InlineData(65535UL, 2),
        InlineData(65536UL, 3),
        InlineData((1UL << 56) - 1, 7),
        InlineData(1UL << 56, 8),
        InlineData(ulong.MaxValue, 8)
    ]
    public void PackSize_ReturnsSmallestWidth(ulong value, int expected)
    {
        Assert.Equal(expected, PackedUInt.PackSize(value));
        Assert.Equal(value == 0 ? 0 : expected, PackedUInt.OutputSize(value));
    }

    [Fact]
    public void WriteRead_RoundTripsEveryWidth()
    {
        var random = new Random(12345);
        Span<byte> buffer = stackalloc byte[8];
        for (int width = 1; width <= 8; width++)
        {
            for (int iteration = 0; iteration < 200; iteration++)
            {
                ulong value = (ulong)random.NextInt64() << 1 ^ (ulong)random.NextInt64();
                if (width < 8)
                {
                    value &= (1UL << (width * 8)) - 1;
                }

                buffer.Clear();
                PackedUInt.Write(buffer, value, width);
                Assert.Equal(value, PackedUInt.Read(buffer, width));
                Assert.True(PackedUInt.PackSize(value) <= width);
            }
        }
    }

    [Fact]
    public void Write_IsLittleEndian()
    {
        Span<byte> buffer = stackalloc byte[3];
        PackedUInt.Write(buffer, 0x030201, 3);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer.ToArray());
    }

    [Fact]
    public void Read_WidthZeroReturnsZero() => Assert.Equal(0UL, PackedUInt.Read([], 0));
}
