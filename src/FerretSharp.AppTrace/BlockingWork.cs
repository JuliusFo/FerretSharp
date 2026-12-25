namespace FerretSharp.AppTrace;

/// <summary>
/// Commands to an app's diagnostics server and reading its stream block until the app answers – one halted at a breakpoint as long as it
/// is halted. On threads of their own: on the pool, a few halted apps held up everything else that runs there, detaching from them too.
/// </summary>
internal static class BlockingWork
{
    public static Task Run(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static Task<T> Run<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
