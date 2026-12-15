using System.Buffers;
using System.Runtime.CompilerServices;
using FstSharp.Automata;
using FstSharp.Encoding;

namespace FstSharp.Collections;

/// <summary>The traversal state of a cursor without the file view. It is not a ref struct, so several can live in one array; the caller passes the file to every <see cref="MoveNext"/>.</summary>
/// <typeparam name="TAutomaton">The automaton type.</typeparam>
/// <typeparam name="TState">The automaton state type.</typeparam>
internal struct CursorState<TAutomaton, TState>
    where TAutomaton : struct, IAutomaton<TState>
    where TState : struct
{
    private TAutomaton _automaton;
    private readonly byte[]? _bounds;
    private readonly int _fromLength;
    private readonly int _endLength;
    private byte[]? _key;
    private Frame[]? _frames;
    private int _depth;
    private int _keyLength;

    // ReSharper disable BadListLineBreaks
    public CursorState(ulong root, TAutomaton automaton, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool hasEnd)
        // ReSharper restore BadListLineBreaks
    {
        _automaton = automaton;
        TState start = automaton.Start();
        if ((hasEnd && to.SequenceCompareTo(from) <= 0) || !automaton.CanMatch(in start))
        {
            return;
        }

        // Layout: from bytes, then to bytes.
        _bounds = ArrayPool<byte>.Shared.Rent(Math.Max(1, from.Length + to.Length));
        from.CopyTo(_bounds);
        to.CopyTo(_bounds.AsSpan(from.Length));
        _fromLength = from.Length;
        _endLength = hasEnd ? to.Length : 0;
        _key = ArrayPool<byte>.Shared.Rent(32);
        _frames = ArrayPool<Frame>.Shared.Rent(32);
        _frames[0] = new Frame { Address = root, State = start, Next = -1, LowerTight = true, UpperTight = hasEnd };
        _depth = 1;
    }

    public readonly ReadOnlySpan<byte> Key => new(_key, 0, _keyLength);

    public ulong Value { get; private set; }

    public bool MoveNext(FstBytes file)
    {
        while (_depth > 0)
        {
            ref Frame frame = ref _frames![_depth - 1];
            int length = frame.Length;
            if (frame.Next < 0)
            {
                // Decode once on first visit; returning to this frame reuses the cached node.
                frame.Node = new Node(file, frame.Address);
                bool seeking = frame.LowerTight && length < _fromLength;
                frame.Next = seeking ? frame.Node.LowerBound(file, _bounds![length]) : 0;
                if (!seeking && frame.Node.IsFinal && _automaton.IsMatch(in frame.State))
                {
                    _keyLength = length;
                    Value = frame.Sum + frame.Node.FinalOutput(file);
                    return true;
                }
            }

            // Valid until Push, which may reallocate _frames; the loop breaks right after Push.
            ref readonly Node node = ref frame.Node;
            int count = node.TransitionCount;
            bool descended = false;
            while (frame.Next < count)
            {
                node.TransitionAt(file, frame.Next++, out byte input, out ulong output, out ulong target);
                bool upper = false;
                if (frame.UpperTight)
                {
                    byte limit = _bounds![_fromLength + length];
                    if (input > limit || (input == limit && length + 1 == _endLength))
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

                bool lower = frame.LowerTight && length < _fromLength && input == _bounds![length];
                SetKeyByte(length, input);
                if (frame.Next == count)
                {
                    // Last transition: this frame has nothing left, so the child takes its slot instead of a new one.
                    // Chains of single-transition nodes then walk in one frame; key bytes below the frame's length stay intact
                    // because deeper frames only write at or past their own length.
                    frame.Address = target;
                    frame.Sum += output;
                    frame.State = next;
                    frame.Next = -1;
                    frame.Length = length + 1;
                    frame.LowerTight = lower;
                    frame.UpperTight = upper;
                }
                else
                {
                    // ReSharper disable once BadListLineBreaks
                    Push(target, frame.Sum + output, in next, lower, upper, length + 1);
                }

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

    private void SetKeyByte(int position, byte input)
    {
        if (position == _key!.Length)
        {
            byte[] key = ArrayPool<byte>.Shared.Rent(position * 2);
            _key.AsSpan(0, position).CopyTo(key);
            ArrayPool<byte>.Shared.Return(_key);
            _key = key;
        }

        _key[position] = input;
    }

    // ReSharper disable BadListLineBreaks
    private void Push(ulong address, ulong sum, in TState state, bool lower, bool upper, int length)
        // ReSharper restore BadListLineBreaks
    {
        if (_depth == _frames!.Length)
        {
            Frame[] frames = ArrayPool<Frame>.Shared.Rent(_depth * 2);
            _frames.AsSpan(0, _depth).CopyTo(frames);
            ArrayPool<Frame>.Shared.Return(_frames, RuntimeHelpers.IsReferenceOrContainsReferences<Frame>());
            _frames = frames;
        }

        _frames[_depth++] = new Frame { Address = address, Sum = sum, State = state, Next = -1, Length = length, LowerTight = lower, UpperTight = upper };
    }

    private struct Frame
    {
        public ulong Address;
        public Node Node;
        public ulong Sum;
        public TState State;
        public int Next;
        public int Length; // key length at this frame; frames reused for a last child make it exceed the stack depth
        public bool LowerTight;
        public bool UpperTight;
    }
}
