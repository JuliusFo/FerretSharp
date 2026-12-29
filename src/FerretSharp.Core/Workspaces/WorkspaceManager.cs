using System.Text.Json;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.IO;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Workspaces;

/// <summary>
/// Workspaces of the connected profile: which are open, which is active, and one database session per open
/// workspace (ACTION = workspace name), opened on first use (<see cref="WorkspaceSessions"/>). Changes are saved shortly
/// after they happen (<see cref="SaveDelay"/>) and immediately on structural changes (create, close, reopen, detach)
/// (<see cref="WorkspaceSaver"/>).
/// </summary>
public sealed class WorkspaceManager : IAsyncDisposable
{
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private const string DefaultNamePrefix = "Workspace ";

    private readonly IWorkspaceStore _store;
    private readonly TimeProvider _time;
    private readonly WorkspaceSessions _sessions;
    private readonly WorkspaceSaver _saver;

    /// <summary>Guards the registry; taken before the sessions' own lock, never the other way round.</summary>
    private readonly Lock _lock = new();
    private List<Workspace> _workspaces = [];

    /// <summary>Workspaces that could not be saved before their connection was closed: they come back from here, not from the file.</summary>
    private List<Workspace> _kept = [];
    private Guid? _activeId;
    private ConnectionProfile? _profile;

    public WorkspaceManager(IWorkspaceStore store, ConnectionManager connections, IDatabaseConnector connector, TimeProvider? timeProvider = null)
    {
        _store = store;
        _time = timeProvider ?? TimeProvider.System;
        _sessions = new WorkspaceSessions(connections, connector, _time);
        _saver = new WorkspaceSaver(store, _time, Current, RaiseChanged);
    }

    /// <summary>Raised when the set of workspaces, their names or the active one changed; may fire on a background thread.</summary>
    public event Action? Changed;

    public ConnectionProfile? Profile
    {
        get
        {
            lock (_lock)
            {
                return _profile;
            }
        }
    }

    /// <summary>Open workspaces in bar order: the pinned ones first (WP-39), each group in its own order.</summary>
    public IReadOnlyList<Workspace> Open
    {
        get
        {
            lock (_lock)
            {
                return OpenOrdered();
            }
        }
    }

    /// <summary>Closed workspaces, most recently used first.</summary>
    public IReadOnlyList<Workspace> Closed
    {
        get
        {
            lock (_lock)
            {
                return _workspaces.Where(w => !w.IsOpen).OrderByDescending(w => w.LastActive).ToList();
            }
        }
    }

    public Workspace? Active
    {
        get
        {
            lock (_lock)
            {
                return _workspaces.FirstOrDefault(w => w.Id == _activeId);
            }
        }
    }

    /// <summary>Workspace files that could not be read on attach.</summary>
    public IReadOnlyList<string> LoadErrors { get; private set; } = [];

    /// <summary>Set while a workspace could not be saved; cleared after the next successful save.</summary>
    public string? SaveError => _saver.Error;

    /// <summary>
    /// The workspaces whose last save failed, also after <see cref="DetachAsync"/> until <see cref="AttachAsync"/> of the same
    /// profile takes them up again: their state is only in memory and gone with this manager (review 3.84.0 saved-state, GS2).
    /// </summary>
    public IReadOnlyList<Workspace> Unsaved
    {
        get
        {
            lock (_lock)
            {
                return [.. _workspaces.Concat(_kept).Where(w => _saver.HasFailed(w.Id))];
            }
        }
    }

    /// <summary>
    /// How long connecting, disconnecting, closing a workspace and quitting wait for the files; behind a silent VPN a share answers after
    /// its timeout.
    /// </summary>
    public static readonly TimeSpan SaveWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Writes all pending changes now and waits at most <paramref name="limit"/>; what is not written by then counts as
    /// <see cref="Unsaved"/> until it is.
    /// </summary>
    public Task SaveWithinAsync(TimeSpan limit) => _saver.SaveWithinAsync(limit);

