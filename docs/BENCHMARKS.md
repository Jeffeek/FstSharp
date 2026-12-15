# FstSharp Benchmarks

This page shows where FstSharp is fast, where it is slow, and how reliable each number is.

## Summary

**Where FstSharp is good:**

| Strength | Evidence |
|---|---|
| Small resident size | 1M random keys: 16.5 MB, against 61.0 MB for a sorted `string[]` and 93.5 to 125.6 MB for the hash tables. 370,105 English words: 2.1 MB, against 19.2 MB and 30.1 to 45.0 MB. |
| No heap cost when memory-mapped | The file is the structure, and opening it does not deserialize anything. |
| Fast startup from a file | 370,105 English words: open plus first lookup takes 0.10 ms, against 40 ms to read the list and rebuild a `Dictionary`. |
| Lookups that scale with key count better than binary search | At 1M keys, hits take 54 ns against 183 ns for `Array.BinarySearch`. |
| Ordered, fuzzy and regex queries with no allocations | Levenshtein distance 1 over 20,000 words: 11.6 us. Distance 2: 114 us. |
| Lopsided set operations | 1,000-key set intersected with a 200,000-key map: 0.28 ms. |
| Zero allocation on every read path | Every lookup, scan, search and set-operation benchmark allocates 0 B. |

**Where FstSharp is slow:**

| Weakness | Evidence |
|---|---|
| Exact lookup against a hash table | 6 to 10 times slower than `Dictionary` and `FrozenDictionary` at both sizes. |
| Exact lookup at small sizes | At 20,000 keys, `Array.BinarySearch` is 2.2 times faster on hits. |
| Prefix scans | About 17 times slower than walking a sorted array, because the cursor rebuilds every key. |
| Build time | 15 times slower than filling a `Dictionary` at 20,000 keys and 3 times slower at 1M. Most of the 20,000-key cost is the fixed 10,000-row node registry. |

If exact lookup speed is all that matters and the data fits in memory, use a hash table.

## Methodology and caveats

