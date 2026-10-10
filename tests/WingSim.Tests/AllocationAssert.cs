namespace WingSim.Tests;

/// <summary>
/// Zero-allocation checks for hot paths. Tiered JIT / on-stack replacement and one-off lazy initialisation
/// can allocate on the test thread during the first runs of a loop (seen intermittently under the parallel
/// suite), so the body is repeated and the least-allocating run is reported: a genuine per-step allocation
/// shows up in every run.
/// </summary>
internal static class AllocationAssert
{
    public static long SteadyState(Action body, int runs = 4)
    {
        ArgumentNullException.ThrowIfNull(body);
        long least = long.MaxValue;
        for (int r = 0; r < runs; r++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
