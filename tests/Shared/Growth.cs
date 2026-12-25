using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FerretSharp.Testing;

/// <summary>
/// "Read in one pass" without a limit in seconds: those limits failed when the machine was busy with other test runs
/// (review 3.83.0 schema-compare-audit, C12). Compares the CPU time of the thread, not the time on the clock: under load a long
/// run is interrupted far more often than a short one – twelve test runs at once made linear work look 80 times slower at
/// eight times the size.
/// </summary>
internal static class Growth
{
    private const int Factor = 8;

    /// <summary>Between 8 (linear) and 64 (quadratic), with room for the garbage collector and cold caches.</summary>
    private const int Limit = 32;

    /// <summary>Runs the work at <paramref name="size"/> and at eight times that and compares the cheapest runs of each.</summary>
    /// <param name="size">Large enough for a few milliseconds, else the noise decides.</param>
    /// <param name="prepare">Builds the input for a size, not measured.</param>
    public static void AssertLinear<T>(int size, Func<int, T> prepare, Action<T> work) =>
        AssertLinearAsync(size, prepare, input =>
        {
            work(input);
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();

    /// <inheritdoc cref="AssertLinear"/>
    /// <param name="work">Asynchronous by its signature only: it has to end on the thread it began on, whose time counts.</param>
    public static Task AssertLinearAsync<T>(int size, Func<int, T> prepare, Func<T, Task> work)
    {
        var (small, large) = (prepare(size), prepare(size * Factor));
        Cost(small); // compiled, caches filled
        // Three first: a collection in the only small run would double it and let quadratic work pass.
        var (low, high) = (Math.Min(Cost(small), Math.Min(Cost(small), Cost(small))), long.MaxValue);
        for (var i = 0; i < 5; i++)
        {
            low = Math.Min(low, Cost(small));
            high = Math.Min(high, Cost(large));
            if (high / Limit < low)
            {
                return Task.CompletedTask;
            }
        }

        Assert.Fail($"{size * Factor} cost {(double)high / low:N0} times as much as {size}: more than linear.");
        return Task.CompletedTask;

        long Cost(T input)
        {
            var before = ThreadCost();
            var done = work(input);
            var after = ThreadCost();
            Assert.True(done.IsCompleted, "The work went on on another thread.");
            done.GetAwaiter().GetResult();
            return after - before;
        }
    }

    /// <summary>CPU time this thread has used so far; the unit differs by system.</summary>
    private static long ThreadCost()
    {
        if (OperatingSystem.IsWindows())
        {
            return QueryThreadCycleTime(GetCurrentThread(), out var cycles) ? (long)cycles : throw new InvalidOperationException("No thread cycles.");
        }

        return OperatingSystem.IsLinux() && ClockGetTime(ThreadCpuTime, out var time) == 0
            ? checked((time.Seconds * 1_000_000_000) + time.Nanoseconds)
            : Stopwatch.GetTimestamp();
    }

    private const int ThreadCpuTime = 3; // CLOCK_THREAD_CPUTIME_ID

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out TimeSpec time);
}
