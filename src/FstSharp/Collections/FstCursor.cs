using System.Buffers;
using System.Runtime.CompilerServices;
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
    private TAutomaton _automaton;
    private readonly ReadOnlySpan<byte> _from;
    private readonly ReadOnlySpan<byte> _end;
    private readonly byte[]? _bounds;
    private byte[]? _key;
    private Frame[]? _frames;
    private int _depth;
    private int _keyLength;

    // ReSharper disable BadListLineBreaks
    internal FstCursor(FstBytes file, ulong root, TAutomaton automaton, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool hasEnd)
        // ReSharper restore BadListLineBreaks
    {
        _file = file;
        _automaton = automaton;
        TState start = automaton.Start();
        if ((hasEnd && to.SequenceCompareTo(from) <= 0) || !automaton.CanMatch(in start))
        {
            return;
        }

        _bounds = ArrayPool<byte>.Shared.Rent(Math.Max(1, from.Length + to.Length));
        from.CopyTo(_bounds);
        to.CopyTo(_bounds.AsSpan(from.Length));
        _from = _bounds.AsSpan(0, from.Length);
        _end = _bounds.AsSpan(from.Length, hasEnd ? to.Length : 0);
        _key = ArrayPool<byte>.Shared.Rent(32);
        _frames = ArrayPool<Frame>.Shared.Rent(32);
        _frames[0] = new Frame { Address = root, State = start, Next = -1, LowerTight = true, UpperTight = hasEnd };
        _depth = 1;
    }

    /// <summary>Gets the current key. It aliases an internal buffer and is valid only until the next <see cref="MoveNext"/> or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<byte> Key => new(_key, 0, _keyLength);

    /// <summary>Gets the value of the current key: the sum of the outputs along its path, or 0 when the file has no outputs.</summary>
    public ulong Value { get; private set; }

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
    public bool MoveNext()
    {
        while (_depth > 0)
        {
            ref Frame frame = ref _frames![_depth - 1];
            int length = _depth - 1;
            var node = new Node(_file, frame.Address);
            if (frame.Next < 0)
            {
                bool seeking = frame.LowerTight && length < _from.Length;
                frame.Next = seeking ? node.LowerBound(_from[length]) : 0;
                if (!seeking && node.IsFinal && _automaton.IsMatch(in frame.State))
                {
                    _keyLength = length;
                    Value = frame.Sum + node.FinalOutput;
                    return true;
                }
            }

            int count = node.TransitionCount;
            bool descended = false;
            while (frame.Next < count)
            {
                node.TransitionAt(frame.Next++, out byte input, out ulong output, out ulong target);
                bool upper = false;
                if (frame.UpperTight)
                {
                    byte limit = _end[length];
                    if (input > limit || (input == limit && length + 1 == _end.Length))
                    {
                        _depth = 0;
                        return false;
                    }

                    upper = input == limit;
                }

                TState next = _automaton.Accept(in frame.State, input);
                if (!_automaton.CanMatch(in next))
                {
                    continue;
                }

                bool lower = frame.LowerTight && length < _from.Length && input == _from[length];
                // ReSharper disable once BadListLineBreaks
                Push(target, frame.Sum + output, in next, lower, upper, input);
                descended = true;
                break;
            }

            if (!descended)
            {
                _depth--;
            }
        }

        return false;
    }

    /// <summary>Returns the pooled buffers. The stream is empty afterwards.</summary>
    public void Dispose()
    {
        byte[]? bounds = _bounds;
        byte[]? key = _key;
        Frame[]? frames = _frames;
        this = default;
        if (bounds is not null)
        {
            ArrayPool<byte>.Shared.Return(bounds);
        }

        if (key is not null)
        {
            ArrayPool<byte>.Shared.Return(key);
        }

        if (frames is not null)
        {
            ArrayPool<Frame>.Shared.Return(frames, RuntimeHelpers.IsReferenceOrContainsReferences<Frame>());
        }
    }

    // ReSharper disable BadListLineBreaks
    private void Push(ulong address, ulong sum, in TState state, bool lower, bool upper, byte input)
        // ReSharper restore BadListLineBreaks
    {
        if ((ulong)_depth >= _file.Length)
        {
            throw new InvalidDataException("Node chain is deeper than the file.");
        }

        if (_depth == _frames!.Length)
        {
            Frame[] frames = ArrayPool<Frame>.Shared.Rent(_depth * 2);
            _frames.AsSpan(0, _depth).CopyTo(frames);
            ArrayPool<Frame>.Shared.Return(_frames, RuntimeHelpers.IsReferenceOrContainsReferences<Frame>());
            _frames = frames;
        }

        int length = _depth - 1;
        if (length == _key!.Length)
        {
            byte[] key = ArrayPool<byte>.Shared.Rent(length * 2);
            _key.AsSpan(0, length).CopyTo(key);
            ArrayPool<byte>.Shared.Return(_key);
            _key = key;
        }

        _key[length] = input;
        _frames[_depth++] = new Frame { Address = address, Sum = sum, State = state, Next = -1, LowerTight = lower, UpperTight = upper };
    }

    private struct Frame
    {
        public ulong Address;
        public ulong Sum;
        public TState State;
        public int Next;
        public bool LowerTight;
        public bool UpperTight;
    }
}
