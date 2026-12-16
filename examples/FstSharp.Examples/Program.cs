using System.Globalization;
using System.Text;
using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;
using FstSharp.Examples;

// 1. Build. Keys must be inserted in ascending byte order.
(string Key, ulong Value)[] fruits =
[
    ("apple", 3), ("apricot", 7), ("banana", 12), ("bandana", 1), ("blueberry", 5),
    ("cherry", 9), ("grape", 4), ("mango", 8), ("orange", 6), ("papaya", 2),
];
byte[] mapBytes = Build(fruits, hasOutputs: true);

using var map = FstMap.Open(mapBytes);
Section("FstMap");
Console.WriteLine($"{map.Count} keys in {mapBytes.Length} bytes");

// 2. Point lookups.
Section("Lookups");
Console.WriteLine(map.TryGetValue("banana"u8, out ulong banana) ? $"banana = {banana}" : "banana missing");
Console.WriteLine($"ContainsKey(kiwi) = {map.ContainsKey("kiwi"u8)}");

// 3. Ordered streams.
Print("Stream()", map.Stream());
Print("StreamFrom(\"c\")", map.StreamFrom("c"u8));
Print("StreamRange(\"b\", \"d\")", map.StreamRange("b"u8, "d"u8));
Print("StreamPrefix(\"ba\")", map.StreamPrefix("ba"u8));

// 4. Automaton searches.
var regex = new RegexAutomaton("b.*|.*rr.*");
Print($"Regex b.*|.*rr.* ({regex.StateCount} DFA states)", map.Search<RegexAutomaton, RegexAutomaton.State>(regex));
Print("Regex b.*|.*rr.* within [\"a\", \"c\")", map.Search<RegexAutomaton, RegexAutomaton.State>(regex, "a"u8, "c"u8));

var fuzzy = new LevenshteinAutomaton("banan", 1);
Print($"Levenshtein banan~1 ({fuzzy.StateCount} DFA states)", map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(fuzzy));

Print("Custom automaton: subsequence \"ae\"", map.Search<Subsequence, int>(new Subsequence("ae"u8.ToArray())));

// 5. FstSet: keys only.
(string Key, ulong Value)[] citrus = [("grapefruit", 0), ("lemon", 0), ("lime", 0), ("orange", 0)];
using var set = FstSet.Open(Build(citrus, hasOutputs: false));
Section("FstSet");
Console.WriteLine($"{set.Count} keys, Contains(lime) = {set.Contains("lime"u8)}, Contains(apple) = {set.Contains("apple"u8)}");
Print("set.StreamPrefix(\"l\")", set.StreamPrefix("l"u8));

// 6. Set operations over any number of maps and sets. Values carry the index of the input they came from.
PrintOp("Union(map, set)", FstOp.Union(map, set));
PrintOp("Intersection(map, set)", FstOp.Intersection(map, set));
PrintOp("Difference(map, set)", FstOp.Difference(map, set));
PrintOp("SymmetricDifference(map, set)", FstOp.SymmetricDifference(map, set));

// 7. Files and integrity.
Section("OpenFile + Verify");
string path = Path.Combine(Path.GetTempPath(), "fstsharp-example.fst");
File.WriteAllBytes(path, mapBytes);
using (var fromFile = FstMap.OpenFile(path))
{
    fromFile.Verify();
    fromFile.TryGetValue("mango"u8, out ulong mango);
    Console.WriteLine($"{path}: checksum ok, mango = {mango}");
}

File.Delete(path);

// 8. Errors.
Section("Errors");
byte[] corrupt = (byte[])mapBytes.Clone();
corrupt[corrupt.Length / 2] ^= 0xFF;
try
{
    using var bad = FstMap.Open(corrupt);
    bad.Verify();
}
catch (InvalidDataException e)
{
    Console.WriteLine($"Corrupt file: {e.Message}");
}

try
{
    _ = new RegexAutomaton("^abc");
}
catch (ArgumentException e)
{
    Console.WriteLine($"Unsupported regex: {e.Message}");
}

try
{
    _ = new RegexAutomaton("(a|b)*a(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)(a|b)", maxStates: 16);
}
catch (RegexStateLimitException e)
{
    Console.WriteLine($"State limit {e.Limit}: {e.Message}");
}

static byte[] Build((string Key, ulong Value)[] entries, bool hasOutputs)
{
    using var output = new MemoryStream();
    using (var builder = new FstBuilder(output, hasOutputs))
    {
        foreach (var (key, value) in entries)
        {
            builder.Insert(Encoding.UTF8.GetBytes(key), value);
        }

        builder.Finish();
    }

    return output.ToArray();
}

static void Section(string title) => Console.WriteLine($"{Environment.NewLine}== {title}");

static void Print<TAutomaton, TState>(string title, FstCursor<TAutomaton, TState> cursor)
    where TAutomaton : struct, IAutomaton<TState>
    where TState : struct
{
    Section(title);
    try
    {
        while (cursor.MoveNext())
        {
            Console.WriteLine($"  {Encoding.UTF8.GetString(cursor.Key)} = {cursor.Value}");
        }
    }
    finally
    {
        cursor.Dispose();
    }
}

static void PrintOp(string title, FstOpCursor cursor)
{
    Section(title);
    try
    {
        while (cursor.MoveNext())
        {
            var line = new StringBuilder($"  {Encoding.UTF8.GetString(cursor.Key)}:");
            foreach (IndexedValue v in cursor.Values)
            {
                line.Append(CultureInfo.InvariantCulture, $" input#{v.Index}={v.Value}");
            }

            Console.WriteLine(line);
        }
    }
    finally
    {
        cursor.Dispose();
    }
}
