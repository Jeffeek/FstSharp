using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace FstSharp.Automata;

internal sealed class LevenshteinTables
{
    internal const int Dead = 0;
    internal const int Start = 1;
    private const int _maxDistance = 1 << 20;

    private readonly int[] _codepoints;
    private readonly int[] _next;
    private readonly bool[] _final;

    public LevenshteinTables(string query, int distance, int maxStates)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(distance);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(distance, _maxDistance);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStates, 2);

        int[] runes = Decode(query);
        _codepoints = [.. runes.Distinct().Order()];
        int classCount = _codepoints.Length + 1;
        int cap = distance + 1;

        int[] dead = new int[runes.Length + 1];
        Array.Fill(dead, cap);
        int[] start = new int[runes.Length + 1];
        for (int i = 0; i < start.Length; i++)
        {
            start[i] = Math.Min(i, cap);
        }

        var rows = new List<int[]>();
        var index = new Dictionary<int[], int>(RowComparer.Instance);
        Intern(rows, index, dead, maxStates);
        Intern(rows, index, start, maxStates);

        var next = new List<int>();
        int[] work = new int[runes.Length + 1];
        for (int state = 0; state < rows.Count; state++)
        {
            int[] row = rows[state];
            for (int k = 0; k < classCount; k++)
            {
                int codepoint = k < _codepoints.Length ? _codepoints[k] : -1;
                Advance(row, runes, codepoint, cap, work);
                next.Add(Intern(rows, index, work, maxStates));
            }
        }

        _next = [.. next];
        _final = new bool[rows.Count];
        for (int state = 0; state < rows.Count; state++)
        {
            _final[state] = rows[state][runes.Length] < cap;
        }
    }

    public int StateCount => _final.Length;

    public bool IsFinal(int state) => _final[state];

    public int Step(int state, int codepoint)
    {
        int k = Array.BinarySearch(_codepoints, codepoint);
        if (k < 0)
        {
            k = _codepoints.Length;
        }

        return _next[(state * (_codepoints.Length + 1)) + k];
    }

    private static int[] Decode(string query)
    {
        var runes = new List<int>(query.Length);
        ReadOnlySpan<char> rest = query;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) != OperationStatus.Done)
            {
                throw new ArgumentException("The query is not valid UTF-16.", nameof(query));
            }

            runes.Add(rune.Value);
            rest = rest[consumed..];
        }

        return [.. runes];
    }

    private static void Advance(int[] row, int[] query, int codepoint, int cap, int[] result)
    {
        result[0] = Math.Min(row[0] + 1, cap);
        for (int i = 1; i < row.Length; i++)
        {
            int substitute = row[i - 1] + (query[i - 1] == codepoint ? 0 : 1);
            result[i] = Math.Min(Math.Min(substitute, row[i] + 1), Math.Min(result[i - 1] + 1, cap));
        }
    }

    // ReSharper disable once BadListLineBreaks
    private static int Intern(List<int[]> rows, Dictionary<int[], int> index, int[] row, int maxStates)
    {
        if (index.TryGetValue(row, out int existing))
        {
            return existing;
        }

        if (rows.Count >= maxStates)
        {
            throw new LevenshteinStateLimitException(maxStates);
        }

        int[] copy = (int[])row.Clone();
        index.Add(copy, rows.Count);
        rows.Add(copy);
        return rows.Count - 1;
    }

    private sealed class RowComparer : IEqualityComparer<int[]>
    {
        public static readonly RowComparer Instance = new();

        public bool Equals(int[]? x, int[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(int[] row)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(row.AsSpan()));
            return hash.ToHashCode();
        }
    }
}
