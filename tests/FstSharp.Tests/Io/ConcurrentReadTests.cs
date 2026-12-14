using FstSharp.Collections;

namespace FstSharp.Tests.Io;

public sealed class ConcurrentReadTests
{
    private const int _keyCount = 20000;
    private const int _threads = 8;
    private const int _operations = 20000;

    private static void AssertNoFailures(System.Collections.Concurrent.ConcurrentQueue<string> failures) =>
        Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures.Take(3)));

    [Fact]
    public void MemoryAndMappedMapsSurviveConcurrentReads()
    {
        SortedDictionary<byte[], ulong> entries = MappedFileTests.RandomEntries(_keyCount, 31);
        byte[] bytes = MappedFileTests.Build(entries, hasOutputs: true);
        var oracle = new ReadOracle([.. entries.Keys], [.. entries.Values]);

        using (var memory = FstMap.Open(bytes))
        {
            Assert.Null(oracle.CheckFullStream(memory));
            AssertNoFailures(oracle.RunThreads(memory, _threads, _operations, drainAll: true));
        }

        MappedFileTests.WithTempFile(bytes,
            path =>
            {
                using var mapped = FstMap.OpenFile(path);
                AssertNoFailures(oracle.RunThreads(mapped, _threads, _operations, drainAll: true));
            });
    }
}
