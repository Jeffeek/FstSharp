using System.Collections.Frozen;
using BenchmarkDotNet.Attributes;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

/// <summary>FstMap against Dictionary, FrozenDictionary and a sorted string[] with Array.BinarySearch. Baselines use ordinal string keys; FST probes are pre-encoded UTF-8, so encoding cost is excluded on both sides.</summary>
[
    MemoryDiagnoser,
    ShortRunJob
]
// ReSharper disable once ClassCanBeSealed.Global
public class ComparisonBenchmarks
{
    private const int _probeCount = 1024;
    private const int _prefixCount = 64;
    private const string _alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    private string[] _keys = [];
    private byte[][] _utf8 = [];
    private ulong[] _values = [];
    private FstMap _fst = null!;
    private Dictionary<string, ulong> _dictionary = null!;
    private FrozenDictionary<string, ulong> _frozen = null!;
    private string[] _hitStrings = [];
    private string[] _missStrings = [];
    private string[] _prefixStrings = [];
    private byte[][] _hitBytes = [];
    private byte[][] _missBytes = [];
    private byte[][] _prefixBytes = [];

    [Params(20_000, 1_000_000)]
    public int KeyCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        long baseline = GC.GetTotalMemory(true);
        _keys = SortedTokens(random, KeyCount);
        long stringsBytes = GC.GetTotalMemory(true) - baseline;

        _values = new ulong[KeyCount];
        for (int i = 0; i < KeyCount; i++)
        {
            _values[i] = (ulong)i;
        }

        long before = GC.GetTotalMemory(true);
        _dictionary = new Dictionary<string, ulong>(KeyCount, StringComparer.Ordinal);
        for (int i = 0; i < KeyCount; i++)
        {
            _dictionary.Add(_keys[i], _values[i]);
        }

        long dictionaryBytes = GC.GetTotalMemory(true) - before;
        before = GC.GetTotalMemory(true);
        _frozen = _dictionary.ToFrozenDictionary(StringComparer.Ordinal);
        long frozenBytes = GC.GetTotalMemory(true) - before;

        _utf8 = [.. _keys.Select(static k => System.Text.Encoding.UTF8.GetBytes(k))];
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs: true))
        {
            for (int i = 0; i < KeyCount; i++)
            {
                builder.Insert(_utf8[i], _values[i]);
            }

            builder.Finish();
        }

        byte[] file = stream.ToArray();
        _fst = FstMap.Open(file);
        Console.WriteLine(
            $"// Memory KeyCount={KeyCount}: FST file={file.Length:N0} B, string[]={stringsBytes:N0} B, "
            + $"Dictionary={stringsBytes + dictionaryBytes:N0} B, FrozenDictionary={stringsBytes + frozenBytes:N0} B (string-based sizes include the keys)");

        _hitStrings = new string[_probeCount];
        _missStrings = new string[_probeCount];
        for (int i = 0; i < _probeCount; i++)
        {
            _hitStrings[i] = _keys[random.Next(KeyCount)];
            string miss;
            do
            {
                miss = RandomToken(random);
            } while (_dictionary.ContainsKey(miss));

            _missStrings[i] = miss;
        }

        _prefixStrings = new string[_prefixCount];
        for (int i = 0; i < _prefixCount; i++)
        {
            _prefixStrings[i] = _keys[random.Next(KeyCount)][..2];
        }

        _hitBytes = [.. _hitStrings.Select(static k => System.Text.Encoding.UTF8.GetBytes(k))];
        _missBytes = [.. _missStrings.Select(static k => System.Text.Encoding.UTF8.GetBytes(k))];
        _prefixBytes = [.. _prefixStrings.Select(static k => System.Text.Encoding.UTF8.GetBytes(k))];
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong FstHit()
    {
        ulong sum = 0;
        foreach (byte[] key in _hitBytes)
        {
            _fst.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong DictionaryHit()
    {
        ulong sum = 0;
        foreach (string key in _hitStrings)
        {
            _dictionary.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong FrozenHit()
    {
        ulong sum = 0;
        foreach (string key in _hitStrings)
        {
            _frozen.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong BinarySearchHit()
    {
        ulong sum = 0;
        foreach (string key in _hitStrings)
        {
            sum += _values[Array.BinarySearch(_keys, key, StringComparer.Ordinal)];
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int FstMiss() => _missBytes.Count(key => _fst.ContainsKey(key));

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int DictionaryMiss() => _missStrings.Count(key => _dictionary.ContainsKey(key));

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int FrozenMiss() => _missStrings.Count(key => _frozen.ContainsKey(key));

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int BinarySearchMiss() => _missStrings.Count(key => Array.BinarySearch(_keys, key, StringComparer.Ordinal) >= 0);

    [Benchmark]
    public long FstBuild()
    {
        using var builder = new FstBuilder(Stream.Null, hasOutputs: true);
        for (int i = 0; i < _utf8.Length; i++)
        {
            builder.Insert(_utf8[i], _values[i]);
        }

        builder.Finish();
        return builder.BytesWritten;
    }

    [Benchmark]
    public int DictionaryBuild()
    {
        var dictionary = new Dictionary<string, ulong>(_keys.Length, StringComparer.Ordinal);
        for (int i = 0; i < _keys.Length; i++)
        {
            dictionary.Add(_keys[i], _values[i]);
        }

        return dictionary.Count;
    }

    [Benchmark]
    public int FrozenBuild() => _dictionary.ToFrozenDictionary(StringComparer.Ordinal).Count;

    [Benchmark(OperationsPerInvoke = _prefixCount)]
    public int FstPrefix()
    {
        int count = 0;
        foreach (byte[] prefix in _prefixBytes)
        {
            using FstCursor<AlwaysMatch, AlwaysMatch> cursor = _fst.StreamPrefix(prefix);
            while (cursor.MoveNext())
            {
                count++;
            }
        }

        return count;
    }

    [Benchmark(OperationsPerInvoke = _prefixCount)]
    public int BinarySearchPrefix()
    {
        int count = 0;
        foreach (string prefix in _prefixStrings)
        {
            int index = Array.BinarySearch(_keys, prefix, StringComparer.Ordinal);
            for (index = index < 0 ? ~index : index; index < _keys.Length && _keys[index].StartsWith(prefix, StringComparison.Ordinal); index++)
            {
                count++;
            }
        }

        return count;
    }

    private static string[] SortedTokens(Random random, int count)
    {
        var set = new HashSet<string>(count, StringComparer.Ordinal);
        while (set.Count < count)
        {
            set.Add(RandomToken(random));
        }

        string[] keys = [.. set];
        Array.Sort(keys, StringComparer.Ordinal);
        return keys;
    }

    private static string RandomToken(Random random)
    {
        Span<char> buffer = stackalloc char[24];
        int length = random.Next(4, 25);
        for (int i = 0; i < length; i++)
        {
            buffer[i] = _alphabet[random.Next(_alphabet.Length)];
        }

        return new string(buffer[..length]);
    }
}
