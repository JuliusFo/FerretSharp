using System.Collections.Concurrent;

namespace FerretSharp.AppTrace;

/// <summary>
/// Commands to an app's diagnostics server (starting and stopping a session), one at a time per app. With two waiting at once while
/// the app was halted – the listing of its methods starting, the trace stopping – it answered neither them nor any later attach once it
/// ran on, until it was restarted (reproduced: 8 of 8 apps within 12 rounds; one after the other: none in 96).
/// </summary>
/// <remarks>Blocks as long as a halted app holds the one before: only on a thread of <see cref="BlockingWork"/>.</remarks>
internal static class AppCommands
{
    private static readonly ConcurrentDictionary<int, Lock> s_locks = new();

    public static T Run<T>(int processId, Func<T> command)
    {
        lock (s_locks.GetOrAdd(processId, _ => new Lock()))
        {
            return command();
        }
    }

    public static void Run(int processId, Action command) => Run(processId, () =>
    {
        command();
        return true;
    });
}
