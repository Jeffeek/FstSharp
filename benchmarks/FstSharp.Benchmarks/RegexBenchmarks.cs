using System.Text;
using BenchmarkDotNet.Attributes;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
// ReSharper disable once ClassCanBeSealed.Global
public class RegexBenchmarks
{
    private const int _wordCount = 20000;
    private readonly string _alternation = "(foo|bar|baz)[0-9]+";
    private readonly string _suffix = "[a-z]*ing";

    private FstMap _map = null!;
    private RegexAutomaton _alternationAutomaton;
    private RegexAutomaton _suffixAutomaton;
    private RegexAutomaton _anyAutomaton;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var words = new SortedSet<string>(StringComparer.Ordinal);
        while (words.Count < _wordCount)
        {
            int length = random.Next(1, 13);
            var word = new StringBuilder(length);
            for (int i = 0; i < length; i++)
            {
                word.Append((char)('a' + random.Next(26)));
            }

            words.Add(word.ToString());
        }

        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs: true))
        {
            ulong value = 0;
            foreach (string word in words)
            {
                builder.Insert(System.Text.Encoding.UTF8.GetBytes(word), value++);
            }

            builder.Finish();
        }

        _map = FstMap.Open(stream.ToArray());
        _alternationAutomaton = new RegexAutomaton(_alternation);
        _suffixAutomaton = new RegexAutomaton(_suffix);
        _anyAutomaton = new RegexAutomaton(".*");
    }

    [Benchmark]
    public int ConstructAlternation() => new RegexAutomaton(_alternation).StateCount;

    [Benchmark]
    public int ConstructSuffix() => new RegexAutomaton(_suffix).StateCount;

    [Benchmark]
    public int SearchAlternation() => Search(_alternationAutomaton);

    [Benchmark]
    public int SearchSuffix() => Search(_suffixAutomaton);

    [Benchmark]
    public int SearchAny() => Search(_anyAutomaton);

    private int Search(RegexAutomaton automaton)
    {
        int hits = 0;
        using FstCursor<RegexAutomaton, RegexAutomaton.State> cursor = _map.Search<RegexAutomaton, RegexAutomaton.State>(automaton);
        while (cursor.MoveNext())
        {
            hits++;
        }

        return hits;
    }
}
