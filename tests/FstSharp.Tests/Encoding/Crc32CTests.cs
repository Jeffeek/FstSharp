using FstSharp.Encoding;

namespace FstSharp.Tests.Encoding;

public class Crc32CTests
{
    [Fact]
    public void Compute_MatchesStandardCheckValue() =>
        Assert.Equal(0xE3069283u, Crc32C.Compute("123456789"u8));

    [Fact]
    public void Compute_EmptyIsZero() => Assert.Equal(0u, Crc32C.Compute([]));

    [Fact]
    public void Append_OverRandomSplitsMatchesCompute()
    {
        var random = new Random(777);
        byte[] data = new byte[1000];
        random.NextBytes(data);
        uint expected = Crc32C.Compute(data);
        for (int iteration = 0; iteration < 100; iteration++)
        {
            int a = random.Next(data.Length + 1);
            int b = random.Next(a, data.Length + 1);
            uint state = 0xFFFFFFFFu;
            state = Crc32C.Append(state, data.AsSpan(0, a));
            state = Crc32C.Append(state, data.AsSpan(a, b - a));
            state = Crc32C.Append(state, data.AsSpan(b));
            Assert.Equal(expected, ~state);
        }
    }
}
