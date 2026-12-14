using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Io;

public sealed class MappedFileTests
{
    private const int _minFileSize = 28;

    private static int Compare(byte[] x, byte[] y) => x.AsSpan().SequenceCompareTo(y);

    internal static SortedDictionary<byte[], ulong> RandomEntries(int count, int seed)
    {
        var random = new Random(seed);
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(Compare));
        while (entries.Count < count)
        {
            byte[] key = new byte[random.Next(1, 13)];
            for (int i = 0; i < key.Length; i++)
            {
                int roll = random.Next(8);
                key[i] = roll switch
                {
                    0 => 0x00,
                    1 => 0xFF,
                    _ => (byte)random.Next(256)
                };
            }

            entries[key] = (ulong)random.NextInt64(0, long.MaxValue);
        }

        return entries;
    }

    internal static byte[] Build(SortedDictionary<byte[], ulong> entries, bool hasOutputs)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs))
        {
            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                builder.Insert(entry.Key, hasOutputs ? entry.Value : 0);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static void WithTempPath(Action<string> body)
    {
        string path = Path.Combine(Path.GetTempPath(), $"fstsharp-{Guid.NewGuid():N}.fst");
        try
        {
            body(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static void WithTempFile(byte[] contents, Action<string> body) => WithTempPath(path =>
    {
        File.WriteAllBytes(path, contents);
        body(path);
    });

    private static List<(string Key, ulong Value)> Drain<TAutomaton, TState>(FstCursor<TAutomaton, TState> cursor)
        where TAutomaton : struct, IAutomaton<TState>
        where TState : struct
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

    private static byte[] RandomBytes(Random random, int maxLength)
    {
        byte[] bytes = new byte[random.Next(0, maxLength + 1)];
        random.NextBytes(bytes);
        return bytes;
    }

    // ReSharper disable once BadListLineBreaks
    private static void AssertSameMap(SortedDictionary<byte[], ulong> entries, FstMap expected, FstMap actual, int seed)
    {
        actual.Verify();
        Assert.Equal(expected.Count, actual.Count);
        foreach (KeyValuePair<byte[], ulong> entry in entries)
        {
            Assert.True(actual.TryGetValue(entry.Key, out ulong value));
            Assert.Equal(entry.Value, value);
        }

        var random = new Random(seed);
        int misses = 0;
        while (misses < 1000)
        {
            byte[] probe = RandomBytes(random, 13);
            if (entries.ContainsKey(probe))
            {
                continue;
            }

            Assert.False(actual.TryGetValue(probe, out _));
            Assert.False(actual.ContainsKey(probe));
            misses++;
        }

        for (int i = 0; i < 100; i++)
        {
            byte[] prefix = RandomBytes(random, 2);
            byte[] from = RandomBytes(random, 3);
            byte[] to = RandomBytes(random, 3);
            Assert.Equal(Drain(expected.StreamPrefix(prefix)), Drain(actual.StreamPrefix(prefix)));
            Assert.Equal(Drain(expected.StreamRange(from, to)), Drain(actual.StreamRange(from, to)));
        }

        Assert.Equal(Drain(expected.Stream()), Drain(actual.Stream()));
    }

    [
        Theory,
        InlineData(0),
        InlineData(1),
        InlineData(1000),
        InlineData(20000)
    ]
    public void MappedMapMatchesInMemory(int count)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(count, count + 5);
        byte[] bytes = Build(entries, hasOutputs: true);
        var memory = FstMap.Open(bytes);

        WithTempFile(bytes,
            path =>
            {
                using var mapped = FstMap.OpenFile(path);
                AssertSameMap(entries, memory, mapped, count);
            });
    }

    [
        Theory,
        InlineData(0),
        InlineData(1),
        InlineData(1000),
        InlineData(20000)
    ]
    public void MappedSetMatchesInMemory(int count)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(count, count + 9);
        byte[] bytes = Build(entries, hasOutputs: false);
        var memory = FstSet.Open(bytes);

        WithTempFile(bytes,
            path =>
            {
                using var mapped = FstSet.OpenFile(path);
                mapped.Verify();
                Assert.Equal(memory.Count, mapped.Count);
                foreach (byte[] key in entries.Keys)
                {
                    Assert.True(mapped.Contains(key));
                }

                var random = new Random(count);
                int misses = 0;
                while (misses < 1000)
                {
                    byte[] probe = RandomBytes(random, 13);
                    if (entries.ContainsKey(probe))
                    {
                        continue;
                    }

                    Assert.False(mapped.Contains(probe));
                    misses++;
                }

                for (int i = 0; i < 100; i++)
                {
                    byte[] prefix = RandomBytes(random, 2);
                    byte[] from = RandomBytes(random, 3);
                    byte[] to = RandomBytes(random, 3);
                    Assert.Equal(Drain(memory.StreamPrefix(prefix)), Drain(mapped.StreamPrefix(prefix)));
                    Assert.Equal(Drain(memory.StreamRange(from, to)), Drain(mapped.StreamRange(from, to)));
                }

                Assert.Equal(Drain(memory.Stream()), Drain(mapped.Stream()));
            });
    }

    [Fact]
    public void TruncatedGarbageAndWrongKindFilesAreRejected()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(1000, 7);
        byte[] bytes = Build(entries, hasOutputs: true);
        for (int length = 0; length <= _minFileSize + 8; length++)
        {
            WithTempFile(bytes[..length], static path => Assert.Throws<InvalidDataException>(() => FstMap.OpenFile(path).Dispose()));
        }

        var random = new Random(1);
        for (int length = _minFileSize; length <= 64; length++)
        {
            byte[] garbage = new byte[length];
            random.NextBytes(garbage);
            WithTempFile(garbage, static path => Assert.Throws<InvalidDataException>(() => FstMap.OpenFile(path).Dispose()));
            WithTempFile(garbage, static path => Assert.Throws<InvalidDataException>(() => FstSet.OpenFile(path).Dispose()));
        }

        WithTempFile(Build(entries, hasOutputs: false), static path => Assert.Throws<InvalidDataException>(() => FstMap.OpenFile(path).Dispose()));

        byte[] corrupt = (byte[])bytes.Clone();
        corrupt[corrupt.Length / 2] ^= 0x5A;
        WithTempFile(corrupt,
            static path =>
            {
                using var map = FstMap.OpenFile(path);
                Assert.Throws<InvalidDataException>(map.Verify);
            });
    }

    private static void AssertMapDisposed(FstMap map)
    {
        ulong count = map.Count;
        map.Dispose();
        map.Dispose();
        Assert.Equal(count, map.Count);
        Assert.Throws<ObjectDisposedException>(() => map.TryGetValue([0x01], out _));
        Assert.Throws<ObjectDisposedException>(() => map.ContainsKey([0x01]));
        Assert.Throws<ObjectDisposedException>(() => { map.Stream().Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { map.StreamFrom([0x01]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { map.StreamRange([0x01], [0x02]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { map.StreamPrefix([0x01]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { map.Search<AlwaysMatch, AlwaysMatch>(default).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { map.Search<AlwaysMatch, AlwaysMatch>(default, [0x01], [0x02]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(map.Verify);
    }

    private static void AssertSetDisposed(FstSet set)
    {
        ulong count = set.Count;
        set.Dispose();
        set.Dispose();
        Assert.Equal(count, set.Count);
        Assert.Throws<ObjectDisposedException>(() => set.Contains([0x01]));
        Assert.Throws<ObjectDisposedException>(() => { set.Stream().Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { set.StreamFrom([0x01]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { set.StreamRange([0x01], [0x02]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { set.StreamPrefix([0x01]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { set.Search<AlwaysMatch, AlwaysMatch>(default).Dispose(); });
        Assert.Throws<ObjectDisposedException>(() => { set.Search<AlwaysMatch, AlwaysMatch>(default, [0x01], [0x02]).Dispose(); });
        Assert.Throws<ObjectDisposedException>(set.Verify);
    }

    [Fact]
    public void DisposedInstancesThrowAndReleaseFile()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(100, 3);
        byte[] mapBytes = Build(entries, hasOutputs: true);
        byte[] setBytes = Build(entries, hasOutputs: false);
        AssertMapDisposed(FstMap.Open(mapBytes));
        AssertSetDisposed(FstSet.Open(setBytes));

        WithTempFile(mapBytes,
            static path =>
            {
                AssertMapDisposed(FstMap.OpenFile(path));
                File.Delete(path);
                Assert.False(File.Exists(path));
            });

        WithTempFile(setBytes,
            static path =>
            {
                AssertSetDisposed(FstSet.OpenFile(path));
                File.Delete(path);
                Assert.False(File.Exists(path));
            });
    }

    private static ulong Touch(FstMap map, byte[][] keys)
    {
        ulong sum = 0;
        foreach (byte[] key in keys)
        {
            if (map.TryGetValue(key, out ulong value))
            {
                sum = unchecked(sum + value);
            }
        }

        FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream();
        try
        {
            while (cursor.MoveNext())
            {
                sum = unchecked(sum + cursor.Value + (ulong)cursor.Key.Length);
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return sum;
    }

    private static ulong Touch(FstSet set, byte[][] keys)
    {
        ulong sum = 0;
        foreach (byte[] key in keys)
        {
            sum += set.Contains(key) ? 1UL : 0;
        }

        FstCursor<AlwaysMatch, AlwaysMatch> cursor = set.Stream();
        try
        {
            while (cursor.MoveNext())
            {
                sum += (ulong)cursor.Key.Length;
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return sum;
    }

    [Fact]
    public void MappedLookupsAndStreamDoNotAllocate()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(1000, 11);
        byte[][] keys = [.. entries.Keys];

        WithTempFile(Build(entries, hasOutputs: true),
            path =>
            {
                using var map = FstMap.OpenFile(path);
                ulong expected = Touch(map, keys);
                long before = GC.GetAllocatedBytesForCurrentThread();
                ulong actual = Touch(map, keys);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(expected, actual);
                Assert.Equal(0, allocated);
            });

        WithTempFile(Build(entries, hasOutputs: false),
            path =>
            {
                using var set = FstSet.OpenFile(path);
                ulong expected = Touch(set, keys);
                long before = GC.GetAllocatedBytesForCurrentThread();
                ulong actual = Touch(set, keys);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(expected, actual);
                Assert.Equal(0, allocated);
            });
    }

    [
        Theory,
        InlineData(1),
        InlineData(255),
        InlineData(65536)
    ]
    public void RelocatedFileRoundTrips(long padding)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(1000, 13);
        byte[] bytes = Build(entries, hasOutputs: true);
        var memory = FstMap.Open(bytes);

        WithTempPath(path =>
        {
            Relocation.Relocate(bytes, padding, path);
            Assert.Equal(bytes.Length + padding, new FileInfo(path).Length);
            using var mapped = FstMap.OpenFile(path);
            AssertSameMap(entries, memory, mapped, (int)padding);
        });
    }
}
