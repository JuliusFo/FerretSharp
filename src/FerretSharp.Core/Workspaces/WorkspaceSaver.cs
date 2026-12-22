using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Workspaces;

/// <summary>
/// Saving the workspaces (R2, out of <see cref="WorkspaceManager"/>): which ones changed, a debounced save shortly after a
/// change (<see cref="WorkspaceManager.SaveDelay"/>), an immediate one on request. A failed save keeps the changes for
/// the next attempt and is reported (<see cref="Error"/>). Thread-safe.
/// </summary>
/// <param name="current">The current state of the given workspaces (the manager reads them under its lock).</param>
/// <param name="errorChanged">Raised when <see cref="Error"/> changed.</param>
internal sealed class WorkspaceSaver(
    IWorkspaceStore store, TimeProvider time, Func<IReadOnlyCollection<Guid>, IReadOnlyList<Workspace>> current, Action errorChanged)
{
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<Guid> _dirty = [];
    private ITimer? _timer;

    /// <summary>Set while a workspace could not be saved; cleared after the next successful save.</summary>
    public string? Error { get; private set; }

    public void MarkDirty(Guid workspaceId)
    {
        lock (_lock)
        {
            _dirty.Add(workspaceId);
        }
    }

    /// <summary>Saves the dirty workspaces after <see cref="WorkspaceManager.SaveDelay"/>; changes until then go along.</summary>
    public void Schedule() => Schedule(WorkspaceManager.SaveDelay);

    /// <summary>A failed save is tried again after this long by itself (a backup or virus scanner held the file).</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private void Schedule(TimeSpan delay)
    {
        lock (_lock)
        {
            _timer ??= time.CreateTimer(_ => _ = SaveAsync(), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The workspace is gone (deleted): nothing to save of it any more.</summary>
    public void Forget(Guid workspaceId)
    {
        lock (_lock)
        {
            _dirty.Remove(workspaceId);
        }
    }

    /// <summary>Disconnected: no timer, nothing dirty (the caller flushed before).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            _dirty.Clear();
        }
    }

    /// <summary>Writes all dirty workspaces now. Never throws: a failure stays dirty and sets <see cref="Error"/>.</summary>
    /// <remarks>
    /// Off the caller's thread: a workspace created or closed right before quitting saved from the UI thread, whose
    /// continuation waited for that thread while it waited in the app's exit for this gate – five seconds, and no session
    /// closed in order (review 3.83.0 windows, A29).
    /// </remarks>
    public Task FlushAsync() => Task.Run(SaveAsync);

    private async Task SaveAsync()
    {
        await _gate.WaitAsync();
        try
        {
            List<Guid> ids;
            lock (_lock)
            {
                _timer?.Dispose();
                _timer = null;
                ids = [.. _dirty];
                _dirty.Clear();
            }

            string? error = null;
            foreach (var workspace in current(ids))
            {
                try
                {
                    await store.SaveAsync(workspace, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // Any failure (locked file, a value that does not serialize …): keep the changes for the next save and say so.
                    MarkDirty(workspace.Id);
                    error = TextFormat.Format(WorkspaceText.SaveFailed, workspace.Name, ex.Message);
                }
            }

            if (Error != error)
            {
                Error = error;
                errorChanged();
            }

            if (error is not null)
            {
                // Not only at the next change or on quitting (review 3.44.0, A21): a crash meanwhile lost the state.
                Schedule(RetryDelay);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
