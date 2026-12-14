using System.Text;

namespace FstSharp.Automata;

/// <summary>Matches the UTF-8 keys whose Levenshtein distance to a query string is at most a given distance.</summary>
/// <remarks>
/// The distance counts insertions, deletions and substitutions of Unicode scalar values between the query and the whole key. Keys that are not valid UTF-8 never match.
/// The tables are built once at construction and are immutable, so one instance can be shared by any number of threads and cursors.
/// </remarks>
public readonly struct LevenshteinAutomaton : IAutomaton<LevenshteinAutomaton.State>
{
    /// <summary>The default maximum number of DFA states.</summary>
    public const int DefaultMaxStates = 10_000;

    private readonly LevenshteinTables? _tables;

    /// <summary>Builds the automaton.</summary>
    /// <param name="query">The string to compare keys with.</param>
    /// <param name="distance">The maximum edit distance, at most 1,048,576.</param>
    /// <param name="maxStates">The maximum number of DFA states, at least 2.</param>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="query"/> contains an unpaired surrogate.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="distance"/> or <paramref name="maxStates"/> is out of range.</exception>
    /// <exception cref="LevenshteinStateLimitException">The DFA needs more than <paramref name="maxStates"/> states.</exception>
    public LevenshteinAutomaton(string query, int distance, int maxStates = DefaultMaxStates)
    {
        _tables = new LevenshteinTables(query, distance, maxStates);
    }

    /// <summary>Gets the number of DFA states, including the shared dead state.</summary>
    public int StateCount => Tables.StateCount;

    private LevenshteinTables Tables => _tables ?? throw new InvalidOperationException("The automaton was not created with a query.");

    /// <inheritdoc/>
    public State Start() => new(LevenshteinTables.Start, 0, 0, 0);

    /// <inheritdoc/>
    public bool IsMatch(in State state) => state.Pending == 0 && Tables.IsFinal(state.Dfa);

    /// <inheritdoc/>
    public bool CanMatch(in State state) => state.Dfa != LevenshteinTables.Dead;

    /// <inheritdoc/>
    public State Accept(in State state, byte input)
    {
        if (state.Dfa == LevenshteinTables.Dead)
        {
            return state;
        }

        LevenshteinTables tables = Tables;
        if (state.Pending == 0)
        {
            return input switch
            {
                < 0x80 => new State(tables.Step(state.Dfa, input), 0, 0, 0),
                >= 0xC2 and <= 0xDF => new State(state.Dfa, input & 0x1F, 1, 2),
                >= 0xE0 and <= 0xEF => new State(state.Dfa, input & 0x0F, 2, 3),
                >= 0xF0 and <= 0xF4 => new State(state.Dfa, input & 0x07, 3, 4),
                _ => default
            };
        }

        if ((input & 0xC0) != 0x80)
        {
            return default;
        }

        int codepoint = (state.Codepoint << 6) | (input & 0x3F);
        if (state.Pending > 1)
        {
            return new State(state.Dfa, codepoint, state.Pending - 1, state.Length);
        }

        int minimum = state.Length switch
        {
            3 => 0x800,
            4 => 0x10000,
            _ => 0
        };
        return codepoint >= minimum && Rune.IsValid(codepoint) ? new State(tables.Step(state.Dfa, codepoint), 0, 0, 0) : default;
    }

    /// <summary>The state of a <see cref="LevenshteinAutomaton"/>: a DFA state plus the UTF-8 sequence being decoded. The default value is the dead state.</summary>
    public readonly struct State
    {
        internal State(int dfa, int codepoint, int pending, int length)
        {
            Dfa = dfa;
            Codepoint = codepoint;
            Pending = (byte)pending;
            Length = (byte)length;
        }

        internal int Dfa { get; }

        internal int Codepoint { get; }

        internal byte Pending { get; }

        internal byte Length { get; }
    }
}
