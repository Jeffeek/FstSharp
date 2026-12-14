using System.Text;
using BenchmarkDotNet.Attributes;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
// ReSharper disable once ClassCanBeSealed.Global
public class LevenshteinBenchmarks
{
    private const int _wordCount = 20000;

    private FstMap _map = null!;
    private string _query = "";
    private LevenshteinAutomaton _automaton;

    [Params(1, 2)]
    public int Distance { get; set; }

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
        _query = words.First(static w => w.Length == 10);
        _automaton = new LevenshteinAutomaton(_query, Distance);
    }

    [Benchmark]
    public int Construct() => new LevenshteinAutomaton(_query, Distance).StateCount;

    [Benchmark]
    public int Search()
    {
        int hits = 0;
        using FstCursor<LevenshteinAutomaton, LevenshteinAutomaton.State> cursor = _map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(_automaton);
        while (cursor.MoveNext())
        {
            hits++;
        }

        return hits;
    }
}
