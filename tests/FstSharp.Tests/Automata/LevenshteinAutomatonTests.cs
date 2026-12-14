using System.Collections.Concurrent;
using System.Text;
using FstSharp.Automata;
using FstSharp.Collections;
using FstSharp.Tests.Collections;

namespace FstSharp.Tests.Automata;

using Encoding = System.Text.Encoding;

public sealed class LevenshteinAutomatonTests(ITestOutputHelper output)
{
    private static readonly string[] _smallAlphabet = ["a", "b", "c", "d"];
    private static readonly string[] _lowerAlphabet = [.. Enumerable.Range('a', 26).Select(static c => ((char)c).ToString())];
    private static readonly string[] _unicodeAlphabet =
    [
        "a", "b", "é", "è", "ñ", "ж", "щ", "я", "漢", "字", "日", "\U0001F600", "\U0001F389", "\U0001F680"
    ];

    private static int Reference(Rune[] a, Rune[] b)
    {
        int[] previous = new int[b.Length + 1];
        int[] current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static Rune[] Runes(string text) => text.EnumerateRunes().ToArray();

    private static bool[] Matching(Corpus corpus, string query, int distance)
    {
        Rune[] runes = Runes(query);
        bool[] flags = new bool[corpus.Words.Length];
        for (int i = 0; i < flags.Length; i++)
        {
            flags[i] = Reference(runes, corpus.RuneMatrix[i]) <= distance;
        }

        return flags;
    }

    private static List<(string Key, ulong Value)> Expected(Corpus corpus, bool[] flags, byte[]? from, byte[]? to)
    {
        var result = new List<(string Key, ulong Value)>();
        for (int i = 0; i < flags.Length; i++)
        {
            if (flags[i]
                && (from is null || FstCursorTests.Compare(corpus.Keys[i], from) >= 0)
                && (to is null || FstCursorTests.Compare(corpus.Keys[i], to) < 0))
            {
                result.Add((corpus.Hex[i], corpus.Values[i]));
            }
        }

        return result;
    }

    private static LevenshteinAutomaton.State Run(LevenshteinAutomaton automaton, ReadOnlySpan<byte> bytes)
    {
        LevenshteinAutomaton.State state = automaton.Start();
        foreach (byte b in bytes)
        {
            state = automaton.Accept(in state, b);
        }

        return state;
    }

    private static void CheckOracle(Corpus corpus, int[] distances, int seed)
    {
        var random = new Random(seed);
        for (int q = 0; q < 50; q++)
        {
            string query = q == 0 ? "" : q % 2 == 1 ? corpus.Words[random.Next(corpus.Words.Length)] : corpus.Generate(random);
            foreach (int distance in distances)
            {
                bool[] flags = Matching(corpus, query, distance);
                var automaton = new LevenshteinAutomaton(query, distance);
                List<(string Key, ulong Value)> expected = Expected(corpus, flags, null, null);

                List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton));
                Assert.True(expected.SequenceEqual(actual), $"map, query '{query}', distance {distance}: expected {expected.Count} entries, got {actual.Count}");

                List<string> setKeys = FstCursorTests.Drain(corpus.Set.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton)).ConvertAll(static e => e.Key);
                Assert.True(expected.ConvertAll(static e => e.Key).SequenceEqual(setKeys), $"set, query '{query}', distance {distance}");

                foreach ((string key, ulong value) in actual)
                {
                    Assert.True(corpus.Map.TryGetValue(Convert.FromHexString(key), out ulong looked) && looked == value, $"value of {key}");
                }
            }
        }
    }

    [Fact]
    public void SmallAsciiAlphabetMatchesOracle() => CheckOracle(new Corpus(2000, 1, _smallAlphabet, 0, 8), [0, 1, 2, 3], 101);

    [Fact]
    public void LowercaseWordsMatchOracle() => CheckOracle(new Corpus(2000, 2, _lowerAlphabet, 1, 12), [0, 1, 2], 102);

    [Fact]
    public void MixedUnicodeMatchesOracle() => CheckOracle(new Corpus(2000, 3, _unicodeAlphabet, 0, 6), [0, 1, 2], 103);

    [Fact]
    public void DistanceZeroEqualsExactLookup()
    {
        var corpus = new Corpus(2000, 4, _unicodeAlphabet, 0, 6);
        var random = new Random(7);
        for (int i = 0; i < 100; i++)
        {
            string query = i % 2 == 0 ? corpus.Words[random.Next(corpus.Words.Length)] : corpus.Generate(random);
            bool found = corpus.Map.TryGetValue(Encoding.UTF8.GetBytes(query), out ulong value);
            List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(new LevenshteinAutomaton(query, 0)));

            Assert.Equal(found ? 1 : 0, actual.Count);
            if (found)
            {
                Assert.Equal(value, actual[0].Value);
            }
        }
    }

    [Fact]
    public void EmptyQueryMatchesKeysUpToDistanceCodepoints()
    {
        foreach (Corpus corpus in new[] { new Corpus(2000, 5, _smallAlphabet, 0, 8), new Corpus(2000, 6, _unicodeAlphabet, 0, 6) })
        {
            for (int distance = 0; distance <= 3; distance++)
            {
                bool[] flags = new bool[corpus.Words.Length];
                for (int i = 0; i < flags.Length; i++)
                {
                    flags[i] = corpus.RuneMatrix[i].Length <= distance;
                }

                List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(new LevenshteinAutomaton("", distance)));
                Assert.Equal(Expected(corpus, flags, null, null), actual);
            }
        }
    }

    [Fact]
    public void InvalidUtf8KeysNeverMatch()
    {
        byte[][] valid = [[], [0x61], [0xC3, 0xA9], [0xE2, 0x82, 0xAC], [0xF0, 0x9F, 0x98, 0x80]];
        byte[][] invalid =
        [
            [0x80], [0xC0, 0x80], [0xC1, 0xBF], [0xED, 0xA0, 0x80], [0xF4, 0x90, 0x80, 0x80], [0xE2, 0x82], [0x61, 0x80], [0x61, 0xE2],
            [0xFF], [0xF5, 0x80, 0x80, 0x80], [0xE0, 0x80, 0x80], [0xF0, 0x80, 0x80, 0x80], [0xC3], [0xF0, 0x9F, 0x98]
        ];
        byte[][] all = [.. valid, .. invalid];
        Array.Sort(all, FstCursorTests.Compare);
        ulong[] values = new ulong[all.Length];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (ulong)i + 1;
        }

        var map = FstMap.Open(FstCursorTests.Build(all, values));
        string[] queries = ["", "a", "é", "€", "ab"];
        foreach (string query in queries)
        {
            foreach (int distance in new[] { 1, 2, 4 })
            {
                var expected = new List<string>();
                foreach (byte[] key in all)
                {
                    if (valid.Any(v => v.AsSpan().SequenceEqual(key)) && Reference(Runes(query), Runes(Encoding.UTF8.GetString(key))) <= distance)
                    {
                        expected.Add(Convert.ToHexString(key));
                    }
                }

                List<string> actual = FstCursorTests.Drain(map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(new LevenshteinAutomaton(query, distance))).ConvertAll(static e => e.Key);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void DecoderAcceptsEveryScalarBoundary()
    {
        int[] boundaries = [0x7F, 0x80, 0x7FF, 0x800, 0xD7FF, 0xE000, 0xFFFF, 0x10000, 0x10FFFF];
        foreach (int scalar in boundaries)
        {
            string text = char.ConvertFromUtf32(scalar);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            var automaton = new LevenshteinAutomaton(text, 0);

            LevenshteinAutomaton.State state = Run(automaton, bytes);
            Assert.True(automaton.IsMatch(in state), $"U+{scalar:X}");
            Assert.True(automaton.CanMatch(in state));

            LevenshteinAutomaton.State other = Run(new LevenshteinAutomaton("a", 0), bytes);
            Assert.False(new LevenshteinAutomaton("a", 0).IsMatch(in other));

            if (bytes.Length > 1)
            {
                LevenshteinAutomaton.State partial = Run(automaton, bytes.AsSpan(0, bytes.Length - 1));
                Assert.False(automaton.IsMatch(in partial));
                Assert.True(automaton.CanMatch(in partial));
            }
        }
    }

    [Fact]
    public void DecoderKillsInvalidSequences()
    {
        var automaton = new LevenshteinAutomaton("", 4);
        LevenshteinAutomaton.State start = automaton.Start();
        for (int b = 0x80; b <= 0xC1; b++)
        {
            LevenshteinAutomaton.State state = automaton.Accept(in start, (byte)b);
            Assert.False(automaton.CanMatch(in state), $"lead 0x{b:X2}");
        }

        for (int b = 0xF5; b <= 0xFF; b++)
        {
            LevenshteinAutomaton.State state = automaton.Accept(in start, (byte)b);
            Assert.False(automaton.CanMatch(in state), $"lead 0x{b:X2}");
        }

        byte[][] invalid = [[0xE0, 0x80, 0x80], [0xED, 0xA0, 0x80], [0xF0, 0x80, 0x80, 0x80], [0xF4, 0x90, 0x80, 0x80], [0xC3, 0x41], [0xE2, 0x82, 0x41]];
        foreach (byte[] bytes in invalid)
        {
            LevenshteinAutomaton.State state = Run(automaton, bytes);
            Assert.False(automaton.CanMatch(in state), Convert.ToHexString(bytes));
            Assert.False(automaton.IsMatch(in state));
        }

        LevenshteinAutomaton.State truncated = Run(automaton, [0xE2, 0x82]);
        Assert.True(automaton.CanMatch(in truncated));
        Assert.False(automaton.IsMatch(in truncated));
    }

    [Fact]
    public void PrunesTheTraversal()
    {
        var corpus = new Corpus(20000, 8, _lowerAlphabet, 1, 12);
        string query = corpus.Words.First(static w => w.Length == 8);

        var full = new Counter();
        int total = FstCursorTests.Drain(corpus.Map.Search<Counting<AlwaysMatch, AlwaysMatch>, AlwaysMatch>(new Counting<AlwaysMatch, AlwaysMatch>(default, full))).Count;
        Assert.Equal(corpus.Words.Length, total);

        var pruned = new Counter();
        var wrapper = new Counting<LevenshteinAutomaton, LevenshteinAutomaton.State>(new LevenshteinAutomaton(query, 1), pruned);
        List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<Counting<LevenshteinAutomaton, LevenshteinAutomaton.State>, LevenshteinAutomaton.State>(wrapper));
        Assert.Equal(Expected(corpus, Matching(corpus, query, 1), null, null), actual);

        double ratio = (double)pruned.Accepts / full.Accepts;
        output.WriteLine($"Accept calls: Levenshtein {pruned.Accepts}, full scan {full.Accepts}, ratio {ratio:P2}");
        Assert.True(ratio < 0.10, $"ratio {ratio:P2}");
    }

    [Fact]
    public void ReportsStateCounts()
    {
        const string letters = "abcdefghijklmnopqrstuvwxyz";
        foreach (int length in new[] { 5, 10, 20 })
        {
            foreach (int distance in new[] { 1, 2, 3 })
            {
                var automaton = new LevenshteinAutomaton(letters[..length], distance, 1_000_000);
                output.WriteLine($"length {length}, distance {distance}: {automaton.StateCount} states");
            }
        }

        Assert.True(new LevenshteinAutomaton(letters[..20], 2).StateCount <= LevenshteinAutomaton.DefaultMaxStates);
    }

    [Fact]
    public void StateLimitAndArgumentsAreChecked()
    {
        string wide = string.Concat(Enumerable.Range(0x100, 64).Select(static i => (char)i));
        var limit = Assert.Throws<LevenshteinStateLimitException>(() =>
        {
            _ = new LevenshteinAutomaton(wide, 3, 100);
        });
        Assert.Equal(100, limit.Limit);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new LevenshteinAutomaton("a", -1);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new LevenshteinAutomaton("a", 1, 1);
        });
        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = new LevenshteinAutomaton(null!, 1);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new LevenshteinAutomaton("a\ud800", 1);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new LevenshteinAutomaton("\udc00a", 1);
        });
        Assert.Throws<InvalidOperationException>(() => default(LevenshteinAutomaton).StateCount);
    }

    [Fact]
    public void DeadStateStaysDead()
    {
        var automaton = new LevenshteinAutomaton("a", 0);
        LevenshteinAutomaton.State dead = automaton.Accept(automaton.Start(), (byte)'b');
        Assert.False(automaton.CanMatch(dead));
        Assert.False(automaton.CanMatch(automaton.Accept(dead, (byte)'a')));
    }

    [Fact]
    public void BoundedSearchEqualsOracleWithinRange()
    {
        var corpus = new Corpus(2000, 9, _smallAlphabet, 0, 8);
        var random = new Random(10);
        for (int i = 0; i < 100; i++)
        {
            string query = corpus.Words[random.Next(corpus.Words.Length)];
            int distance = 1 + (i % 2);
            byte[] from = random.Next(2) == 0 ? corpus.Keys[random.Next(corpus.Keys.Length)] : Encoding.UTF8.GetBytes(corpus.Generate(random));
            byte[] to = random.Next(2) == 0 ? corpus.Keys[random.Next(corpus.Keys.Length)] : Encoding.UTF8.GetBytes(corpus.Generate(random));

            var automaton = new LevenshteinAutomaton(query, distance);
            List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton, from, to));
            Assert.True(Expected(corpus, Matching(corpus, query, distance), from, to).SequenceEqual(actual), $"query '{query}', distance {distance}, range {i}");
        }
    }

    [Fact]
    public void SearchDoesNotAllocate()
    {
        var corpus = new Corpus(2000, 12, _lowerAlphabet, 1, 12);
        var automaton = new LevenshteinAutomaton(corpus.Words[500], 2);
        long expected = RunSearches(corpus.Map, automaton, 5);

        // The minimum over attempts ignores one-off runtime allocations; a per-call allocation appears in every attempt.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long actual = RunSearches(corpus.Map, automaton, 100);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(expected * 20, actual);
        }

        Assert.Equal(0, allocated);
    }

    private static long RunSearches(FstMap map, LevenshteinAutomaton automaton, int repeat)
    {
        long total = 0;
        for (int i = 0; i < repeat; i++)
        {
            FstCursor<LevenshteinAutomaton, LevenshteinAutomaton.State> cursor = map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton);
            try
            {
                while (cursor.MoveNext())
                {
                    total += (long)cursor.Value + cursor.Key.Length;
                }
            }
            finally
            {
                cursor.Dispose();
            }
        }

        return total;
    }

    [Fact]
    public void OneInstanceIsSafeFromManyThreads()
    {
        const int threadCount = 8;
        var corpus = new Corpus(2000, 13, _lowerAlphabet, 1, 12);
        string query = corpus.Words.First(static w => w.Length == 3);
        var automaton = new LevenshteinAutomaton(query, 2);
        bool[] flags = Matching(corpus, query, 2);
        List<(string Key, ulong Value)> everything = Expected(corpus, flags, null, null);
        Assert.NotEmpty(everything);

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
                        throw new TimeoutException("Threads did not start together.");
                    }

                    var random = new Random(seed);
                    for (int i = 0; i < 40; i++)
                    {
                        List<(string Key, ulong Value)> expected;
                        List<(string Key, ulong Value)> actual;
                        if (i % 2 == 0)
                        {
                            expected = everything;
                            actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton));
                        }
                        else
                        {
                            byte[] from = corpus.Keys[random.Next(corpus.Keys.Length)];
                            byte[] to = corpus.Keys[random.Next(corpus.Keys.Length)];
                            expected = Expected(corpus, flags, from, to);
                            actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(automaton, from, to));
                        }

                        if (!expected.SequenceEqual(actual))
                        {
                            failures.Enqueue($"thread {seed}, iteration {i}: expected {expected.Count} entries, got {actual.Count}");
                        }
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

        Assert.Empty(failures);
    }

    internal sealed class Corpus
    {
        private readonly string[] _alphabet;
        private readonly int _min;
        private readonly int _max;

        public Corpus(int count, int seed, string[] alphabet, int min, int max)
        {
            _alphabet = alphabet;
            _min = min;
            _max = max;
            var random = new Random(seed);
            var unique = new HashSet<string>(StringComparer.Ordinal);
            while (unique.Count < count)
            {
                unique.Add(Generate(random));
            }

            Keys = [.. unique.Select(static w => Encoding.UTF8.GetBytes(w))];
            Array.Sort(Keys, FstCursorTests.Compare);
            Words = [.. Keys.Select(static k => Encoding.UTF8.GetString(k))];
            Hex = [.. Keys.Select(static k => Convert.ToHexString(k))];
            RuneMatrix = [.. Words.Select(static w => LevenshteinAutomatonTests.Runes(w))];
            Values = new ulong[count];
            for (int i = 0; i < count; i++)
            {
                Values[i] = ((ulong)i * 7919) + 13;
            }

            byte[] file = FstCursorTests.Build(Keys, Values);
            Map = FstMap.Open(file);
            Set = FstSet.Open(file);
        }

        public byte[][] Keys { get; }

        public string[] Words { get; }

        public string[] Hex { get; }

        public Rune[][] RuneMatrix { get; }

        public ulong[] Values { get; }

        public FstMap Map { get; }

        public FstSet Set { get; }

        public string Generate(Random random)
        {
            int length = random.Next(_min, _max + 1);
            var builder = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                builder.Append(_alphabet[random.Next(_alphabet.Length)]);
            }

            return builder.ToString();
        }
    }

    internal sealed class Counter
    {
        public long Accepts { get; set; }
    }

    internal readonly struct Counting<TAutomaton, TState>(TAutomaton inner, Counter counter) : IAutomaton<TState>
        where TAutomaton : struct, IAutomaton<TState>
        where TState : struct
    {
        // ReSharper disable PossiblyImpureMethodCallOnReadonlyVariable
        public TState Start() => inner.Start();

        public bool IsMatch(in TState state) => inner.IsMatch(in state);

        public bool CanMatch(in TState state) => inner.CanMatch(in state);

        public TState Accept(in TState state, byte input)
        {
            counter.Accepts++;
            return inner.Accept(in state, input);
        }
        // ReSharper restore PossiblyImpureMethodCallOnReadonlyVariable
    }
}
