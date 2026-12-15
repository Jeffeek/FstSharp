using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Collections;

public sealed class FstCursorTests
{
    private static readonly byte[][] _edgeKeys =
    [
        [], [0x00], [0x01], [0x7F], [0xFE], [0xFE, 0xFF], [0xFF], [0xFF, 0x00], [0xFF, 0xFF], [0xFF, 0xFF, 0xFF], [0x41, 0xFF], [0x41, 0xFF, 0x01], [0x42]
    ];

    private static readonly byte[][] _edgePrefixes =
    [
        [], [0x00], [0xFE], [0xFF], [0xFF, 0xFF], [0xFF, 0xFF, 0xFF], [0xFF, 0xFF, 0xFF, 0xFF], [0x41], [0x41, 0xFF], [0x43]
    ];

    internal static int Compare(byte[] x, byte[] y) => x.AsSpan().SequenceCompareTo(y);

    private static SortedDictionary<byte[], ulong> RandomEntries(int count, int seed)
    {
        var random = new Random(seed);
        byte[] alphabet = [0x00, 0x01, 0x41, 0x42, 0xFE, 0xFF];
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(Compare));
        while (entries.Count < count)
        {
            byte[] key = new byte[random.Next(0, 7)];
            for (int i = 0; i < key.Length; i++)
            {
                key[i] = random.Next(4) == 0 ? (byte)random.Next(256) : alphabet[random.Next(alphabet.Length)];
            }

            entries[key] = (ulong)random.NextInt64(0, long.MaxValue);
        }

