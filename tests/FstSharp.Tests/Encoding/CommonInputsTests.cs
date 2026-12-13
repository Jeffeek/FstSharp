using FstSharp.Encoding;

namespace FstSharp.Tests.Encoding;

public sealed class CommonInputsTests
{
    [Fact]
    public void Tables_ArePermutationsAndInverse()
    {
        Assert.Equal(256, CommonInputs.Ranks.Length);
        Assert.Equal(256, CommonInputs.Bytes.Length);
        Assert.Equal(Enumerable.Range(0, 256), CommonInputs.Ranks.ToArray().Select(static b => (int)b).Order());
        for (int b = 0; b < 256; b++)
        {
            Assert.Equal(b, CommonInputs.Bytes[CommonInputs.Ranks[b]]);
        }
    }

    [Fact]
    public void ToIndexFromIndex_AreBijectiveOnCommonBytes()
    {
        var seen = new HashSet<byte>();
        for (int b = 0; b < 256; b++)
        {
            byte index = CommonInputs.ToIndex((byte)b);
            if (index == 0)
            {
                continue;
            }

            Assert.InRange(index, 1, 63);
            Assert.True(seen.Add(index));
            Assert.Equal((byte)b, CommonInputs.FromIndex(index));
        }

        Assert.Equal(63, seen.Count);
    }

    [Fact]
    public void ToIndex_MapsRareBytesToZero()
    {
        Assert.Equal(1, CommonInputs.ToIndex((byte)'t'));
        Assert.Equal(0, CommonInputs.ToIndex(0x00));
        Assert.Equal(0, CommonInputs.ToIndex(0xFF));
    }
}
