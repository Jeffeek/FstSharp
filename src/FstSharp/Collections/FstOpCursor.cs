using System.Buffers;
using FstSharp.Automata;

namespace FstSharp.Collections;

/// <summary>Iterates the result of an <see cref="FstOp"/> set operation in ascending key order.</summary>
/// <remarks>
/// Dispose the cursor to return its pooled buffers. <see cref="Values"/> is the output combinator: reduce it however you need (sum, min, first).
/// Corruption surfaces as <see cref="InvalidDataException"/> from <see cref="MoveNext"/>, and a disposed input as <see cref="ObjectDisposedException"/>.
/// </remarks>
public ref struct FstOpCursor : IDisposable
{
    private readonly FstSource[]? _sources;
    private readonly CursorState<AlwaysMatch, AlwaysMatch>[]? _states;
    private readonly bool[]? _live;
    private readonly IndexedValue[]? _values;
    private readonly int _count;
    private readonly FstOpKind _kind;
    private int _liveCount;
    private int _valueCount;
    private int _keyIndex;
    private bool _started;

    internal FstOpCursor(FstOpKind kind, scoped ReadOnlySpan<FstSource> inputs)
    {
        // Validate every input before renting anything, so a throw leaks nothing.
        foreach (FstSource input in inputs)
        {
            input.Bytes();
        }

        _kind = kind;
        _count = inputs.Length;
        if (_count == 0)
        {
            return;
        }

        _sources = ArrayPool<FstSource>.Shared.Rent(_count);
        _states = ArrayPool<CursorState<AlwaysMatch, AlwaysMatch>>.Shared.Rent(_count);
        _live = ArrayPool<bool>.Shared.Rent(_count);
        _values = ArrayPool<IndexedValue>.Shared.Rent(_count);
        for (int i = 0; i < _count; i++)
        {
            _sources[i] = inputs[i];
            // ReSharper disable once BadListLineBreaks
            _states[i] = new CursorState<AlwaysMatch, AlwaysMatch>(inputs[i].RootAddress, default, default, default, hasEnd: false);
            _live[i] = true;
        }

        _liveCount = _count;
    }

    /// <summary>Gets the current key. It aliases an internal buffer and is valid only until the next <see cref="MoveNext"/> or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<byte> Key => _valueCount > 0 ? _states![_keyIndex].Key : default;

    /// <summary>Gets one entry per input that holds the current key, in ascending input order. Valid only until the next <see cref="MoveNext"/> or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<IndexedValue> Values => new(_values, 0, _valueCount);

    /// <summary>Advances to the next key of the result.</summary>
    /// <returns>True if a key is available; false when the result is exhausted.</returns>
    /// <exception cref="InvalidDataException">An input file is corrupt.</exception>
    /// <exception cref="ObjectDisposedException">An input is disposed.</exception>
    public bool MoveNext()
    {
        if (!_started)
        {
            _started = true;
            for (int i = 0; i < _count; i++)
            {
                Advance(i);
            }
        }
        else
        {
            AdvanceHits();
        }

        // ponytail: linear min scan is O(inputs) per key; use a binary heap if many inputs matter.
        while (!IsFinished())
        {
            if (_kind == FstOpKind.Intersection && !AlignToMax())
            {
                // An input moved: the max may have risen or an input may have ended, so check again.
                continue;
            }

            int min = -1;
            for (int i = 0; i < _count; i++)
            {
                if (_live![i] && (min < 0 || _states![i].Key.SequenceCompareTo(_states[min].Key) < 0))
                {
                    min = i;
                }
            }

            // Inputs before min hold strictly greater keys, so hits start at min.
            ReadOnlySpan<byte> key = _states![min].Key;
            _valueCount = 0;
            for (int i = min; i < _count; i++)
            {
                if (_live![i] && _states[i].Key.SequenceEqual(key))
                {
                    _values![_valueCount++] = new IndexedValue(i, _states[i].Value);
                }
            }

            _keyIndex = min;
            if (Accepts())
            {
                return true;
            }

            AdvanceHits();
        }

        _valueCount = 0;
        return false;
    }

    /// <summary>Returns the pooled buffers. The cursor is empty afterwards.</summary>
    public void Dispose()
    {
        FstSource[]? sources = _sources;
        CursorState<AlwaysMatch, AlwaysMatch>[]? states = _states;
        bool[]? live = _live;
        IndexedValue[]? values = _values;
        int count = _count;
        this = default;
        if (states is not null)
        {
            for (int i = 0; i < count; i++)
            {
                states[i].Dispose();
            }

            ArrayPool<CursorState<AlwaysMatch, AlwaysMatch>>.Shared.Return(states, clearArray: true);
        }

        if (sources is not null)
        {
            ArrayPool<FstSource>.Shared.Return(sources, clearArray: true);
        }

        if (live is not null)
        {
            ArrayPool<bool>.Shared.Return(live);
        }

        if (values is not null)
        {
            ArrayPool<IndexedValue>.Shared.Return(values);
        }
    }

    private readonly bool Accepts() => _kind switch
    {
        FstOpKind.Union => true,
        FstOpKind.Intersection => _valueCount == _count,
        FstOpKind.Difference => _valueCount == 1 && _values![0].Index == 0,
        _ => (_valueCount & 1) == 1,
    };

    private readonly bool IsFinished()
        => _liveCount == 0
        || (_kind == FstOpKind.Intersection && _liveCount < _count)
        || (_kind == FstOpKind.Difference && !_live![0]);

    private void AdvanceHits()
    {
        for (int k = 0; k < _valueCount; k++)
        {
            Advance(_values![k].Index);
        }
    }

    // Intersection only, with every input live: moves each input below the largest current key up to it.
    // One plain step first, which is cheaper than a seek when the input lags by a key or two; a seek otherwise,
    // so a small input intersected with a large one skips the large one's gaps instead of streaming them.
    // Returns true when no input had to move.
    private bool AlignToMax()
    {
        int max = 0;
        for (int i = 1; i < _count; i++)
        {
            if (_states![i].Key.SequenceCompareTo(_states[max].Key) > 0)
            {
                max = i;
            }
        }

        bool aligned = true;
        for (int i = 0; i < _count && _liveCount == _count; i++)
        {
            if (i == max || _states![i].Key.SequenceCompareTo(_states[max].Key) >= 0)
            {
                continue;
            }

            aligned = false;
            Advance(i);
            if (_live![i] && _states[i].Key.SequenceCompareTo(_states[max].Key) < 0)
            {
                Seek(i, max);
            }
        }

        return aligned;
    }

    // Restarts input index at the first key >= the key of input target. The two differ, so the target key buffer stays valid.
    private void Seek(int index, int target)
    {
        ReadOnlySpan<byte> key = _states![target].Key;
        _states[index].Dispose();
        // ReSharper disable once BadListLineBreaks
        _states[index] = new CursorState<AlwaysMatch, AlwaysMatch>(_sources![index].RootAddress, default, key, default, hasEnd: false);
        Advance(index);
    }

    private void Advance(int index)
    {
        if (!_states![index].MoveNext(_sources![index].Bytes()))
        {
            _states[index].Dispose();
            _live![index] = false;
            _liveCount--;
        }
    }
}
