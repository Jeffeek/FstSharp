# FstSharp

FstSharp is a finite state transducer (FST) library for .NET. It stores a large sorted set of byte-string keys, or a map from keys to `ulong` values, in a compact immutable file that you can query in place. It is inspired by the Rust crate [BurntSushi/fst](https://github.com/BurntSushi/fst).

An FST shares both common prefixes and common suffixes between keys, so sets of words, URLs or identifiers usually take far less space than a hash table or sorted array of the same keys. Unlike a hash table, it also answers ordered queries: ranges, prefixes and automaton searches.

> **Status:** pre-release. The binary format and public API may still change.

## Features

- **Compact storage:** a minimal (or near-minimal) acyclic FST built in one pass from sorted keys.
- **Constant-time open:** `OpenFile` memory-maps the file and only checks the header and footer, so opening a 10 KB file and a 10 GB file costs the same. There is no deserialization step.
- **No size limit:** all offsets are 64-bit, so files larger than 2 GB work.
- **Zero-allocation reads:** lookups and streaming cursors allocate nothing per call or per key.
- **SIMD lookup:** nodes with 16 or more transitions are searched with `Vector128`/`Vector256`, with a scalar fallback.
- **Ordered queries:** full scan, seek, half-open range, prefix, and custom automata through `IAutomaton<TState>`.
- **Thread-safe reads:** one instance can be read from any number of threads without locks.
- **Corruption-safe:** a damaged file throws `InvalidDataException`, never an out-of-range read. `Verify()` checks the CRC32C of the whole file.
- **No dependencies, AOT-compatible:** no reflection or runtime code generation, and trimming and Native AOT publish with zero warnings.

## Quick start

### Build an FST

Keys must be inserted in ascending byte order (ordinal comparison of the raw bytes). Out-of-order or duplicate keys throw `ArgumentException`.

```csharp
using FstSharp.Builder;

using (FileStream output = File.Create("fruit.fst"))
using (var builder = new FstBuilder(output, hasOutputs: true))
{
    builder.Insert("apple"u8, 3);
    builder.Insert("banana"u8, 7);
    builder.Insert("blueberry"u8, 12);
    builder.Finish();
}
```

The builder writes forward only and never seeks, so any writable `Stream` works. It does not close the stream. Pass `hasOutputs: false` to build a set.

### Look up keys

```csharp
using FstSharp.Collections;

using FstMap map = FstMap.OpenFile("fruit.fst");

if (map.TryGetValue("banana"u8, out ulong value))
{
    Console.WriteLine(value); // 7
}

bool known = map.ContainsKey("cherry"u8); // false
```

`FstSet` has the same `Open`/`OpenFile` methods and a `Contains` lookup. `Open(ReadOnlyMemory<byte>)` reads an FST that is already in memory.

### Stream keys in order

```csharp
using System.Text;
using FstSharp.Automata;
using FstSharp.Collections;

FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.StreamPrefix("b"u8);
try
{
    while (cursor.MoveNext())
    {
        Console.WriteLine($"{Encoding.UTF8.GetString(cursor.Key)} = {cursor.Value}");
    }
}
finally
{
    cursor.Dispose();
}
// banana = 7
// blueberry = 12
```

| Method | Keys returned |
|---|---|
| `Stream()` | all keys |
| `StreamFrom(from)` | `[from, ∞)` |
| `StreamRange(from, to)` | `[from, to)`, empty when `to <= from` |
| `StreamPrefix(prefix)` | keys starting with `prefix`, including `prefix` itself |
| `Search(automaton[, from, to])` | keys accepted by a custom automaton |

`cursor.Key` points into a pooled buffer and is valid only until the next `MoveNext()` or `Dispose()`. Copy it if you need to keep it.

### Custom automata

Implement `IAutomaton<TState>` as a struct. The traversal is generic over the struct type, so the JIT specializes and inlines it. Returning `false` from `CanMatch` skips the whole subtree.

```csharp
using FstSharp.Automata;

// Matches keys whose length in bytes is even.
readonly struct EvenLength : IAutomaton<int>
{
    public int Start() => 0;
    public bool IsMatch(in int length) => length % 2 == 0;
    public bool CanMatch(in int length) => true;
    public int Accept(in int length, byte input) => length + 1;
}

FstCursor<EvenLength, int> even = map.Search<EvenLength, int>(default);
```

### Fuzzy search

`LevenshteinAutomaton` matches keys within an edit distance of a query, counted in Unicode characters. Keys that are not valid UTF-8 never match.

```csharp
var fuzzy = new LevenshteinAutomaton("banan", distance: 1);
FstCursor<LevenshteinAutomaton, LevenshteinAutomaton.State> matches = map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(fuzzy);
try
{
    while (matches.MoveNext())
    {
        Console.WriteLine(Encoding.UTF8.GetString(matches.Key)); // banana
    }
}
finally
{
    matches.Dispose();
}
```

The DFA is built when the automaton is constructed. A query that needs more than 10,000 states (settable) throws `LevenshteinStateLimitException`. One instance can be shared across threads.

### Regex search

`RegexAutomaton` matches keys that a regular expression matches in full, as if anchored with `^` and `$`.

```csharp
var regex = new RegexAutomaton("b[a-z]*y|ap.*");
using FstCursor<RegexAutomaton, RegexAutomaton.State> found = map.Search<RegexAutomaton, RegexAutomaton.State>(regex);
while (found.MoveNext())
{
    Console.WriteLine(Encoding.UTF8.GetString(found.Key)); // apple, blueberry
}
```

Supported syntax: see the remarks on [`RegexAutomaton`](src/FstSharp/Automata/RegexAutomaton.cs). More than 10,000 DFA states (settable) throws `RegexStateLimitException`.

### Set operations

`FstOp` merges any number of maps and sets in one streaming pass, in ascending key order, without loading either side into memory.

```csharp
using FstOpCursor op = FstOp.Union(mapA, mapB, setC);
while (op.MoveNext())
{
    ulong sum = 0;
    foreach (IndexedValue hit in op.Values) // one entry per input holding op.Key
    {
        sum += hit.Value;
    }
}
```

| Method | Keys returned |
|---|---|
| `Union(inputs)` | in at least one input |
| `Intersection(inputs)` | in every input |
| `Difference(inputs)` | in the first input and no other |
| `SymmetricDifference(inputs)` | in an odd number of inputs |

`Values` lists `(Index, Value)` for each input that holds the key, in input order; set inputs report 0. Reduce it however you need. That is the output combinator. Like `Key`, it is valid only until the next `MoveNext()`. To save the result, insert each key into an `FstBuilder`.

## Lifetime and threading

- An instance from `OpenFile` owns a memory map and must be disposed. Dispose all cursors first, and do not dispose while another thread is still reading.
- The file must not change while it is open.
- Lookups and cursor creation are safe from any number of threads. Each `FstCursor` belongs to one thread.
- After `Dispose`, every member except `Count` throws `ObjectDisposedException`.

## Performance

Measured with BenchmarkDotNet on an AMD Ryzen 9 9950X, .NET 10.0.15. Full tables and methodology are in [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

| Operation (20,000 random keys, in memory) | Mean | Allocated |
|---|---:|---:|
| `TryGetValue`, hit | 30 ns | 0 B |
| `TryGetValue`, miss | 25 ns | 0 B |
| Full `Stream()` pass | 1.08 ms | 0 B |
| Intersection, 1,000-key set ∩ 200,000-key map | 0.28 ms | 0 B |

Compared at 1,000,000 random ASCII keys (ShortRun, details in [docs/BENCHMARKS.md](docs/BENCHMARKS.md#comparison-with-dictionary-frozendictionary-and-arraybinarysearch)):

| | FstMap | Dictionary | FrozenDictionary | sorted `string[]` + BinarySearch |
|---|---:|---:|---:|---:|
| Hit lookup | 54 ns | 6.6 ns | 9.4 ns | 183 ns |
| Resident size | 16.5 MB | 93.5 MB | 125.6 MB | 61.0 MB |

Use a hash table when lookup speed is all that matters. Use the FST when size, memory mapping or ordered queries matter.

In the stress suite, 10,000,000 generated keys (12 to 24 bytes) with `ulong` values produced a 238 MB file. The build took 2.95 s and a full verified `Stream()` pass took 1.57 s. That is a single run, not a benchmark.

## Roadmap

Implemented: binary format, builder, exact lookup, SIMD transition search, ordered cursors, memory mapping, concurrent reads, corruption checks, the Levenshtein (fuzzy) search automaton, the regex subset automaton (character classes, `*`, `+`, `?`, `|`), streaming set operations (union, intersection, difference, symmetric difference), comparison benchmarks against `Dictionary`, `FrozenDictionary` and `Array.BinarySearch`, and a 10M-key stress run.

Planned:

- **Prefix and range scans:** streaming costs about 55 ns per key, down from about 100 ns. Each frame caches its decoded node, a last child reuses its parent's frame, and `Node` is packed to 40 bytes. A `dotnet-trace` profile now spreads the cost over `MoveNext`, node decoding (about 30%) and the common-input table, with no single hotspot.
- **Builder:** a 20k-key build takes 5.2 ms and allocates 1.7 MB; a 1M-key build takes about 230 ms, roughly 23 ns per compiled node. A `dotnet-trace` profile spreads that over the registry probe, node writing and `Compile` itself, with no single hotspot. Most of the 1M build's 11.5 MB of allocations are registry cells growing their `Trans` arrays for nodes with many transitions. A flat slab of fixed-width registry slots was rejected because it would allocate about 1.4 MB up front even for tiny builds.
- **Realistic benchmarks:** random tokens barely compress. Add a real corpus (word list, URLs) for size, plus time to first lookup from a file against rebuilding a `Dictionary`.
- **100% line and branch coverage** of `src/FstSharp`, measured in CI.

## Building from source

Requires the .NET 10 SDK (see `global.json`).

```bash
dotnet build -c Release
dotnet test -c Release --project tests/FstSharp.Tests
dotnet test -c Release --project tests/FstSharp.StressTests   # slow, writes a 3 GiB temp file
dotnet run -c Release --project benchmarks/FstSharp.Benchmarks
```

The binary format, node encoding and internal design are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## License

[MIT](LICENSE). The common-input table and the overall design are adapted from [BurntSushi/fst](https://github.com/BurntSushi/fst) (MIT / Unlicense).
