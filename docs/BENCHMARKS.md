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
| TryGetValueHit | 65.7 ns | 32.4 ns | 20.2 ns | 0 |
| TryGetValueMiss | 22.7 ns | 25.7 ns | 2.26 ns | 0 |
| StreamDrain | 2.15 ms | 1.08 ms | 0.17 ms | 0 |

Before is the ShortRun after the `Pack = 1` transition change. After adds four read-path changes: the slim lookup step with masked 8-byte reads, caching the decoded node in each cursor frame, reusing a frame for its last child, and packing `Node` to 40 bytes. StreamDrain went 2.15 → 1.28 → 1.14 → 1.03–1.08 ms across those steps. The hit error in this run is wide; earlier runs of the same code gave 29.5 to 30.3 ns. A OneTransNext fast path in the lookup loop was measured and rejected: hits got 9% faster at 20k, but misses got 35 to 44% slower. The first `FstBytes` measurement (15 iterations) was 72.0 ns / 23.6 ns / 2.25 ms.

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
| Hit | 20,000 | 39.6 ns | 5.0 ns | 4.1 ns | 18.1 ns |
| Miss | 20,000 | 24.6 ns | 3.7 ns | 3.0 ns | 19.9 ns |
| Build | 20,000 | 5.22 ms | 0.35 ms | 1.43 ms | - |
| Prefix | 20,000 | 0.81 us | - | - | 0.05 us |
| Hit | 1,000,000 | 54.0 ns | 6.6 ns | 9.4 ns | 183.3 ns |
| Miss | 1,000,000 | 39.0 ns | 4.9 ns | 5.3 ns | 211.0 ns |
| Build | 1,000,000 | 232 ms | 76 ms | 174 ms | - |
| Prefix | 1,000,000 | 43.0 us | - | - | 2.5 us |

The FstMap column was re-measured after the lookup, cursor and builder-registry changes. Hits vary between 34 and 40 ns (20k) and 51 and 54 ns (1M) across runs of the same code. The earlier run was 90.2 ns / 30.0 ns / 9.02 ms / 1.48 us at 20k and 110.9 ns / 52.3 ns / 273 ms / 73.5 us at 1M. The baseline columns come from that earlier run on the same machine.

Lookups and prefix scans allocate nothing for any structure. Build allocations: FST 1.7 MB / 11.5 MB (20k / 1M), Dictionary 0.6 MB / 32.6 MB, FrozenDictionary 1.9 MB / 101 MB. The 3-iteration runs have errors of up to 3x the standard deviation, and up to 160% for the 1M FST miss, so read these as rough ratios.

Resident size, from the FST file length and the `GC.GetTotalMemory(true)` delta while building each baseline. The string-based sizes include the key strings.

| Keys | FST file | string[] | Dictionary | FrozenDictionary |
|---:|---:|---:|---:|---:|
| 20,000 | 0.35 MB | 1.22 MB | 1.81 MB | 2.71 MB |
| 1,000,000 | 16.5 MB | 61.0 MB | 93.5 MB | 125.6 MB |

The registry's multiply-high row mapping deduplicates slightly differently from the old `%`: the 1M file grew from 16,433,755 to 16,487,309 B (+0.33%) and the 20k file from 348,074 to 348,228 B (+0.04%), in exchange for builds about 13% faster.

Takeaways:

- The hash tables look up keys 6 to 10 times faster than the FST. The FST is not a hash-table replacement for speed.
- The FST is 3.7 times smaller than the bare sorted `string[]` and 5.7 to 7.6 times smaller than the hash tables. It is also a file that opens in O(1) and can be memory-mapped, so it costs no heap.
- `BinarySearch` slows with size as cache misses grow. At 20k it is still 2.2 times faster than the FST on hits; at 1M the FST beats it by 3.4x on hits and 5.4x on misses.
- Prefix scans walk a sorted array about 17 times faster than the FST cursor rebuilds keys, but the array has to stay on the heap. Only the FST and the array support ordered queries at all.
- FST build at 20k keys is dominated by the fixed cost of the 10,000-row node registry. At 1M it is 1.3 times slower than `ToFrozenDictionary`.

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
| Construct | 1 | 8.22 us | 6.37 us | 14,992 B |
| Search | 1 | 11.57 us | 15.92 us | 0 |
| Construct | 2 | 25.64 us | 3.04 us | 34,128 B |
| Search | 2 | 113.51 us | 20.57 us | 0 |

Search was 13.22 / 138.45 us before the cursor changes (frame node cache, frame reuse, packed `Node`).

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
| Construct | `(foo\|bar\|baz)[0-9]+` | 3,128.9 ns | 2,905.8 ns | 13,992 B |
| Construct | `[a-z]*ing` | 2,091.8 ns | 1,299.7 ns | 7,776 B |
| Search | `(foo\|bar\|baz)[0-9]+` | 361.3 ns | 7.8 ns | 0 |
| Search | `[a-z]*ing` | 658,116.2 ns | 54,758.0 ns | 0 |
| Search | `.*` | 799,496.2 ns | 69,901.8 ns | 0 |

`.*` accepts every key, so its search is the full traversal. Search allocates nothing. The two full-traversal searches were 1.23 / 1.18 ms before the cursor changes. Construction is unchanged, within its wide error.

## Set operations

`SetOpBenchmarks`: two in-memory maps A and B of 200,000 random keys of 4 to 16 bytes that share 100,221 keys, and a 1,000-key set (500 keys of A, 500 random). Each method drains one `FstOp` cursor and counts the keys.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

| Method | Before seeking | After | Error (after) | Allocated |
|---|---:|---:|---:|---:|
| IntersectSmallLarge (1k ∩ 200k) | 11.98 ms | 0.284 ms | 0.10 ms | 0 |
| IntersectBalanced (200k ∩ 200k) | 42.16 ms | 31.34 ms | 1.95 ms | 0 |
| Union (control) | 43.61 ms | 44.07 ms | 2.82 ms | 0 |

Without seeking, an intersection streams every key of every input. Now a lagging input takes one plain step, then seeks to the largest current key if it is still behind, so small ∩ large is 42x faster. Seeks rent from `ArrayPool`, so the steady state still allocates nothing.