All numbers come from one machine:

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26100.6584/24H2/2024Update/HudsonValley)
AMD Ryzen 9 9950X 4.30GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.404, .NET 10.0.15 (10.0.1526.53008), X64 RyuJIT x86-64-v4
Job=ShortRun IterationCount=3 LaunchCount=1 WarmupCount=3
```

Read them with these caveats:

- **ShortRun is noisy.** Three iterations give wide error bars, sometimes larger than the mean, and the same code moves by 10 to 15% between runs. Treat the numbers as rough ratios, not exact timings. The Error column is shown wherever it matters.
- **Random keys are close to the worst case for size.** Random tokens share few prefixes and suffixes, so they compress poorly: 16.5 bytes per key at 1M. An English word list takes 5.7 bytes per key (see [Real corpus](#real-corpus-english-word-list)). URLs and paths have not been measured yet.
- **Everything is in memory and warm.** Memory-mapped files on a cold page cache add page-fault cost that these benchmarks do not include.
- **Encoding is excluded.** FST probes are pre-encoded UTF-8; the baselines use `string` keys. A caller that starts from `string` pays the encoding cost on top.

To run them:

```bash
dotnet run -c Release --project benchmarks/FstSharp.Benchmarks
```

## Comparison with Dictionary, FrozenDictionary and Array.BinarySearch

`ComparisonBenchmarks`: random tokens over `[a-z0-9]`, 4 to 24 characters, with `ulong` values. Baselines use `string` keys with `StringComparer.Ordinal`. `BinarySearch` runs over a sorted `string[]`, where ordinal order equals byte order for ASCII. Hit and miss are the mean per lookup over 1,024 probes. Build inserts the sorted keys; the FST writes to `Stream.Null`. Prefix is the mean per 2-character prefix over 64 prefixes, counting the matches (about 15 per prefix at 20k, about 770 at 1M).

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

FstMap hits vary between 34 and 40 ns (20k) and 51 and 54 ns (1M) across runs of the same code, and the 1M miss has an error of up to 160%. The baseline columns come from an earlier run on the same machine; their code did not change.

Lookups and prefix scans allocate nothing for any structure. Build allocations: FST 1.7 MB / 11.5 MB (20k / 1M), Dictionary 0.6 MB / 32.6 MB, FrozenDictionary 1.9 MB / 101 MB.

Resident size, from the FST file length and the `GC.GetTotalMemory(true)` delta while building each baseline. The string-based sizes include the key strings.

| Keys | FST file | string[] | Dictionary | FrozenDictionary |
|---:|---:|---:|---:|---:|
| 20,000 | 0.35 MB | 1.22 MB | 1.81 MB | 2.71 MB |
| 1,000,000 | 16.5 MB | 61.0 MB | 93.5 MB | 125.6 MB |

What this shows:

- **Size:** the FST is 3.5 to 3.7 times smaller than the bare sorted array and 5.2 to 7.7 times smaller than the hash tables. It is also a file that opens in O(1) and can be memory-mapped, so it costs no heap.
- **Exact lookup:** the hash tables are 6 to 10 times faster. The FST is not a hash-table replacement for speed.
- **Scaling:** `BinarySearch` slows as cache misses grow. At 20k it is 2.2 times faster than the FST on hits; at 1M the FST is 3.4 times faster on hits and 5.4 times faster on misses.
- **Prefix scans:** a sorted array is about 17 times faster, but it has to stay on the heap. The hash tables cannot answer the question at all.
- **Build:** at 20k keys the FST build is dominated by the fixed cost of the 10,000-row node registry. At 1M it is 3 times slower than `Dictionary` and 1.3 times slower than `ToFrozenDictionary`.

## Real corpus: English word list

`CorpusBenchmarks`: the [dwyl/english-words](https://github.com/dwyl/english-words) `words_alpha.txt` list, 370,105 distinct lowercase a-z words (9.4 bytes on average), pinned to commit `20f5cc9` and checked by SHA-256. The list is downloaded to the temp folder on the first run. Values are each word's index in sorted order. Hit is the mean per lookup over 1,024 probes. The load benchmarks start from files on disk: the FST side memory-maps a prebuilt file with `OpenFile` and does one lookup; the baselines read the text file, fill a `Dictionary` (and freeze it for `FrozenDictionary`), and do one lookup. The OS file cache is warm after the first iteration, so neither side pays for disk reads.

Size, from the file lengths and the `GC.GetTotalMemory(true)` delta while building each baseline. The string-based sizes include the key strings.

| | Size | Per key | Against FST |
|---|---:|---:|---:|
| FST file | 2.10 MB | 5.7 B | 1.0x |
| Raw key bytes | 3.49 MB | 9.4 B | 1.7x |
| Text file (CRLF) | 4.23 MB | 11.4 B | 2.0x |
| string[] | 19.2 MB | 51.9 B | 9.2x |
| Dictionary | 30.1 MB | 81.3 B | 14.4x |
| FrozenDictionary | 45.0 MB | 121.5 B | 21.4x |

Time:

| Method | Mean | Error | Allocated |
|---|---:|---:|---:|
| FstHit | 52.8 ns | 15.7 ns | 0 |
| DictionaryHit | 5.3 ns | 1.1 ns | 0 |
| FrozenHit | 6.3 ns | 1.7 ns | 0 |
| FstOpenFirstLookup | 0.10 ms | 0.07 ms | 584 B |
| DictionaryLoadFirstLookup | 40.3 ms | 55.2 ms | 52.6 MB |
| FrozenLoadFirstLookup | 53.7 ms | 32.4 ms | 87.7 MB |

What this shows:

- **Size:** real words compress far better than random tokens, at 5.7 bytes per key against 16.5. The FST, values included, is 60% of the raw key bytes alone and 9 to 21 times smaller than the managed structures.
- **Startup:** opening the file and answering the first lookup is about 400 times faster than rebuilding a `Dictionary` and about 530 times faster than a `FrozenDictionary`, and it allocates 584 B instead of 53 to 88 MB.
- **Exact lookup:** the same picture as with random keys. The hash tables are 8 to 10 times faster.
- The load errors are wide (137% for `Dictionary`). Treat them as "tens of milliseconds" against "about 0.1 ms".

## Map lookup and streaming

`LookupBenchmarks`: an in-memory `FstMap` of 20,000 random keys of 4 to 16 bytes over the full byte range. Hit and miss are the mean per lookup over 1,024 probes; StreamDrain is one full `Stream()` pass.

| Method | Mean | Error | Allocated |
|---|---:|---:|---:|
| TryGetValueHit | 32.4 ns | 20.2 ns | 0 |
| TryGetValueMiss | 25.7 ns | 2.26 ns | 0 |
| StreamDrain | 1.08 ms | 0.17 ms | 0 |

The hit error in this run is wide; other runs of the same code gave 29.5 to 30.3 ns. These keys differ from the comparison benchmark (shorter, full byte range), which is why the hit time is lower than the 39.6 ns above. StreamDrain is about 55 ns per key.

## Levenshtein

`LevenshteinBenchmarks`: an in-memory `FstMap` of 20,000 random a-z words of 1 to 12 letters, and a 10-letter query taken from the dictionary. Construct builds the DFA. Search drains one `Search` cursor and counts the hits.

| Method | Distance | Mean | Error | Allocated |
|---|---:|---:|---:|---:|
| Construct | 1 | 8.22 us | 6.37 us | 14,992 B |
| Search | 1 | 11.57 us | 15.92 us | 0 |
| Construct | 2 | 25.64 us | 3.04 us | 34,128 B |
| Search | 2 | 113.51 us | 20.57 us | 0 |

Construction allocates only the DFA tables and their working rows, and one automaton can be reused across searches and threads. Search allocates nothing. Distance 2 visits far more of the FST than distance 1, so it costs about 10 times more. The distance-1 error is larger than its mean; treat it as "around 10 us".

## Regex

`RegexBenchmarks`: the same 20,000-word a-z dictionary as the Levenshtein benchmark. Construct builds the DFA. Search drains one `Search` cursor and counts the hits.

| Method | Pattern | Mean | Error | Allocated |
|---|---|---:|---:|---:|
| Construct | `(foo\|bar\|baz)[0-9]+` | 3,128.9 ns | 2,905.8 ns | 13,992 B |
| Construct | `[a-z]*ing` | 2,091.8 ns | 1,299.7 ns | 7,776 B |
| Search | `(foo\|bar\|baz)[0-9]+` | 361.3 ns | 7.8 ns | 0 |
| Search | `[a-z]*ing` | 658,116.2 ns | 54,758.0 ns | 0 |
| Search | `.*` | 799,496.2 ns | 69,901.8 ns | 0 |

Search cost depends on how much of the FST the pattern can prune. A pattern with a literal prefix (`foo|bar|baz`) skips almost everything and finishes in 0.36 us. A pattern that starts with `[a-z]*` has to visit nearly every node, so it costs about as much as the full traversal (`.*`, 0.80 ms). Construction errors are wide; treat them as "a few microseconds".

## Set operations

`SetOpBenchmarks`: two in-memory maps A and B of 200,000 random keys of 4 to 16 bytes that share 100,221 keys, and a 1,000-key set (500 keys of A, 500 random). Each method drains one `FstOp` cursor and counts the keys.

| Method | Mean | Error | Allocated |
|---|---:|---:|---:|
| IntersectSmallLarge (1k ∩ 200k) | 0.284 ms | 0.10 ms | 0 |
| IntersectBalanced (200k ∩ 200k) | 31.34 ms | 1.95 ms | 0 |
| Union (200k ∪ 200k) | 44.07 ms | 2.82 ms | 0 |

An intersection lets a lagging input take one plain step, then seek to the largest current key if it is still behind. A small set intersected with a large map therefore skips the large map's gaps instead of streaming them: before seeking, the same benchmark took 11.98 ms. A union has to emit every key of both inputs, so it cannot skip anything; at about 300,000 output keys it costs about 150 ns per key. Seeks rent from `ArrayPool`, so the steady state allocates nothing.

## Internals: transition lookup

`TransitionLookupBenchmarks` measures one internal step: finding an input byte among a node's `n` sorted transitions. Mean ns per lookup over random ascending inputs, half hits at random positions and half misses.

| n | Scalar | `IndexOf` | Vector |
|---:|---:|---:|---:|
| 4 | 0.76 | 1.13 | 0.78 |
| 8 | 1.35 | 1.36 | 1.36 |
| 16 | 2.32 | 1.10 | 0.50 |
| 32 | 4.52 | 1.08 | 0.49 |
| 64 | 9.63 | 1.06 | 0.73 |
| 128 | 21.52 | 1.34 | 0.88 |
| 256 | 31.77 | 1.34 | 1.08 |

The n = 16 row is a re-run with 15 iterations and 5 warmups because the 3-iteration run had an error larger than the mean. All rows allocate nothing. Shipped: scalar below 16 transitions, vector from 16 (`Vector256` from 32).

## Optimization history

The same benchmarks before the read-path and builder work, for context:

| Benchmark | First measurement | Now |
|---|---:|---:|
| `TryGetValue` hit (20k) | 65.7 ns | about 30 ns |
| `TryGetValue` miss (20k) | 22.7 ns | about 25 ns (within noise) |
| StreamDrain (20k) | 2.15 ms | 1.08 ms |
| Comparison prefix scan (1M) | 73.5 us | 43.0 us |
| Regex `.*` | 1.18 ms | 0.80 ms |
| Levenshtein distance 2 | 138 us | 114 us |
| Build (1M) | 273 ms | 232 ms |
| Intersection 1k ∩ 200k | 11.98 ms | 0.28 ms |

The changes: a slim lookup step with masked 8-byte reads, a decoded-node cache in each cursor frame, frame reuse for the last child, `Node` packed to 40 bytes, intersection seeking, and multiply-high row mapping in the builder registry. That last change deduplicates slightly differently from the old `%`: the 1M file grew by 0.33% (16,433,755 to 16,487,309 B) in exchange for builds about 13% faster.

Measured and rejected: a fast path for single-transition nodes in the lookup loop. Hits got 9% faster at 20k, but misses got 35 to 44% slower.
