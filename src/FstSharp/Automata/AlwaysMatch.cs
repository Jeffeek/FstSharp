namespace FstSharp.Automata;

/// <summary>An automaton that matches every key. It is its own zero-size state.</summary>
public readonly struct AlwaysMatch : IAutomaton<AlwaysMatch>
{
    /// <inheritdoc/>
    public AlwaysMatch Start() => default;

    /// <inheritdoc/>
    public bool IsMatch(in AlwaysMatch state) => true;

    /// <inheritdoc/>
    public bool CanMatch(in AlwaysMatch state) => true;

    /// <inheritdoc/>
    public AlwaysMatch Accept(in AlwaysMatch state, byte input) => default;
}
