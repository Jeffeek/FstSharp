using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FstSharp.Encoding;

internal readonly ref struct Node
{
    // measured on AMD Ryzen 9 9950X, .NET 10.0.15: scalar ties vector at n=8 and vector wins from n=16; must stay >= Vector128<byte>.Count, raise if a slower CPU says otherwise
    private const int _vectorThreshold = 16;
    private const int _kindEmpty = 0;
    private const int _kindOneTransNext = 1;
    private const int _kindOneTrans = 2;
    private const int _kindAnyTrans = 3;

    private readonly FstBytes _file;
    private readonly int _kind;
    private readonly ulong _address;
    private readonly ulong _start;
    private readonly int _tsize;
    private readonly int _osize;
    private readonly ulong _outputsStart;
    private readonly ulong _deltasStart;
    private readonly ulong _inputsStart;
    private readonly byte _input;
    private readonly ulong _output;
    private readonly ulong _target;

    public Node(FstBytes file, ulong address)
    {
        _file = file;
        if (address == FstFormat.EmptyAddress)
        {
            _kind = _kindEmpty;
            IsFinal = true;
            return;
        }

        // The root is range-checked by FstLayout.Parse; targets lie in [HeaderSize, start) by ResolveTarget and the OneTransNext guard.
        System.Diagnostics.Debug.Assert(address >= FstFormat.HeaderSize && address < file.Length - FstFormat.FooterSize);

        byte state = file[address];
        int index = state & 0x3F;
        _address = address;
        switch (state >> 6)
        {
            case 3:
            {
                _kind = _kindOneTransNext;
                ulong start = address;
                if (index == 0)
                {
                    start = Down(address, 1);
                    _input = file[start];
                }
                else
                {
                    _input = CommonInputs.FromIndex((byte)index);
                }

                if (start - 1 < FstFormat.HeaderSize)
                {
                    throw Corrupt("OneTransNext has no preceding node.");
                }

                _start = start;
                TransitionCount = 1;
                _target = start - 1;
                break;
            }

            case 2:
            {
                _kind = _kindOneTrans;
                ulong p = address;
                if (index == 0)
                {
                    p = Down(p, 1);
                    _input = file[p];
                }
                else
                {
                    _input = CommonInputs.FromIndex((byte)index);
                }

                p = Down(p, 1);
                byte pack = file[p];
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize > 8 || osize > 8)
                {
                    throw Corrupt("Pack width is greater than 8.");
                }

                p = Down(p, tsize);
                ulong delta = PackedUInt.Read(file.Slice(p, tsize), tsize);
                p = Down(p, osize);
                _output = PackedUInt.Read(file.Slice(p, osize), osize);
                _start = p;
                TransitionCount = 1;
                _target = ResolveTarget(delta, address, p);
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
                    int v = file[p];
                    n = v == 1 ? 256 : v;
                }

                p = Down(p, 1);
                byte pack = file[p];
                int tsize = pack >> 4;
                int osize = pack & 0xF;
                if (tsize is 0 or > 8 || osize > 8)
                {
                    throw Corrupt("Invalid pack widths.");
                }

                p = Down(p, n);
                _inputsStart = p;
                p = Down(p, n * tsize);
                _deltasStart = p;
                p = Down(p, n * osize);
                _outputsStart = p;
                if ((state & 0x40) != 0)
                {
                    IsFinal = true;
                    if (osize > 0)
                    {
                        p = Down(p, osize);
                        FinalOutput = PackedUInt.Read(file.Slice(p, osize), osize);
                    }
                }

                _start = p;
                TransitionCount = n;
                _tsize = tsize;
                _osize = osize;
                break;
            }
        }
    }

    public bool IsFinal { get; }

    public ulong FinalOutput { get; }

    public int TransitionCount { get; }

    // ReSharper disable once BadListLineBreaks
    public static bool TryLookup(FstBytes file, ulong root, ReadOnlySpan<byte> key, out ulong value)
    {
        ulong sum = 0;
        var node = new Node(file, root);
        foreach (byte t in key)
        {
            if (!node.FindTransition(t, out ulong output, out ulong target))
            {
                value = 0;
                return false;
            }

            sum += output;
            node = new Node(file, target);
        }

        value = node.IsFinal ? sum + node.FinalOutput : 0;
        return node.IsFinal;
    }

    private bool FindTransition(byte input, out ulong output, out ulong target)
    {
        output = 0;
        target = 0;
        switch (_kind)
        {
            case _kindEmpty:
                return false;
            case _kindAnyTrans:
            break;
            default:
                if (input != _input)
                {
                    return false;
                }

                output = _output;
                target = _target;
                return true;
        }

        int i = IndexOf(_file.Slice(_inputsStart, TransitionCount), input);
        if (i < 0)
        {
            return false;
        }

        ReadTransition(i, out output, out target);
        return true;
    }

    // ReSharper disable once BadListLineBreaks
    public void TransitionAt(int index, out byte input, out ulong output, out ulong target)
    {
        System.Diagnostics.Debug.Assert((uint)index < (uint)TransitionCount);
        if (_kind != _kindAnyTrans)
        {
            input = _input;
            output = _output;
            target = _target;
            return;
        }

        input = _file[_inputsStart + (ulong)index];
        ReadTransition(index, out output, out target);
    }

    public int LowerBound(byte input)
    {
        if (_kind != _kindAnyTrans)
        {
            return TransitionCount == 0 || _input >= input ? 0 : 1;
        }

        ReadOnlySpan<byte> inputs = _file.Slice(_inputsStart, TransitionCount);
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

    private void ReadTransition(int index, out ulong output, out ulong target)
    {
        output = _osize == 0 ? 0 : PackedUInt.Read(_file.Slice(_outputsStart + (ulong)(index * _osize), _osize), _osize);
        ulong delta = PackedUInt.Read(_file.Slice(_deltasStart + (ulong)(index * _tsize), _tsize), _tsize);
        target = ResolveTarget(delta, _address, _start);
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
