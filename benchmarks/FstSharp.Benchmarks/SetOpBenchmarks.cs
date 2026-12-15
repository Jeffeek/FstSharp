using BenchmarkDotNet.Attributes;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
// ReSharper disable once ClassCanBeSealed.Global
public class SetOpBenchmarks
{
    private const int _largeCount = 200_000;
    private const int _smallCount = 1_000;

    private FstMap _a = null!;
    private FstMap _b = null!;
    private FstSet _small = null!;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var comparer = Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b));
        var shared = new SortedSet<byte[]>(comparer);
        var a = new SortedSet<byte[]>(comparer);
        var b = new SortedSet<byte[]>(comparer);
        while (a.Count < _largeCount)
        {
            byte[] key = RandomKey(random);
            a.Add(key);
            // About half of A is also in B.
            if (random.Next(2) == 0)
            {
                b.Add(key);
                shared.Add(key);
            }
        }

        while (b.Count < _largeCount)
        {
            b.Add(RandomKey(random));
        }

        // Half of the small set comes from A, half is random.
        byte[][] all = [.. a];
        var small = new SortedSet<byte[]>(comparer);
        while (small.Count < _smallCount / 2)
        {
            small.Add(all[random.Next(all.Length)]);
        }

        while (small.Count < _smallCount)
        {
            small.Add(RandomKey(random));
        }

        _a = FstMap.Open(Build(a, hasOutputs: true));
        _b = FstMap.Open(Build(b, hasOutputs: true));
        _small = FstSet.Open(Build(small, hasOutputs: false));
        Console.WriteLine($"// SetOp: A={a.Count}, B={b.Count}, shared={shared.Count}, small={small.Count}");
    }

    [Benchmark]
    public int IntersectSmallLarge() => Drain(FstOp.Intersection(_small, _a));

    [Benchmark]
    public int IntersectBalanced() => Drain(FstOp.Intersection(_a, _b));

    [Benchmark]
    public int Union() => Drain(FstOp.Union(_a, _b));

    private static int Drain(FstOpCursor cursor)
    {
        using (cursor)
        {
            int count = 0;
            while (cursor.MoveNext())
            {
                count++;
            }

            return count;
        }
    }

    private static byte[] Build(SortedSet<byte[]> keys, bool hasOutputs)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs))
        {
            ulong value = 0;
            foreach (byte[] key in keys)
            {
                builder.Insert(key, hasOutputs ? value++ : 0);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    private static byte[] RandomKey(Random random)
    {
        var key = new byte[random.Next(4, 17)];
        random.NextBytes(key);
        return key;
    }
}
