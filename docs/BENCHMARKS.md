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
IterationCount=15 LaunchCount=1 WarmupCount=5
```

| Method | Mean | Error | Allocated |
|---|---:|---:|---:|
| TryGetValueHit | 71.98 ns | 2.78 ns | 0 |
| TryGetValueMiss | 23.58 ns | 0.79 ns | 0 |
| StreamDrain | 2.25 ms | 0.09 ms | 0 |

These were measured after the `FstBytes` refactor. There is no earlier baseline for them.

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
