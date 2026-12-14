namespace FstSharp.Automata;

/// <summary>The exception thrown when building a <see cref="RegexAutomaton"/> would need more DFA states than the allowed maximum.</summary>
public sealed class RegexStateLimitException : InvalidOperationException
{
    /// <summary>Initializes a new instance for the given state limit.</summary>
    /// <param name="limit">The maximum number of DFA states that was exceeded.</param>
    public RegexStateLimitException(int limit)
        : base($"The regex DFA needs more than {limit} states. Use a simpler pattern or a larger limit.")
    {
        Limit = limit;
    }

    /// <summary>Gets the maximum number of DFA states that was exceeded.</summary>
    public int Limit { get; }
}
