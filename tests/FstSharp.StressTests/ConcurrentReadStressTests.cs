using System.Buffers.Binary;
using System.Diagnostics;
using FstSharp.Builder;
using FstSharp.Collections;
using FstSharp.Tests.Io;

namespace FstSharp.StressTests;

public sealed class ConcurrentReadStressTests(ITestOutputHelper output)
{
    private const int _keyCount = 1_000_000;
    private const int _threads = 32;
    private const int _operations = 200_000;

    private static byte[][] RandomKeys(Random random)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var set = new HashSet<string>(_keyCount, StringComparer.Ordinal);
        char[] buffer = new char[24];
        while (set.Count < _keyCount)
        {
            int length = random.Next(4, 25);
            for (int i = 0; i < length; i++)
            {
                buffer[i] = alphabet[random.Next(alphabet.Length)];
            }

            set.Add(new string(buffer, 0, length));
        }

        string[] tokens = new string[_keyCount];
        set.CopyTo(tokens);
        Array.Sort(tokens, StringComparer.Ordinal);
        byte[][] keys = new byte[_keyCount][];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = System.Text.Encoding.ASCII.GetBytes(tokens[i]);
        }

        return keys;
    }

    private static ulong[] RandomValues(Random random)
    {
        ulong[] values = new ulong[_keyCount];
        byte[] raw = new byte[8];
        for (int i = 0; i < values.Length; i++)
        {
            random.NextBytes(raw);
            values[i] = random.Next(16) == 0 ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(raw);
        }

        values[0] = 0;
        values[1] = ulong.MaxValue;
        values[^1] = ulong.MaxValue;
        return values;
    }

    [
        Fact,
        Trait("Category", "Stress")
    ]
    public void MillionKeysSurviveThirtyTwoConcurrentReaders()
    {
        var random = new Random(2026);
        byte[][] keys = RandomKeys(random);
        ulong[] values = RandomValues(random);
        string path = Path.Combine(Path.GetTempPath(), $"fstsharp-stress-{Guid.NewGuid():N}.fst");
        try
        {
            var buildWatch = Stopwatch.StartNew();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var builder = new FstBuilder(stream, true))
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    builder.Insert(keys[i], values[i]);
                }

                builder.Finish();
            }

            buildWatch.Stop();
            long size = new FileInfo(path).Length;
            var oracle = new ReadOracle(keys, values);
            using var map = FstMap.OpenFile(path);
            Assert.Equal((ulong)_keyCount, map.Count);

            var queryWatch = Stopwatch.StartNew();
            System.Collections.Concurrent.ConcurrentQueue<string> failures = oracle.RunThreads(map, _threads, _operations, drainAll: true);
            queryWatch.Stop();

            double seconds = queryWatch.Elapsed.TotalSeconds;
            output.WriteLine($"file {size:N0} bytes, build {buildWatch.Elapsed.TotalSeconds:F2} s, query {seconds:F2} s, {_threads * (double)_operations / seconds:N0} ops/s ({_threads} threads x {_operations:N0} ops + {_threads} full drains)");
            Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures.Take(3)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
