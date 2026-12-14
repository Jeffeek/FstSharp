using System.Buffers;
using FstSharp.Automata;
using FstSharp.Encoding;

namespace FstSharp.Collections;

/// <summary>Iterates the keys accepted by an automaton in ascending byte order, together with their values.</summary>
/// <typeparam name="TAutomaton">The automaton type.</typeparam>
/// <typeparam name="TState">The automaton state type.</typeparam>
/// <remarks>
/// Dispose the stream to return its pooled buffers. It reads the file in place, so the file must stay unchanged until then.
/// Corruption surfaces as <see cref="InvalidDataException"/> from <see cref="MoveNext"/>.
/// </remarks>
public ref struct FstCursor<TAutomaton, TState> : IDisposable
    where TAutomaton : struct, IAutomaton<TState>
    where TState : struct
{
    private readonly FstBytes _file;
    private CursorState<TAutomaton, TState> _state;

    // ReSharper disable BadListLineBreaks
    internal FstCursor(FstBytes file, ulong root, TAutomaton automaton, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool hasEnd)
        // ReSharper restore BadListLineBreaks
    {
        _file = file;
        _state = new CursorState<TAutomaton, TState>(root, automaton, from, to, hasEnd);
    }

    /// <summary>Gets the current key. It aliases an internal buffer and is valid only until the next <see cref="MoveNext"/> or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<byte> Key => _state.Key;

    /// <summary>Gets the value of the current key: the sum of the outputs along its path, or 0 when the file has no outputs.</summary>
    public readonly ulong Value => _state.Value;

    // ReSharper disable once BadListLineBreaks
    internal static FstCursor<TAutomaton, TState> ForPrefix(FstBytes file, ulong root, TAutomaton automaton, ReadOnlySpan<byte> prefix)
    {
        int length = prefix.Length;
        while (length > 0 && prefix[length - 1] == 0xFF)
        {
            length--;
        }

        if (length == 0)
        {
            // ReSharper disable once BadListLineBreaks
            return new(file, root, automaton, prefix, default, hasEnd: false);
        }

        byte[] successor = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            prefix[..length].CopyTo(successor);
            successor[length - 1]++;
            // ReSharper disable once BadListLineBreaks
            return new(file, root, automaton, prefix, successor.AsSpan(0, length), hasEnd: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(successor);
        }
    }

    /// <summary>Advances to the next matching key.</summary>
    /// <returns>True if a key is available; false when the stream is exhausted.</returns>
    /// <exception cref="InvalidDataException">The file is corrupt.</exception>
    public bool MoveNext() => _state.MoveNext(_file);

    /// <summary>Returns the pooled buffers. The stream is empty afterwards.</summary>
    public void Dispose() => _state.Dispose();
}
