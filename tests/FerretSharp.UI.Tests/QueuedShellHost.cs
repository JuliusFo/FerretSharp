using System.Collections.Concurrent;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests;

/// <summary>
/// The UI thread of <see cref="ShellController"/> in the tests: work from events waits until a test works it off
/// (<see cref="Pump"/>) on its own thread – events arrive on pool threads, and the shell's state is the UI thread's alone.
/// Work started while pumping runs at once, like Blazor's dispatcher does on its own thread. An exception is thrown, not
/// shown, so the test sees it.
/// </summary>
internal sealed class QueuedShellHost : IShellHost
{
    private readonly ConcurrentQueue<Func<Task>> _queue = new();
    private int _pumping = -1;

    public void Run(Func<Task> work)
    {
        if (Environment.CurrentManagedThreadId == Volatile.Read(ref _pumping))
        {
            RunNow(work);
        }
        else
        {
            _queue.Enqueue(work);
        }
    }

    public Task InvokeAsync(Func<Task> work) => work();

    public void Render()
    {
    }

    /// <summary>Runs what waits, and what that starts, on the calling thread.</summary>
    public void Pump()
    {
        Volatile.Write(ref _pumping, Environment.CurrentManagedThreadId);
        try
        {
            while (_queue.TryDequeue(out var work))
            {
                RunNow(work);
            }
        }
        finally
        {
            Volatile.Write(ref _pumping, -1);
        }
    }

    private static void RunNow(Func<Task> work)
    {
        try
        {
            work().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
    }
}
