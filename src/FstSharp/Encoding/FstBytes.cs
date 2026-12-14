using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FstSharp.Encoding;

internal readonly ref struct FstBytes
{
    private readonly ref readonly byte _start;

    public FstBytes(ReadOnlySpan<byte> span)
    {
        _start = ref MemoryMarshal.GetReference(span);
        Length = (ulong)span.Length;
    }

    public unsafe FstBytes(byte* pointer, ulong length)
    {
        _start = ref *pointer;
        Length = length;
    }

    public ulong Length { get; }

    public byte this[ulong offset]
    {
        get
        {
            if (offset >= Length)
            {
                ThrowOutOfRange();
            }

            return Unsafe.Add(ref Unsafe.AsRef(in _start), (nuint)offset);
        }
    }

    // The unchecked reads below are for Node, which only passes offsets it has validated; see the invariant in Node.
    public byte At(ulong offset)
    {
        Debug.Assert(offset < Length);
        return Unsafe.Add(ref Unsafe.AsRef(in _start), (nuint)offset);
    }

    public ulong ReadUInt64Unchecked(ulong offset)
    {
        Debug.Assert(offset <= Length && Length - offset >= 8);
        ulong value = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref Unsafe.AsRef(in _start), (nuint)offset));
        return BitConverter.IsLittleEndian ? value : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);
    }

    public ReadOnlySpan<byte> SliceUnchecked(ulong offset, int length)
    {
        Debug.Assert(offset <= Length && (ulong)length <= Length - offset);
        return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref Unsafe.AsRef(in _start), (nuint)offset), length);
    }

    public ReadOnlySpan<byte> Slice(ulong offset, int length)
    {
        if (offset > Length || (ulong)length > Length - offset)
        {
            ThrowOutOfRange();
        }

        return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref Unsafe.AsRef(in _start), (nuint)offset), length);
    }

    [
        DoesNotReturn,
        MethodImpl(MethodImplOptions.NoInlining)
    ]
    private static void ThrowOutOfRange() => throw new InvalidDataException("Read is outside the file.");
}
