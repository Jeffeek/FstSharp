using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using BenchmarkDotNet.Attributes;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
// ReSharper disable once ClassCanBeSealed.Global
public class TransitionLookupBenchmarks
{
    private const int _probeCount = 1024;

    private byte[] _inputs = [];
    private byte[] _probes = [];

    // ReSharper disable BadListLineBreaks
    [Params(4, 8, 16, 32, 64, 128, 256)]
    // ReSharper restore BadListLineBreaks
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    public int N { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(12345 + N);
        byte[] all = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            all[i] = (byte)i;
        }

        random.Shuffle(all);
        _inputs = [.. all.AsSpan(0, N)];
        Array.Sort(_inputs);
        var present = new HashSet<byte>(_inputs);
        byte[] absent = [.. Enumerable.Range(0, 256).Select(static i => (byte)i).Where(b => !present.Contains(b))];
        _probes = new byte[_probeCount];
        for (int i = 0; i < _probeCount; i++)
        {
            bool hit = absent.Length == 0 || (i & 1) == 0;
            _probes[i] = hit ? _inputs[random.Next(N)] : absent[random.Next(absent.Length)];
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = _probeCount)]
    public int Scalar()
    {
        ReadOnlySpan<byte> inputs = _inputs;

        int sum = 0;
        foreach (byte input in inputs)
        {
            sum += ScalarIndexOf(inputs, input);
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int Bcl()
    {
        ReadOnlySpan<byte> inputs = _inputs;

        int sum = 0;
        foreach (byte input in inputs)
        {
            sum += inputs.IndexOf(input);
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public int Vector()
    {
        ReadOnlySpan<byte> inputs = _inputs;

        int sum = 0;
        foreach (byte input in inputs)
        {
            sum += VectorIndexOf(inputs, input);
        }

        return sum;
    }

    private static int ScalarIndexOf(ReadOnlySpan<byte> inputs, byte input)
    {
        for (int i = 0; i < inputs.Length; i++)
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

    private static int VectorIndexOf(ReadOnlySpan<byte> inputs, byte input)
    {
        int n = inputs.Length;
        if (!Vector128.IsHardwareAccelerated || n < Vector128<byte>.Count)
        {
            return ScalarIndexOf(inputs, input);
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
}
