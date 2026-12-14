using System.Diagnostics;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.StressTests;

public sealed class StressSmokeTests(ITestOutputHelper output)
{
    private const int _keyCount = 10_000_000;
    private const int _seed = 1234;
    private const int _sampleEvery = 100;

    private static ulong Value(int index) => index % 16 == 0 ? 0 : unchecked((ulong)index * 0x9E3779B97F4A7C15UL);

    [
        Fact,
        Trait("Category", "Stress")
    ]
    public void TenMillionKeysRoundTrip()
    {
        string path = Path.GetTempFileName();
        try
        {
            var watch = Stopwatch.StartNew();
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var builder = new FstBuilder(stream, hasOutputs: true))
            {
                var generator = new KeyGenerator(_seed);
                for (int i = 0; i < _keyCount; i++)
                {
                    builder.Insert(generator.Next(), Value(i));
                }

                builder.Finish();
            }

            TimeSpan build = watch.Elapsed;
            using FstMap map = FstMap.OpenFile(path);
            map.Verify();
            Assert.Equal((ulong)_keyCount, map.Count);

            watch.Restart();
            var samples = new List<(byte[] Key, int Index)>(_keyCount / _sampleEvery);
            var expected = new KeyGenerator(_seed);
            int count = 0;
            using (FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream())
            {
                while (cursor.MoveNext())
                {
                    ReadOnlySpan<byte> key = expected.Next();
                    if (!cursor.Key.SequenceEqual(key) || cursor.Value != Value(count))
                    {
                        Assert.Fail($"Mismatch at {count}: got {System.Text.Encoding.ASCII.GetString(cursor.Key)}={cursor.Value}, expected {System.Text.Encoding.ASCII.GetString(key)}={Value(count)}");
                    }

                    if (count % _sampleEvery == 0)
                    {
                        samples.Add((key.ToArray(), count));
                    }

                    count++;
                }
            }

            TimeSpan drain = watch.Elapsed;
            Assert.Equal(_keyCount, count);

            foreach ((byte[] key, int index) in samples)
            {
                Assert.True(map.TryGetValue(key, out ulong value));
                Assert.Equal(Value(index), value);
                // '~' is outside the key alphabet, so an extended key is always a miss.
                Assert.False(map.ContainsKey([.. key, (byte)'~']));
            }

            output.WriteLine($"{_keyCount:N0} keys: file {new FileInfo(path).Length:N0} B, build {build.TotalSeconds:F2} s, full stream {drain.TotalSeconds:F2} s, {samples.Count:N0} hit and miss lookups");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Deterministic, strictly ascending keys generated in O(1) memory, so the sequence is replayed instead of stored.
    /// A key is a 12-digit base-36 counter that grows by a random gap of 1 to 1,000, then a random suffix of 0 to 12 characters.
    /// The fixed-width counter alone orders the keys; 10M keys use about 5e9 of the 36^12 counter space.
    /// </summary>
    private sealed class KeyGenerator(int seed)
    {
        private const string _alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";
        private const int _counterDigits = 12;
        private readonly Random _random = new(seed);
        private readonly byte[] _key = new byte[_counterDigits * 2];
        private ulong _counter;

        public ReadOnlySpan<byte> Next()
        {
            _counter += (ulong)_random.Next(1, 1001);
            ulong rest = _counter;
            for (int i = _counterDigits - 1; i >= 0; i--)
            {
                _key[i] = (byte)_alphabet[(int)(rest % 36)];
                rest /= 36;
            }

            int length = _counterDigits + _random.Next(_counterDigits + 1);
            for (int i = _counterDigits; i < length; i++)
            {
                _key[i] = (byte)_alphabet[_random.Next(_alphabet.Length)];
            }

            return _key.AsSpan(0, length);
        }
    }
}
