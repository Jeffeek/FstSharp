using System.Diagnostics;
using System.Numerics;

namespace FstSharp.Encoding;

internal static class PackedUInt
{
    public static int PackSize(ulong value) => value == 0 ? 1 : (71 - BitOperations.LeadingZeroCount(value)) >> 3;

    public static int OutputSize(ulong value) => value == 0 ? 0 : PackSize(value);

    public static void Write(Span<byte> destination, ulong value, int width)
    {
        Debug.Assert(width is >= 0 and <= 8);
        Debug.Assert(width == 8 || value >> (width * 8) == 0);
        for (int i = 0; i < width; i++)
        {
            destination[i] = (byte)(value >> (i * 8));
        }
    }

    // One unaligned 8-byte load plus a mask; the caller guarantees offset + 8 is inside the file.
    public static ulong ReadUnchecked(FstBytes file, ulong offset, int width)
    {
        Debug.Assert(width is >= 0 and <= 8);
        int half = width << 2;
        // Two half shifts so width 8 gives a full mask and width 0 gives zero, without a branch.
        return file.ReadUInt64Unchecked(offset) & (((1UL << half) << half) - 1);
    }

    public static ulong Read(ReadOnlySpan<byte> source, int width)
    {
        Debug.Assert(width is >= 0 and <= 8);
        ulong value = 0;
        for (int i = 0; i < width; i++)
        {
            value |= (ulong)source[i] << (i * 8);
        }

        return value;
    }
}
