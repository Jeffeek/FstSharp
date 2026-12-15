# FstSharp Architecture

## Binary format v1

This section is the complete specification: a reader written from it alone reads every FstSharp file. All integers are little-endian. N is the file length; offsets are from the start of the file.

### Stability

- Format v1 is frozen from 1.0. Any change to the layout bumps the header `version`, and readers keep reading v1 files.
- Readers reject every version other than the ones they know, and every unknown flag bit, so an old reader never misreads a newer file.
- `tests/FstSharp.Tests/Golden/` holds a v1 map and a v1 set. The tests read both back and check that the builder reproduces them byte for byte with `registryRows: 0`. Do not regenerate them; a new version gets its own files next to them.
- Only exact minimization (`registryRows: 0`) is locked. The default bounded registry may produce different, equally valid, bytes in a later release.

### File layout

| Region | Offset | Size |
|---|---|---|
| Header | 0 | 8 |
| Body (nodes) | 8 | N - 28 |
| Footer | N - 20 | 20 |

Minimum file size is 28 (empty body).

### Header

| Offset | Field | Type | Value |
|---|---|---|---|
| 0 | magic | 4 bytes | ASCII `FSTS` |
| 4 | version | u16 | 1 |
| 6 | flags | u16 | bit0 = HasOutputs (map); all other bits must be 0 |

### Footer

| Offset | Field | Type | Value |
|---|---|---|---|
| N - 20 | keyCount | u64 | number of keys |
| N - 12 | rootAddr | u64 | 0 (EMPTY) or in [8, N - 20) |
| N - 4 | crc32c | u32 | CRC32C over bytes [0, N - 4) |

`keyCount` is informational: readers report it but do not check it against the body. A file with no keys has a non-final AnyTrans root with no transitions. A file whose only key is the empty key, with value 0, has rootAddr 0.

CRC32C is Castagnoli, init 0xFFFFFFFF, final xor 0xFFFFFFFF, unmasked (check value of `123456789` is 0xE3069283). The writer computes it over [0, N - 4); it is checked only by an explicit `Verify()`. Opening a file is O(1).

### Addresses

- Address 0 is EMPTY: an implicit final node with no transitions and final output 0. It occupies no bytes; the header guarantees no real node lives there.
- A node's address is the offset of its LAST byte (the state byte). Nodes are decoded backward from it.
- Children are always written before parents, so every target address is < the node's start offset.

### Common inputs

A 256-entry rank table orders bytes by frequency. A byte's index is rank + 1 if rank < 63, else 0. Indices 1..63 live in the low 6 bits of the state byte. Index 0 means the raw input byte is stored explicitly in the byte just below the state byte (`[input?]` below).

A reader needs only the 63 common bytes. Index i (1..63) stands for this byte:

| Indices | Bytes (hex) | As ASCII |
|---|---|---|
| 1-16 | 74 65 2F 6F 61 73 72 69 70 63 6E 77 2E 68 6C 6D | `t e / o a s r i p c n w . h l m` |
| 17-32 | 2D 64 75 30 31 32 67 3D 3A 62 66 33 79 35 26 5F | `- d u 0 1 2 g = : b f 3 y 5 & _` |
| 33-48 | 34 76 39 36 37 38 6B 25 3F 78 43 44 41 53 46 49 | `4 v 9 6 7 8 k % ? x C D A S F I` |
| 49-63 | 42 45 6A 50 54 7A 52 4E 4D 2B 4C 4F 71 48 47 | `B E j P T z R N M + L O q H G` |

The full table is `CommonInputs.Bytes` in `src/FstSharp/Encoding/CommonInputs.cs`. A reader accepts index 0 with an explicit byte for any input, including a common one.

### Pack byte

| Bits | Name | Meaning |
|---|---|---|
| 7..4 | tsize | delta width in bytes, 0..8 |
| 3..0 | osize | output width in bytes, 0..8 |

