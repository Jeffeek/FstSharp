using FstSharp.Encoding;

namespace FstSharp.Builder;

/// <summary>Builds a serialized finite state transducer from keys inserted in strictly ascending byte order.</summary>
public sealed class FstBuilder : IDisposable
{
    private readonly FstWriter _writer;
    private readonly NodeRegistry _registry;
    private readonly bool _hasOutputs;
    private Unfinished?[] _stack = new Unfinished?[16];
    private int _depth = 1;
    private byte[] _prev = new byte[32];
    private int _prevLength;
    private bool _finished;
    private bool _disposed;

    /// <summary>Creates a builder that writes a forward-only stream to <paramref name="output"/>.</summary>
    /// <param name="output">The destination stream. It is never seeked, closed or disposed by the builder.</param>
    /// <param name="hasOutputs">True to build a map with <see cref="ulong"/> values; false to build a set.</param>
    /// <param name="registryRows">Rows of the bounded node registry (two cells each). Zero selects an unbounded registry that yields the minimal FST.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="registryRows"/> is negative or greater than <see cref="Array.MaxLength"/> / 2, the most rows whose two cells each fit in one array.</exception>
    public FstBuilder(Stream output, bool hasOutputs, int registryRows = 10_000)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(registryRows);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(registryRows, Array.MaxLength / 2);
        if (!output.CanWrite)
        {
            throw new ArgumentException("The stream must be writable.", nameof(output));
        }

