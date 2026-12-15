using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Tests.Collections;

public sealed class FstOpTests
{
    private static readonly Comparer<byte[]> _comparer = Comparer<byte[]>.Create(FstCursorTests.Compare);

    private sealed record Input(SortedDictionary<byte[], ulong> Entries, bool IsMap)
    {
        public FstSource Open()
        {
            byte[] file = Build(Entries, IsMap);
            return IsMap ? FstMap.Open(file) : FstSet.Open(file);
        }
    }

    private static byte[] Build(SortedDictionary<byte[], ulong> entries, bool hasOutputs)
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

    private static SortedDictionary<byte[], ulong> RandomEntries(Random random, int count)
    {
        byte[] alphabet = [0x00, 0x41, 0x42, 0xFF];
        var entries = new SortedDictionary<byte[], ulong>(_comparer);
        for (int attempt = 0; entries.Count < count && attempt < count * 20; attempt++)
        {
            byte[] key = new byte[random.Next(0, 5)];
            for (int i = 0; i < key.Length; i++)
            {
                key[i] = alphabet[random.Next(alphabet.Length)];
            }

            entries[key] = (ulong)random.NextInt64(0, long.MaxValue);
        }

        return entries;
    }

    private static SortedDictionary<byte[], ulong> GenerateEntries(params byte[][] keys)
    {
        var entries = new SortedDictionary<byte[], ulong>(_comparer);
        for (int i = 0; i < keys.Length; i++)
        {
            entries[keys[i]] = (ulong)(i + 1) * 11;
        }

        return entries;
    }

    private static FstOpCursor Run(string kind, FstSource[] sources) => kind switch
    {
        "union" => FstOp.Union(sources),
        "intersection" => FstOp.Intersection(sources),
        "difference" => FstOp.Difference(sources),
        _ => FstOp.SymmetricDifference(sources),
    };