- osize 0: no outputs are stored; all outputs are 0. A set file (HasOutputs = 0) uses osize 0 everywhere.
- tsize 0 is legal only in OneTrans and means the target is EMPTY. AnyTrans needs tsize 1..8.
- Packed integers are unsigned, little-endian, `width` bytes long; width 0 is the value 0.

### Deltas

Stored delta = nodeAddr - targetAddr. Delta 0 means the target is EMPTY.

### Node layouts

Fields are listed LOW -> HIGH address; the state byte is always last.

| Kind | State byte | Fields |
|---|---|---|
| OneTransNext | `0b11iiiiii` | [input?] [state] |
| OneTrans | `0b10iiiiii` | [output: osize] [delta: tsize] [pack] [input?] [state] |
| AnyTrans | `0b0Fcccccc` | [finalOutput: osize] [outputs: n * osize] [deltas: n * tsize] [inputs: n] [pack] [count?] [state] |

- OneTransNext: never final, output 0, one transition whose target is the node immediately preceding it (targetAddr = nodeStart - 1).
- OneTrans: never final, one transition.
- AnyTrans: used for final nodes, n == 0, or n >= 2. F = final. finalOutput is present iff F and osize > 0. Outputs, deltas and inputs are in ascending input order; inputs are contiguous.
- AnyTrans count: c = n when n is 1..63. Otherwise c = 0 and a count byte v sits between pack and state, with n = (v == 1 ? 256 : v).

To decode a node, read the state byte at its address, then walk down: the optional input or count byte, the pack byte, then the fields in the order above from high to low. OneTransNext has no pack byte.

### Keys and values

A key is the sequence of transition inputs from the root. It is in the FST when the walk consumes every byte and ends on a final node: EMPTY or an AnyTrans with F set. Its value is the sum of the outputs of the transitions on the path plus that node's final output. Sums never overflow, because the builder only splits each value across its path. A missing transition means the key is absent.

### Writer choices

Readers accept any file that follows the rules above. To produce the same bytes as FstSharp, a writer also:

- writes children before parents, in the order the incremental builder finishes them;
- uses the common index whenever the byte has one;
- uses OneTransNext for a non-final node with one transition whose output is 0 and whose target is the node written just before it, OneTrans for any other non-final single transition, and AnyTrans otherwise;
- picks the smallest osize that fits every output (and the final output) of the node, and the smallest tsize that fits every delta;
- writes EMPTY (address 0) for a final node with no transitions and final output 0, instead of writing a node.

### Transition lookup (AnyTrans)

The inputs field is contiguous and ascending. The threshold T is 16 (`VectorThreshold` in `Node.cs`).

| n | Strategy |
|---|---|
| < 16 (or no `Vector128` acceleration) | linear scan with early exit |
| >= 16 | `Vector128<byte>` compares |
| >= 32 and `Vector256.IsHardwareAccelerated` | `Vector256<byte>` compares |

Each step compares a vector against the broadcast input, takes `ExtractMostSignificantBits` and resolves the first hit with `BitOperations.TrailingZeroCount`. The tail uses an overlapping last-vector load that ends exactly at inputsStart + n. Loads never leave [inputsStart, inputsStart + n).

Why: measured on a Ryzen 9 9950X, the scalar scan ties the vector code at n = 8 and loses from n = 16 (2.3 ns vs 0.5 ns). `MemoryExtensions.IndexOf` is faster than scalar from n = 16 but the hand-written vector code beats it by 19% to 54% at every n >= 16, so the vector code ships. Numbers are in BENCHMARKS.md.

### Exact lookup

`Node.TryLookup` doesn't build a `Node` per key byte. A static `Step` decodes only what that step needs: the input, and for a match its output and target. A middle node never reads its final output. The validation is the same as the `Node` constructor's, in the same order, so corrupt files throw the same exceptions. The final node is decoded once at the end, and `FinalOutput(file)` is read only on demand.

