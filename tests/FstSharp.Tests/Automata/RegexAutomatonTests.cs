using System.Collections.Concurrent;
using FstSharp.Automata;
using FstSharp.Collections;
using FstSharp.Tests.Collections;
using DotNetRegex = System.Text.RegularExpressions.Regex;

namespace FstSharp.Tests.Automata;

using Corpus = LevenshteinAutomatonTests.Corpus;
using Encoding = System.Text.Encoding;

public sealed class RegexAutomatonTests(ITestOutputHelper output)
{
    // One scalar value in .NET UTF-16 terms: a surrogate pair or a non-surrogate char.
    private const string _netDot = @"(?:[\uD800-\uDBFF][\uDC00-\uDFFF]|[^\uD800-\uDFFF])";
    private const string _meta = @"\.*+?|()[]{}^$-";

    private static readonly string[] _smallAlphabet = ["a", "b", "c"];
    private static readonly string[] _mixedAlphabet = ["a", "b", ".", "*", "é", "漢", "\U0001F600", "\n"];

    // Generates a pattern in our syntax and an equivalent .NET pattern at the same time,
    // so the oracle does not depend on our parser.
    private static (string Ours, string Net) Generate(Random random, string[] alphabet, int depth)
    {
        int pick = random.Next(depth <= 0 ? 4 : 9);
        switch (pick)
        {
            case 0:
            case 1:
            {
                string atom = alphabet[random.Next(alphabet.Length)];
                string ours = atom switch
                {
                    "\n" => @"\n",
                    _ when atom.Length == 1 && _meta.Contains(atom[0]) => "\\" + atom,
                    _ => atom
                };
                return (ours, "(?:" + DotNetRegex.Escape(atom) + ")");
            }

            case 2:
                return (".", _netDot);
            case 3:
                return random.Next(5) switch
                {
                    0 => ("[a-b]", "[a-b]"),
                    1 => ("[^a]", "(?:(?!a)" + _netDot + ")"),
                    2 => (@"\w", "[A-Za-z0-9_]"),
                    3 => (@"[\s.]", @"[ \t\n\r\f\v.]"),
                    _ => (@"[^\d*]", @"(?:(?![0-9*])" + _netDot + ")")
                };
            case 4:
            case 5:
            {
                (string Ours, string Net) a = Generate(random, alphabet, depth - 1);
                (string Ours, string Net) b = Generate(random, alphabet, depth - 1);
                return ("(?:" + a.Ours + b.Ours + ")", "(?:" + a.Net + b.Net + ")");
            }

            case 6:
            {
                (string Ours, string Net) a = Generate(random, alphabet, depth - 1);
                (string Ours, string Net) b = random.Next(4) == 0 ? ("", "") : Generate(random, alphabet, depth - 1);
                return ("(" + a.Ours + "|" + b.Ours + ")", "(?:" + a.Net + "|" + b.Net + ")");
            }

            default:
            {
                (string Ours, string Net) a = Generate(random, alphabet, depth - 1);
                string op = "*+?"[random.Next(3)].ToString();
                return ("(?:" + a.Ours + ")" + op, "(?:" + a.Net + ")" + op);
            }
        }
    }

    private static List<(string Key, ulong Value)> Expected(Corpus corpus, string net, byte[]? from, byte[]? to)
    {
        var regex = new DotNetRegex(@"\A(?:" + net + @")\z");
        var result = new List<(string Key, ulong Value)>();
        for (int i = 0; i < corpus.Words.Length; i++)
        {
            if (regex.IsMatch(corpus.Words[i])
                && (from is null || FstCursorTests.Compare(corpus.Keys[i], from) >= 0)
                && (to is null || FstCursorTests.Compare(corpus.Keys[i], to) < 0))
            {
                result.Add((corpus.Hex[i], corpus.Values[i]));
            }
        }

        return result;
    }

    // The bounded overload has no open end: a null `to` would be an empty span, so it means unbounded here.
    private static List<(string Key, ulong Value)> SearchMap(Corpus corpus, RegexAutomaton automaton, byte[]? from, byte[]? to)
        => FstCursorTests.Drain(to is null
            ? corpus.Map.Search<RegexAutomaton, RegexAutomaton.State>(automaton)
            : corpus.Map.Search<RegexAutomaton, RegexAutomaton.State>(automaton, from, to));