    /// <summary>Transaction of the workspace's session; null while the session is not open (yet).</summary>
    public TransactionInfo? TransactionOf(Guid workspaceId) => _sessions.Connection(workspaceId)?.Transaction;

    /// <summary>The uncommitted writes of the workspace's transaction (status bar, undo); empty while the session is not open.</summary>
    public IReadOnlyList<WriteAction> ActionsOf(Guid workspaceId) => _sessions.Connection(workspaceId)?.Editor.Actions ?? [];

    /// <summary>Since when a cancelled call still holds the workspace's session (<see cref="IDatabaseConnection.CancelUnansweredSince"/>).</summary>
    public DateTimeOffset? CancelUnansweredSince(Guid workspaceId) => _sessions.Connection(workspaceId)?.CancelUnansweredSince;

    /// <summary>The tag of the workspace's open session (WP-52); null while none is open.</summary>
    public string? SessionTagOf(Guid workspaceId) => _sessions.Connection(workspaceId)?.SessionTag;

    /// <summary>The open workspace whose session carries the tag (a lock holder or blocker that is one of ours, WP-52).</summary>
    public Workspace? FindBySessionTag(string? tag) =>
        string.IsNullOrEmpty(tag) ? null : Open.FirstOrDefault(w => SessionTagOf(w.Id) == tag);

    /// <summary>The writes taken back that can be applied again (redo, WP-30), the next one first.</summary>
    public IReadOnlyList<WriteAction> UndoneOf(Guid workspaceId) => _sessions.Connection(workspaceId)?.Editor.Undone ?? [];

    /// <summary>
    /// Whether the workspace may write: always on profiles without the read-only lock, on locked profiles (Prod by
    /// default) only after <see cref="UnlockAsync"/>.
    /// </summary>
    public bool IsWritable(Guid workspaceId) => _sessions.IsWritable(workspaceId);

    /// <summary>A workspace of a read-only profile that the user unlocked for writing (shown prominently).</summary>
    public bool IsUnlocked(Guid workspaceId) => _sessions.IsUnlocked(workspaceId);

