# FstSharp

## Opening a file

`OpenFile` memory-maps the file read-only in constant time, with no checksum pass. Dispose the instance to release the mapping.

```csharp
using FstMap map = FstMap.OpenFile("words.fst");
if (map.TryGetValue("banana"u8, out ulong value))
{
    Use(value);
}

map.Verify(); // optional full CRC32C check
```

- The file must stay unchanged while it is open. It is opened with read sharing only.
- After `Dispose`, every member except `Count` throws `ObjectDisposedException`. Dispose cursors first, and do not dispose while another thread is reading.
- `FstSet.OpenFile` works the same way. `Open(ReadOnlyMemory<byte>)` reads from memory you already hold.

## Streaming

`FstMap` and `FstSet` stream their keys in ascending byte order through `FstCursor<TAutomaton, TState>`, a `ref struct` that reads the file in place and does not allocate per key.

| Method | Keys |
|---|---|
| `Stream()` | all |
| `StreamFrom(from)` | `[from, infinity)` |
| `StreamRange(from, to)` | `[from, to)`; empty when `to <= from` |
| `StreamPrefix(prefix)` | starting with `prefix`, including `prefix` itself |
| `Search<TAutomaton, TState>(automaton[, from, to])` | accepted by the automaton, optionally within `[from, to)` |

```csharp
FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.StreamPrefix("b"u8);
try
{
    while (cursor.MoveNext())
    {
        Use(cursor.Key, cursor.Value);
    }
}
finally
{
    cursor.Dispose();
}
```

- `Key` aliases an internal buffer and is valid only until the next `MoveNext` or `Dispose`. Copy it to keep it.
- `Dispose` returns pooled buffers. The file must stay unchanged until then.
- The lower bound is a seek, not a scan: it descends straight to `from`.
- Implement `IAutomaton<TState>` as a struct so the traversal is specialized for it. `CanMatch` returning false prunes the whole subtree.
- A corrupt file surfaces as `InvalidDataException` from `MoveNext`.

## Fuzzy search

`LevenshteinAutomaton` matches keys within an edit distance (insert, delete, substitute) of a query, counted in Unicode scalar values. Invalid UTF-8 keys never match.

```csharp
var fuzzy = new LevenshteinAutomaton("banan", 1);
FstCursor<LevenshteinAutomaton, LevenshteinAutomaton.State> cursor = map.Search<LevenshteinAutomaton, LevenshteinAutomaton.State>(fuzzy);
```

Construction builds the DFA eagerly and throws `LevenshteinStateLimitException` above `maxStates` (default 10,000). The instance is immutable and thread-safe.

## Regex search

`RegexAutomaton` matches whole keys against a regular-expression subset (literals, `.`, classes, `*`, `+`, `?`, `|`, groups).

```csharp
var regex = new RegexAutomaton("ch[a-z]+");
FstCursor<RegexAutomaton, RegexAutomaton.State> cursor = map.Search<RegexAutomaton, RegexAutomaton.State>(regex);
```

Unsupported constructs throw `ArgumentException`; more than `maxStates` (default 10,000) DFA states throws `RegexStateLimitException`. The instance is immutable and thread-safe.

## Set operations

`FstOp.Union`, `Intersection`, `Difference` (first input minus all others) and `SymmetricDifference` (keys in an odd number of inputs) merge any mix of `FstMap` and `FstSet` inputs in one streaming pass.

```csharp
using FstOpCursor op = FstOp.Intersection(mapA, setB);
while (op.MoveNext())
{
    Use(op.Key, op.Values); // Values: (Index, Value) per input holding Key; sets report 0
}
```

- `Key` and `Values` are valid only until the next `MoveNext` or `Dispose`.
- Inputs must stay open until the cursor is disposed. A disposed input throws `ObjectDisposedException` from `MoveNext`.
- Iteration does not allocate.
