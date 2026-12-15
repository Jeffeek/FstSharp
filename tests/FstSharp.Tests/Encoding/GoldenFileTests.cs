using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Encoding;

/// <summary>
/// Locks binary format v1 with checked-in files in Golden/.
/// If a test here fails, the format or the builder's output changed. Files written by released versions must keep reading,
/// so do not regenerate these files: fix the change, or bump the format version and add new golden files next to these.
/// </summary>
public sealed class GoldenFileTests
{
    [Theory]
    [InlineData("v1-map.fst", true)]
    [InlineData("v1-set.fst", false)]
    public void BuilderReproducesGoldenFile(string name, bool hasOutputs) => Assert.Equal(File.ReadAllBytes(GoldenPath(name)), Build(hasOutputs));

    [Fact]
    public void GoldenMapReadsBack()
    {
        SortedDictionary<byte[], ulong> entries = Entries();
        using FstMap map = FstMap.OpenFile(GoldenPath("v1-map.fst"));
        map.Verify();
        Assert.Equal((ulong)entries.Count, map.Count);
        using (FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream())
        {
            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                Assert.True(cursor.MoveNext());
                Assert.Equal(entry.Key, cursor.Key.ToArray());
                Assert.Equal(entry.Value, cursor.Value);
            }

            Assert.False(cursor.MoveNext());
        }

        foreach (KeyValuePair<byte[], ulong> entry in entries)
        {
            Assert.True(map.TryGetValue(entry.Key, out ulong value));
            Assert.Equal(entry.Value, value);
        }
    }

    [Fact]
    public void GoldenSetReadsBack()
    {
        SortedDictionary<byte[], ulong> entries = Entries();
        using FstSet set = FstSet.OpenFile(GoldenPath("v1-set.fst"));
        set.Verify();
        Assert.Equal((ulong)entries.Count, set.Count);
        using (FstCursor<AlwaysMatch, AlwaysMatch> cursor = set.Stream())
        {
            foreach (byte[] key in entries.Keys)
            {
                Assert.True(cursor.MoveNext());
                Assert.Equal(key, cursor.Key.ToArray());
                Assert.Equal(0UL, cursor.Value);
            }

            Assert.False(cursor.MoveNext());
        }

        foreach (byte[] key in entries.Keys)
        {
            Assert.True(set.Contains(key));
        }
    }

    internal static byte[] Build(bool hasOutputs)
    {
        using var stream = new MemoryStream();
        // Exact minimization, so the expected bytes do not depend on the bounded registry's design.
        using (var builder = new FstBuilder(stream, hasOutputs, registryRows: 0))
        {
            foreach (KeyValuePair<byte[], ulong> entry in Entries())
            {
                builder.Insert(entry.Key, hasOutputs ? entry.Value : 0);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    /// <summary>Keys that exercise every node kind: OneTransNext chains, OneTrans with and without an explicit input byte,
    /// AnyTrans with 16 to 63 transitions, with a count byte (100) and with 256, final outputs, the empty key and 8-byte values.</summary>
    private static SortedDictionary<byte[], ulong> Entries()
    {
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b)));
        entries[[]] = 7;
        string[] words = ["abcdefghijklmnop", "singing", "talk", "talking", "walk", "walking"];
        for (int i = 0; i < words.Length; i++)
        {
            entries[System.Text.Encoding.UTF8.GetBytes(words[i])] = (ulong)(i + 1) * 1000;
        }

        entries["max"u8.ToArray()] = ulong.MaxValue;
        entries[[0x00]] = 0;
        entries[[0xFF, 0x00, 0xFF]] = 0x1234_5678_9ABC;
        for (int i = 0; i < 20; i++)
        {
            entries[[(byte)'f', (byte)('a' + i)]] = (ulong)i;
        }

        for (int i = 0; i < 100; i++)
        {
            entries[[(byte)'g', (byte)i]] = (ulong)i << 20;
        }

        for (int i = 0; i < 256; i++)
        {
            entries[[(byte)'h', (byte)i, (byte)'z']] = (ulong)i * 3;
        }

        return entries;
    }

    private static string GoldenPath(string name) => Path.Combine(AppContext.BaseDirectory, "Golden", name);
}