    /// <summary>
    /// Unlocks one workspace of a read-only profile for writing (WP-10): its session leaves the read-only transaction.
    /// Per workspace and never saved – closing the workspace, disconnecting or reconnecting locks it again.
    /// </summary>
    public async Task UnlockAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!_sessions.MarkUnlocked(workspaceId))
        {
            return;
        }

        try
        {
            // A session opened from now on stays unlocked; one already open (or opening) is unlocked here.
            var connection = await GetConnectionAsync(workspaceId, cancellationToken);
            await connection.StopReadOnlySnapshotsAsync(cancellationToken);
        }
        catch
        {
            if (_sessions.LockAfterFailedUnlock(workspaceId) is { } unprotected)
            {
                _ = WorkspaceSessions.CloseAsync(unprotected); // the next one opens locked
            }

            throw;
        }

        RaiseChanged();
    }

    /// <summary>
    /// Locks an unlocked workspace again: its session goes back into a read-only transaction. A writing transaction
    /// must be committed or rolled back first.
    /// </summary>
    /// <exception cref="RefusedException">A writing transaction is still open.</exception>
    public async Task LockAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            await _sessions.LockAsync(workspaceId, cancellationToken);
        }
        finally
        {
            RaiseChanged();
        }
    }

    /// <summary>Workspace sessions that are open (for the keep-alive); sessions still opening or failed are left out.</summary>
    public IReadOnlyList<IDatabaseConnection> OpenSessions() => _sessions.Open();

    public Workspace? Find(Guid workspaceId)
    {
        lock (_lock)
        {
            return Get(workspaceId);
        }
    }

    /// <summary>
    /// Loads the workspaces of <paramref name="profile"/>. Makes sure one is open: reopens the most recently used one,
    /// or creates "Workspace 1". The most recently active open workspace becomes active.
    /// </summary>
    public async Task AttachAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        await DetachCoreAsync(keepAheadOf: profile);
        var result = await _store.LoadAsync(profile.Id, cancellationToken);
        lock (_lock)
        {
            _profile = profile;
            _sessions.Attach(profile);
            _workspaces = WithKept(result.Workspaces, profile.Id);
            _kept = [];
            LoadErrors = result.Errors;

            var chosen = WillBeActive(_workspaces);
            var active = chosen switch
            {
                null => NewWorkspace(NextName()),
                { IsOpen: false } closed => closed with { IsOpen = true, Order = NextOrder() },
                var open => open,
            };
            if (chosen is null && LoadErrors.Count > 0)
            {
                _workspaces.Add(active); // stands in for one whose file cannot be read: kept once it is used (review 3.84.0 saved-state, GS5)
            }
            else if (!ReferenceEquals(active, chosen))
            {
                Put(active); // reopened or new: one is always open
            }

            _activeId = active.Id;
        }

        await SaveWithinAsync(SaveWait);
        RaiseChanged();
    }

    /// <summary>
    /// Opens the session of the workspace <see cref="AttachAsync"/> will make active, in the background, while the schema is
    /// read (WP-86): its tabs would otherwise wait for a whole login over the VPN once connecting is done. Only for a workspace
    /// with tabs – one without needs no session yet. <see cref="AttachAsync"/> with the same profile keeps it; anything else
    /// (<see cref="DetachAsync"/>, another profile) closes it. Opening it does not count for the measure of connecting.
    /// </summary>
    public async Task OpenAheadAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        var result = await _store.LoadAsync(profile.Id, cancellationToken, waitForHeld: false); // only a guess ahead: attaching waits
        lock (_lock)
        {
            if (WillBeActive(WithKept(result.Workspaces, profile.Id)) is not { Tabs.Count: > 0 } workspace)
            {
                return;
            }

            if (_profile is not null)
            {
                return; // attached already: its tabs open their sessions themselves
            }

            _sessions.Attach(profile);
            using (ExecutionContext.SuppressFlow())
            {
                _ = WorkspaceSessions.ObserveAsync(_sessions.GetOrOpen(workspace.Id, workspace.Name));
            }
        }
    }

    /// <summary>
    /// The workspaces of the files, those that could not be saved as they were in memory (still marked for saving, or saved since
    /// the files were read). Caller holds the lock.
    /// </summary>
    private List<Workspace> WithKept(IReadOnlyList<Workspace> loaded, Guid connectionId)
    {
        var kept = _kept.Where(w => w.ConnectionId == connectionId).ToList();
        return [.. loaded.Where(l => kept.TrueForAll(k => k.Id != l.Id)), .. kept];
    }

    /// <summary>
    /// The workspace <see cref="AttachAsync"/> makes active: the last active open one, else the last active one (reopened) –
    /// one rule for attaching and for the session opened ahead (Review WP-86, 5); none: a new one.
    /// </summary>
    private static Workspace? WillBeActive(IReadOnlyList<Workspace> workspaces) =>
        workspaces.Where(w => w.IsOpen).MaxBy(w => w.LastActive) ?? workspaces.MaxBy(w => w.LastActive);

    /// <summary>Saves pending changes and closes all workspace sessions, also one opened ahead (<see cref="OpenAheadAsync"/>).</summary>
    public Task DetachAsync() => DetachCoreAsync(keepAheadOf: null);

    /// <param name="keepAheadOf">Attaching this profile: a session opened ahead for it stays.</param>
    private async Task DetachCoreAsync(ConnectionProfile? keepAheadOf)
    {
        IReadOnlyList<Task<IDatabaseConnection>> sessions;
        bool attached;
        lock (_lock)
        {
            attached = _profile is not null;
            sessions = !attached && _sessions.IsAttachedTo(keepAheadOf) ? [] : _sessions.Detach();
        }

        if (!attached)
        {
            // Not attached: at most a session opened ahead, nothing to save.
            await Task.WhenAll(sessions.Select(WorkspaceSessions.CloseAsync));
            return;
        }

        // Side by side, each on its own (review 3.31.0, A7): one after another, every silent session added its wait. Saving beside them and
        // with a limit: in front, files on a share behind the same silent VPN kept every session and its locks open (deep review 3.86.0
        // connection-sessions, A5).
        await Task.WhenAll([.. sessions.Select(WorkspaceSessions.CloseAsync), SaveWithinAsync(SaveWait)]);

        // Rolling back can take a while; tab changes recorded meanwhile are saved too. Not behind a save that still waits – asked now: one
        // that was only slow ended while the sessions closed, and those changes got lost without a word (code review R37, second pass).
        if (!_saver.IsUnanswered)
        {
            await SaveWithinAsync(SaveWait);
        }

        lock (_lock)
        {
            // Dropped here, the tabs came back from the older file, and the notice went, too (review 3.84.0 saved-state, GS2).
            _kept = [.. _workspaces.Where(w => _saver.HasFailed(w.Id))];
            _saver.Reset([.. _kept.Select(w => w.Id)]);
            _profile = null;
            _workspaces = [];
            _activeId = null;
            LoadErrors = [];
        }

        RaiseChanged();
    }

    /// <summary>Creates, opens and activates a workspace. <paramref name="name"/> null picks "Workspace N".</summary>
    public async Task<Workspace> CreateAsync(string? name = null)
    {
        Workspace workspace;
        lock (_lock)
        {
            RequireAttached();
            workspace = NewWorkspace(name is null ? NextName() : Workspace.NormalizeName(name) ?? throw InvalidName());
            Put(workspace);
            _activeId = workspace.Id;
        }

        await FlushAsync();
        RaiseChanged();
        return workspace;
    }

    public void Activate(Guid workspaceId)
    {
        lock (_lock)
        {
            if (Get(workspaceId) is not { IsOpen: true } workspace || _activeId == workspaceId)
            {
                return;
            }

            Put(workspace with { LastActive = _time.GetUtcNow() });
            _activeId = workspaceId;
            _saver.Schedule();
        }

        RaiseChanged();
    }

    public void Rename(Guid workspaceId, string name)
    {
        var normalized = Workspace.NormalizeName(name) ?? throw InvalidName();
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            if (Get(workspaceId) is not { } workspace || workspace.Name == normalized)
            {
                return;
            }

            Put(workspace with { Name = normalized });
            _saver.Schedule();
            session = _sessions.Find(workspaceId);
        }

        if (session is not null)
        {
            _ = WorkspaceSessions.SetActionAsync(session, normalized);
        }

        RaiseChanged();
    }

    /// <summary>Saves and closes the workspace and its session; the neighbor becomes active. The last open workspace stays open.</summary>
    public async Task CloseAsync(Guid workspaceId)
    {
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            var open = OpenOrdered();
            var index = open.FindIndex(w => w.Id == workspaceId);
            if (index < 0)
            {
                return;
            }

            if (open.Count == 1)
            {
                throw new RefusedException(WorkspaceText.LastWorkspaceCannotClose);
            }

            Put(open[index] with { IsOpen = false });
            if (_activeId == workspaceId)
            {
                var next = open[index + 1 < open.Count ? index + 1 : index - 1];
                Put(next with { LastActive = _time.GetUtcNow() });
                _activeId = next.Id;
            }

            session = _sessions.Remove(workspaceId);
        }

        var closing = session is null ? Task.CompletedTask : WorkspaceSessions.CloseAsync(session); // not behind the file (A5, as in DetachCoreAsync)
        await SaveWithinAsync(SaveWait);
        RaiseChanged();
        await closing;
    }

    /// <summary>
    /// Gives up the workspace's session, e.g. when a statement does not react to cancelling: closes its connection (Oracle
    /// rolls back an open transaction; a statement still running there ends as cancelled). The workspace stays open and
    /// unlocked; its next database access opens a new session.
    /// </summary>
    public async Task ResetSessionAsync(Guid workspaceId)
    {
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            session = _sessions.Drop(workspaceId);
        }

        if (session is null)
        {
            return;
        }

        RaiseChanged();
        await WorkspaceSessions.CloseAsync(session);
    }

    /// <summary>Opens a closed workspace again (at the end of the bar) and activates it.</summary>
    public async Task ReopenAsync(Guid workspaceId)
    {
        lock (_lock)
        {
            if (Get(workspaceId) is not { IsOpen: false } workspace)
            {
                return;
            }

            Put(workspace with { IsOpen = true, Order = NextOrder(), LastActive = _time.GetUtcNow() });
            _activeId = workspaceId;
        }

        await FlushAsync();
        RaiseChanged();
    }

    /// <summary>Deletes a closed workspace for good.</summary>
    /// <exception cref="IOException">Its file cannot be removed; the workspace stays.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public async Task DeleteAsync(Guid workspaceId)
    {
        var deleted = false;
        await _saver.BetweenSavesAsync(async () =>
        {
            if (!MayDelete())
            {
                return;
            }

            await _store.DeleteAsync(workspaceId, CancellationToken.None);
            lock (_lock)
            {
                if (Get(workspaceId) is { IsOpen: false } workspace) // opened again while its file went: written with the next save
                {
                    _workspaces.Remove(workspace);
                    _saver.Forget(workspaceId);
                }
            }

            deleted = true;
        });
        if (deleted)
        {
            RaiseChanged();
        }

        bool MayDelete()
        {
            lock (_lock)
            {
                return Get(workspaceId) switch
                {
                    null => false,
                    { IsOpen: true } => throw new RefusedException(WorkspaceText.OnlyClosedCanBeDeleted),
                    _ => true,
                };
            }
        }
    }

    /// <summary>Removes the stored workspaces of a deleted connection.</summary>
    /// <returns><see cref="IWorkspaceStore.DeleteForConnectionAsync"/></returns>
    public Task<IReadOnlyList<string>> DeleteForConnectionAsync(Guid connectionId) => _store.DeleteForConnectionAsync(connectionId, CancellationToken.None);

    /// <summary>Records the current tabs of a workspace; saved after <see cref="SaveDelay"/> if anything differs.</summary>
    public void UpdateTabs(Guid workspaceId, IReadOnlyList<TabState> tabs, int activeTabIndex)
    {
        lock (_lock)
        {
            if (Get(workspaceId) is not { } workspace
                || (workspace.ActiveTabIndex == activeTabIndex && SameTabs(workspace.Tabs, tabs)))
            {
                return;
            }

            Put(workspace with { Tabs = tabs, ActiveTabIndex = activeTabIndex });
            _saver.Schedule();
        }
    }

    /// <summary>
    /// Pins or unpins the workspace (WP-39). A pinned one goes to the end of the pinned ones in front of the bar; an unpinned
    /// one to the front of the others, right after the pinned ones – where it stood, as far as possible.
    /// </summary>
    public void SetPinned(Guid workspaceId, bool pinned)
    {
        lock (_lock)
        {
            if (Get(workspaceId) is not { } workspace || workspace.IsPinned == pinned)
            {
                return;
            }

            var others = _workspaces.Where(w => w.IsOpen && w.Id != workspaceId && !w.IsPinned).Select(w => w.Order).DefaultIfEmpty(0);
            var order = pinned ? NextOrder() : others.Min() - 1;
            Put(workspace with { IsPinned = pinned, Order = order });
            _saver.Schedule();
        }

        RaiseChanged();
    }

    /// <summary>
    /// Records the workspace's notes (WP-39), cut to <see cref="Workspace.MaxNotesLength"/>; saved after <see cref="SaveDelay"/>.
    /// Raises no <see cref="Changed"/>: it comes with every key typed, and the shell, every grid and every SQL tab render on
    /// it (Review WP-39). The text box holds what was typed; nothing else shows the notes.
    /// </summary>
    public void SetNotes(Guid workspaceId, string notes)
    {
        var fitted = Workspace.FitNotes(notes);
        lock (_lock)
        {
            if (Get(workspaceId) is not { } workspace || workspace.Notes == fitted)
            {
                return;
            }

            Put(workspace with { Notes = fitted });
            _saver.Schedule();
        }
    }

    /// <summary>
    /// Sets or clears the start point of the workspace's data diff (WP-44) with what it compares; saved after
    /// <see cref="SaveDelay"/>. Only the SCN and the tables with their filters, never row values.
    /// </summary>
    public void SetDataDiff(Guid workspaceId, DataDiffState? state)
    {
        lock (_lock)
        {
            if (Get(workspaceId) is not { } workspace
                || JsonSerializer.Serialize(workspace.DataDiff, JsonFiles.Options) == JsonSerializer.Serialize(state, JsonFiles.Options))
            {
                return;
            }

            Put(workspace with { DataDiff = state });
            _saver.Schedule();
        }

        RaiseChanged();
    }

    /// <summary>
    /// Data access on the workspace's own session, opened on first use. A failed open is not cached, so the next
    /// call tries again. Cancelling <paramref name="cancellationToken"/> only stops waiting; the open continues.
    /// </summary>
    public async Task<IDataAccess> GetDataAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        (await GetConnectionAsync(workspaceId, cancellationToken)).Data;

    /// <summary>A page of a free query (SQL editor, LINQ console) on the workspace's session.</summary>
    public async Task<SqlPage> ReadSqlAsync(Guid workspaceId, QuerySpec query, int skip, int take, CancellationToken cancellationToken) =>
        await (await GetDataAsync(workspaceId, cancellationToken)).ReadSqlAsync(query, skip, take, cancellationToken);

    /// <summary>A writing statement (SQL editor, LINQ console) in the workspace's transaction; see <see cref="IDataEditor.ExecuteAsync"/>.</summary>
    public async Task<WriteAction> ExecuteAsync(Guid workspaceId, QuerySpec statement, CancellationToken cancellationToken)
    {
        // Oracle refuses DML in the read-only transaction of a locked session anyway; this says so before it is touched,
        // as for DDL (R4a).
        if (!IsWritable(workspaceId))
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        return await (await GetEditorAsync(workspaceId, cancellationToken)).ExecuteAsync(statement, cancellationToken);
    }

    /// <summary>
    /// Rows copied from another connection into the workspace's transaction (WP-42); see <see cref="IDataEditor.CopyAsync"/>.
    /// Refused on a workspace that may not write (a locked Prod), before its session is touched.
    /// </summary>
    public async Task<WriteAction> CopyAsync(Guid workspaceId, CopyWrite copy, CancellationToken cancellationToken)
    {
        if (!IsWritable(workspaceId))
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        return await (await GetEditorAsync(workspaceId, cancellationToken)).CopyAsync(copy, cancellationToken);
    }

    /// <summary>
    /// A PL/SQL block or CALL of the SQL editor in the workspace's transaction (WP-94); see <see cref="IDataEditor.ExecutePlSqlAsync"/>.
    /// Refused on a workspace that may not write, before its session is touched.
    /// </summary>
    public async Task<PlSqlRun> ExecutePlSqlAsync(Guid workspaceId, QuerySpec statement, CancellationToken cancellationToken)
    {
        if (!IsWritable(workspaceId))
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        return await (await GetEditorAsync(workspaceId, cancellationToken)).ExecutePlSqlAsync(statement, cancellationToken);
    }

    /// <summary>
    /// A DDL statement of the SQL editor on the workspace's session (WP-22); see <see cref="IDataEditor.ExecuteDdlAsync"/>.
    /// Refused on a workspace that may not write, before its session is touched.
    /// </summary>
    public async Task ExecuteDdlAsync(Guid workspaceId, string statement, CancellationToken cancellationToken)
    {
        if (!IsWritable(workspaceId))
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        await (await GetEditorAsync(workspaceId, cancellationToken)).ExecuteDdlAsync(statement, cancellationToken);
    }

    /// <summary>Writing on the workspace's session (same transaction as its queries, so they see the flushed changes).</summary>
    public async Task<IDataEditor> GetEditorAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        (await GetConnectionAsync(workspaceId, cancellationToken)).Editor;

    /// <summary>Writes all pending changes now.</summary>
    public Task FlushAsync() => _saver.FlushAsync();

    public async ValueTask DisposeAsync()
    {
        await DetachAsync();
        lock (_lock)
        {
            _kept = [];
            _saver.Reset([]);
        }
    }

    private async Task<IDatabaseConnection> GetConnectionAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        Task<IDatabaseConnection> session;
        lock (_lock)
        {
            // Under the registry's lock: a workspace being closed right now cannot get a new session.
            if (Get(workspaceId) is not { IsOpen: true } workspace || _profile is null)
            {
                throw new WorkspaceClosedException();
            }

            session = _sessions.GetOrOpen(workspaceId, workspace.Name);
        }

        return await session.WaitAsync(cancellationToken);
    }

    /// <summary>The current state of the given workspaces, for the saver.</summary>
    private IReadOnlyList<Workspace> Current(IReadOnlyCollection<Guid> workspaceIds)
    {
        lock (_lock)
        {
            return _workspaces.Concat(_kept).Where(w => workspaceIds.Contains(w.Id)).ToList();
        }
    }

    /// <summary>Records hold lists, so record equality would compare references; the JSON form is what gets saved anyway.</summary>
    private static bool SameTabs(IReadOnlyList<TabState> a, IReadOnlyList<TabState> b) =>
        JsonSerializer.Serialize(a, JsonFiles.Options) == JsonSerializer.Serialize(b, JsonFiles.Options);

    private Workspace NewWorkspace(string name) =>
        new(Guid.NewGuid(), _profile!.Id, name) { Order = NextOrder(), LastActive = _time.GetUtcNow() };

    /// <summary>"Workspace N" with the smallest N not in use.</summary>
    private string NextName() => Workspace.FirstFreeName(DefaultNamePrefix, _workspaces.Select(w => w.Name));

    private int NextOrder() => _workspaces.Where(w => w.IsOpen).Select(w => w.Order + 1).DefaultIfEmpty(0).Max();

    private List<Workspace> OpenOrdered() => _workspaces.Where(w => w.IsOpen).OrderByDescending(w => w.IsPinned).ThenBy(w => w.Order).ToList();

    private Workspace? Get(Guid workspaceId) => _workspaces.FirstOrDefault(w => w.Id == workspaceId);

    /// <summary>Adds or replaces the workspace and marks it for saving. Caller holds the lock.</summary>
    private void Put(Workspace workspace)
    {
        var index = _workspaces.FindIndex(w => w.Id == workspace.Id);
        if (index < 0)
        {
            _workspaces.Add(workspace);
        }
        else
        {
            _workspaces[index] = workspace;
        }

        _saver.MarkDirty(workspace.Id);
    }

    private void RequireAttached()
    {
        if (_profile is null)
        {
            throw new RefusedException(WorkspaceText.NoActiveConnection);
        }
    }

    private static ArgumentException InvalidName() =>
        new(TextFormat.Format(WorkspaceText.NameInvalid, Workspace.MaxNameLength), "name");

    private void RaiseChanged() => Changed?.Invoke();
}
