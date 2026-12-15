namespace FstSharp.Tests;

internal static class Allocations
{
    /// <summary>Bytes allocated on this thread by <paramref name="body"/>, minimum over several attempts.</summary>
    /// <remarks>
    /// One-off runtime allocations (tiered JIT/OSR, coverage instrumentation) show up in a single attempt only;
    /// a real per-call allocation shows up in every attempt, so the minimum keeps the check strict but not flaky.
    /// </remarks>
    public static long Min(Action body, int attempts = 5)
    {
        long min = long.MaxValue;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            min = Math.Min(min, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return min;
    }
}
