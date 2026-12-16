# FstSharp

[![CI](https://github.com/Jeffeek/FstSharp/actions/workflows/ci.yml/badge.svg)](https://github.com/Jeffeek/FstSharp/actions/workflows/ci.yml)
[![CodeQL](https://github.com/Jeffeek/FstSharp/actions/workflows/codeql.yml/badge.svg)](https://github.com/Jeffeek/FstSharp/actions/workflows/codeql.yml)
[![codecov](https://codecov.io/gh/Jeffeek/FstSharp/branch/main/graph/badge.svg)](https://codecov.io/gh/Jeffeek/FstSharp)
[![OpenSSF Scorecard](https://api.securityscorecards.dev/projects/github.com/Jeffeek/FstSharp/badge)](https://securityscorecards.dev/viewer/?uri=github.com/Jeffeek/FstSharp)
[![NuGet](https://img.shields.io/nuget/v/FstSharp.svg)](https://www.nuget.org/packages/FstSharp)
[![NuGet downloads](https://img.shields.io/nuget/dt/FstSharp.svg)](https://www.nuget.org/packages/FstSharp)
[![.NET 10 | 11](https://img.shields.io/badge/.NET-10%20%7C%2011-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

![FstSharp overview: 1,000,000 keys in 16.5 MB, shared prefixes and suffixes, zero-allocation lookups](docs/assets/presentation.gif)

FstSharp is a finite state transducer (FST) library for .NET. It stores a large, sorted, read-only set of byte-string keys, or a map from those keys to `ulong` values, in a compact file that you query in place: exact lookups, ordered scans, prefix and range queries, fuzzy (Levenshtein) and regex search, and streaming set operations.

It has no dependencies, is Native AOT and trimming compatible, and allocates nothing on the read path.

## Contents

- [What an FST is](#what-an-fst-is)
- [Problems it solves](#problems-it-solves)
- [Why this library exists](#why-this-library-exists)
- [When to use it, and when not to](#when-to-use-it-and-when-not-to)
- [Features](#features)
- [Install](#install)
- [Quick start](#quick-start)
- [Lifetime and threading](#lifetime-and-threading)
- [Limitations](#limitations)
- [Performance](#performance)
- [Roadmap](#roadmap)
- [Building from source](#building-from-source)
- [Releasing](#releasing)
- [License and acknowledgements](#license-and-acknowledgements)

## What an FST is

Think of a dictionary drawn as a maze of letters. To look up `cats`, you walk `c`, `a`, `t`, `s`. If the walk ends on an accepting state, the key exists, and the values collected along the way add up to the key's value.

A trie shares common **prefixes** (`cat`, `cats`, `catch` share `cat`). An FST also shares common **suffixes** (`walking`, `talking`, `singing` share `ing`), so it is a minimal automaton rather than a tree. For many real key sets that makes it much smaller than the keys themselves, while still answering every ordered question a sorted array can.

The FST is built once from sorted keys and is then immutable. The file is the data structure: opening it does not deserialize anything.

## Problems it solves

| Problem | How FstSharp handles it |
|---|---|
| Millions of string keys use too much heap and put pressure on the GC | The FST is a compact byte file. Memory-mapped, it lives outside the managed heap, so the GC never scans it, and the OS pages it in on demand. |
| Loading a large lookup table at startup is slow | `OpenFile` checks the header and footer and returns. Opening a 10 KB file and a 10 GB file costs the same. |
| A hash table cannot answer "all keys starting with `/api/v2/`" or "all keys between `a` and `f`" | Keys are stored in byte order, so prefix, range and seek queries are native. |
| Autocomplete, spell-check and "did you mean" need fuzzy matching over a large vocabulary | `LevenshteinAutomaton` and `RegexAutomaton` walk the FST and prune whole subtrees that cannot match. Custom automata plug in through `IAutomaton<TState>`. |
| Intersecting or merging large key sets means loading them all into memory | `FstOp` streams union, intersection, difference and symmetric difference over any number of inputs, in key order, with no allocations per key. |
| A corrupted index file crashes the process or returns garbage | Every read is bounds-checked against the file. Damage throws `InvalidDataException`, and `Verify()` checks a CRC32C of the whole file. |

Typical data: search-engine term dictionaries, autocomplete vocabularies, URL or path sets, product or geo catalogs, blocklists and allowlists, routing tables, and any other large key set that is rebuilt in batches and read many times.

## Why this library exists

FSTs are a proven structure. [Lucene](https://lucene.apache.org/) uses them for its term dictionary, Elasticsearch and OpenSearch suggesters are built on them, and the Rust crate [BurntSushi/fst](https://github.com/BurntSushi/fst) by Andrew Gallant made a standalone, memory-mappable FST library popular outside search engines.

.NET did not have an equivalent. The FST in Lucene.NET is part of Lucene's codec code: it follows Lucene's design and release cycle and is not built around `Span<T>`, memory-mapped files or Native AOT. Using it on its own means taking on Lucene.NET.

FstSharp fills that gap with a library written for current .NET:

- `ReadOnlySpan<byte>` keys, `u8` literals and zero-allocation cursors (`ref struct`).
- Automata as generic struct parameters, so the JIT specializes and inlines the search loop.
- SIMD transition search with `Vector128` and `Vector256`.
- 64-bit offsets, so files larger than 2 GB work.
- No reflection or runtime code generation, so trimming and Native AOT publish with zero warnings.

It is not a line-by-line port. The overall design and the common-input table are adapted from BurntSushi/fst. The file format is FstSharp's own (magic, version and a CRC32C footer), so it does not read files written by the Rust crate, and vice versa.

## When to use it, and when not to

**Use FstSharp when:**

- You have a large key set (hundreds of thousands to billions of keys) and heap size, GC pauses or startup time matter.
- You need ordered queries over the keys: prefix, range, seek, or full ordered iteration.
- You need fuzzy or pattern search over the keys.
- You need set operations over large key sets without materializing them.
- The data is built in batches and read many times, and can be shipped as a file.

**Use something else when:**

| Situation | Better choice | Why |
|---|---|---|
| Exact lookups are all you need and the data fits comfortably in memory | `Dictionary<,>` or `FrozenDictionary<,>` | 6 to 10 times faster per lookup (see [Performance](#performance)). |
| The data changes often | `Dictionary<,>`, `SortedDictionary<,>`, or a database | An FST is immutable. Any change means rebuilding it. |
| You have a few thousand keys | A `Dictionary` or a sorted array | The size advantage is irrelevant at that scale, and a sorted array scans prefixes faster. |
| Values are records, strings or other rich data | A database or key-value store, or an FST that maps keys to row ids | Values are `ulong` only. |
| Keys arrive unsorted and you cannot sort them | A hash table or B-tree | The builder requires keys in ascending byte order. |
| You need full regex syntax or full-text search | `System.Text.RegularExpressions`, Lucene.NET | The regex automaton supports a subset, and FstSharp is not a search engine. |

## Features

- **Compact storage:** a minimal (or near-minimal) acyclic FST built in one pass from sorted keys.
- **Constant-time open:** `OpenFile` memory-maps the file and only checks the header and footer. There is no deserialization step.
- **No size limit:** all offsets are 64-bit.
- **Zero-allocation reads:** lookups and streaming cursors allocate nothing per call or per key.
- **SIMD lookup:** nodes with 16 or more transitions are searched with `Vector128`/`Vector256`, with a scalar fallback.
- **Ordered queries:** full scan, seek, half-open range, prefix, and custom automata through `IAutomaton<TState>`.
- **Fuzzy and regex search:** Levenshtein distance in Unicode characters, and a regex subset (character classes, `*`, `+`, `?`, `|`).
- **Set operations:** streaming union, intersection, difference and symmetric difference over any number of maps and sets.
- **Thread-safe reads:** one instance can be read from any number of threads without locks.
- **Corruption-safe:** a damaged file throws `InvalidDataException`, never an out-of-range read. `Verify()` checks the CRC32C of the whole file.
- **No dependencies, AOT-compatible:** trimming and Native AOT publish with zero warnings, checked in CI on Linux, Windows and macOS.

## Install

```bash
dotnet add package FstSharp
```

Requires .NET 10 or .NET 11.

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

Sort the **encoded bytes**, not the strings. `string.CompareOrdinal` sorts UTF-16 code units, which differs from UTF-8 byte order for characters outside the Basic Multilingual Plane. Sorting `byte[]` keys with `a.AsSpan().SequenceCompareTo(b)` is always correct.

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

`FstOp` merges any number of maps and sets in one streaming pass, in ascending key order, without loading any input into memory.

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

`Values` lists `(Index, Value)` for each input that holds the key, in input order; set inputs report 0. Reduce it however you need. Like `Key`, it is valid only until the next `MoveNext()`. To save the result, insert each key into an `FstBuilder`.

### Runnable example

[examples/FstSharp.Examples](examples/FstSharp.Examples) is a console app that walks through every feature above, plus a custom `IAutomaton<TState>`, file round-tripping and error handling:

```bash
dotnet run --project examples/FstSharp.Examples -f net10.0
```

## Lifetime and threading

- An instance from `OpenFile` owns a memory map and must be disposed. Dispose all cursors first, and do not dispose while another thread is still reading.
- The file must not change while it is open. It is opened with read sharing only.
- Lookups and cursor creation are safe from any number of threads. Each cursor belongs to one thread.
- After `Dispose`, every member except `Count` throws `ObjectDisposedException`.

## Limitations

- **Immutable.** There is no insert or delete after `Finish()`. Rebuild, or keep a small `Dictionary` of recent changes and merge it in the next build.
- **Sorted input.** The builder needs keys in ascending byte order. Sorting is your job.
- **`ulong` values only.** Store an id or an offset into another file for richer data.
- **Byte-string keys.** Text is compared as raw UTF-8 bytes. There is no culture-aware or case-insensitive ordering; normalize keys before building if you need it.
- **Cursors are `ref struct`s.** They cannot be stored in fields or cross an `await`. Copy keys out if you need them later.
- **No async API.** Reads are CPU-bound or page faults that cannot be awaited. To use remote storage, copy the file locally (or into memory) first.
- **Regex subset only.** No anchors, backreferences, lookaround or lazy quantifiers.

## Performance

Measured with BenchmarkDotNet ShortRun on an AMD Ryzen 9 9950X with .NET 10.0.15. Full tables, methodology and caveats are in [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

1,000,000 random ASCII keys of 4 to 24 characters:

| | FstMap | Dictionary | FrozenDictionary | sorted `string[]` + BinarySearch |
|---|---:|---:|---:|---:|
| Hit lookup | 54 ns | 6.6 ns | 9.4 ns | 183 ns |
| Miss lookup | 39 ns | 4.9 ns | 5.3 ns | 211 ns |
| Build | 232 ms | 76 ms | 174 ms | - |
| Prefix scan (about 770 matches) | 43 us | - | - | 2.5 us |
| Resident size | 16.5 MB | 93.5 MB | 125.6 MB | 61.0 MB |

The short version:

- **Size is the main win.** 3.7 times smaller than the bare sorted array and 5.7 to 7.6 times smaller than the hash tables, and it can live outside the heap.
- **Exact lookups are 6 to 10 times slower than a hash table.** Still tens of nanoseconds, with no allocations.
- **Against binary search, the FST wins at scale.** It is 3.4 times faster on hits at 1M keys, but 2.2 times slower at 20k keys, where the array fits in cache.
- **Prefix scans are about 17 times slower than walking a sorted array**, because the cursor rebuilds each key. Only these two structures support ordered queries at all.
- **Intersecting a 1,000-key set with a 200,000-key map takes 0.28 ms**, because lagging inputs seek instead of streaming.
- These are random keys, which share few prefixes and suffixes. Real data compresses better. For 370,105 English words the FST is 2.1 MB (5.7 bytes per key), 9 to 21 times smaller than `string[]`, `Dictionary` and `FrozenDictionary`. For 411,247 URLs it is 13.4 MB (32.7 bytes per key), 4 to 6 times smaller. Both are smaller than the raw key bytes.
- **Startup from a file is 360 to 730 times faster.** Opening the FST and answering one lookup takes about 0.1 ms, against 42 ms (words) and 78 ms (URLs) to read the keys and rebuild a `Dictionary`.

In the stress suite, 10,000,000 generated keys (12 to 24 bytes) with `ulong` values produced a 238 MB file. The build took 2.95 s, and a full verified `Stream()` pass took 1.57 s. That is a single run, not a benchmark.

## Roadmap

Implemented: binary format, builder, exact lookup, SIMD transition search, ordered cursors, memory mapping, concurrent reads, corruption checks, Levenshtein and regex automata, streaming set operations with intersection seeking, comparison and real-corpus benchmarks, a 10M-key stress run, and full line coverage of `src/FstSharp` (reported to Codecov). 823 of 826 branches are covered; the other 3 cannot run in tests: the big-endian byte swap in `FstBytes`, and two cleanup branches in `MappedFile` that need the OS to fail while mapping the file.

Planned:

- **Build and scan speed:** current profiles show no single hotspot (about 23 ns per compiled node, about 55 ns per streamed key). Further gains likely need a different registry design rather than local tweaks.
- **1.0:** freeze the binary format and the public API.

## Building from source

Requires the .NET 11 SDK (see `global.json`). Every project targets `net10.0` and `net11.0`; running the tests on both needs the .NET 10 and .NET 11 runtimes. Add `-f net10.0` or `-f net11.0` to use one.

```bash
dotnet build -c Release
dotnet test -c Release --project tests/FstSharp.Tests
dotnet test -c Release --project tests/FstSharp.StressTests   # slow, writes a 3 GiB temp file
dotnet run -c Release -f net11.0 --project benchmarks/FstSharp.Benchmarks
```

The binary format, node encoding and internal design are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Releasing

```bash
./scripts/Release/Release.sh 0.1.0
```

The script checks for a clean tree, builds and tests locally, then creates the `release/<major>.<minor>.x` branch and the `v<version>` tag after confirmation, and pushes both. The tag starts the release workflow, which builds, tests, packs and publishes to nuget.org.

## License and acknowledgements

[MIT](LICENSE). The common-input table and the overall design are adapted from [BurntSushi/fst](https://github.com/BurntSushi/fst) (MIT / Unlicense).
