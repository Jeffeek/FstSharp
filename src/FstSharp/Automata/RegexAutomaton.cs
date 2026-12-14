namespace FstSharp.Automata;

/// <summary>Matches the UTF-8 keys that a regular expression matches in full.</summary>
/// <remarks>
/// The whole key must match, as if the pattern were anchored with ^ and $. Matching works on Unicode scalar values; keys that are not valid UTF-8 never match.
/// Supported syntax: literals; <c>.</c> (any scalar value, including line feed); the postfix operators <c>*</c>, <c>+</c> and <c>?</c>; alternation <c>|</c>; groups <c>(...)</c> and <c>(?:...)</c>;
/// classes such as <c>[abc]</c>, <c>[a-z]</c> and <c>[^a]</c> (a leading <c>]</c> and a leading or trailing <c>-</c> are literal); the escapes <c>\\ \. \* \+ \? \| \( \) \[ \] \{ \} \^ \$ \- \n \t \r</c>;
/// and the ASCII-only classes <c>\d</c> = [0-9], <c>\w</c> = [A-Za-z0-9_] and <c>\s</c> = [ \t\n\r\f\v]. An empty pattern or alternative matches the empty key.
/// Anchors, counted repetition, backreferences, lookaround, lazy quantifiers, inline flags, named groups, word boundaries and Unicode properties throw <see cref="ArgumentException"/>.
/// The DFA is built once at construction and is immutable, so one instance can be shared by any number of threads and cursors.
/// </remarks>
public readonly struct RegexAutomaton : IAutomaton<RegexAutomaton.State>
{
    /// <summary>The default maximum number of DFA states.</summary>
    public const int DefaultMaxStates = 10_000;

    private readonly RegexTables? _tables;

    /// <summary>Builds the automaton.</summary>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="maxStates">The maximum number of DFA states, at least 2.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="pattern"/> is malformed, is not valid UTF-16 or uses an unsupported construct. The message names the construct and its UTF-16 position.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxStates"/> is less than 2.</exception>
    /// <exception cref="RegexStateLimitException">The DFA needs more than <paramref name="maxStates"/> states.</exception>
    public RegexAutomaton(string pattern, int maxStates = DefaultMaxStates)
    {
        _tables = new RegexTables(pattern, maxStates);
    }

    /// <summary>Gets the number of DFA states, including the shared dead state.</summary>
    public int StateCount => Tables.StateCount;

    internal int ByteClassCount => Tables.ByteClassCount;

    private RegexTables Tables => _tables ?? throw new InvalidOperationException("The automaton was not created with a pattern.");

    /// <inheritdoc/>
    public State Start() => new(RegexTables.Start);

    /// <inheritdoc/>
    public bool IsMatch(in State state) => Tables.IsFinal(state.Index);

    /// <inheritdoc/>
    public bool CanMatch(in State state) => state.Index != RegexTables.Dead;

    /// <inheritdoc/>
    public State Accept(in State state, byte input) => new(Tables.Step(state.Index, input));

    /// <summary>The state of a <see cref="RegexAutomaton"/>: a DFA state index. The default value is the dead state.</summary>
    public readonly struct State
    {
        internal State(int index)
        {
            Index = index;
        }

        internal int Index { get; }
    }
}
