using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FstSharp.Encoding;

// Range invariant behind the unchecked reads: node addresses lie in [HeaderSize, Length - FooterSize) (the root by FstLayout.Parse,
// targets by ResolveTarget and the OneTransNext guard), and Down keeps every field offset in [HeaderSize, address].
// So single-byte reads are in range, and 8-byte loads at a field offset end before the file does because FooterSize >= 8.
// Not a ref struct, so cursor frames can cache a decoded node; methods that read the file take it as a parameter.
// Packed to 40 bytes because every cursor frame holds one: the single-transition kinds and AnyTrans share two slots.
internal readonly struct Node
{
    // measured on AMD Ryzen 9 9950X, .NET 10.0.15: scalar ties vector at n=8 and vector wins from n=16; must stay >= Vector128<byte>.Count, raise if a slower CPU says otherwise
    private const int _vectorThreshold = 16;
    private const byte _kindEmpty = 0;
    private const byte _kindOneTransNext = 1;
    private const byte _kindOneTrans = 2;
    private const byte _kindAnyTrans = 3;

    private readonly ulong _start; // AnyTrans: lowest field offset (final output, if any, starts here)
    private readonly ulong _inputsOrOutput; // AnyTrans: inputs offset; single-transition kinds: the output
    private readonly ulong _addressOrTarget; // AnyTrans: node address; single-transition kinds: the target
    private readonly byte _kind;
    private readonly byte _tsize;
    private readonly byte _osize;
    private readonly byte _input; // single-transition kinds only

    public Node(FstBytes file, ulong address)
    {
        if (address == FstFormat.EmptyAddress)
        {
            _kind = _kindEmpty;
            IsFinal = true;
            return;
        }

        Debug.Assert(address >= FstFormat.HeaderSize && address < file.Length - FstFormat.FooterSize);

        byte state = file.At(address);
        int index = state & 0x3F;
        switch (state >> 6)
        {
            case 3:
            {
                _kind = _kindOneTransNext;
                ulong start = address;
                if (index == 0)
                {
                    start = Down(address, 1);
                    _input = file.At(start);
                }
                else
                {
                    _input = CommonInputs.FromIndex((byte)index);
                }

                if (start - 1 < FstFormat.HeaderSize)
                {
                    throw Corrupt("OneTransNext has no preceding node.");
                }

                TransitionCount = 1;
                _addressOrTarget = start - 1;
                break;
            }

            case 2:
            {
                _kind = _kindOneTrans;
                ulong p = address;
                if (index == 0)
                {
                    p = Down(p, 1);
                    _input = file.At(p);
                }
                else
                {
                    _input = CommonInputs.FromIndex((byte)index);
                }

                p = Down(p, 1);
                byte pack = file.At(p);
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize > 8 || osize > 8)
                {
                    throw Corrupt("Pack width is greater than 8.");
                }

                p = Down(p, tsize);
                ulong delta = PackedUInt.ReadUnchecked(file, p, tsize);
                p = Down(p, osize);
                _inputsOrOutput = PackedUInt.ReadUnchecked(file, p, osize);
                TransitionCount = 1;
                _addressOrTarget = ResolveTarget(delta, address, p);
                break;
            }

            default:
            {
                _kind = _kindAnyTrans;
                int n = index;
                ulong p = address;
                if (n == 0)
                {
                    p = Down(p, 1);
                    int v = file.At(p);
                    n = v == 1 ? 256 : v;
                }

                p = Down(p, 1);
                byte pack = file.At(p);
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize is 0 or > 8 || osize > 8)
                {
                    throw Corrupt("Invalid pack widths.");
                }

                p = Down(p, n);
                _inputsOrOutput = p;
                p = Down(p, n * tsize);
                p = Down(p, n * osize);
                if ((state & 0x40) != 0)
                {
                    IsFinal = true;
                    if (osize > 0)
                    {
                        p = Down(p, osize);
                    }
                }

                _start = p;
                _addressOrTarget = address;
                TransitionCount = n;
                _tsize = (byte)tsize;
                _osize = (byte)osize;
                break;
            }
        }
    }

    public bool IsFinal { get; }

    public int TransitionCount { get; }

    // Only a final AnyTrans node with osize > 0 stores a final output, at _start; read it on demand.
    public ulong FinalOutput(FstBytes file) => IsFinal && _osize > 0 ? PackedUInt.ReadUnchecked(file, _start, _osize) : 0;

    // ReSharper disable once BadListLineBreaks
    public static bool TryLookup(FstBytes file, ulong root, ReadOnlySpan<byte> key, out ulong value)
    {
        ulong sum = 0;
        ulong address = root;
        // A OneTransNext fast path here was measured and rejected: hits -9% at 20k, flat at 1M, misses +35-44%.
        foreach (byte t in key)
        {
            if (address == FstFormat.EmptyAddress || !Step(file, ref address, t, ref sum))
            {
                value = 0;
                return false;
            }
        }

        var node = new Node(file, address);
        value = node.IsFinal ? sum + node.FinalOutput(file) : 0;
        return node.IsFinal;
    }

    // ReSharper disable once BadListLineBreaks
    public void TransitionAt(FstBytes file, int index, out byte input, out ulong output, out ulong target)
    {
        Debug.Assert((uint)index < (uint)TransitionCount);
        if (_kind != _kindAnyTrans)
        {
            input = _input;
            output = _inputsOrOutput;
            target = _addressOrTarget;
            return;
        }

        // Layout below the inputs: deltas (n * tsize), then outputs (n * osize).
        ulong inputs = _inputsOrOutput;
        ulong deltas = inputs - (ulong)(TransitionCount * _tsize);
        ulong outputs = deltas - (ulong)(TransitionCount * _osize);
        input = file.At(inputs + (ulong)index);
        output = PackedUInt.ReadUnchecked(file, outputs + (ulong)(index * _osize), _osize);
        ulong delta = PackedUInt.ReadUnchecked(file, deltas + (ulong)(index * _tsize), _tsize);
        target = ResolveTarget(delta, _addressOrTarget, _start);
    }

    public int LowerBound(FstBytes file, byte input)
    {
        if (_kind != _kindAnyTrans)
        {
            return TransitionCount == 0 || _input >= input ? 0 : 1;
        }

        ReadOnlySpan<byte> inputs = file.SliceUnchecked(_inputsOrOutput, TransitionCount);
        int low = 0;
        int high = inputs.Length;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            if (inputs[mid] < input)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    // One lookup step: same validation, in the same order, as the constructor plus the old FindTransition,
    // but decodes only the fields this step needs and keeps no Node struct alive.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Step(FstBytes file, ref ulong address, byte input, ref ulong sum)
    {
        ulong a = address;
        Debug.Assert(a >= FstFormat.HeaderSize && a < file.Length - FstFormat.FooterSize);
        byte state = file.At(a);
        int index = state & 0x3F;
        ulong p = a;
        byte actual;
        switch (state >> 6)
        {
            case 3:
            {
                if (index == 0)
                {
                    p = Down(p, 1);
                    actual = file.At(p);
                }
                else
                {
                    actual = CommonInputs.FromIndex((byte)index);
                }

                if (p - 1 < FstFormat.HeaderSize)
                {
                    throw Corrupt("OneTransNext has no preceding node.");
                }

                if (input != actual)
                {
                    return false;
                }

                address = p - 1;
                return true;
            }

            case 2:
            {
                if (index == 0)
                {
                    p = Down(p, 1);
                    actual = file.At(p);
                }
                else
                {
                    actual = CommonInputs.FromIndex((byte)index);
                }

                p = Down(p, 1);
                byte pack = file.At(p);
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize > 8 || osize > 8)
                {
                    throw Corrupt("Pack width is greater than 8.");
                }

                p = Down(p, tsize);
                ulong delta = PackedUInt.ReadUnchecked(file, p, tsize);
                p = Down(p, osize);
                ulong output = PackedUInt.ReadUnchecked(file, p, osize);
                ulong target = ResolveTarget(delta, a, p);
                if (input != actual)
                {
                    return false;
                }

                sum += output;
                address = target;
                return true;
            }

            default:
            {
                int n = index;
                if (n == 0)
                {
                    p = Down(p, 1);
                    int v = file.At(p);
                    n = v == 1 ? 256 : v;
                }

                p = Down(p, 1);
                byte pack = file.At(p);
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize is 0 or > 8 || osize > 8)
                {
                    throw Corrupt("Invalid pack widths.");
                }

                p = Down(p, n);
                ulong inputsStart = p;
                p = Down(p, n * tsize);
                ulong deltasStart = p;
                p = Down(p, n * osize);
                ulong outputsStart = p;
                if ((state & 0x40) != 0 && osize > 0)
                {
                    p = Down(p, osize);
                }

                int i = IndexOf(file.SliceUnchecked(inputsStart, n), input);
                if (i < 0)
                {
                    return false;
                }

                ulong delta = PackedUInt.ReadUnchecked(file, deltasStart + (ulong)(i * tsize), tsize);
                sum += PackedUInt.ReadUnchecked(file, outputsStart + (ulong)(i * osize), osize);
                address = ResolveTarget(delta, a, p);
                return true;
            }
        }
    }

    private static int IndexOf(ReadOnlySpan<byte> inputs, byte input)
    {
        int n = inputs.Length;
        if (n < _vectorThreshold || !Vector128.IsHardwareAccelerated)
        {
            for (int i = 0; i < n; i++)
            {
                byte candidate = inputs[i];
                if (candidate == input)
                {
                    return i;
                }

                if (candidate > input)
                {
                    break;
                }
            }

            return -1;
        }

        ref byte start = ref MemoryMarshal.GetReference(inputs);
        if (Vector256.IsHardwareAccelerated && n >= Vector256<byte>.Count)
        {
            var target = Vector256.Create(input);
            int last = n - Vector256<byte>.Count;
            for (int i = 0; i < last; i += Vector256<byte>.Count)
            {
                uint mask = Vector256.Equals(Vector256.LoadUnsafe(ref start, (nuint)i), target).ExtractMostSignificantBits();
                if (mask != 0)
                {
                    return i + BitOperations.TrailingZeroCount(mask);
                }
            }

            uint tail = Vector256.Equals(Vector256.LoadUnsafe(ref start, (nuint)last), target).ExtractMostSignificantBits();
            return tail == 0 ? -1 : last + BitOperations.TrailingZeroCount(tail);
        }

        var target128 = Vector128.Create(input);
        int last128 = n - Vector128<byte>.Count;
        for (int i = 0; i < last128; i += Vector128<byte>.Count)
        {
            uint mask = Vector128.Equals(Vector128.LoadUnsafe(ref start, (nuint)i), target128).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return i + BitOperations.TrailingZeroCount(mask);
            }
        }

        uint tail128 = Vector128.Equals(Vector128.LoadUnsafe(ref start, (nuint)last128), target128).ExtractMostSignificantBits();
        return tail128 == 0 ? -1 : last128 + BitOperations.TrailingZeroCount(tail128);
    }

    private static ulong ResolveTarget(ulong delta, ulong address, ulong start)
    {
        if (delta == 0)
        {
            return FstFormat.EmptyAddress;
        }

        if (delta <= address - start || delta > address - FstFormat.HeaderSize)
        {
            throw Corrupt("Transition target is out of range.");
        }

        return address - delta;
    }

    private static ulong Down(ulong p, int amount)
    {
        if ((ulong)amount > p - FstFormat.HeaderSize)
        {
            throw Corrupt("Node field reaches into the header.");
        }

        return p - (ulong)amount;
    }

    private static InvalidDataException Corrupt(string message) => new(message);
}
