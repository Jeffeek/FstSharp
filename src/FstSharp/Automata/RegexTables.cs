using System.Text;

namespace FstSharp.Automata;

internal sealed class RegexTables
{
    internal const int Dead = 0;
    internal const int Start = 1;
    private static readonly int[] _scalarBoundaries = [0x7F, 0x7FF, 0xFFFF];

    private readonly byte[] _classes = new byte[256];
    private readonly int[] _next;
    private readonly bool[] _final;

    public RegexTables(string pattern, int maxStates)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStates, 2);

        var nfa = new Nfa();
        (int nfaStart, int nfaAccept) = nfa.Compile(RegexParser.Parse(pattern));
        nfa.Seal();

        bool[] starts = new bool[257];
        nfa.MarkBoundaries(starts);
        var representatives = new List<int>();
        for (int b = 0; b < 256; b++)
        {
            if (b == 0 || starts[b])
            {
                representatives.Add(b);
            }

            _classes[b] = (byte)(representatives.Count - 1);
        }

        int classCount = representatives.Count;
        ByteClassCount = classCount;

        var sets = new List<int[]>();
        var index = new Dictionary<int[], int>(SetComparer.Instance);

        int Intern(int[] key)
        {
            if (index.TryGetValue(key, out int id))
            {
                return id;
            }

            if (sets.Count >= maxStates)
            {
                throw new RegexStateLimitException(maxStates);
            }

            id = sets.Count;
            sets.Add(key);
            index.Add(key, id);
            return id;
        }

        Intern([]);
        Intern(nfa.StartSet(nfaStart));
        var next = new List<int>();
        var final = new List<bool>();
        for (int state = 0; state < sets.Count; state++)
        {
            int[] members = sets[state];
            final.Add(Array.BinarySearch(members, nfaAccept) >= 0);
            for (int c = 0; c < classCount; c++)
            {
                next.Add(members.Length == 0 ? Dead : Intern(nfa.Move(members, representatives[c])));
            }
        }

        _next = [.. next];
        _final = [.. final];
    }

    public int StateCount => _final.Length;

    public int ByteClassCount { get; }

    public bool IsFinal(int state) => _final[state];

    public int Step(int state, byte input) => _next[(state * ByteClassCount) + _classes[input]];

    private static bool TrySplit(int start, int end, out int mid)
    {
        mid = 0;
        foreach (int max in _scalarBoundaries)
        {
            if (start <= max && max < end)
            {
                mid = max;
                return true;
            }
        }

        if (end <= 0x7F)
        {
            return false;
        }

        for (int i = 1; i < 4; i++)
        {
            int mask = (1 << (6 * i)) - 1;
            if ((start & ~mask) == (end & ~mask))
            {
                continue;
            }

            if ((start & mask) != 0)
            {
                mid = start | mask;
                return true;
            }

            if ((end & mask) != mask)
            {
                mid = (end & ~mask) - 1;
                return true;
            }
        }

        return false;
    }

    private static void SplitUtf8(int lo, int hi, List<(byte Lo, byte Hi)[]> output)
    {
        byte[] low = new byte[4];
        byte[] high = new byte[4];
        var stack = new Stack<(int Start, int End)>();
        stack.Push((lo, hi));
        while (stack.TryPop(out (int Start, int End) range))
        {
            (int start, int end) = range;
            if (start > end)
            {
                continue;
            }

            if (start <= 0xDFFF && end >= 0xD800)
            {
                if (start < 0xD800)
                {
                    stack.Push((start, 0xD7FF));
                }

                if (end > 0xDFFF)
                {
                    stack.Push((0xE000, end));
                }

                continue;
            }

            if (TrySplit(start, end, out int mid))
            {
                stack.Push((start, mid));
                stack.Push((mid + 1, end));
                continue;
            }

            int length = new Rune(start).EncodeToUtf8(low);
            new Rune(end).EncodeToUtf8(high);
            var sequence = new (byte Lo, byte Hi)[length];
            for (int i = 0; i < length; i++)
            {
                sequence[i] = (low[i], high[i]);
            }

            output.Add(sequence);
        }
    }

    private readonly record struct Edge(int Lo, int Hi, int To);

    private sealed class SetComparer : IEqualityComparer<int[]>
    {
        internal static readonly SetComparer Instance = new();

        public bool Equals(int[]? x, int[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(int[] obj)
        {
            var hash = new HashCode();
            foreach (int value in obj)
            {
                hash.Add(value);
            }

            return hash.ToHashCode();
        }
    }

    private sealed class Nfa
    {
        private readonly List<List<int>> _epsilon = [];
        private readonly List<List<Edge>> _moves = [];
        private readonly List<int> _work = [];
        private int[] _seen = [];
        private int _generation;

        public (int Start, int End) Compile(RegexNode node)
        {
            switch (node.Kind)
            {
                case RegexKind.Empty:
                {
                    int state = AddState();
                    return (state, state);
                }

                case RegexKind.Set:
                    return CompileSet(node.Ranges);
                case RegexKind.Concat:
                {
                    (int start, int end) = Compile(node.Children[0]);
                    for (int i = 1; i < node.Children.Count; i++)
                    {
                        (int childStart, int childEnd) = Compile(node.Children[i]);
                        _epsilon[end].Add(childStart);
                        end = childEnd;
                    }

                    return (start, end);
                }

                case RegexKind.Alternate:
                {
                    int start = AddState();
                    int end = AddState();
                    foreach (RegexNode child in node.Children)
                    {
                        (int childStart, int childEnd) = Compile(child);
                        _epsilon[start].Add(childStart);
                        _epsilon[childEnd].Add(end);
                    }

                    return (start, end);
                }

                default:
                {
                    int start = AddState();
                    int end = AddState();
                    (int childStart, int childEnd) = Compile(node.Children[0]);
                    _epsilon[start].Add(childStart);
                    _epsilon[childEnd].Add(end);
                    if (node.Kind != RegexKind.Plus)
                    {
                        _epsilon[start].Add(end);
                    }

                    if (node.Kind != RegexKind.Optional)
                    {
                        _epsilon[childEnd].Add(childStart);
                    }

                    return (start, end);
                }
            }
        }

        public void Seal() => _seen = new int[_epsilon.Count];

        public void MarkBoundaries(bool[] starts)
        {
            foreach (List<Edge> edges in _moves)
            {
                foreach (Edge edge in edges)
                {
                    starts[edge.Lo] = true;
                    starts[edge.Hi + 1] = true;
                }
            }
        }

        public int[] StartSet(int start)
        {
            Begin();
            Add(start);
            return Close();
        }

        public int[] Move(int[] set, int input)
        {
            Begin();
            foreach (int state in set)
            {
                foreach (Edge edge in _moves[state])
                {
                    if (edge.Lo <= input && input <= edge.Hi)
                    {
                        Add(edge.To);
                    }
                }
            }

            return Close();
        }

        private int AddState()
        {
            _epsilon.Add([]);
            _moves.Add([]);
            return _epsilon.Count - 1;
        }

        private (int Start, int End) CompileSet(int[] ranges)
        {
            int start = AddState();
            int end = AddState();
            var sequences = new List<(byte Lo, byte Hi)[]>();
            for (int i = 0; i < ranges.Length; i += 2)
            {
                SplitUtf8(ranges[i], ranges[i + 1], sequences);
            }

            foreach ((byte Lo, byte Hi)[] sequence in sequences)
            {
                int current = start;
                for (int i = 0; i < sequence.Length; i++)
                {
                    int target = i == sequence.Length - 1 ? end : AddState();
                    _moves[current].Add(new Edge(sequence[i].Lo, sequence[i].Hi, target));
                    current = target;
                }
            }

            return (start, end);
        }

        private void Begin()
        {
            _work.Clear();
            _generation++;
        }

        private void Add(int state)
        {
            if (_seen[state] != _generation)
            {
                _seen[state] = _generation;
                _work.Add(state);
            }
        }

        private int[] Close()
        {
            for (int i = 0; i < _work.Count; i++)
            {
                foreach (int target in _epsilon[_work[i]])
                {
                    Add(target);
                }
            }

            int[] result = [.. _work];
            Array.Sort(result);
            return result;
        }
    }
}
