using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Builder;

public sealed class FstBuilderSpecTests
{
    private static readonly Comparer<byte[]> _ordinal = Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b));

    private static byte[] Build(IEnumerable<KeyValuePair<byte[], ulong>> entries, bool hasOutputs = true, int registryRows = 10_000)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs, registryRows))
        {
            foreach (KeyValuePair<byte[], ulong> e in entries)
            {
                builder.Insert(e.Key, e.Value);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static byte[] RandomKey(Random random, int alphabet)
    {
        byte[] key = new byte[random.Next(0, 21)];
        for (int i = 0; i < key.Length; i++)
        {
            key[i] = (byte)(alphabet == 3 ? 'a' + random.Next(0, 3) : random.Next(0, 256));
        }

        return key;
    }

    private static SortedDictionary<byte[], ulong> RandomEntries(int count, int alphabet, int seed)
    {
        var random = new Random(seed);
        var entries = new SortedDictionary<byte[], ulong>(_ordinal);
        int attempts = 0;
        while (entries.Count < count && attempts++ < count * 100)
        {
            ulong value = random.Next(0, 10) switch
            {
                0 => 0,
                1 => ulong.MaxValue,
                _ => (ulong)random.NextInt64()
            };
            entries[RandomKey(random, alphabet)] = value;
        }

        return entries;
    }

    // ReSharper disable once BadListLineBreaks
    private static void AssertRoundTrip(SortedDictionary<byte[], ulong> entries, FstMap map, Random probes, int alphabet)
    {
        Assert.Equal((ulong)entries.Count, map.Count);
        foreach ((byte[] key, ulong value) in entries)
        {
            Assert.True(map.TryGetValue(key, out ulong actual));
            Assert.Equal(value, actual);
        }

        for (int i = 0; i < 2000; i++)
        {
            byte[] probe = RandomKey(probes, alphabet);
            Assert.Equal(entries.TryGetValue(probe, out ulong expected), map.TryGetValue(probe, out ulong actual));
            Assert.Equal(expected, actual);
        }
    }

    [
        Theory,
        InlineData(0, 3),
        InlineData(1, 3),
        InlineData(10, 3),
        InlineData(1000, 3),
        InlineData(20000, 3),
        InlineData(0, 256),
        InlineData(1, 256),
        InlineData(10, 256),
        InlineData(1000, 256),
        InlineData(20000, 256)
    ]
    public void Oracle_MatchesSortedDictionary(int count, int alphabet)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(count, alphabet, count + alphabet);
        var map = FstMap.Open(Build(entries));
        map.Verify();
        AssertRoundTrip(entries, map, new Random(count), alphabet);
    }

    [Fact]
    public void RegistrySizes_AreOrderedAndLookupsIdentical()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(5000, 3, 42);
        byte[] unbounded = Build(entries, true, 0);
        // ReSharper disable RedundantArgumentDefaultValue
        byte[] bounded = Build(entries, true, 10_000);
        // ReSharper restore RedundantArgumentDefaultValue
        byte[] tiny = Build(entries, true, 1);
        foreach (FstMap map in new[] { unbounded, bounded, tiny }.Select(static file => FstMap.Open(file)))
        {
            map.Verify();
            AssertRoundTrip(entries, map, new Random(5), 3);
        }

        TestContext.Current.SendDiagnosticMessage($"Registry sizes: rows=0 {unbounded.Length}, rows=10000 {bounded.Length}, rows=1 {tiny.Length}");
        Assert.True(unbounded.Length <= bounded.Length, $"{unbounded.Length} > {bounded.Length}");
        Assert.True(bounded.Length <= tiny.Length, $"{bounded.Length} > {tiny.Length}");
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(3000, 256, 9);
        Assert.True(Build(entries).AsSpan().SequenceEqual(Build(entries)));
    }

    [Fact]
    public void SharedSuffixes_AreStoredOnce()
    {
        var random = new Random(1);
        byte[] suffix = new byte[32];
        random.NextBytes(suffix);
        var prefixes = new SortedDictionary<byte[], ulong>(_ordinal);
        while (prefixes.Count < 1000)
        {
            byte[] prefix = new byte[4];
            random.NextBytes(prefix);
            prefixes[prefix] = 0;
        }

        var keys = new SortedDictionary<byte[], ulong>(_ordinal);
        foreach (byte[] prefix in prefixes.Keys)
        {
            keys[[.. prefix, .. suffix]] = 0;
        }

        byte[] fileA = Build(prefixes, false, 0);
        byte[] fileB = Build(keys, false, 0);
        TestContext.Current.SendDiagnosticMessage($"Suffix-sharing sizes: A={fileA.Length}, B={fileB.Length}");
        Assert.True(fileB.Length - fileA.Length < 4000, $"A={fileA.Length}, B={fileB.Length}");
        foreach ((SortedDictionary<byte[], ulong> entries, byte[] file) in new[] { (prefixes, fileA), (keys, fileB) })
        {
            var set = FstSet.Open(file);
            set.Verify();
            Assert.Equal((ulong)entries.Count, set.Count);
            foreach (byte[] key in entries.Keys)
            {
                Assert.True(set.Contains(key));
            }
        }
    }

    [Fact]
    public void FanOut_256And64Children_RoundTrip()
    {
        var entries = new SortedDictionary<byte[], ulong>(_ordinal);
        for (int b = 0; b < 256; b++)
        {
            entries[[(byte)b]] = (ulong)b * 3;
        }

        for (int b = 0; b < 64; b++)
        {
            entries[[(byte)'x', (byte)(b * 4)]] = (ulong)b + 1000;
        }

        var map = FstMap.Open(Build(entries));
        map.Verify();
        AssertRoundTrip(entries, map, new Random(2), 256);
    }

    [Fact]
    public void OutputPushDown_RoundTripsExactly()
    {
        KeyValuePair<byte[], ulong>[] entries =
        [
            new([.. "a"u8], 10),
            new([.. "ab"u8], 5),
            new([.. "abc"u8], 7),
            new([.. "b"u8], 1)
        ];
        var map = FstMap.Open(Build(entries));
        map.Verify();
        foreach ((byte[] key, ulong value) in entries)
        {
            Assert.True(map.TryGetValue(key, out ulong actual));
            Assert.Equal(value, actual);
        }

        Assert.False(map.ContainsKey([.. "abcd"u8]));
        Assert.False(map.ContainsKey([]));
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(1000, 3, 77);
        var map = FstMap.Open(Build(entries));
        var set = FstSet.Open(Build(entries.Select(static e => new KeyValuePair<byte[], ulong>(e.Key, 0)), false));
        var random = new Random(3);
        byte[][] probes = new byte[10_000][];
        for (int i = 0; i < probes.Length; i++)
        {
            probes[i] = random.Next(2) == 0 ? entries.Keys.ElementAt(random.Next(entries.Count)) : RandomKey(random, 3);
        }

        ulong sink = 0;
        foreach (byte[] p in probes)
        {
            sink += set.Contains(p) ? 1UL : 0;
            sink += map.TryGetValue(p, out ulong v) ? v : 0;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (byte[] p in probes)
        {
            sink += set.Contains(p) ? 1UL : 0;
            sink += map.TryGetValue(p, out ulong v) ? v : 0;
        }

        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, delta);
        GC.KeepAlive(sink);
    }

    [Fact]
    public void CorruptionSweep_OnlyInvalidDataException()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(200, 256, 13);
        byte[] original = Build(entries);
        byte[][] probes = [.. entries.Keys.Take(25), .. Enumerable.Range(0, 25).Select(static i => new byte[] { (byte)i, 7 })];
        byte[] file = (byte[])original.Clone();
        for (int offset = 8; offset < file.Length - 20; offset++)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                file[offset] ^= (byte)(1 << bit);
                FstMap? map = null;
                try
                {
                    map = FstMap.Open(file);
                    foreach (byte[] p in probes)
                    {
                        map.TryGetValue(p, out _);
                    }
                }
                catch (Exception ex)
                {
                    Assert.True(ex is InvalidDataException, $"offset {offset} bit {bit}: {ex}");
                }

                if (map is not null)
                {
                    Assert.Throws<InvalidDataException>(map.Verify);
                }

                file[offset] ^= (byte)(1 << bit);
            }
        }
    }
}
