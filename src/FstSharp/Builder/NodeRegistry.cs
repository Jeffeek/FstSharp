namespace FstSharp.Builder;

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
    public bool TryGet(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions, out ulong address)
    {
        ulong hash = ComputeHash(isFinal, finalOutput, transitions);
        if (_map is not null)
        {
            _probe!.Set(isFinal, finalOutput, transitions, hash);
            return _map.TryGetValue(_probe, out address);
        }

        Cell[] cells = _cells!;
        int row = (int)(hash % (ulong)_rows) * 2;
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
    public void Add(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions, ulong address)
    {
        ulong hash = ComputeHash(isFinal, finalOutput, transitions);
        if (_map is not null)
        {
            var key = new NodeKey();
            key.Set(isFinal, finalOutput, transitions, hash);
            _map.Add(key, address);
            return;
        }

        Cell[] cells = _cells!;
        int row = (int)(hash % (ulong)_rows) * 2;
        Cell cell = cells[row + 1];
        cells[row + 1] = cells[row];
        if (cell.Trans is null || cell.Trans.Length < transitions.Length)
        {
            cell.Trans = new BuilderTransition[Math.Max(transitions.Length, 4)];
        }

        transitions.CopyTo(cell.Trans);
        cell.Used = true;
        cell.Hash = hash;
        cell.IsFinal = isFinal;
        cell.FinalOutput = finalOutput;
        cell.Count = transitions.Length;
        cell.Address = address;
        cells[row] = cell;
    }

    private static ulong ComputeHash(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions)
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

    private static bool Same(ReadOnlySpan<BuilderTransition> a, ReadOnlySpan<BuilderTransition> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Input != b[i].Input || a[i].Output != b[i].Output || a[i].Target != b[i].Target)
            {
                return false;
            }
        }

        return true;
    }

    // ReSharper disable BadListLineBreaks
    private static bool Matches(ref Cell cell, ulong hash, bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions) =>
        // ReSharper restore BadListLineBreaks
        cell.Used
        && cell.Hash == hash
        && cell.IsFinal == isFinal
        && cell.FinalOutput == finalOutput
        && Same(cell.Trans.AsSpan(0, cell.Count), transitions);

    private struct Cell
    {
        public bool Used;
        public bool IsFinal;
        public ulong Hash;
        public ulong FinalOutput;
        public ulong Address;
        public int Count;
        public BuilderTransition[]? Trans;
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
        public bool Equals(NodeKey? x, NodeKey? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            return x is not null
                   && y is not null
                   && x.Hash == y.Hash
                   && x.IsFinal == y.IsFinal
                   && x.FinalOutput == y.FinalOutput
                   && Same(x.Trans.AsSpan(0, x.Count), y.Trans.AsSpan(0, y.Count));
        }

        public int GetHashCode(NodeKey obj) => (int)obj.Hash ^ (int)(obj.Hash >> 32);
    }
}
