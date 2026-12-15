using System.Runtime.InteropServices;

namespace FstSharp.Builder;

// Pack = 1 leaves no padding bytes, so Same can compare raw bytes exactly.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct BuilderTransition
{
    public byte Input;
    public ulong Output;
    public ulong Target;
}

internal sealed class NodeRegistry
{
    private const ulong _fnvBasis = 14695981039346656037UL;
    private const ulong _fnvPrime = 1099511628211UL;

    private readonly int _rows;
    private readonly Cell[]? _cells;
    private readonly Dictionary<NodeKey, ulong>? _map;
    private readonly NodeKey? _probe;

    public NodeRegistry(int rows)
    {
        _rows = rows;
        if (rows == 0)
        {
            // ponytail: unbounded mode allocates per unique node; open-addressed table if this mode gets used at scale
            _map = new Dictionary<NodeKey, ulong>(new NodeKeyComparer());
            _probe = new NodeKey();
        }
        else
        {
            _cells = new Cell[checked(rows * 2)];
        }
    }

    // ReSharper disable once BadListLineBreaks
    public bool TryGet(ulong hash, bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions, out ulong address)
    {
        if (_map is not null)
        {
            _probe!.Set(isFinal, finalOutput, transitions, hash);
            return _map.TryGetValue(_probe, out address);
        }

        Cell[] cells = _cells!;
        int row = Row(hash);
        if (Matches(ref cells[row], hash, isFinal, finalOutput, transitions))
        {
            address = cells[row].Address;
            return true;
        }

        if (Matches(ref cells[row + 1], hash, isFinal, finalOutput, transitions))
        {
            (cells[row], cells[row + 1]) = (cells[row + 1], cells[row]);
            address = cells[row].Address;
            return true;
        }

        address = 0;
        return false;
    }

    // ReSharper disable once BadListLineBreaks
    public void Add(ulong hash, bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions, ulong address)
    {
        if (_map is not null)
        {
            var key = new NodeKey();
            key.Set(isFinal, finalOutput, transitions, hash);
            _map.Add(key, address);
            return;
        }

        Cell[] cells = _cells!;
        int row = Row(hash);
        Cell cell = cells[row + 1];
        cells[row + 1] = cells[row];
        if (transitions.Length <= 1)
        {
            // Kept inline so the common single-transition node never touches a separate array (a cache miss per Add).
            cell.First = transitions.Length == 1 ? transitions[0] : default;
        }
        else
        {
            if (cell.Trans is null || cell.Trans.Length < transitions.Length)
            {
                cell.Trans = new BuilderTransition[Math.Max(transitions.Length, 4)];
            }

            transitions.CopyTo(cell.Trans);
        }

        cell.Used = true;
        cell.Hash = hash;
        cell.IsFinal = isFinal;
        cell.FinalOutput = finalOutput;
        cell.Count = transitions.Length;
        cell.Address = address;
        cells[row] = cell;
    }

    // Index of the row's first cell. Multiply-high maps the hash onto [0, rows) without a 64-bit division.
    private int Row(ulong hash) => (int)Math.BigMul(hash, (ulong)_rows, out _) * 2;

    // Computed once by the caller and passed to TryGet and, on a miss, Add.
    public static ulong ComputeHash(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions)
    {
        ulong h = (_fnvBasis ^ (isFinal ? 1UL : 0UL)) * _fnvPrime;
        h = (h ^ finalOutput) * _fnvPrime;
        for (int i = 0; i < transitions.Length; i++)
        {
            h = (h ^ transitions[i].Input) * _fnvPrime;
            h = (h ^ transitions[i].Output) * _fnvPrime;
            h = (h ^ transitions[i].Target) * _fnvPrime;
        }

        return h;
    }

    private static bool Same(ReadOnlySpan<BuilderTransition> a, ReadOnlySpan<BuilderTransition> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

    // ReSharper disable BadListLineBreaks
    private static bool Matches(ref Cell cell, ulong hash, bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions) =>
        // ReSharper restore BadListLineBreaks
        // Past a 64-bit hash match the fields differ only on a collision, so they are compared without short-circuiting.
        cell.Used
        && cell.Hash == hash
        && (cell.IsFinal == isFinal) & (cell.FinalOutput == finalOutput) & Same(TransitionsOf(ref cell), transitions);

    private static ReadOnlySpan<BuilderTransition> TransitionsOf(ref Cell cell) =>
        cell.Count <= 1 ? MemoryMarshal.CreateReadOnlySpan(ref cell.First, cell.Count) : cell.Trans!.AsSpan(0, cell.Count);

    private struct Cell
    {
        public bool Used;
        public bool IsFinal;
        public ulong Hash;
        public ulong FinalOutput;
        public ulong Address;
        public int Count;
        public BuilderTransition First; // the transition when Count == 1
        public BuilderTransition[]? Trans; // all transitions when Count > 1
    }

    private sealed class NodeKey
    {
        public bool IsFinal;
        public ulong FinalOutput;
        public ulong Hash;
        public int Count;
        public BuilderTransition[] Trans = [];

        // ReSharper disable once BadListLineBreaks
        public void Set(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions, ulong hash)
        {
            IsFinal = isFinal;
            FinalOutput = finalOutput;
            Hash = hash;
            if (Trans.Length < transitions.Length)
            {
                Trans = new BuilderTransition[transitions.Length];
            }

            transitions.CopyTo(Trans);
            Count = transitions.Length;
        }
    }

    private sealed class NodeKeyComparer : IEqualityComparer<NodeKey>
    {
        // The dictionary never passes null keys, and once the folded hash matches the fields differ only on a collision.
        public bool Equals(NodeKey? x, NodeKey? y) =>
            (x!.Hash == y!.Hash) & (x.IsFinal == y.IsFinal) & (x.FinalOutput == y.FinalOutput) & Same(x.Trans.AsSpan(0, x.Count), y.Trans.AsSpan(0, y.Count));

        public int GetHashCode(NodeKey obj) => (int)obj.Hash ^ (int)(obj.Hash >> 32);
    }
}