    private static List<string> Drain(FstOpCursor cursor)
    {
        var result = new List<string>();
        try
        {
            while (cursor.MoveNext())
            {
                var parts = new List<string>();
                foreach (IndexedValue hit in cursor.Values)
                {
                    parts.Add($"{hit.Index}:{hit.Value}");
                }

                result.Add($"{Convert.ToHexString(cursor.Key)}={string.Join(',', parts)}");
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return result;
    }

    private static List<string> Expected(string kind, IReadOnlyList<Input> inputs)
    {
        var keys = new SortedSet<byte[]>(_comparer);
        foreach (Input input in inputs)
        {
            keys.UnionWith(input.Entries.Keys);
        }

        var result = new List<string>();
        foreach (byte[] key in keys)
        {
            var hits = new List<(int Index, ulong Value)>();
            for (int i = 0; i < inputs.Count; i++)
            {
                if (inputs[i].Entries.TryGetValue(key, out ulong value))
                {
                    hits.Add((i, inputs[i].IsMap ? value : 0));
                }
            }

            bool keep = kind switch
            {
                "union" => true,
                "intersection" => hits.Count == inputs.Count,
                "difference" => hits.Count == 1 && hits[0].Index == 0,
                _ => hits.Count % 2 == 1,
            };
            if (keep)
            {
                result.Add($"{Convert.ToHexString(key)}={string.Join(',', hits.Select(static h => $"{h.Index}:{h.Value}"))}");
            }
        }

        return result;
    }

    private static void Check(string kind, List<Input> inputs)
    {
        FstSource[] sources = [.. inputs.Select(static i => i.Open())];
        Assert.Equal(Expected(kind, inputs), Drain(Run(kind, sources)));
    }

    [
        Theory,
        InlineData("union"),
        InlineData("intersection"),
        InlineData("difference"),
        InlineData("symmetric")
    ]
    public void RandomInputsMatchOracle(string kind)
    {
        var random = new Random(kind.Length * 31);
        for (int trial = 0; trial < 200; trial++)
        {
            var inputs = new List<Input>();
            int inputCount = random.Next(1, 6);
            for (int i = 0; i < inputCount; i++)
            {
                int size = random.Next(5) == 0 ? 0 : random.Next(1, 150);
                inputs.Add(new Input(RandomEntries(random, size), random.Next(2) == 0));
            }

            Check(kind, inputs);
        }
    }

    [
        Theory,
        InlineData("union"),
        InlineData("intersection"),
        InlineData("difference"),
        InlineData("symmetric")
    ]
    public void EdgeKeysMatchOracle(string kind)
    {
        List<Input> inputs =
        [
            new(GenerateEntries([], [0x41], [0xFF], [0xFF, 0xFF]), true),
            new(GenerateEntries([], [0x00], [0xFF, 0xFF]), false),
            new(GenerateEntries([0x41], [0xFF, 0x00]), true),
            new(GenerateEntries(), true),
        ];

        Check(kind, inputs);
        Check(kind, inputs[..1]);
        Check(kind, inputs[..2]);
        Check(kind, [inputs[3], inputs[0]]);
    }

    // Lopsided inputs make intersection seek the large input past gaps of many keys, including seeks that run off its end.
    [Fact]
    public void LopsidedIntersectionMatchesOracle()
    {
        var random = new Random(7);
        for (int trial = 0; trial < 100; trial++)
        {
            var large = new Input(RandomEntries(random, 340), random.Next(2) == 0);
            var small = new Input(RandomEntries(random, random.Next(1, 6)), random.Next(2) == 0);
            var tiny = new Input(RandomEntries(random, random.Next(1, 4)), random.Next(2) == 0);
            Check("intersection", [small, large]);
            Check("intersection", [large, small]);
            Check("intersection", [large, tiny, small]);
        }
    }

    [Fact]
    public void NoInputsYieldNothing()
    {
        Assert.Empty(Drain(FstOp.Union()));
        Assert.Empty(Drain(FstOp.Intersection()));
        Assert.Empty(Drain(FstOp.Difference()));
        Assert.Empty(Drain(FstOp.SymmetricDifference()));
    }

    [Fact]
    public void SameInputTwiceReportsBothValues()
    {
        var map = FstMap.Open(Build(GenerateEntries([0x41], [0x42]), true));

        Assert.Equal(["41=0:11,1:11", "42=0:22,1:22"], Drain(FstOp.Intersection(map, map)));
        Assert.Empty(Drain(FstOp.SymmetricDifference(map, map)));
        Assert.Empty(Drain(FstOp.Difference(map, map)));
    }

    [Fact]
    public void InvalidInputsThrow()
    {
        var map = FstMap.Open(Build(GenerateEntries([0x41]), true));
        var set = FstSet.Open(Build(GenerateEntries([0x41]), false));

        Assert.Throws<ArgumentException>(() => Drain(FstOp.Union(set, default)));
        Assert.Throws<ArgumentNullException>(() => FstSource.FromFstMap(null!));

        map.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Drain(FstOp.Union(set, map)));
    }

    [Fact]
    public void KeyIsEmptyBeforeTheFirstMove()
    {
        var set = FstSet.Open(Build(GenerateEntries([0x41]), false));
        FstOpCursor cursor = FstOp.Union(set, set);
        Assert.True(cursor.Key.IsEmpty);
        cursor.Dispose();
    }

    [Fact]
    public void IterationDoesNotAllocate()
    {
        var map = FstMap.Open(Build(RandomEntries(new Random(5), 150), true));
        var set = FstSet.Open(Build(RandomEntries(new Random(6), 150), false));
        int expected = Count(FstOp.Union(map, set));

        // The minimum over attempts ignores one-off runtime allocations; a per-call allocation appears in every attempt.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            int actual = Count(FstOp.Union(map, set));
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(expected, actual);
        }

        Assert.Equal(0, allocated);
    }

    private static int Count(FstOpCursor cursor)
    {
        int count = 0;
        try
        {
            while (cursor.MoveNext())
            {
                count += cursor.Values.Length;
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return count;
    }
}
