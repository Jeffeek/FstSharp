using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;
using FstSharp.Tests.Io;

namespace FstSharp.StressTests;

public sealed class RelocationStressTests
{
    private static List<(string Key, ulong Value)> Drain(FstCursor<AlwaysMatch, AlwaysMatch> cursor)
    {
        var result = new List<(string, ulong)>();
        try
        {
            while (cursor.MoveNext())
            {
                result.Add((Convert.ToHexString(cursor.Key), cursor.Value));
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return result;
    }

    [
        Fact,
        Trait("Category", "Stress")
    ]
    public void ThreeGiBPaddingRoundTrips()
    {
        const long padding = 3L << 30;
        var random = new Random(42);
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(static (x, y) => x.AsSpan().SequenceCompareTo(y)));
        while (entries.Count < 1000)
        {
            byte[] key = new byte[random.Next(1, 13)];
            random.NextBytes(key);
            entries[key] = (ulong)random.NextInt64(0, long.MaxValue);
        }

        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            using (var builder = new FstBuilder(stream, true))
            {
                foreach (KeyValuePair<byte[], ulong> entry in entries)
                {
                    builder.Insert(entry.Key, entry.Value);
                }

                builder.Finish();
            }

            bytes = stream.ToArray();
        }

        var memory = FstMap.Open(bytes);
        string path = Path.Combine(Path.GetTempPath(), $"fstsharp-stress-{Guid.NewGuid():N}.fst");
        try
        {
            Relocation.Relocate(bytes, padding, path);
            Assert.Equal(bytes.Length + padding, new FileInfo(path).Length);
            using var mapped = FstMap.OpenFile(path);
            Assert.Equal(memory.Count, mapped.Count);
            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                Assert.True(mapped.TryGetValue(entry.Key, out ulong value));
                Assert.Equal(entry.Value, value);
            }

            Assert.Equal(Drain(memory.Stream()), Drain(mapped.Stream()));
            mapped.Verify();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