Packed integers are read with `PackedUInt.ReadUnchecked`: one unaligned 8-byte load and a branch-free mask (two half shifts, so width 0 and width 8 need no special case). This is in range because of an invariant documented in `Node.cs`. Node addresses lie in [HeaderSize, N - FooterSize): the root through `FstLayout.Parse`, targets through `ResolveTarget` and the OneTransNext guard. `Down` keeps every field offset in [HeaderSize, address]. So single-byte reads stay in range, and an 8-byte load at any field offset ends before the 20-byte footer does. `FstBytes.At`, `ReadUInt64Unchecked` and `SliceUnchecked` assert this in Debug builds and skip the check in Release.

### Corruption contract

All of the following throw `InvalidDataException`; readers never perform an out-of-range read:

- file shorter than 28 bytes;
- bad magic, version != 1, or any unknown flag bit;
- rootAddr not 0 and not in [8, N - 20);
- any node field reaching below offset 8 (into the header);
- a pack width above 8, or tsize 0 in AnyTrans;
- a OneTransNext with no node below it;
- any transition target >= the node's start offset.

The full CRC check runs only in an explicit `Verify()`.

## Data access

- All readers take `FstBytes`, a `ref struct` view with a `ulong` length. `Slice` checks `offset <= Length && (ulong)length <= Length - offset`, so the check itself cannot overflow, and the throw helper is `[DoesNotReturn]` and `NoInlining`. Files of any size are addressable. `Node` alone uses the unchecked readers, and only on offsets it has validated (see Exact lookup).
- `Open(ReadOnlyMemory<byte>)` builds the view from `Memory.Span` on every call. Nothing is pinned, and the caller keeps the memory alive and unchanged.
- `OpenFile(path)` opens the file with `FileShare.Read` and maps it read-only. It acquires the view pointer once and keeps it until `Dispose`. Opening does no checksum pass.
- Disposal: `Dispose` is idempotent and releases the pointer, the view and the file, so the file can be deleted right after. Every member except `Count` then throws `ObjectDisposedException`. Dispose all cursors first.
- Concurrency: after open nothing mutable is shared on the read path, so any number of threads may call lookups and create cursors on one instance without locks. Each `FstCursor` owns pooled buffers and a stack and is single-threaded; give every thread its own. `Dispose` must not race any read.
- Limitation: reads do not ref-count the handle, so disposing while another thread reads is undefined. Add `SafeHandle` AddRef/Release around reads if that case must be supported.
- Relocation: node targets are stored as deltas relative to the node, so a body moved by any offset stays valid once `rootAddr` is shifted and the CRC is recomputed. The tests use this to put the body past 3 GiB.

## Streaming

