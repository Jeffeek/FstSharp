using FstSharp.Automata;

namespace FstSharp.Examples;

/// <summary>A custom automaton: matches keys that contain the needle's bytes in order, not necessarily adjacent.</summary>
internal readonly struct Subsequence(byte[] needle) : IAutomaton<int>
{
    // The state is the number of needle bytes matched so far.
    public int Start() => 0;

    public bool IsMatch(in int state) => state == needle.Length;

    // Any key can still become a match, so nothing is pruned.
    public bool CanMatch(in int state) => true;

    public int Accept(in int state, byte input) => state < needle.Length && needle[state] == input ? state + 1 : state;
}
