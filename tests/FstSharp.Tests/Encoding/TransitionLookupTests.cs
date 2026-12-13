using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Encoding;

public sealed class TransitionLookupTests
{
    private const int _garbage = 64;

    private static ulong ValueOf(byte input) => input * 1_000_003UL + 5;

    private static byte[] Build(IEnumerable<byte> inputs)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, true))
        {
            foreach (byte input in inputs)
            {
                builder.Insert([input, 1], ValueOf(input));
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static IEnumerable<byte[]> Subsets(int n)
    {
        if (n < 256)
        {
            for (int seed = 1; seed <= 3; seed++)
            {
                var random = new Random(seed * 1000 + n);
                yield return [.. Enumerable.Range(0, 256).OrderBy(_ => random.Next()).Take(n).Select(static b => (byte)b).Order()];
            }
        }

        yield return [.. Enumerable.Range(0, n).Select(static b => (byte)b)];
        yield return [.. Enumerable.Range(256 - n, n).Select(static b => (byte)b)];
    }

    // ReSharper disable once SuggestBaseTypeForParameter
    private static void CheckAllBytes(FstMap map, byte[] inputs)
    {
        var expected = new HashSet<byte>(inputs);
        Assert.Equal((ulong)inputs.Length, map.Count);
        for (int b = 0; b < 256; b++)
        {
            byte input = (byte)b;
            bool found = map.TryGetValue([input, 1], out ulong value);
            Assert.Equal(expected.Contains(input), found);
            Assert.Equal(found ? ValueOf(input) : 0UL, value);
            Assert.False(map.ContainsKey([input]));
        }
    }

    [
        Theory,
        InlineData(1),
        InlineData(2),
        InlineData(3),
        InlineData(15),
        InlineData(16),
        InlineData(17),
        InlineData(31),
        InlineData(32),
        InlineData(33),
        InlineData(63),
        InlineData(64),
        InlineData(65),
        InlineData(127),
        InlineData(128),
        InlineData(255),
        InlineData(256)
    ]
    public void RootLookup_MatchesReferenceForEveryByte(int n)
    {
        foreach (byte[] inputs in Subsets(n))
        {
            CheckAllBytes(FstMap.Open(Build(inputs)), inputs);
        }
    }

    [
        Theory,
        InlineData(2),
        InlineData(15),
        InlineData(16),
        InlineData(17),
        InlineData(31),
        InlineData(32),
        InlineData(33),
        InlineData(63),
        InlineData(64),
        InlineData(65),
        InlineData(255),
        InlineData(256)
    ]
    public void RootLookup_IsIdenticalOnExactAndPaddedBuffers(int n)
    {
        foreach (byte[] inputs in Subsets(n))
        {
            byte[] file = Build(inputs);
            var random = new Random(n);
            byte[] padded = new byte[_garbage + file.Length + _garbage];
            random.NextBytes(padded);
            file.CopyTo(padded, _garbage);
            byte[] trailing = new byte[file.Length + _garbage];
            random.NextBytes(trailing);
            file.CopyTo(trailing, 0);

            CheckAllBytes(FstMap.Open(file.AsMemory()), inputs);
            CheckAllBytes(FstMap.Open(trailing.AsMemory(0, file.Length)), inputs);
            CheckAllBytes(FstMap.Open(new ReadOnlyMemory<byte>(padded, _garbage, file.Length)), inputs);
        }
    }
}
