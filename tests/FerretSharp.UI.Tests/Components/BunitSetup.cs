using System.Runtime.CompilerServices;
using Bunit;

namespace FerretSharp.UI.Tests.Components;

/// <summary>
/// The waits of the component tests, set once for the assembly. Under load on the CI runners a synchronous
/// <c>WaitForAssertion</c> did not get its first check within bUnit's default second: the renderer's dispatcher had no
/// thread pool thread for it while the other tests ran in parallel ("the wait condition was never checked",
/// <c>DetailPaneViewTests.The_apply_shortcut_…</c>, red on main 2026-12-15). More threads from the start and a longer
/// timeout; a test that passes waits no longer than before, only a failing one takes up to the timeout. 5 s were too few for the first
/// use of Roslyn on a busy machine: <c>ProjectCodeChangeViewTests</c> failed in each of five suites run side by side (R34).
/// </summary>
internal static class BunitSetup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(30);
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount * 4), io);
    }
}