        return entries;
    }

    private static SortedDictionary<byte[], ulong> EdgeEntries()
    {
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(Compare));
        for (int i = 0; i < _edgeKeys.Length; i++)
        {
            entries[_edgeKeys[i]] = (ulong)(i * 7) + 3;
        }

        return entries;
    }

    private static byte[] Build(SortedDictionary<byte[], ulong> entries)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, true))
        {
            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                builder.Insert(entry.Key, entry.Value);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    internal static List<(string Key, ulong Value)> Drain<TAutomaton, TState>(FstCursor<TAutomaton, TState> cursor)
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

    private static List<string> Keys(List<(string Key, ulong Value)> items) => items.ConvertAll(static item => item.Key);

    private static List<(string Key, ulong Value)> Expected(SortedDictionary<byte[], ulong> entries, Func<byte[], bool> filter)
        => [.. entries.Where(e => filter(e.Key)).Select(static e => (Convert.ToHexString(e.Key), e.Value))];

    private static byte[] RandomProbe(Random random)
    {
        byte[] probe = new byte[random.Next(0, 5)];
        for (int i = 0; i < probe.Length; i++)
        {
            probe[i] = random.Next(3) == 0 ? (byte)0xFF : (byte)random.Next(256);
        }

        return probe;
    }

    [
        Theory,
        InlineData(0),
        InlineData(1),
        InlineData(10),
        InlineData(500)
    ]
    public void StreamsMatchOracle(int count)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(count, count + 17);
        byte[] file = Build(entries);
        var map = FstMap.Open(file);
        var set = FstSet.Open(file);

        Assert.Equal(Expected(entries, static _ => true), Drain(map.Stream()));
        Assert.Equal(Keys(Expected(entries, static _ => true)), Keys(Drain(set.Stream())));

        var random = new Random(count);
        for (int probe = 0; probe < 200; probe++)
        {
            byte[] from = random.Next(2) == 0 && count > 0 ? entries.Keys.ElementAt(random.Next(count)) : RandomProbe(random);
            byte[] to = RandomProbe(random);
            byte[] prefix = from[..Math.Min(2, from.Length)];

            Assert.Equal(Expected(entries, k => Compare(k, from) >= 0), Drain(map.StreamFrom(from)));
            Assert.Equal(Expected(entries, k => Compare(k, from) >= 0 && Compare(k, to) < 0), Drain(map.StreamRange(from, to)));
            Assert.Equal(Expected(entries, k => k.AsSpan().StartsWith(prefix)), Drain(map.StreamPrefix(prefix)));
            Assert.Equal(Expected(entries, k => k.AsSpan().StartsWith(from)), Drain(map.StreamPrefix(from)));
            Assert.Equal(Keys(Expected(entries, k => k.AsSpan().StartsWith(from))), Keys(Drain(set.StreamPrefix(from))));
        }
    }

    [Fact]
    public void PrefixHandlesFfAndEmptyKeys()
    {
        SortedDictionary<byte[], ulong> entries = EdgeEntries();
        byte[] file = Build(entries);
        var map = FstMap.Open(file);
        var set = FstSet.Open(file);

        foreach (byte[] prefix in _edgePrefixes)
        {
            List<(string Key, ulong Value)> expected = Expected(entries, k => k.AsSpan().StartsWith(prefix));
            Assert.Equal(expected, Drain(map.StreamPrefix(prefix)));
            Assert.Equal(Keys(expected), Keys(Drain(set.StreamPrefix(prefix))));
        }

        Assert.Empty(Drain(map.StreamPrefix([0x43])));
    }

    [Fact]
    public void EmptyAndReversedRangesYieldNothing()
    {
        var map = FstMap.Open(Build(EdgeEntries()));

        Assert.Empty(Drain(map.StreamRange([0x41], [0x41])));
        Assert.Empty(Drain(map.StreamRange([0xFF], [0x00])));
        Assert.Empty(Drain(map.StreamRange([], [])));
    }

    [Fact]
    public void EmptyMapHasNoKeys()
    {
        byte[] file = Build(RandomEntries(0, 1));
        var map = FstMap.Open(file);

        Assert.Equal(0UL, map.Count);
        Assert.False(map.ContainsKey([]));
        Assert.Empty(Drain(map.Stream()));
        Assert.Empty(Drain(map.StreamPrefix([])));
    }

    [
        Theory,
        InlineData(0),
        InlineData(2),
        InlineData(4)
    ]
    public void SearchMatchesOracle(int maxLength)
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(300, 99);
        var map = FstMap.Open(Build(entries));
        var automaton = new MaxLength(maxLength);

        Assert.Equal(Expected(entries, k => k.Length <= maxLength), Drain(map.Search<MaxLength, int>(automaton)));
        Assert.Equal(
            Expected(entries, k => k.Length <= maxLength && Compare(k, [0x01]) >= 0 && Compare(k, [0xFF]) < 0),
            Drain(map.Search<MaxLength, int>(automaton, [0x01], [0xFF])));
    }

    [Fact]
    public void LowerBoundSeeksInsteadOfScanning()
    {
        SortedDictionary<byte[], ulong> entries = RandomEntries(500, 7);
        var map = FstMap.Open(Build(entries));
        byte[] last = entries.Keys.Last();

        var full = new Counter();
        Assert.Equal(entries.Count, Drain(map.Search<Counting, AlwaysMatch>(new Counting(full))).Count);

        var seek = new Counter();
        byte[] to = [.. last, 0x00];
        Assert.Single(Drain(map.Search<Counting, AlwaysMatch>(new Counting(seek), last, to)));
        Assert.True(seek.Accepts <= last.Length + 1, $"seek visited {seek.Accepts} transitions");
        Assert.True(seek.Accepts < full.Accepts);
        Assert.Single(Drain(map.StreamFrom(last)));
    }

    [Fact]
    public void StreamsKeysLongerThanTheInitialBuffers()
    {
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(Compare));
        for (int length = 30; length <= 70; length += 20)
        {
            byte[] key = new byte[length];
            key.AsSpan().Fill(0x41);
            key[^1] = (byte)length;
            entries[key] = (ulong)length;
        }

        var map = FstMap.Open(Build(entries));
        Assert.Equal(Expected(entries, static _ => true), Drain(map.Stream()));
    }

    [Fact]
    public void IterationDoesNotAllocate()
    {
        var map = FstMap.Open(Build(RandomEntries(500, 3)));
        ulong expected = Sum(map);

        ulong actual = 0;
        long allocated = Allocations.Min(() => actual = Sum(map));

        Assert.Equal(expected, actual);
        Assert.Equal(0, allocated);
    }

    private static ulong Sum(FstMap map)
    {
        ulong sum = 0;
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

    [Fact]
    public void CorruptFilesThrowOnlyInvalidData()
    {
        const int keyCount = 200;
        byte[] file = Build(RandomEntries(keyCount, 11));
        const int cap = keyCount * 4 + 16;
        for (int bit = 0; bit < file.Length * 8; bit++)
        {
            byte[] damaged = (byte[])file.Clone();
            damaged[bit / 8] ^= (byte)(1 << (bit % 8));
            try
            {
                var map = FstMap.Open(damaged);
                CountCapped(map.Stream(), cap);
                CountCapped(map.StreamPrefix([0x41]), cap);
                CountCapped(map.StreamRange([0x01], [0xFF, 0x00]), cap);
            }
            catch (InvalidDataException)
            {
                // ignored
            }
        }
    }

    internal static void CountCapped(FstCursor<AlwaysMatch, AlwaysMatch> cursor, int cap)
    {
        try
        {
            int emitted = 0;
            while (cursor.MoveNext())
            {
                if (++emitted > cap)
                {
                    Assert.Fail($"Corrupt file emitted more than {cap} keys.");
                }
            }
        }
        finally
        {
            cursor.Dispose();
        }
    }

    private static readonly Comparer<byte[]> _keyComparer = Comparer<byte[]>.Create(Compare);

    public static TheoryData<int, bool> ScaleCases()
    {
        var data = new TheoryData<int, bool>();
        int[] counts = [0, 1, 10, 500, 1000, 20000];
        foreach (int count in counts)
        {
            data.Add(count, true);
            data.Add(count, false);
        }

        return data;
    }

    [
        Theory,
        MemberData(nameof(ScaleCases))
    ]
    public void ScaleStreamsMatchOracle(int count, bool small)
    {
        (byte[][] keys, ulong[] values) = ScaleEntries(count, small, count * 2 + (small ? 1 : 0));
        byte[] file = Build(keys, values);
        var map = FstMap.Open(file);
        var set = FstSet.Open(file);

        Assert.Equal((ulong)count, map.Count);
        Assert.Equal((ulong)count, set.Count);
        // ReSharper disable BadListLineBreaks
        AssertWalk(map.Stream(), keys, values, 0, count, map);
        AssertWalk(set.Stream(), keys, null, 0, count, null);
        // ReSharper restore BadListLineBreaks

        var random = new Random(count + 5);
        for (int probe = 0; probe < 500; probe++)
        {
            byte[] from = RandomBound(random, keys, small);
            byte[] to = random.Next(10) == 0 ? from : RandomBound(random, keys, small);
            if (probe % 25 == 1 && Compare(to, from) > 0)
            {
                (from, to) = (to, from);
            }

            int lo = LowerIndex(keys, from);
            int hi = Math.Max(lo, LowerIndex(keys, to));
            // ReSharper disable BadListLineBreaks
            AssertWalk(map.StreamFrom(from), keys, values, lo, count, null);
            AssertWalk(set.StreamFrom(from), keys, null, lo, count, null);
            AssertWalk(map.StreamRange(from, to), keys, values, lo, hi, null);
            AssertWalk(set.StreamRange(from, to), keys, null, lo, hi, null);
            // ReSharper restore BadListLineBreaks

            if (probe >= 100)
            {
                continue;
            }

            byte[] prefix = from[..Math.Min(from.Length, random.Next(4))];
            int plo = LowerIndex(keys, prefix);
            int phi = plo;
            while (phi < count && keys[phi].AsSpan().StartsWith(prefix))
            {
                phi++;
            }

            // ReSharper disable BadListLineBreaks
            AssertWalk(map.StreamPrefix(prefix), keys, values, plo, phi, null);
            AssertWalk(set.StreamPrefix(prefix), keys, null, plo, phi, null);
            // ReSharper restore BadListLineBreaks
        }
    }

    private static (byte[][] Keys, ulong[] Values) ScaleEntries(int count, bool small, int seed)
    {
        var random = new Random(seed);
        var entries = new SortedDictionary<byte[], ulong>(_keyComparer);
        if (count >= 10)
        {
            entries[[.. "a"u8]] = 10;
            entries[[.. "ab"u8]] = 5;
            entries[[.. "abc"u8]] = 7;
            entries[[.. "b"u8]] = 1;
        }

        while (entries.Count < count)
        {
            entries.TryAdd(RandomKey(random, small), ((ulong)random.NextInt64() << 1) | (uint)random.Next(2));
        }

        byte[][] keys = [.. entries.Keys];
        ulong[] values = [.. entries.Values];
        if (count < 2)
        {
            return (keys, values);
        }

        values[0] = 0;
        values[^1] = ulong.MaxValue;

        return (keys, values);
    }

    // ReSharper disable SuggestBaseTypeForParameter
    internal static byte[] Build(byte[][] keys, ulong[] values)
        // ReSharper restore SuggestBaseTypeForParameter
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, true))
        {
            for (int i = 0; i < keys.Length; i++)
            {
                builder.Insert(keys[i], values[i]);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static byte[] RandomKey(Random random, bool small)
    {
        byte[] key = new byte[random.Next(0, 21)];
        for (int i = 0; i < key.Length; i++)
        {
            key[i] = small ? (byte)('a' + random.Next(3)) : (byte)random.Next(256);
        }

        return key;
    }

    // ReSharper disable once SuggestBaseTypeForParameter
    private static byte[] RandomBound(Random random, byte[][] keys, bool small)
    {
        byte[] key = keys.Length > 0 ? keys[random.Next(keys.Length)] : [];
        switch (random.Next(7))
        {
            case 0:
                return key;
            case 1:
                return RandomKey(random, small);
            case 2:
                return [];
            case 3:
                return keys.Length > 0 && keys[0].Length > 0 ? keys[0][..^1] : [];
            case 4:
                return keys.Length > 0 ? [.. keys[^1], 0x00] : [0x00];
            case 5:
                return [.. key, 0x00];
            default:
                if (key.Length == 0)
                {
                    return [0x00];
                }

                byte[] incremented = (byte[])key.Clone();
                incremented[^1]++;
                return incremented;
        }
    }

    private static int LowerIndex(byte[][] keys, byte[] bound)
    {
        int index = Array.BinarySearch(keys, bound, _keyComparer);
        return index >= 0 ? index : ~index;
    }

    // ReSharper disable BadListLineBreaks
    // ReSharper disable once SuggestBaseTypeForParameter
    private static void AssertWalk(FstCursor<AlwaysMatch, AlwaysMatch> cursor, byte[][] keys, ulong[]? values, int lo, int hi, FstMap? map)
        // ReSharper restore BadListLineBreaks
    {
        try
        {
            int i = lo;
            while (cursor.MoveNext())
            {
                if (i >= hi || !cursor.Key.SequenceEqual(keys[i]))
                {
                    Assert.Fail($"Key #{i - lo} was {Convert.ToHexString(cursor.Key)}, expected {(i < hi ? Convert.ToHexString(keys[i]) : "end")} (range [{lo}, {hi})).");
                }

                if (values is not null && cursor.Value != values[i])
                {
                    Assert.Fail($"Value of {Convert.ToHexString(cursor.Key)} was {cursor.Value}, expected {values[i]}.");
                }

                if (map is not null && (!map.TryGetValue(cursor.Key, out ulong looked) || looked != cursor.Value))
                {
                    Assert.Fail($"TryGetValue disagrees with the stream for {Convert.ToHexString(cursor.Key)}.");
                }

                i++;
            }

            Assert.Equal(hi, i);
        }
        finally
        {
            cursor.Dispose();
        }
    }

    private readonly struct MaxLength(int max) : IAutomaton<int>
    {
        public int Start() => 0;

        public bool IsMatch(in int state) => state <= max;

        public bool CanMatch(in int state) => state <= max;

        public int Accept(in int state, byte input) => state + 1;
    }

    [Fact]
    public void StreamGrowsTheFrameStackPastItsInitialSize()
    {
        // Keys a^i b for i = 0..40: every node on the a* spine has two transitions, so each level pushes a frame (41, past the initial 32).
        var entries = new SortedDictionary<byte[], ulong>(Comparer<byte[]>.Create(Compare));
        for (int i = 0; i <= 40; i++)
        {
            byte[] key = new byte[i + 1];
            key.AsSpan(0, i).Fill((byte)'a');
            key[i] = (byte)'b';
            entries[key] = (ulong)i;
        }

        using var map = FstMap.Open(Build(entries));
        using FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream();
        foreach (KeyValuePair<byte[], ulong> entry in entries)
        {
            Assert.True(cursor.MoveNext());
            Assert.Equal(entry.Key, cursor.Key.ToArray());
            Assert.Equal(entry.Value, cursor.Value);
        }

        Assert.False(cursor.MoveNext());
    }

    private sealed class Counter
    {
        public int Accepts { get; set; }
    }

    private readonly struct Counting(Counter counter) : IAutomaton<AlwaysMatch>
    {
        public AlwaysMatch Start() => default;

        public bool IsMatch(in AlwaysMatch state) => true;

        public bool CanMatch(in AlwaysMatch state) => true;

        public AlwaysMatch Accept(in AlwaysMatch state, byte input)
        {
            counter.Accepts++;
            return default;
        }
    }
}
