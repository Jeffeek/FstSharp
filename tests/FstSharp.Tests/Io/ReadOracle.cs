using System.Collections.Concurrent;
using FstSharp.Automata;
using FstSharp.Collections;

namespace FstSharp.Tests.Io;

internal sealed class ReadOracle
{
    private readonly byte[][] _keys;
    private readonly ulong[] _values;
    private readonly ulong _valueSum;
    private readonly ulong _valueXor;
    private readonly ulong _keyBytes;

    public ReadOracle(byte[][] keys, ulong[] values)
    {
        _keys = keys;
        _values = values;
        for (int i = 0; i < keys.Length; i++)
        {
            _valueSum = unchecked(_valueSum + values[i]);
            _valueXor ^= values[i];
            _keyBytes += (ulong)keys[i].Length;
        }
    }

    // ReSharper disable once BadListLineBreaks
    public ConcurrentQueue<string> RunThreads(FstMap map, int threadCount, int operations, bool drainAll)
    {
        var failures = new ConcurrentQueue<string>();
        using var barrier = new Barrier(threadCount);
        var threads = new Thread[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            int seed = t + 1;
            threads[t] = new Thread(() =>
            {
                try
                {
                    // ReSharper disable once AccessToDisposedClosure
                    if (!barrier.SignalAndWait(TimeSpan.FromSeconds(60)))
                    {
                        throw new TimeoutException("Reader threads did not start together.");
                    }

                    string? error = Run(map, seed, operations);
                    if (error is null && drainAll)
                    {
                        error = CheckFullStream(map);
                    }

                    if (error is not null)
                    {
                        failures.Enqueue($"thread {seed}: {error}");
                    }
                }
                catch (Exception ex)
                {
                    failures.Enqueue($"thread {seed}: {ex}");
                }
            })
            {
                IsBackground = true
            };
            threads[t].Start();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        return failures;
    }

    internal string? CheckFullStream(FstMap map)
    {
        ulong count = 0;
        ulong sum = 0;
        ulong xor = 0;
        ulong keyBytes = 0;
        FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream();
        try
        {
            while (cursor.MoveNext())
            {
                count++;
                sum = unchecked(sum + cursor.Value);
                xor ^= cursor.Value;
                keyBytes += (ulong)cursor.Key.Length;
            }
        }
        finally
        {
            cursor.Dispose();
        }

        return count == (ulong)_keys.Length && sum == _valueSum && xor == _valueXor && keyBytes == _keyBytes
            ? null
            : $"full stream mismatch: count {count} of {_keys.Length}, sum {sum == _valueSum}, xor {xor == _valueXor}, key bytes {keyBytes == _keyBytes}";
    }

    private string? Run(FstMap map, int seed, int operations)
    {
        var random = new Random(seed);
        for (int i = 0; i < operations; i++)
        {
            string? error = random.Next(5) switch
            {
                0 => CheckHit(map, random),
                1 => CheckLookup(map, random),
                2 => CheckPrefix(map, random),
                3 => CheckRange(map, random),
                _ => CheckFrom(map, random)
            };
            if (error is not null)
            {
                return $"op {i}: {error}";
            }
        }

        return null;
    }

    private string? CheckHit(FstMap map, Random random)
    {
        int i = random.Next(_keys.Length);
        return map.TryGetValue(_keys[i], out ulong value) && value == _values[i] ? null : $"hit {Convert.ToHexString(_keys[i])} returned a wrong result";
    }

    private string? CheckLookup(FstMap map, Random random)
    {
        byte[] key = new byte[random.Next(1, 13)];
        random.NextBytes(key);
        int at = LowerBound(key);
        bool expected = at < _keys.Length && _keys[at].AsSpan().SequenceEqual(key);
        bool actual = map.TryGetValue(key, out ulong value);
        if (actual != expected || (expected && value != _values[at]))
        {
            return $"lookup {Convert.ToHexString(key)} expected {expected} got {actual}";
        }

        return null;
    }

    private string? CheckPrefix(FstMap map, Random random)
    {
        byte[] source = _keys[random.Next(_keys.Length)];
        ReadOnlySpan<byte> prefix = source.AsSpan(0, Math.Min(3, source.Length));
        int start = LowerBound(prefix);
        int count = 0;
        while (start + count < _keys.Length && _keys[start + count].AsSpan().StartsWith(prefix))
        {
            count++;
        }

        return Check(map.StreamPrefix(prefix), start, count, false, "prefix");
    }

    private string? CheckRange(FstMap map, Random random)
    {
        int from = random.Next(_keys.Length);
        int to = Math.Min(_keys.Length - 1, from + random.Next(21));
        byte[] low = _keys[from];
        if (random.Next(2) == 0)
        {
            low = [.. low, (byte)random.Next(256)];
        }

        byte[] high = _keys[to];
        int start = LowerBound(low);
        int end = LowerBound(high);
        return Check(map.StreamRange(low, high), start, Math.Max(0, end - start), false, "range");
    }

    private string? CheckFrom(FstMap map, Random random)
    {
        byte[] from = _keys[random.Next(_keys.Length)];
        if (random.Next(2) == 0)
        {
            from = new byte[random.Next(1, 13)];
            random.NextBytes(from);
        }

        int start = LowerBound(from);
        return Check(map.StreamFrom(from), start, Math.Min(10, _keys.Length - start), true, "from");
    }

    // ReSharper disable BadListLineBreaks
    private string? Check(FstCursor<AlwaysMatch, AlwaysMatch> cursor, int start, int expected, bool capped, string what)
        // ReSharper restore BadListLineBreaks
    {
        try
        {
            int n = 0;
            while (cursor.MoveNext())
            {
                if (n == expected)
                {
                    return capped ? null : $"{what}: more than {expected} entries";
                }

                if (!cursor.Key.SequenceEqual(_keys[start + n]) || cursor.Value != _values[start + n])
                {
                    return $"{what}: entry {n} differs";
                }

                n++;
            }

            return n == expected ? null : $"{what}: {n} entries, expected {expected}";
        }
        finally
        {
            cursor.Dispose();
        }
    }

    private int LowerBound(ReadOnlySpan<byte> key)
    {
        int low = 0;
        int high = _keys.Length;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (_keys[mid].AsSpan().SequenceCompareTo(key) < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }
}
