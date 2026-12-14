using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Builder;

public sealed class FstBuilderTests
{
    private static byte[] Bytes(string s) => System.Text.Encoding.ASCII.GetBytes(s);

    private static byte[] Build(IEnumerable<KeyValuePair<string, ulong>> entries, bool hasOutputs, int registryRows = 10_000)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs, registryRows))
        {
            foreach (KeyValuePair<string, ulong> e in entries)
            {
                builder.Insert(Bytes(e.Key), e.Value);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static SortedDictionary<string, ulong> RandomEntries(int count, int seed)
    {
        var random = new Random(seed);
        var entries = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
        while (entries.Count < count)
        {
            int length = random.Next(0, 12);
            var chars = new char[length];
            for (int i = 0; i < length; i++)
            {
                chars[i] = (char)('a' + random.Next(0, 4));
            }

            entries[new string(chars)] = (ulong)random.NextInt64(0, 1L << 40);
        }

        return entries;
    }

    [
        Theory,
        InlineData(0, 0),
        InlineData(0, 4),
        InlineData(10_000, 1)
    ]
    public void Map_RoundTripsRandomKeys(int registryRows, int seed)
    {
        SortedDictionary<string, ulong> entries = RandomEntries(2000, seed);
        byte[] file = Build(entries, true, registryRows);

        var map = FstMap.Open(file);
        map.Verify();
        Assert.Equal((ulong)entries.Count, map.Count);
        foreach ((string key, ulong value) in entries)
        {
            Assert.True(map.TryGetValue(Bytes(key), out ulong actual), key);
            Assert.Equal(value, actual);
        }

        foreach (string missing in new[] { "e", "abcdabcdabcdabcd", "zzz" })
        {
            Assert.False(map.ContainsKey(Bytes(missing)));
        }
    }

    [Fact]
    public void Set_RoundTripsAndRejectsAbsentKeys()
    {
        SortedDictionary<string, ulong> entries = RandomEntries(1000, 7);
        var set = FstSet.Open(Build(entries.Select(static e => new KeyValuePair<string, ulong>(e.Key, 0)), false));
        set.Verify();
        Assert.Equal((ulong)entries.Count, set.Count);
        foreach (string key in entries.Keys)
        {
            Assert.True(set.Contains(Bytes(key)), key);
        }

        // A strict prefix of a key is absent unless it was inserted itself.
        foreach (string prefix in entries.Keys.Where(static k => k.Length > 1).Take(200).Select(static key => key[..^1]))
        {
            Assert.Equal(entries.ContainsKey(prefix), set.Contains(Bytes(prefix)));
        }
    }

    [Fact]
    public void EmptyKey_IsStoredWithItsValue()
    {
        byte[] file = Build([new("", 9), new("a", 3)], true);
        var map = FstMap.Open(file);
        Assert.True(map.TryGetValue([], out ulong empty));
        Assert.Equal(9UL, empty);
        Assert.True(map.TryGetValue(Bytes("a"), out ulong a));
        Assert.Equal(3UL, a);
    }

    [Fact]
    public void NoKeys_ProducesEmptyMap()
    {
        var map = FstMap.Open(Build([], true));
        map.Verify();
        Assert.Equal(0UL, map.Count);
        Assert.False(map.ContainsKey(Bytes("a")));
        Assert.False(map.ContainsKey([]));
    }

    [Fact]
    public void UnboundedRegistry_IsNoLargerThanBounded()
    {
        SortedDictionary<string, ulong> entries = RandomEntries(3000, 11);
        int unbounded = Build(entries, true, 0).Length;
        int bounded = Build(entries, true, 16).Length;
        Assert.True(unbounded <= bounded, $"{unbounded} > {bounded}");
    }

    [Fact]
    public void MapOpen_RejectsSetFile()
    {
        byte[] file = Build([new("a", 0)], false);
        Assert.Throws<InvalidDataException>(() => FstMap.Open(file));
        Assert.True(FstSet.Open(file).Contains(Bytes("a")));
    }

    [Fact]
    public void Verify_DetectsCorruption()
    {
        byte[] file = Build(RandomEntries(100, 3), true);
        file[file.Length / 2] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => FstMap.Open(file).Verify());
    }

    [Fact]
    public void Insert_RejectsBadInput()
    {
        using var stream = new MemoryStream();
        using var builder = new FstBuilder(stream, true);
        builder.Insert(Bytes("b"), 1);
        Assert.Throws<ArgumentException>(() => builder.Insert(Bytes("b"), 1));
        Assert.Throws<ArgumentException>(() => builder.Insert(Bytes("a"), 1));

        using var setBuilder = new FstBuilder(new MemoryStream(), false);
        Assert.Throws<ArgumentException>(() => setBuilder.Insert(Bytes("a"), 5));
    }

    [Fact]
    public void Builder_RejectsUseAfterFinishAndLeavesStreamOpen()
    {
        using var stream = new MemoryStream();
        var builder = new FstBuilder(stream, true);
        builder.Insert(Bytes("a"), 1);
        builder.Finish();
        Assert.Equal(stream.Length, builder.BytesWritten);
        Assert.Throws<InvalidOperationException>(() => builder.Insert(Bytes("b"), 1));
        Assert.Throws<InvalidOperationException>(builder.Finish);
        builder.Dispose();
        builder.Dispose();
        Assert.True(stream.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => builder.Insert(Bytes("c"), 1));
    }

    [Fact]
    public void Constructor_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(static () => new FstBuilder(null!, true));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new FstBuilder(new MemoryStream(), true, -1));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new FstBuilder(new MemoryStream(), true, Array.MaxLength / 2 + 1));
        Assert.Throws<ArgumentException>(static () => new FstBuilder(new MemoryStream(new byte[1], writable: false), true));
    }
}