    private static void Check(Corpus corpus, string ours, string net, byte[]? from = null, byte[]? to = null)
    {
        Assert.True(to is not null || from is null, "a lower bound needs an upper bound");
        var automaton = new RegexAutomaton(ours);
        List<(string Key, ulong Value)> expected = Expected(corpus, net, from, to);
        List<(string Key, ulong Value)> actual = SearchMap(corpus, automaton, from, to);
        Assert.True(expected.SequenceEqual(actual), $"map, pattern '{ours}': expected {expected.Count} entries, got {actual.Count}");
        foreach ((string key, ulong value) in actual)
        {
            Assert.True(corpus.Map.TryGetValue(Convert.FromHexString(key), out ulong looked) && looked == value, $"value of {key}");
        }

        FstSet set = corpus.Set;
        List<string> setKeys = FstCursorTests.Drain(to is null
            ? set.Search<RegexAutomaton, RegexAutomaton.State>(automaton)
            : set.Search<RegexAutomaton, RegexAutomaton.State>(automaton, from, to)).ConvertAll(static e => e.Key);
        Assert.True(expected.ConvertAll(static e => e.Key).SequenceEqual(setKeys), $"set, pattern '{ours}'");
    }

    private static RegexAutomaton.State Run(RegexAutomaton automaton, ReadOnlySpan<byte> bytes)
    {
        RegexAutomaton.State state = automaton.Start();
        foreach (byte b in bytes)
        {
            state = automaton.Accept(in state, b);
        }

        return state;
    }

    [Theory]
    [InlineData(1, 6)]
    [InlineData(2, 6)]
    public void MatchesOracleOnRandomPatterns(int seed, int max)
    {
        var corpus = new Corpus(300, seed, _smallAlphabet, 1, max);
        var mixed = new Corpus(400, seed + 100, _mixedAlphabet, 1, max);
        var random = new Random(seed);
        for (int i = 0; i < 150; i++)
        {
            (string ours, string net) = Generate(random, _smallAlphabet, 4);
            Check(corpus, ours, net);
            (ours, net) = Generate(random, _mixedAlphabet, 4);
            Check(mixed, ours, net);
        }
    }

    [Fact]
    public void MatchesOracleOnHandWrittenPatterns()
    {
        var corpus = new Corpus(400, 7, _mixedAlphabet, 1, 5);
        (string Ours, string Net)[] cases =
        [
            ("", ""),
            ("a|", "a|"),
            (".*", _netDot + "*"),
            (".", _netDot),
            (@"\.\*", @"\.\*"),
            ("[]a]", @"[\]a]"),
            ("[a-]", @"[a\-]"),
            ("[-a]", @"[\-a]"),
            (@"[\w-]", @"[A-Za-z0-9_\-]"),
            ("é|漢+", "é|漢+"),
            ("\U0001F600+", "(?:\U0001F600)+"),
            ("[à-ÿ]a*", "[à-ÿ]a*"),
            (@"(a|b)*\n?", @"(?:a|b)*\n?"),
            ("(|a)*", "(?:|a)*"),
        ];
        foreach ((string ours, string net) in cases)
        {
            Check(corpus, ours, net);
        }
    }

