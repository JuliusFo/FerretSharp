using System.Collections.Concurrent;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Testing;

/// <summary>Workspace files in memory. Thread-safe: the debounced saver writes from a timer thread while a test reads.</summary>
public sealed class InMemoryWorkspaceStore : IWorkspaceStore
{
    private int _saveCount;
    private Exception? _failNextSave;

    public ConcurrentDictionary<Guid, Workspace> Saved { get; } = [];

    public List<string> LoadErrors { get; } = [];

    /// <summary>Thrown by the next save, then reset.</summary>
    public Exception? FailNextSave
    {
        get => Volatile.Read(ref _failNextSave);
        set => Volatile.Write(ref _failNextSave, value);
    }

    /// <summary>Thrown by every save until it is reset: the disk is full, the file is held.</summary>
    public Exception? FailSaves { get; set; }

    /// <summary>Held at the start of a save; completes at once unless a test holds it.</summary>
    public Func<Workspace, Task>? OnSave { get; set; }

    public int SaveCount => Volatile.Read(ref _saveCount);

    public Task<WorkspaceLoadResult> LoadAsync(Guid connectionId, CancellationToken cancellationToken, bool waitForHeld = true) =>
        Task.FromResult(new WorkspaceLoadResult(Saved.Values.Where(w => w.ConnectionId == connectionId).ToList(), LoadErrors.ToList()));

    public async Task SaveAsync(Workspace workspace, CancellationToken cancellationToken)
    {
        if (OnSave is { } hold)
        {
            await hold(workspace);
        }

        if ((Interlocked.Exchange(ref _failNextSave, null) ?? FailSaves) is { } failure)
        {
            throw failure;
        }

        Interlocked.Increment(ref _saveCount);
        Saved[workspace.Id] = workspace;
    }

    /// <summary>Thrown by every delete until it is reset: another program holds the file.</summary>
    public Exception? FailDeletes { get; set; }

    /// <summary>Held at the start of a delete, as <see cref="OnSave"/>.</summary>
    public Func<Task>? OnDelete { get; set; }

    public async Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (OnDelete is { } hold)
        {
            await hold();
        }

        if (FailDeletes is { } failure)
        {
            throw failure;
        }

        Saved.TryRemove(workspaceId, out _);
    }

    public Task<IReadOnlyList<string>> DeleteForConnectionAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        foreach (var id in Saved.Values.Where(w => w.ConnectionId == connectionId).Select(w => w.Id).ToList())
        {
            Saved.TryRemove(id, out _);
        }

        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}
