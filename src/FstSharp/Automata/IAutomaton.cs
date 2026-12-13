namespace FstSharp.Automata;

/// <summary>A deterministic automaton that consumes the bytes of a key one at a time.</summary>
/// <typeparam name="TState">The automaton state, a small value type.</typeparam>
/// <remarks>Implement it as a struct so the JIT specializes the traversal for it.</remarks>
public interface IAutomaton<TState>
    where TState : struct
{
    /// <summary>Returns the state before any byte is consumed.</summary>
    TState Start();

    /// <summary>Determines whether a key that ends in <paramref name="state"/> matches.</summary>
    bool IsMatch(in TState state);

    /// <summary>Determines whether <paramref name="state"/> can still lead to a match. False prunes every key below it, so it must be true whenever <see cref="IsMatch"/> is true.</summary>
    bool CanMatch(in TState state);

    /// <summary>Returns the state reached from <paramref name="state"/> after consuming <paramref name="input"/>.</summary>
    TState Accept(in TState state, byte input);
}