Internal design of `FstCursor<TAutomaton, TState>`; the user-facing API is in the [package README](../src/FstSharp/README.md#streaming). The type is not named `FstStream` because CA1711 rejects type names ending in `Stream`.

- Order: an explicit DFS stack of frames (node address, decoded node, output sum, automaton state, next transition index). The node is decoded on a frame's first visit and cached there, so returning to the frame after a child costs no decoding. `Node` is a plain `readonly struct` and holds no file view, which is what lets it live in the pooled frame array. Its readers take the `FstBytes` as a parameter. It is packed to 40 bytes: the single-transition kinds keep output and target in the same two slots where AnyTrans keeps its inputs offset and address, and the deltas and outputs offsets are derived from the inputs offset. A frame that takes its last transition has nothing left to visit, so the child reuses that frame's slot instead of pushing a new one. Each frame therefore stores its key length, which can exceed the stack depth. That's safe for the key buffer, because deeper frames only write at or past their own length. A node's final key is emitted before its transitions, and transitions are visited in ascending input order, so keys come out in ascending byte order with the empty key first.
- Seek: each frame carries `LowerTight` (the path so far equals the `from` prefix) and `UpperTight` (it equals the `to` prefix). A lower-tight frame starts at `Node.LowerBound(from[depth])`, a binary search over the inputs, and does not emit its own final key while `from` is longer than the path. Only the frame on the exact `from` byte stays tight, so a seek touches one node per byte of `from`.
- End bound: in an upper-tight frame, an input above `to[depth]`, or equal to the last byte of `to`, means every remaining key is >= `to`, so the cursor clears its stack and stops instead of scanning on.
- Prefix: `StreamPrefix(p)` is `[p, successor(p))`. The successor drops trailing `0xFF` bytes and increments the last remaining byte; an empty or all-`0xFF` prefix has no successor and becomes `StreamFrom(p)`.
- Automata: `TAutomaton` and `TState` are struct-constrained generics, so the JIT specializes the loop and devirtualizes and inlines `Accept`/`CanMatch`/`IsMatch`; `AlwaysMatch` costs nothing. `CanMatch == false` skips the whole subtree.
- Split: `FstCursor` is a thin `ref struct` wrapper around the file view and an internal `CursorState`, a plain struct that takes the file on each `MoveNext`. That lets set operations keep many traversals in one pooled array.
- Ownership: the cursor is a `ref struct`, so it cannot escape the stack or outlive the file span. The key buffer, frame stack and copied bounds are rented from `ArrayPool` and doubled on demand; `Dispose` returns them and resets the cursor. `Key` aliases the pooled key buffer, so it is only valid until the next `MoveNext`/`Dispose`.
- Corruption: node decoding throws `InvalidDataException`, and every decoded target lies strictly below its node's start, so a path takes at most one step per file byte and a cyclic or bogus file cannot loop forever.

## Set operations

`FstOp` returns an `FstOpCursor`, a k-way merge of one full-stream `CursorState` per input.

- Inputs: `FstSource` wraps an `FstMap` or `FstSet` (implicit conversions). The cursor stores the sources and calls `Bytes()` on every step, so a disposed input throws `ObjectDisposedException` instead of reading unmapped memory. All inputs are validated before anything is rented.
- Step: a linear scan finds the smallest current key, then collects every input on that key into `Values` in input order. Only those inputs advance afterwards. O(inputs) per key, which is fine for a handful of inputs; a binary heap would be the upgrade.
- Filters: union keeps every key; intersection needs all inputs and stops once any input is exhausted; difference needs only input 0 and stops once input 0 is exhausted; symmetric difference needs an odd hit count, as in BurntSushi/fst.
- Output combinators: none are built in. `Values` exposes each input's value, and the caller reduces it.
- Intersection seek: before the min scan, every input below the largest current key takes one plain step, which is cheap when it lags by a key or two. If it is still behind, it restarts as a `StreamFrom(max key)` traversal. A small input intersected with a large one then skips the large one's gaps instead of streaming them.
- Not included: per-input ranges or automata.

### Builder and registry

- Daciuk-style incremental construction with a stack of unfinished nodes for the current key prefix.
- Outputs are `ulong`. A shared prefix keeps the min of the outputs along it; the remainder is pushed down to later transitions or the final output.
- Keys must be strictly ascending; an out-of-order or duplicate key throws `ArgumentException`.
- NodeRegistry: 10_000 rows x 2 cells with per-row LRU. Hash is FNV-1a over u64 words: final, finalOutput, then input, output and target for each transition. `FstBuilder.Compile` computes the hash once and passes it to both `TryGet` and, on a miss, `Add`. A cell stores a single transition inline. Only nodes with several transitions use the cell's `Trans` array, which is reused and grown on demand. That avoids one array per cell and about 1.2 MB of allocations in a 20k build. Rows are chosen by multiply-high (`Math.BigMul(hash, rows)`) instead of a 64-bit `%`. That made builds about 13% faster, and it deduplicates slightly differently: the 1M benchmark file is 0.33% larger.
- A bounded registry yields a near-minimal FST; rows = 0 means exact minimization.

### Attribution

The COMMON_INPUTS / COMMON_INPUTS_INV tables come from [BurntSushi/fst](https://github.com/BurntSushi/fst) `src/raw/common_inputs.rs` (MIT).

## Levenshtein automaton

`LevenshteinAutomaton(query, distance, maxStates)` matches keys whose whole UTF-8 decoding is within `distance` classic edits (insert, delete, substitute; no transposition) of `query`, counted in Unicode scalar values. Keys that are not valid UTF-8 never match.

- Construction: the codepoint DFA is built eagerly. A state is one row of the edit-distance DP matrix with every cell capped at `distance + 1`. Rows are interned in a `Dictionary` keyed by row content, so equal rows share one state. The all-capped row is the single dead state 0 and the capped start row `[0, 1, ..., n]` is state 1. States are expanded breadth-first by index.
- Final: last cell <= `distance`. Dead: every cell > `distance`, so `CanMatch` is false and the cursor prunes the subtree.
- State cap: more than `maxStates` (default 10,000) states throws `LevenshteinStateLimitException`. A 20-char query needs 81 / 299 / 1,097 states at distance 1 / 2 / 3.
- Classes: every codepoint outside the query behaves the same, so the alphabet is the sorted distinct query codepoints plus one "other" class. Transitions are a flat `int[]` indexed `state * classCount + class`; `Array.BinarySearch` maps a codepoint to its class, and a miss means "other".
- Bytes: the cursor feeds bytes, so `State` carries the DFA state, a partial codepoint and the number of pending continuation bytes. Lead bytes 0x80-0xC1 and 0xF5-0xFF, a non-continuation byte inside a sequence, overlongs, surrogates and values above 0x10FFFF go to `default(State)`, which is dead. `IsMatch` also requires no pending bytes, so truncated keys fail.
- Sharing: the tables are immutable and reads allocate nothing, so one instance serves any number of threads.
- Why not Schulz-Mihov: the parametric DFA skips per-query construction but needs large precomputed tables per distance and extra work for Unicode. As in BurntSushi/fst, eager per-query construction is simpler and fast enough for practical distances (see [BENCHMARKS.md](BENCHMARKS.md#levenshtein)).

## Regex automaton

`RegexAutomaton(pattern, maxStates)` matches whole keys: the pattern is implicitly anchored, so a key must match all of it. Matching works on Unicode scalar values, and keys that are not valid UTF-8 never match.

- Syntax: literals; `.` (any scalar value, including line feed); `*`, `+`, `?`; `|`; groups `(...)` and `(?:...)`; classes `[abc]`, codepoint ranges `[a-z]` and negation `[^...]`; escapes `\\ \. \* \+ \? \| \( \) \[ \] \{ \} \^ \$ \- \n \t \r`. `\d`, `\w` and `\s` are ASCII-only (`[0-9]`, `[A-Za-z0-9_]`, `[ \t\n\r\f\v]`), unlike .NET, where they are Unicode-aware. Anchors, counted repetition, backreferences, lookaround, lazy quantifiers, inline flags, named groups, `\b` and `\p{..}` throw `ArgumentException` naming the construct and its position.
- Pipeline: the parser builds a small AST. The AST compiles to a Thompson NFA whose edges are codepoint ranges. Each range is split at the UTF-8 length boundaries (U+007F, U+07FF, U+FFFF) and the surrogate gap, then encoded as byte-sequence ranges. The byte NFA therefore never accepts overlongs, surrogates or values above U+10FFFF.
- Subset construction: the byte DFA is built eagerly from epsilon closures. Bytes that every transition treats alike share a class. A 256-entry map gives each byte its class, and transitions are a flat `int[]` indexed `state * classCount + class`. State 0 is the shared dead state and state 1 is the start state.
- State cap: more than `maxStates` (default 10,000) DFA states throws `RegexStateLimitException`, which exposes `Limit`.
- Why eager: construction is paid once per pattern. The tables are then immutable, so reads allocate nothing and one instance serves any number of threads. A lazily built DFA would need locking or per-thread copies.
- Pruning: a dead state makes `CanMatch` false, so the cursor skips the whole subtree below it.
