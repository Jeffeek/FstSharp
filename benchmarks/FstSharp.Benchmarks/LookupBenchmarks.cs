using BenchmarkDotNet.Attributes;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
// ReSharper disable once ClassCanBeSealed.Global
public class LookupBenchmarks
{
    private const int _keyCount = 20000;
    private const int _probeCount = 1024;

    private FstMap _map = null!;
    private byte[][] _hits = [];
    private byte[][] _misses = [];

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var keys = new SortedSet<byte[]>(Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b)));
        while (keys.Count < _keyCount)
        {
            keys.Add(RandomKey(random));
        }

        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs: true))
        {
            ulong value = 0;
            foreach (byte[] key in keys)
            {
                builder.Insert(key, value++);
            }

            builder.Finish();
        }

        _map = FstMap.Open(stream.ToArray());
        byte[][] all = [.. keys];
        _hits = new byte[_probeCount][];
        _misses = new byte[_probeCount][];
        for (int i = 0; i < _probeCount; i++)
        {
            _hits[i] = all[random.Next(all.Length)];
            byte[] miss;
            do
            {
                miss = RandomKey(random);
            } while (keys.Contains(miss));

            _misses[i] = miss;
        }
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong TryGetValueHit()
    {
        ulong sum = 0;
        foreach (byte[] key in _hits)
        {
            _map.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int TryGetValueMiss() => _misses.Count(key => _map.TryGetValue(key, out _));

    [Benchmark]
    public ulong StreamDrain()
    {
        ulong sum = 0;
        using FstCursor<AlwaysMatch, AlwaysMatch> cursor = _map.Stream();
        while (cursor.MoveNext())
        {
            sum += cursor.Value;
        }

        return sum;
    }

    private static byte[] RandomKey(Random random)
    {
        byte[] key = new byte[random.Next(4, 17)];
        random.NextBytes(key);
        return key;
    }
}