        _hasOutputs = hasOutputs;
        _registry = new NodeRegistry(registryRows);
        _writer = new FstWriter(output);
        _stack[0] = new Unfinished();
        FstFormat.WriteHeader(_writer.GetSpan(FstFormat.HeaderSize), hasOutputs);
        _writer.Advance(FstFormat.HeaderSize);
    }

    /// <summary>Gets the number of bytes written to the output so far.</summary>
    public long BytesWritten => _writer.Position;

    /// <summary>Gets the number of keys inserted so far.</summary>
    public ulong KeyCount { get; private set; }

    /// <summary>Adds a key and its value. Keys must be strictly ascending in ordinal byte order.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value; must be 0 when the builder has no outputs.</param>
    /// <exception cref="ArgumentException">The key is a duplicate or out of order, or a nonzero value was given to a set builder.</exception>
    /// <exception cref="InvalidOperationException">The builder is already finished.</exception>
    public void Insert(ReadOnlySpan<byte> key, ulong value = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("The builder is already finished.");
        }

        if (!_hasOutputs && value != 0)
        {
            throw new ArgumentException("A builder without outputs only accepts the value 0.", nameof(value));
        }

        if (KeyCount != 0)
        {
            int order = key.SequenceCompareTo(_prev.AsSpan(0, _prevLength));
            switch (order)
            {
                case < 0:
                    throw new ArgumentException("Keys must be inserted in ascending order: the key is smaller than the previous key.", nameof(key));
                case 0:
                    throw new ArgumentException("Duplicate key.", nameof(key));
            }
        }

        if (key.Length == 0)
        {
            Unfinished root = At(0);
            root.IsFinal = true;
            root.FinalOutput = value;
        }
        else
        {
            ulong remaining = value;
            int prefix = 0;
            while (prefix < _depth - 1 && prefix < key.Length && At(prefix).LastInput == key[prefix])
            {
                Unfinished node = At(prefix);
                ulong common = Math.Min(node.LastOutput, remaining);
                ulong excess = node.LastOutput - common;
                remaining -= common;
                node.LastOutput = common;
                if (excess != 0)
                {
                    At(prefix + 1).AddOutputPrefix(excess);
                }

                prefix++;
            }

            CompileDown(prefix);
            for (int i = prefix; i < key.Length; i++)
            {
                At(i).SetLast(key[i], i == prefix ? remaining : 0);
                Push();
            }

            At(_depth - 1).IsFinal = true;
        }

        KeyCount++;
        if (_prev.Length < key.Length)
        {
            _prev = new byte[Math.Max(key.Length, _prev.Length * 2)];
        }

        key.CopyTo(_prev);
        _prevLength = key.Length;
    }

    /// <summary>Writes the remaining nodes and the footer, then flushes the stream without closing it.</summary>
    /// <exception cref="InvalidOperationException">The builder is already finished.</exception>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("The builder is already finished.");
        }

        CompileDown(0);
        ulong rootAddress = Compile(At(0), register: false);
        _writer.Complete(KeyCount, rootAddress);
        _finished = true;
    }

    /// <summary>Releases the internal buffers. The output stream is left open.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _writer.Dispose();
    }

    private Unfinished At(int index) => _stack[index]!;

    private void Push()
    {
        if (_depth == _stack.Length)
        {
            Array.Resize(ref _stack, _depth * 2);
        }

        Unfinished node = _stack[_depth] ??= new Unfinished();
        node.Reset();
        _depth++;
    }

    private void CompileDown(int targetIndex)
    {
        while (_depth - 1 > targetIndex)
        {
            Unfinished top = At(--_depth);
            ulong address = Compile(top, register: true);
            At(_depth - 1).CommitLast(address);
        }
    }

    private ulong Compile(Unfinished node, bool register)
    {
        ReadOnlySpan<BuilderTransition> transitions = node.Trans.AsSpan(0, node.Count);
        if (node.IsFinal && transitions.Length == 0 && node.FinalOutput == 0)
        {
            return FstFormat.EmptyAddress;
        }

        if (!register)
        {
            return WriteNode(node.IsFinal, node.FinalOutput, transitions);
        }

        ulong hash = NodeRegistry.ComputeHash(node.IsFinal, node.FinalOutput, transitions);
        if (_registry.TryGet(hash, node.IsFinal, node.FinalOutput, transitions, out ulong address))
        {
            return address;
        }

        address = WriteNode(node.IsFinal, node.FinalOutput, transitions);
        _registry.Add(hash, node.IsFinal, node.FinalOutput, transitions, address);
        return address;
    }

    private ulong WriteNode(bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions)
    {
        long position = _writer.Position;
        return !isFinal && transitions.Length == 1
            ? WriteSingle(position, transitions[0])
            : WriteAny(position, isFinal, finalOutput, transitions);
    }

    private ulong WriteSingle(long position, BuilderTransition transition)
    {
        byte index = CommonInputs.ToIndex(transition.Input);
        int inputBytes = index == 0 ? 1 : 0;
        if (transition.Output == 0 && transition.Target != 0 && transition.Target == (ulong)(position - 1))
        {
            int nextSize = inputBytes + 1;
            Span<byte> next = _writer.GetSpan(nextSize);
            if (inputBytes != 0)
            {
                next[0] = transition.Input;
            }

            next[inputBytes] = (byte)(0xC0 | index);
            _writer.Advance(nextSize);
            return (ulong)(position + nextSize - 1);
        }

        int osize = PackedUInt.OutputSize(transition.Output);
        int fixedSize = osize + 1 + inputBytes + 1;
        int tsize = 0;
        if (transition.Target != 0)
        {
            tsize = 1;
            while (tsize < 8 && PackedUInt.PackSize((ulong)(position + fixedSize + tsize - 1) - transition.Target) > tsize)
            {
                tsize++;
            }
        }

        int size = fixedSize + tsize;
        ulong address = (ulong)(position + size - 1);
        Span<byte> s = _writer.GetSpan(size);
        int o = 0;
        PackedUInt.Write(s[o..], transition.Output, osize);
        o += osize;
        if (tsize != 0)
        {
            PackedUInt.Write(s[o..], address - transition.Target, tsize);
            o += tsize;
        }

        s[o++] = (byte)((tsize << 4) | osize);
        if (inputBytes != 0)
        {
            s[o++] = transition.Input;
        }

        s[o] = (byte)(0x80 | index);
        _writer.Advance(size);
        return address;
    }

    // ReSharper disable once BadListLineBreaks
    private ulong WriteAny(long position, bool isFinal, ulong finalOutput, ReadOnlySpan<BuilderTransition> transitions)
    {
        int n = transitions.Length;
        int osize = isFinal ? PackedUInt.OutputSize(finalOutput) : 0;
        ulong minTarget = ulong.MaxValue;
        for (int i = 0; i < n; i++)
        {
            osize = Math.Max(osize, PackedUInt.OutputSize(transitions[i].Output));
            if (transitions[i].Target != 0 && transitions[i].Target < minTarget)
            {
                minTarget = transitions[i].Target;
            }
        }

        int count = n is >= 1 and <= 63 ? n : 0;
        int countBytes = count == 0 ? 1 : 0;
        int finalBytes = isFinal ? osize : 0;
        int baseSize = finalBytes + n * osize + n + 1 + countBytes + 1;
        int tsize = 1;
        if (minTarget != ulong.MaxValue)
        {
            while (tsize < 8 && PackedUInt.PackSize((ulong)(position + baseSize + n * tsize - 1) - minTarget) > tsize)
            {
                tsize++;
            }
        }

        int size = baseSize + n * tsize;
        ulong address = (ulong)(position + size - 1);
        Span<byte> s = _writer.GetSpan(size);
        int o = 0;
        if (isFinal)
        {
            PackedUInt.Write(s[o..], finalOutput, osize);
            o += osize;
        }

        for (int i = 0; i < n; i++)
        {
            PackedUInt.Write(s[o..], transitions[i].Output, osize);
            o += osize;
        }

        for (int i = 0; i < n; i++)
        {
            ulong delta = transitions[i].Target == 0 ? 0 : address - transitions[i].Target;
            PackedUInt.Write(s[o..], delta, tsize);
            o += tsize;
        }

        for (int i = 0; i < n; i++)
        {
            s[o++] = transitions[i].Input;
        }

        s[o++] = (byte)((tsize << 4) | osize);
        if (countBytes != 0)
        {
            s[o++] = n == 256 ? (byte)1 : (byte)n;
        }

        s[o] = (byte)((isFinal ? 0x40 : 0) | count);
        _writer.Advance(size);
        return address;
    }

    private sealed class Unfinished
    {
        public BuilderTransition[] Trans = new BuilderTransition[4];
        public int Count;
        public bool IsFinal;
        public ulong FinalOutput;
        public byte LastInput;
        public ulong LastOutput;

        public void Reset()
        {
            Count = 0;
            IsFinal = false;
            FinalOutput = 0;
            LastInput = 0;
            LastOutput = 0;
        }

        public void SetLast(byte input, ulong output)
        {
            LastInput = input;
            LastOutput = output;
        }

        public void CommitLast(ulong target)
        {
            if (Count == Trans.Length)
            {
                Array.Resize(ref Trans, Count * 2);
            }

            Trans[Count++] = new BuilderTransition { Input = LastInput, Output = LastOutput, Target = target };
        }

        public void AddOutputPrefix(ulong prefix)
        {
            checked
            {
                if (IsFinal)
                {
                    FinalOutput += prefix;
                }

                for (int i = 0; i < Count; i++)
                {
                    Trans[i].Output += prefix;
                }

                LastOutput += prefix;
            }
        }
    }
}
