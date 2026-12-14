# FstSharp Benchmarks

## Transition lookup (AnyTrans)

`TransitionLookupBenchmarks`, mean ns per lookup over random ascending inputs, half hits at random positions and half misses.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| n | S scalar | B `IndexOf` | V vector |
|---:|---:|---:|---:|
| 4 | 0.76 | 1.13 | 0.78 |
| 8 | 1.35 | 1.36 | 1.36 |
| 16 | 2.32 | 1.10 | 0.50 |
| 32 | 4.52 | 1.08 | 0.49 |
| 64 | 9.63 | 1.06 | 0.73 |
| 128 | 21.52 | 1.34 | 0.88 |
| 256 | 31.77 | 1.34 | 1.08 |

The n = 16 row is a re-run with 15 iterations and 5 warmups because the 3-iteration run had an error larger than the mean. All rows allocate nothing.

Shipped: S below 16, V from 16 (`Vector256` from 32).

## Map lookup and streaming

`LookupBenchmarks`, an in-memory `FstMap` of 20,000 random keys of 4 to 16 bytes. Hit and miss are the mean per lookup over 1,024 probes; StreamDrain is one full `Stream()` pass.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| Method | Before | After | Error (after) | Allocated |
|---|---:|---:|---:|---:|
| TryGetValueHit | 65.7 ns | 30.3 ns | 1.25 ns | 0 |
| TryGetValueMiss | 22.7 ns | 24.2 ns | 2.81 ns | 0 |
| StreamDrain | 2.15 ms | 1.28 ms | 0.19 ms | 0 |

Before is the ShortRun after the `Pack = 1` transition change. After adds two read-path changes: the slim lookup step with masked 8-byte reads, and caching the decoded node in each cursor frame. The miss change is within the error. The first `FstBytes` measurement (15 iterations) was 72.0 ns / 23.6 ns / 2.25 ms.

## Comparison with Dictionary, FrozenDictionary and Array.BinarySearch

`ComparisonBenchmarks`: random tokens over `[a-z0-9]`, 4 to 24 characters, with `ulong` values. Baselines use `string` keys with `StringComparer.Ordinal`. `BinarySearch` runs over a sorted `string[]`, where ordinal order equals byte order for ASCII. FST probes are pre-encoded UTF-8, so encoding cost is excluded on both sides. Hit and miss are the mean per lookup over 1,024 probes. Build inserts the sorted keys; the FST writes to `Stream.Null`. Prefix is the mean per 2-character prefix over 64 prefixes, counting the matches (about 15 per prefix at 20k, about 770 at 1M).

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| Operation | Keys | FstMap | Dictionary | FrozenDictionary | BinarySearch |
|---|---:|---:|---:|---:|---:|
| Hit | 20,000 | 37.7 ns | 5.0 ns | 4.1 ns | 18.1 ns |
| Miss | 20,000 | 24.2 ns | 3.7 ns | 3.0 ns | 19.9 ns |
| Build | 20,000 | 6.01 ms | 0.35 ms | 1.43 ms | - |
| Prefix | 20,000 | 1.07 us | - | - | 0.05 us |
| Hit | 1,000,000 | 51.7 ns | 6.6 ns | 9.4 ns | 183.3 ns |
| Miss | 1,000,000 | 39.1 ns | 4.9 ns | 5.3 ns | 211.0 ns |
| Build | 1,000,000 | 268 ms | 76 ms | 174 ms | - |
| Prefix | 1,000,000 | 54.5 us | - | - | 2.5 us |

The FstMap column was re-measured after the lookup, cursor and builder-registry changes. The 1M build varies between 254 and 268 ms across runs, within the ±42 ms error. The earlier run was 90.2 ns / 30.0 ns / 9.02 ms / 1.48 us at 20k and 110.9 ns / 52.3 ns / 273 ms / 73.5 us at 1M. The baseline columns come from that earlier run on the same machine.

Lookups and prefix scans allocate nothing for any structure. Build allocations: FST 1.7 MB / 11.5 MB (20k / 1M), Dictionary 0.6 MB / 32.6 MB, FrozenDictionary 1.9 MB / 101 MB. The 3-iteration runs have errors of up to 3x the standard deviation, and up to 160% for the 1M FST miss, so read these as rough ratios.

Resident size, from the FST file length and the `GC.GetTotalMemory(true)` delta while building each baseline. The string-based sizes include the key strings.

| Keys | FST file | string[] | Dictionary | FrozenDictionary |
|---:|---:|---:|---:|---:|
| 20,000 | 0.35 MB | 1.22 MB | 1.81 MB | 2.71 MB |
| 1,000,000 | 16.4 MB | 61.0 MB | 93.5 MB | 125.6 MB |

Takeaways:

- The hash tables look up keys 5 to 9 times faster than the FST. The FST is not a hash-table replacement for speed.
- The FST is 3.7 times smaller than the bare sorted `string[]` and 5.7 to 7.6 times smaller than the hash tables. It is also a file that opens in O(1) and can be memory-mapped, so it costs no heap.
- `BinarySearch` slows with size as cache misses grow. At 20k it is still 2 times faster than the FST on hits; at 1M the FST beats it by 3.5x on hits and 5.4x on misses.
- Prefix scans walk a sorted array about 20 times faster than the FST cursor rebuilds keys, but the array has to stay on the heap. Only the FST and the array support ordered queries at all.
- FST build at 20k keys is dominated by the fixed cost of the 10,000-row node registry. At 1M it is 1.5 times slower than `ToFrozenDictionary`.

## Levenshtein

`LevenshteinBenchmarks`: an in-memory `FstMap` of 20,000 random a-z words of 1 to 12 letters, and a 10-letter query taken from the dictionary. Construct builds the DFA. Search drains one `Search` cursor and counts the hits.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| Method | Distance | Mean | Error | Allocated |
|---|---:|---:|---:|---:|
| Construct | 1 | 9.19 us | 2.64 us | 15,032 B |
| Search | 1 | 13.22 us | 0.50 us | 0 |
| Construct | 2 | 27.18 us | 16.90 us | 34,128 B |
| Search | 2 | 138.45 us | 41.30 us | 0 |

Construction allocates only the DFA tables and their working rows. Search allocates nothing.

## Regex

`RegexBenchmarks`: the same 20,000-word a-z dictionary as the Levenshtein benchmark. Construct builds the DFA. Search drains one `Search` cursor and counts the hits.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404
  [Host]   : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  ShortRun : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| Method | Pattern | Mean | Error | Allocated |
|---|---|---:|---:|---:|
| Construct | `(foo\|bar\|baz)[0-9]+` | 2,921.5 ns | 493.4 ns | 13,992 B |
| Construct | `[a-z]*ing` | 1,996.2 ns | 327.2 ns | 7,776 B |
| Search | `(foo\|bar\|baz)[0-9]+` | 382.1 ns | 102.6 ns | 0 |
| Search | `[a-z]*ing` | 1,227,724.3 ns | 458,461.9 ns | 0 |
| Search | `.*` | 1,176,890.1 ns | 391,108.0 ns | 0 |

`.*` accepts every key, so its search is the full traversal. Search allocates nothing.
