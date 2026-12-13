using BenchmarkDotNet.Attributes;

namespace FstSharp.Benchmarks;

[MemoryDiagnoser]
public class TrivialBenchmark
{
    private int _value = 1;

    [Benchmark]
    public int Increment() => ++_value;
}