    [Fact]
    public void BoundedSearchMatchesOracle()
    {
        var corpus = new Corpus(300, 3, _smallAlphabet, 1, 6);
        var random = new Random(3);
        for (int i = 0; i < 100; i++)
        {
            (string ours, string net) = Generate(random, _smallAlphabet, 3);
            byte[] from = corpus.Keys[random.Next(corpus.Keys.Length)];
            byte[] to = corpus.Keys[random.Next(corpus.Keys.Length)];
            Check(corpus, ours, net, null, to);
            Check(corpus, ours, net, from, to);
            Check(corpus, ours, net, from, corpus.Keys[^1]);
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xC0, 0x80 })]
    [InlineData(new byte[] { 0xE0, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
    [InlineData(new byte[] { 0xF0, 0x80, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xF4, 0x90, 0x80, 0x80 })]
    [InlineData(new byte[] { 0x80 })]
    [InlineData(new byte[] { 0xFF })]
    public void InvalidUtf8IsDead(byte[] bytes)
    {
        var automaton = new RegexAutomaton(".*");
        Assert.False(automaton.CanMatch(Run(automaton, bytes)));
    }

    [Fact]
    public void TruncatedUtf8CanContinueButDoesNotMatch()
    {
        var automaton = new RegexAutomaton(".*");
        RegexAutomaton.State state = Run(automaton, [0xE2, 0x82]);
        Assert.True(automaton.CanMatch(state));
        Assert.False(automaton.IsMatch(state));
        Assert.True(automaton.IsMatch(automaton.Accept(in state, 0xAC)));
    }

    [Theory]
    [InlineData(0x0)]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    [InlineData(0x7FF)]
    [InlineData(0x800)]
    [InlineData(0xD7FF)]
    [InlineData(0xE000)]
    [InlineData(0xFFFF)]
    [InlineData(0x10000)]
    [InlineData(0x10FFFF)]
    public void BoundaryScalars(int scalar)
    {
        string text = char.ConvertFromUtf32(scalar);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        string escaped = text.Length == 1 && _meta.Contains(text[0]) ? "\\" + text : text;
        foreach (string pattern in new[] { escaped, ".", "[" + escaped + "]", "[\u0000-" + char.ConvertFromUtf32(0x10FFFF) + "]" })
        {
            var automaton = new RegexAutomaton(pattern);
            Assert.True(automaton.IsMatch(Run(automaton, bytes)), $"pattern for U+{scalar:X}");
            for (int n = 1; n < bytes.Length; n++)
            {
                RegexAutomaton.State prefix = Run(automaton, bytes.AsSpan(0, n));
                Assert.False(automaton.IsMatch(prefix));
                Assert.True(automaton.CanMatch(prefix));
            }
        }
    }

    [Theory]
    [InlineData("(")]
    [InlineData(")")]
    [InlineData("[a")]
    [InlineData("[]")]
    [InlineData("[^]")]
    [InlineData("*")]
    [InlineData("a|*")]
    [InlineData("a**")]
    [InlineData("a*?")]
    [InlineData("^a")]
    [InlineData("a$")]
    [InlineData("a{2}")]
    [InlineData("(?=a)")]
    [InlineData("(?<=a)")]
    [InlineData("(?<n>a)")]
    [InlineData("(?i)a")]
    [InlineData(@"\b")]
    [InlineData(@"\p{L}")]
    [InlineData(@"\1")]
    [InlineData("\\")]
    [InlineData("[b-a]")]
    [InlineData(@"[a-\d]")]
    [InlineData("[")]
    [InlineData("(?")]
    [InlineData("(?<")]
    [InlineData("(?!a)")]
    [InlineData("(?<!a)")]
    [InlineData("(?'n'a)")]
    [InlineData("(?P<n>a)")]
    [InlineData(@"\B")]
    [InlineData(@"\P{L}")]
    [InlineData(@"\k<n>")]
    [InlineData(@"\A")]
    [InlineData(@"\z")]
    [InlineData(@"\Z")]
    [InlineData(@"\G")]
    [InlineData(@"\q")]
    public void RejectsMalformedPatterns(string pattern)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new RegexAutomaton(pattern));
        Assert.Contains("position", ex.Message);
    }

    [Fact]
    public void MatchesControlEscapesAndOverlappingRanges()
    {
        var controls = new RegexAutomaton(@"\t\r");
        Assert.True(controls.IsMatch(Run(controls, "\t\r"u8)));
        var merged = new RegexAutomaton("[a-cb-d]");
        Assert.True(merged.IsMatch(Run(merged, "d"u8)));
        Assert.False(merged.IsMatch(Run(merged, "e"u8)));
    }

    // Not InlineData: xUnit does not round-trip a lone surrogate through test data.
    [Fact]
    public void RejectsUnpairedSurrogate()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new RegexAutomaton("a" + '\uD800'));
        Assert.Contains("position 1", ex.Message);
    }

    [Fact]
    public void RejectsDeepNesting()
    {
        string pattern = new string('(', 100_000) + new string(')', 100_000);
        Assert.Throws<ArgumentException>(() => new RegexAutomaton(pattern));
    }

    [Fact]
    public void ChecksArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new RegexAutomaton(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegexAutomaton("a", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegexAutomaton("a", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegexAutomaton("a", -1));
        Assert.Throws<InvalidOperationException>(() => default(RegexAutomaton).StateCount);
    }

    [Fact]
    public void EnforcesStateLimit()
    {
        const string pattern = "(a|b)*a(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)";
        RegexStateLimitException ex = Assert.Throws<RegexStateLimitException>(() => new RegexAutomaton(pattern, 100));
        Assert.Equal(100, ex.Limit);
        Assert.True(new RegexAutomaton(pattern).StateCount > 100);
    }

    [Fact]
    public void PrunesTheTraversal()
    {
        var corpus = new Corpus(20000, 8, [.. Enumerable.Range('a', 26).Select(static c => ((char)c).ToString())], 1, 12);

        var full = new LevenshteinAutomatonTests.Counter();
        int total = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomatonTests.Counting<AlwaysMatch, AlwaysMatch>, AlwaysMatch>(new LevenshteinAutomatonTests.Counting<AlwaysMatch, AlwaysMatch>(default, full))).Count;
        Assert.Equal(corpus.Words.Length, total);

        var pruned = new LevenshteinAutomatonTests.Counter();
        var wrapper = new LevenshteinAutomatonTests.Counting<RegexAutomaton, RegexAutomaton.State>(new RegexAutomaton("qu[a-z]*"), pruned);
        List<(string Key, ulong Value)> actual = FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomatonTests.Counting<RegexAutomaton, RegexAutomaton.State>, RegexAutomaton.State>(wrapper));
        Assert.Equal(Expected(corpus, "qu[a-z]*", null, null), actual);
        Assert.NotEmpty(actual);

        double ratio = (double)pruned.Accepts / full.Accepts;
        output.WriteLine($"Accept calls: regex {pruned.Accepts}, full scan {full.Accepts}, ratio {ratio:P2}");
        Assert.True(ratio < 0.10, $"ratio {ratio:P2}");
    }

    [Fact]
    public void ReportsStateCounts()
    {
        foreach (string pattern in new[] { "a*", "(a|b)*abb", "[a-z]+", ".*", "[^a]*", "(foo|bar|baz)[0-9]+", "(a|b)*a(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)" })
        {
            var automaton = new RegexAutomaton(pattern);
            output.WriteLine($"STATES {pattern}: {automaton.StateCount} states, {automaton.ByteClassCount} byte classes");
        }

        Assert.True(new RegexAutomaton("(foo|bar|baz)[0-9]+").StateCount <= RegexAutomaton.DefaultMaxStates);
    }

    [Fact]
    public void PrunesTheSearch()
    {
        var corpus = new Corpus(3000, 5, [.. Enumerable.Range('a', 26).Select(static c => ((char)c).ToString())], 1, 8);
        long Count(string pattern)
        {
            var counter = new LevenshteinAutomatonTests.Counter();
            var counting = new LevenshteinAutomatonTests.Counting<RegexAutomaton, RegexAutomaton.State>(new RegexAutomaton(pattern), counter);
            FstCursorTests.Drain(corpus.Map.Search<LevenshteinAutomatonTests.Counting<RegexAutomaton, RegexAutomaton.State>, RegexAutomaton.State>(counting));
            return counter.Accepts;
        }

        long full = Count(".*");
        long pruned = Count("ab.*");
        Assert.True(pruned * 10 < full, $"pruned {pruned}, full {full}");
    }

    [Fact]
    public void SearchDoesNotAllocatePerIteration()
    {
        var corpus = new Corpus(500, 9, _smallAlphabet, 1, 6);
        var automaton = new RegexAutomaton("(a|b)*c?");
        RunSearches(corpus.Map, automaton, 5);

        // The minimum over attempts ignores one-off runtime allocations; a per-call allocation appears in every attempt.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            RunSearches(corpus.Map, automaton, 100);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, allocated);
    }

    private static void RunSearches(FstMap map, RegexAutomaton automaton, int repeat)
    {
        for (int i = 0; i < repeat; i++)
        {
            FstCursor<RegexAutomaton, RegexAutomaton.State> cursor = map.Search<RegexAutomaton, RegexAutomaton.State>(automaton);
            try
            {
                while (cursor.MoveNext())
                {
                }
            }
            finally
            {
                cursor.Dispose();
            }
        }
    }

    [Fact]
    public void OneInstanceIsSafeFromManyThreads()
    {
        const int threadCount = 8;
        var corpus = new Corpus(2000, 13, _smallAlphabet, 1, 9);
        const string ours = "(a|bc)*b?";
        const string net = "(?:a|bc)*b?";
        var automaton = new RegexAutomaton(ours);
        List<(string Key, ulong Value)> everything = Expected(corpus, net, null, null);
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
                        byte[]? from = i % 2 == 0 ? null : corpus.Keys[random.Next(corpus.Keys.Length)];
                        byte[]? to = i % 2 == 0 ? null : corpus.Keys[random.Next(corpus.Keys.Length)];
                        List<(string Key, ulong Value)> expected = from is null ? everything : Expected(corpus, net, from, to);
                        List<(string Key, ulong Value)> actual = SearchMap(corpus, automaton, from, to);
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
}
