using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Encoding;

/// <summary>
/// Locks binary format v1 with checked-in files in Golden/.
/// If a test here fails, the format or the builder's output changed. Files written by released versions must keep reading,
/// so do not regenerate these files: fix the change, or bump the format version and add new golden files next to these.
/// </summary>
/// <remarks>
/// Together the files hold every node kind: OneTransNext with a common and an explicit input; OneTrans with an EMPTY target,
/// and with an output and a real target (only a root whose keys share their first byte gets one); AnyTrans with 0, 1, 2, 10, 20, 100 and 256
/// transitions, with and without a count byte, and final with an output; output widths 0, 1, 2, 4 and 8, and delta widths 0, 1 and 2.
/// </remarks>
public sealed class GoldenFileTests
{
    internal static readonly string[] Names = ["v1-map.fst", "v1-set.fst", "v1-single-root.fst", "v1-empty.fst"];

    public static TheoryData<string> GoldenNames => [.. Names];

    [Theory]
    [MemberData(nameof(GoldenNames))]
    public void BuilderReproducesGoldenFile(string name) => Assert.Equal(File.ReadAllBytes(GoldenPath(name)), Build(name));

    [Theory]
    [MemberData(nameof(GoldenNames))]
    public void GoldenFileReadsBack(string name)
    {
        SortedDictionary<byte[], ulong> entries = Entries(name);
        if (HasOutputs(name))
        {
            using FstMap map = FstMap.OpenFile(GoldenPath(name));
            map.Verify();
            Assert.Equal((ulong)entries.Count, map.Count);
            FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream();
            try
            {
                AssertStream(ref cursor, entries);
            }
            finally
            {
                cursor.Dispose();
            }

            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                Assert.True(map.TryGetValue(entry.Key, out ulong value));
                Assert.Equal(entry.Value, value);
            }

            Assert.False(map.ContainsKey("absent"u8));
        }
        else
        {
            using FstSet set = FstSet.OpenFile(GoldenPath(name));
            set.Verify();
            Assert.Equal((ulong)entries.Count, set.Count);
            FstCursor<AlwaysMatch, AlwaysMatch> cursor = set.Stream();
            try
            {
                AssertStream(ref cursor, entries);
            }
            finally
            {
                cursor.Dispose();
            }

            foreach (byte[] key in entries.Keys)
            {
                Assert.True(set.Contains(key));
            }

            Assert.False(set.Contains("absent"u8));
        }
    }

    internal static byte[] Build(string name)
    {
        bool hasOutputs = HasOutputs(name);
        using var stream = new MemoryStream();
        // Exact minimization, so the expected bytes do not depend on the bounded registry's design.
        using (var builder = new FstBuilder(stream, hasOutputs, registryRows: 0))
        {
            foreach (KeyValuePair<byte[], ulong> entry in Entries(name))
            {
                builder.Insert(entry.Key, entry.Value);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static void AssertStream(ref FstCursor<AlwaysMatch, AlwaysMatch> cursor, SortedDictionary<byte[], ulong> entries)
    {
        foreach (KeyValuePair<byte[], ulong> entry in entries)
        {
            Assert.True(cursor.MoveNext());
            Assert.Equal(entry.Key, cursor.Key.ToArray());
            Assert.Equal(entry.Value, cursor.Value);
        }

        Assert.False(cursor.MoveNext());
    }

    private static bool HasOutputs(string name) => name != "v1-set.fst";

    private static SortedDictionary<byte[], ulong> Entries(string name)
    {
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b)));
        switch (name)
        {
            case "v1-map.fst" or "v1-set.fst":
                AddMixed(entries, HasOutputs(name));
                break;
            case "v1-single-root.fst":
                entries["xa"u8.ToArray()] = 5;
                entries["xb"u8.ToArray()] = 9;
                break;
            case "v1-empty.fst":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }

        return entries;
    }

    /// <summary>Most node kinds in one file: chains, explicit input bytes, wide fan-outs, final outputs, the empty key and 8-byte values.</summary>
    private static void AddMixed(SortedDictionary<byte[], ulong> entries, bool hasOutputs)
    {
        ulong V(ulong value) => hasOutputs ? value : 0;
        entries[[]] = V(7);
        string[] words = ["abcdefghijklmnop", "singing", "talk", "talking", "walk", "walking"];
        for (int i = 0; i < words.Length; i++)
        {
            entries[System.Text.Encoding.UTF8.GetBytes(words[i])] = V((ulong)(i + 1) * 1000);
        }

        entries["max"u8.ToArray()] = V(ulong.MaxValue);
        entries[[0x00]] = 0;
        entries[[0xFF, 0x00, 0xFF]] = V(0x1234_5678_9ABC);
        for (int i = 0; i < 20; i++)
        {
            entries[[(byte)'f', (byte)('a' + i)]] = V((ulong)i);
        }

        for (int i = 0; i < 100; i++)
        {
            entries[[(byte)'g', (byte)i]] = V((ulong)i << 20);
        }

        for (int i = 0; i < 256; i++)
        {
            entries[[(byte)'h', (byte)i, (byte)'z']] = V((ulong)i * 3);
        }
    }

    private static string GoldenPath(string name) => Path.Combine(AppContext.BaseDirectory, "Golden", name);
}
