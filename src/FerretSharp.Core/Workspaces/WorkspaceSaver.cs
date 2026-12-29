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
    private readonly HashSet<Guid> _failed = [];

    /// <summary>What the save under way still has to write.</summary>
    private HashSet<Guid> _writing = [];

    /// <summary>
    /// The save that was waited for in vain (<see cref="SaveWithinAsync"/>): until it has ended, everything not written is only in memory
    /// – what a save under way still holds, and what changed since behind it.
    /// </summary>
    private Run? _unanswered;

    private sealed class Run
    {
        public bool Ended { get; set; }
    }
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

    /// <summary>
    /// The last save of this workspace failed, or does not answer: its state is only in memory (review 3.84.0 saved-state, GS2).
    /// </summary>
    public bool HasFailed(Guid workspaceId)
    {
        lock (_lock)
        {
            return IsUnsaved(workspaceId);
        }
    }

    /// <summary>A save was waited for in vain and has not ended yet: another one would only wait behind it.</summary>
    public bool IsUnanswered
    {
        get
        {
            lock (_lock)
            {
                return _unanswered is not null;
            }
        }
    }

    private bool IsUnsaved(Guid workspaceId) =>
        _failed.Contains(workspaceId) || _unanswered is not null && (_dirty.Contains(workspaceId) || _writing.Contains(workspaceId));

    /// <summary>
    /// Writes all dirty workspaces now and waits at most <paramref name="limit"/>: a share behind a silent VPN does not fail, it does not
    /// answer.
    /// </summary>
    public async Task SaveWithinAsync(TimeSpan limit)
    {
        var run = new Run();
        var flush = Task.Run(() => SaveAsync(run));
        if (await Task.WhenAny(flush, Task.Delay(limit, time)) == flush)
        {
            return;
        }

        List<Guid> waiting;
        lock (_lock)
        {
            if (run.Ended)
            {
                return; // just now
            }

            _unanswered = run;
            waiting = [.. _writing.Union(_dirty)];
        }

        if (current(waiting) is not [var first, ..]) // outside the lock: the manager's comes first
        {
            return;
        }

        lock (_lock)
        {
            if (_unanswered != run)
            {
                return;
            }

            Error = TextFormat.Format(WorkspaceText.SaveFailed, first.Name, CoreText.FileNotAnswering);
        }

        errorChanged();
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
            _failed.Remove(workspaceId);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> while nothing is being saved: a workspace deleted under a save that already held its state came
    /// back with the file (review 3.84.0 saved-state, GS6).
    /// </summary>
    public async Task BetweenSavesAsync(Func<Task> work)
    {
        await _gate.WaitAsync();
        try
        {
            await work();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Disconnected (the caller flushed before): nothing dirty but the workspaces of <paramref name="kept"/>, which could not be
    /// saved and are tried again as before.
    /// </summary>
    public void Reset(IReadOnlyCollection<Guid> kept)
    {
        lock (_lock)
        {
            _dirty.IntersectWith(kept);
            _failed.Clear();
            _failed.UnionWith(kept);
            if (_dirty.Count == 0)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    /// <summary>Writes all dirty workspaces now. Never throws: a failure stays dirty and sets <see cref="Error"/>.</summary>
    /// <remarks>
    /// Off the caller's thread: a workspace created or closed right before quitting saved from the UI thread, whose
    /// continuation waited for that thread while it waited in the app's exit for this gate – five seconds, and no session
    /// closed in order (review 3.83.0 windows, A29).
    /// </remarks>
    public Task FlushAsync() => Task.Run(() => SaveAsync());

    /// <param name="run">For <see cref="SaveWithinAsync"/>: which save it waits for.</param>
    private async Task SaveAsync(Run? run = null)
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
                _writing = [.. ids]; // never counted nowhere in between
                _dirty.Clear();
            }

            string? error = null;
            var writing = current(ids);
            for (var i = 0; i < writing.Count; i++)
            {
                var workspace = writing[i];
                lock (_lock)
                {
                    _writing = [.. writing.Skip(i).Select(w => w.Id)];
                }

                try
                {
                    await store.SaveAsync(workspace, CancellationToken.None);
                    lock (_lock)
                    {
                        if (!_dirty.Contains(workspace.Id)) // changed since: what is written is not what is in memory
                        {
                            _failed.Remove(workspace.Id);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Any failure (locked file, a value that does not serialize …): keep the changes for the next save and say so.
                    lock (_lock)
                    {
                        _dirty.Add(workspace.Id);
                        _failed.Add(workspace.Id);
                    }

                    error = TextFormat.Format(WorkspaceText.SaveFailed, workspace.Name, ex.Message);
                }
            }

            bool changed;
            lock (_lock)
            {
                _writing = [];
                run?.Ended = true;
                _unanswered = _unanswered == run ? null : _unanswered;

                // While something else is still unsaved, the notice stays.
                var shown = error ?? (_failed.Count > 0 || _unanswered is not null && _dirty.Count > 0 ? Error : null);
                changed = Error != shown;
                Error = shown;
            }

            if (changed)
            {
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
