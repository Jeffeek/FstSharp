namespace FstSharp.Automata;

/// <summary>The exception thrown when building a <see cref="LevenshteinAutomaton"/> would need more DFA states than the allowed maximum.</summary>
public sealed class LevenshteinStateLimitException : InvalidOperationException
{
    /// <summary>Initializes a new instance for the given state limit.</summary>
    /// <param name="limit">The maximum number of DFA states that was exceeded.</param>
    public LevenshteinStateLimitException(int limit)
        : base($"The Levenshtein DFA needs more than {limit} states. Use a shorter query, a smaller distance or a larger limit.")
    {
        Limit = limit;
    }

    /// <summary>Gets the maximum number of DFA states that was exceeded.</summary>
    public int Limit { get; }
}
