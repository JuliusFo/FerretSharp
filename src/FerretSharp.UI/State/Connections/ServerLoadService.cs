using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.ServerLoad;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>Where the server load of a connection stands.</summary>
public enum ServerLoadStatus
{
    /// <summary>Not looked at yet.</summary>
    Idle,

    Connecting,

    /// <summary>Reading the figures of every cursor once (<see cref="ServerLoadStep.Baseline"/>).</summary>
    Baseline,

    /// <summary>Reading every cursor again, as every hour (<see cref="ServerLoadStep.FullRead"/>).</summary>
    FullRead,

    Watching,

    /// <summary>The user may not read the V$ views: nothing more is tried (<see cref="ServerLoadView.Error"/>).</summary>
    Unavailable,

    /// <summary>The latest look failed (<see cref="ServerLoadView.Error"/>); the next one opens a new session.</summary>
    Failed,
}

/// <summary>The folding parts of the statement dialog of the server load.</summary>
public enum StatementPart
{
    Sql,
    Origin,
    Plan,
}

/// <summary>Which top list the page shows.</summary>
public enum ServerLoadMode
{
    /// <summary>What the statements did while the page looked (<see cref="ServerLoadTracker"/>).</summary>
    Window,

    /// <summary>The figures since each statement was loaded into the shared pool (<c>V$SQLSTATS</c>, like SQL Developer).</summary>
    SinceLoad,
}

/// <summary>
/// The server load page of one connection (WP-75): what was seen, and how the user looks at it. Kept while the app runs, so
/// the history and „since opened“ survive leaving the page; the session behind it does not.
/// </summary>
public sealed class ServerLoadView(Guid profileId)
{
    public Guid ProfileId => profileId;

    public ServerLoadTracker Tracker { get; } = new();

    public ServerLoadStatus Status { get; internal set; }

    public string? Error { get; internal set; }

    public ServerEnvironment? Environment { get; internal set; }

    public IReadOnlyList<ActiveSession> Sessions { get; internal set; } = [];

    /// <summary>When the latest look ended (this computer's clock, for „12 s ago“).</summary>
    public DateTimeOffset? LastLookAt { get; internal set; }

    /// <summary>The user paused the looks: the page stays as it is.</summary>
    public bool Paused { get; internal set; }

    /// <summary>
    /// Every page that shows the connection is in a minimized window: no looks, as after leaving it (decision of the user, WP-75) – they
    /// went on all night, 600 round trips an hour (deep review 3.84.0 long-run, LB5).
    /// </summary>
    internal bool Unseen { get; set; }

    public ServerLoadMode Mode { get; set; }

    /// <summary>The window of the top list; null: since the page was first opened.</summary>
    public TimeSpan? Window { get; set; }

    public TopStatementSort Sort { get; set; }

    public StatementFilter Filter { get; set; } = StatementFilter.None;

    /// <summary>The list since loading, as read last (<see cref="ServerLoadService.LoadSinceLoadAsync"/>).</summary>
    public IReadOnlyList<StatementRow> SinceLoad { get; internal set; } = [];

    /// <summary>When <see cref="SinceLoad"/> was read (this computer's clock); null before the first time.</summary>
    public DateTimeOffset? SinceLoadAt { get; internal set; }

    public bool SinceLoadLoading { get; internal set; }

    /// <summary>The read of <see cref="SinceLoad"/> still running: the next sort or filter cancels it.</summary>
    internal CancellationTokenSource? SinceLoadReading { get; set; }

    /// <summary>This list is wanted – the page is shown again with it, or the user asked while there was no session: read it with the next.</summary>
    internal bool SinceLoadDue { get; set; }

    public string? SinceLoadError { get; internal set; }

    /// <summary>The statement whose details are shown.</summary>
    public string? Selected { get; internal set; }

    /// <summary>Figures and plan of <see cref="Selected"/>; null while loading, after an error, or when it left the shared pool.</summary>
    public CursorInfo? Cursor { get; internal set; }

    public bool CursorLoading { get; internal set; }

    public string? CursorError { get; internal set; }

    /// <summary>
    /// The whole text of <see cref="Selected"/> (<c>SQL_FULLTEXT</c>), also when its cursor is gone; null while loading or when
    /// it is gone from <c>V$SQLSTATS</c> too – the list's text may then be cut (<see cref="StatementInfo.MayBeCut"/>).
    /// </summary>
    public string? FullText { get; internal set; }

    /// <summary>
    /// What <c>V$SQLSTATS</c> keeps of <see cref="Selected"/> when <see cref="FullText"/> is not known: maybe cut, shown as such,
    /// never opened (third review of WP-75: a statement from the active sessions has no line in the list to show).
    /// </summary>
    public string? KeptText { get; internal set; }

    /// <summary>The loop ended by itself (no rights, login refused): only „Refresh“ tries again.</summary>
    public bool Stopped { get; internal set; }

    /// <summary>What helps now that the loop stopped: "Refresh" – or, after a refused login, only another password or connecting again.</summary>
    public string? StoppedHint { get; internal set; }

    /// <summary>The lines of the top list as the page shows them.</summary>
    public IReadOnlyList<StatementRow> Top =>
        Mode == ServerLoadMode.Window ? Tracker.Top(Window, Sort, Filter, ServerLoadService.TopCount) : SinceLoad;

    /// <summary>
    /// The statements before and after <paramref name="sqlId"/> in <paramref name="rows"/> (the list as shown): what the
    /// statement dialog steps to; none for a statement not in it (one from the active sessions, one that left the window).
    /// </summary>
    public static (string? Previous, string? Next) Neighbours(IReadOnlyList<StatementRow> rows, string? sqlId)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].SqlId == sqlId)
            {
                return (i > 0 ? rows[i - 1].SqlId : null, i + 1 < rows.Count ? rows[i + 1].SqlId : null);
            }
        }

        return (null, null);
    }

    internal IDatabaseConnection? Connection { get; set; }

    /// <summary>The lookup of <see cref="Selected"/> still running: the next statement cancels it (review: stepping through the dialog).</summary>
    internal CancellationTokenSource? Lookup { get; set; }

    /// <summary>Cancels the running lookup; its end changes nothing any more.</summary>
    internal void CancelLookup()
    {
        var lookup = Lookup;
        Lookup = null;
        Cancel(lookup);
    }

    internal static void Cancel(CancellationTokenSource? reading)
    {
        try
        {
            reading?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // it ended meanwhile
        }
    }

    internal ServerLoadMonitor? Monitor { get; set; }

    internal TaskCompletionSource Wake { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _lookOnce;

    /// <summary>„Refresh“ while paused: the next round looks once.</summary>
    internal void LookOnce() => Interlocked.Exchange(ref _lookOnce, 1);

    internal bool TakeLookOnce() => Interlocked.Exchange(ref _lookOnce, 0) == 1;
}

/// <summary>
/// Looks at the server of the connection the server load page shows (WP-75, ADR 0045): a session of its own (ACTION
/// <see cref="SessionAction"/>, never a workspace's or the explorer's, which work one call after the other), a look every
/// <see cref="Interval"/> while the page is shown, the session closed when it is left. Each connection shown has a loop of its
/// own – two windows show two (review 3.84.0 app statements, AS4); its state stays (<see cref="ServerLoadView"/>).
/// </summary>
/// <remarks>
/// Looks run on the pool; <see cref="Changed"/> comes from there. SQL texts of other sessions stay in memory: nothing here
/// logs a statement, only the error of a look.
/// </remarks>
public sealed class ServerLoadService(
    ConnectionManager connections, IDatabaseConnector connector, ILogger<ServerLoadService> logger, TimeProvider? timeProvider = null) : IAsyncDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>Looking up one statement (text, figures, plan) gives up after this.</summary>
    public static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A look (or opening the session with the baseline) gives up after this (review of WP-75): over a silent VPN it would
    /// hang until TCP gives up. Then the session is closed – a call hanging on it ends at once – and the next look opens anew.
    /// </summary>
    public static readonly TimeSpan LookTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The limit of a look that reads all cursors (opening with the baseline, a restart, the hourly full read): thousands of
    /// rows over a VPN. Twice past it, the page stops until „Refresh“ (second review of WP-75).
    /// </summary>
    public static readonly TimeSpan BaselineTimeout = TimeSpan.FromMinutes(10);

    /// <summary>MODULE stays FerretSharp; ACTION tells a DBA what this session is for (ASCII only, <c>.claude/rules/oracle.md</c>).</summary>
    public const string SessionAction = "Serverlast";

    public const int TopCount = 50;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _switching = new(1, 1);
    private readonly Dictionary<Guid, ServerLoadView> _views = [];
    private readonly Dictionary<Guid, Running> _running = [];

    /// <summary>
    /// How many pages show a connection, also when its loop gave up: a page built anew comes before the old one goes.
    /// </summary>
    private readonly Dictionary<Guid, int> _shown = [];

    /// <summary>The pages in a minimized window, by connection; only pages that are shown (<see cref="_pages"/>).</summary>
    private readonly Dictionary<Guid, HashSet<object>> _minimized = [];

    /// <summary>The pages that show a connection and say when their window is minimized.</summary>
    private readonly Dictionary<Guid, HashSet<object>> _pages = [];

    /// <summary>At rest this long, the session is closed, as after leaving the page: a firewall drops an idle line without a word, and the first
    /// look after it hung for minutes (code review of R35, 5). Confirmed by the user.</summary>
    public static readonly TimeSpan CloseUnseenAfter = TimeSpan.FromMinutes(5);

    /// <summary>The window of <paramref name="page"/> was minimized or restored; restored, it looks at once.</summary>
    public Task SetMinimizedAsync(Guid profileId, object page, bool minimized) => InTurnAsync(async () =>
    {
        if (!_pages.TryGetValue(profileId, out var shown) || !shown.Contains(page))
        {
            return; // it left meanwhile: counted as minimized for good, the page never looked again (code review of R35, 1)
        }

        var pages = _minimized.TryGetValue(profileId, out var known) ? known : _minimized[profileId] = [];
        _ = minimized ? pages.Add(page) : pages.Remove(page);
        Follow(profileId);
    });

    /// <summary>
    /// One after the other, in the order asked for, and off the caller's thread: a page of a second window left as the app ended took the turn
    /// on the UI thread, which waited in the exit for the same turn – until its limit (deep review 3.86.0 connection-sessions, A13).
    /// </summary>
    private Task InTurnAsync(Func<Task> work)
    {
        var turn = _switching.WaitAsync();
        return Task.Run(async () =>
        {
            await turn;
            try
            {
                await work();
            }
            finally
            {
                _switching.Release();
            }
        });
    }

    private void Follow(Guid profileId)
    {
        var view = For(profileId);
        var unseen = _minimized.TryGetValue(profileId, out var pages) && pages.Count > 0 && pages.Count >= _shown.GetValueOrDefault(profileId);
        if (view.Unseen && !unseen)
        {
            view.Unseen = false;
            view.Wake.TrySetResult();
        }

        view.Unseen = unseen;
    }

    private sealed record Running(ServerLoadView View, CancellationTokenSource Stop, Task Loop);

    public event Action? Changed;

    /// <summary>
    /// The parts of the statement dialog unfolded, for the app's run and every connection: at first only the SQL text
    /// (decision of the user); one unfolded stays so for the next statement.
    /// </summary>
    public IReadOnlySet<StatementPart> OpenParts => _openParts;

    private readonly HashSet<StatementPart> _openParts = [StatementPart.Sql];

    public void TogglePart(StatementPart part)
    {
        if (!_openParts.Remove(part))
        {
            _openParts.Add(part);
        }
    }

    public ServerLoadView For(Guid profileId)
    {
        lock (_lock)
        {
            if (!_views.TryGetValue(profileId, out var view))
            {
                _views[profileId] = view = new ServerLoadView(profileId);
            }

            return view;
        }
    }

    /// <summary>The page shows <paramref name="profile"/>: look at its server from now on.</summary>
    /// <param name="page">The page, if it says when its window is minimized (<see cref="SetMinimizedAsync"/>).</param>
    public Task ShowAsync(ConnectionProfile profile, object? page = null) => InTurnAsync(async () =>
    {
        var view = For(profile.Id);
        _shown[profile.Id] = _shown.GetValueOrDefault(profile.Id) + 1;
        if (page is not null)
        {
            _ = (_pages.TryGetValue(profile.Id, out var pages) ? pages : _pages[profile.Id] = []).Add(page);
        }

        Follow(profile.Id);
        if (_running.TryGetValue(profile.Id, out var running) && !running.Loop.IsCompleted)
        {
            return; // a loop that ended (missing rights) is replaced below
        }

        await StopAsync(profile.Id);
        if (view.Mode == ServerLoadMode.SinceLoad)
        {
            (view.SinceLoadDue, view.SinceLoadError) = (true, null);
        }

        if (!view.Stopped) // rights and a refused login do not mend by themselves; „Refresh“ tries again
        {
            Start(view, profile);
        }
    });

    private void Start(ServerLoadView view, ConnectionProfile profile)
    {
        var stop = new CancellationTokenSource();
        _running[profile.Id] = new Running(view, stop, Task.Run(() => RunAsync(view, profile, stop.Token), CancellationToken.None));
    }

    /// <summary>
    /// A page of <paramref name="profileId"/> was left: with the last one no more looks, the session closes. What was seen stays.
    /// </summary>
    /// <param name="page">The page that goes, if it may have been minimized (<see cref="SetMinimizedAsync"/>).</param>
    public Task HideAsync(Guid profileId, object? page = null) => InTurnAsync(async () =>
    {
        var left = _shown.GetValueOrDefault(profileId) - 1;
        if (page is not null)
        {
            _ = _pages.GetValueOrDefault(profileId)?.Remove(page);
            _ = _minimized.GetValueOrDefault(profileId)?.Remove(page);
        }

        if (left > 0)
        {
            _shown[profileId] = left;
            Follow(profileId);
            return;
        }

        _shown.Remove(profileId);
        Follow(profileId);
        await StopAsync(profileId);

        // The statement dialog does not open by itself when the page is shown again (review: it came back as a modal).
        var view = For(profileId);
        view.CancelLookup();
        (view.Selected, view.Cursor, view.FullText, view.KeptText, view.CursorError, view.CursorLoading) = (null, null, null, null, null, false);
    });

    /// <summary>
    /// Looks now instead of at the next interval, also once while paused; after missing rights it tries again. After a refused
    /// login it logs in only once the password changed or the user connected again (<see cref="ConnectionManager.RequireLoginAllowed"/>).
    /// </summary>
    public async Task RefreshAsync(ConnectionProfile profile)
    {
        var view = For(profile.Id);
        if (view.Stopped)
        {
            await StartAgainAsync(view, profile);
            return;
        }

        if (view.Paused)
        {
            view.LookOnce(); // not running: a wish left over would look later while paused (second review of WP-75)
        }

        view.Wake.TrySetResult();
        if (view.Mode == ServerLoadMode.SinceLoad)
        {
            await LoadSinceLoadAsync(profile);
        }
    }

    /// <summary>
    /// A new loop for a view whose loop gave up. In one go under the gate: that loop may not have returned yet (taken for one that
    /// runs, nothing would look any more), the page may be left meanwhile, and a second click finds the first one's loop.
    /// </summary>
    private async Task StartAgainAsync(ServerLoadView view, ConnectionProfile profile)
    {
        await _switching.WaitAsync();
        try
        {
            if (!view.Stopped || !_shown.ContainsKey(profile.Id))
            {
                return;
            }

            await StopAsync(profile.Id);
            (view.Stopped, view.Status, view.Error) = (false, ServerLoadStatus.Idle, null);
            Start(view, profile);
        }
        finally
        {
            _switching.Release();
        }
    }

    /// <summary>Pauses the looks; resuming looks at once.</summary>
    public void SetPaused(Guid profileId, bool paused)
    {
        var view = For(profileId);
        view.Paused = paused;
        if (paused)
        {
            view.TakeLookOnce();
        }
        else
        {
            view.Wake.TrySetResult();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Reads the list since loading with the view's sort and filter, on the page's session. Only the newest read shows: the end of
    /// one before cleared the spinner and showed its lines under the new sort (review 3.84.0 app statements, AS11).
    /// </summary>
    public async Task LoadSinceLoadAsync(ConnectionProfile profile)
    {
        var view = For(profile.Id);
        ServerLoadView.Cancel(view.SinceLoadReading);
        if (view.Connection is not { } connection)
        {
            view.SinceLoadDue = true;
            view.SinceLoadError = view.Status switch
            {
                ServerLoadStatus.Connecting => null, // it comes by itself
                ServerLoadStatus.Unavailable => view.Error,
                _ => ServerLoadText.ServerLoad_NotWatching,
            };
            Changed?.Invoke();
            return;
        }

        view.SinceLoadDue = false;
        view.SinceLoadLoading = true;
        view.SinceLoadError = null;
        Changed?.Invoke();
        using var timeout = new CancellationTokenSource(LookupTimeout, _time); // the page's clock (review 3.70.0, C5)
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        view.SinceLoadReading = reading;
        IReadOnlyList<StatementRow>? rows = null;
        string? error = null;
        try
        {
            var (sort, filter) = (view.Sort, view.Filter);
            rows = await Task.Run(() => connection.ServerLoad.ReadTopSinceLoadAsync(sort, filter, TopCount, reading.Token), CancellationToken.None);
        }
        catch (Exception ex) when (ex is OperationCanceledException or DatabaseException or RefusedException)
        {
            error = Failure(ex, profile, timeout); // null: the session was closed, or a newer read took over
        }
        finally
        {
            if (view.SinceLoadReading == reading)
            {
                view.SinceLoadReading = null;
                if (rows is not null)
                {
                    (view.SinceLoad, view.SinceLoadAt) = (rows, _time.GetUtcNow());
                }
                else
                {
                    // Not the lines of another sort or filter below the error. Without one the session ended under the read: the next
                    // one reads the list (code review of R27, 6).
                    (view.SinceLoad, view.SinceLoadAt) = ([], null);
                    view.SinceLoadDue = error is null;
                    error ??= ServerLoadText.ServerLoad_NotWatching;
                }

                (view.SinceLoadError, view.SinceLoadLoading) = (error, false);
                Changed?.Invoke();
            }
        }
    }

    /// <summary>
    /// Shows the details of a statement (null: none): figures and plan, and its whole text – read on its own when the cursor
    /// left the library cache (review of WP-75: the list's text may be cut at 1000 characters).
    /// </summary>
    public async Task SelectAsync(ConnectionProfile profile, string? sqlId)
    {
        var view = For(profile.Id);
        view.CancelLookup(); // review: each step through the dialog queued a lookup at the session's gate, all waited for
        (view.Selected, view.Cursor, view.FullText, view.KeptText, view.CursorError) = (sqlId, null, null, null, null);
        view.CursorLoading = sqlId is not null && view.Connection is not null;
        if (sqlId is not null && view.Connection is null)
        {
            view.CursorError = ServerLoadText.ServerLoad_NotWatching;
        }

        Changed?.Invoke();
        if (!view.CursorLoading || view.Connection is not { } connection)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(LookupTimeout, _time); // the page's clock (review 3.70.0, C5)
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        view.Lookup = lookup;
        CursorInfo? cursor = null;
        string? fullText = null, keptText = null, error = null;
        try
        {
            cursor = await Task.Run(() => connection.Schema.GetCursorByIdAsync(sqlId!, lookup.Token), CancellationToken.None);
            if (cursor is not null)
            {
                fullText = cursor.Plan.Sql; // from V$SQL: whole
            }
            else if (await Task.Run(() => connection.ServerLoad.ReadFullTextAsync(sqlId!, lookup.Token), CancellationToken.None) is { } kept)
            {
                // What V$SQLSTATS keeps may be cut: never taken as whole (second review of WP-75), but shown as cut.
                if (kept.MayBeCut)
                {
                    keptText = kept.Text;
                }
                else
                {
                    fullText = kept.Text;
                }
            }
            error = cursor is null ? ServerLoadText.ServerLoad_NotInPool : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or DatabaseException or RefusedException)
        {
            error = Failure(ex, profile, timeout); // null for a cancel that is not the timeout's: the session was closed or another was chosen
        }
        finally
        {
            // Every end clears the spinner (review of WP-75: a cancel left it turning) – unless another lookup took over meanwhile,
            // also one of the same statement chosen again (review: the first one's end cleared the second one's spinner).
            if (view.Lookup == lookup)
            {
                view.Lookup = null;
                (view.Cursor, view.FullText, view.KeptText, view.CursorError, view.CursorLoading) = (cursor, fullText, keptText, error, false);
                Changed?.Invoke();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _switching.WaitAsync();
        try
        {
            await Task.WhenAll(_running.Keys.ToList().Select(StopAsync));
        }
        finally
        {
            _switching.Release();
        }

        _switching.Dispose();
    }

    private async Task StopAsync(Guid profileId)
    {
        if (!_running.Remove(profileId, out var running))
        {
            return;
        }

        await running.Stop.CancelAsync();
        await CloseAsync(running.View); // a look hanging on a silent line ends at once (OracleSession.DisposeAsync)
        await running.Loop;
        running.Stop.Dispose();
        await CloseAsync(running.View); // a session the loop opened meanwhile
        if (running.View.Status is ServerLoadStatus.Connecting or ServerLoadStatus.Baseline or ServerLoadStatus.FullRead or ServerLoadStatus.Watching)
        {
            running.View.Status = ServerLoadStatus.Idle;
        }

        Changed?.Invoke();
    }

    private async Task RunAsync(ServerLoadView view, ConnectionProfile profile, CancellationToken cancellationToken)
    {
        var baselineTimeouts = 0;
        long? resting = null;
        var closedAtRest = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            // Before the look: a „Refresh“ during it wakes the wait after it, instead of a wake nobody waits for (second review).
            view.Wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Only reading all cursors gets the long limit – not every reopening (third review of WP-75): after a hang it reads
            // the changed ones only, and two hangs there are no slow baseline.
            var reading = view.Tracker.NeedsBaseline || view.Tracker.FullReadDue;
            var limit = reading ? BaselineTimeout : LookTimeout;
            try
            {
                // Paused: no look, and nothing claims one – „As of“ stays at the latest real look (review of WP-75). The wish to
                // look once is used up every round.
                var once = view.TakeLookOnce();
                resting = view.Unseen ? resting ?? _time.GetTimestamp() : null;
                if (resting is { } since && view.Connection is not null && _time.GetElapsedTime(since) >= CloseUnseenAfter)
                {
                    await CloseAsync(view);
                    closedAtRest = true; // paused, the page stays as it is, also without its session
                }

                if (!view.Unseen && ((view.Monitor is null && !closedAtRest) || !view.Paused || once))
                {
                    closedAtRest = false;
                    await WithinLimitAsync(view, token => view.Monitor is { } monitor ? LookAsync(view, monitor, token) : OpenAsync(view, profile, token),
                        limit, cancellationToken);
                    view.Status = ServerLoadStatus.Watching;
                    view.Error = null;
                    view.LastLookAt = _time.GetUtcNow();
                    baselineTimeouts = 0;
                    Changed?.Invoke();
                    if (view is { SinceLoadDue: true, Mode: ServerLoadMode.SinceLoad })
                    {
                        // Within a limit of its own: over a silent line the read does not end by its token, and the loop waited for
                        // it for good (code review of R27, 2).
                        await WithinLimitAsync(view, _ => LoadSinceLoadAsync(profile), LookTimeout, cancellationToken);
                    }
                }
                else if (!view.Unseen && view.Connection is { } paused && !await AnswersAsync(view, paused, cancellationToken))
                {
                    closedAtRest = true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // Not ours: the database or a DBA cancelled the statement. Uncaught it ended the loop without a word (review
                // 3.83.0, A16); the next look tries again.
                await FailAsync(view, ServerLoadStatus.Failed, ServerLoadText.ServerLoad_LookCancelled);
            }
            catch (LookTimedOutException ex) when (ex.Limit == BaselineTimeout && ++baselineTimeouts >= 2) // not the list read after the look
            {
                // All cursors once more would load server and line again and again without a result (second review of WP-75).
                await FailAsync(view, ServerLoadStatus.Failed, TextFormat.Format(ServerLoadText.ServerLoad_BaselineTooSlow, (int)ex.Limit.TotalMinutes), stop: true, ServerLoadText.ServerLoad_StoppedRetry);
                return;
            }
            catch (LookTimedOutException ex)
            {
                (view.Status, view.Error) = (ServerLoadStatus.Failed, TextFormat.Format(ServerLoadText.ServerLoad_LookTimedOut, (int)ex.Limit.TotalSeconds));
                Changed?.Invoke();
            }
            catch (ServerLoadUnavailableException ex)
            {
                await FailAsync(view, ServerLoadStatus.Unavailable, WithUser(ex.Message, profile), stop: true);
                return;
            }
            catch (DatabaseException) when (cancellationToken.IsCancellationRequested)
            {
                return; // the session was closed under the look
            }
            catch (LoginRefusedException ex)
            {
                // Never log in again by itself (review of WP-75): every refused login counts towards FAILED_LOGIN_ATTEMPTS,
                // every 30 s the account would be locked in minutes (.claude/rules/connections.md).
                logger.LogWarning(ex.InnerException, "Opening the server load session was refused");
                // The refusal remembered names the way out itself; "Refresh" would not log in (code review R13, 3).
                await FailAsync(view, ServerLoadStatus.Failed, ex.Message, stop: true,
                    ex.InnerException is LoginRefusedBeforeException ? null
                    : ConnectionManager.IsLoginRefusal(ex) ? ServerLoadText.ServerLoad_StoppedRefused
                    : ServerLoadText.ServerLoad_StoppedRetry);
                return;
            }
            catch (DatabaseException ex)
            {
                logger.LogWarning(ex, "A look at the server load failed");
                await FailAsync(view, ServerLoadStatus.Failed, ex.Message);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return; // whatever closing the session under the look brought up
            }
            catch (Exception ex)
            {
                // Nothing a look is known to throw: uncaught it ended the loop, and the page went on saying it looks (review 3.84.0
                // app statements, AS7). It would come again with every look.
                logger.LogError(ex, "A look at the server load failed unexpectedly");
                await FailAsync(view, ServerLoadStatus.Failed, ex.Message, stop: true, ServerLoadText.ServerLoad_StoppedRetry);
                return;
            }

            try
            {
                await Task.WhenAny(Task.Delay(Interval, _time, cancellationToken), view.Wake.Task);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Paused in sight, the session is kept for the details of a statement and pinged: nobody else does, a firewall drops an idle line without
    /// a word, and the first look after hours hung (deep review 3.86.0 connection-sessions, A12). One that does not answer is closed quietly,
    /// as at rest.
    /// </summary>
    private async Task<bool> AnswersAsync(ServerLoadView view, IDatabaseConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await WithinLimitAsync(view, token => connection.PingIfIdleAsync(ConnectionKeepAlive.IdleFor, token), ConnectionKeepAlive.PingTimeout, cancellationToken);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is LookTimedOutException or DatabaseException or OperationCanceledException)
        {
            await CloseAsync(view);
            return false;
        }
    }

    private async Task OpenAsync(ServerLoadView view, ConnectionProfile profile, CancellationToken cancellationToken)
    {
        Set(view, ServerLoadStatus.Connecting);
        IDatabaseConnection opened;
        try
        {
            // Reads only V$ views, without read-only snapshots as before; a missing password or a refused login stops the loop.
            opened = await OwnSession.OpenAsync(connector, connections, profile, SessionAction, _time, readOnlySnapshots: false, cancellationToken);
        }
        catch (DatabaseException ex) when (!ReconnectPolicy.IsUnreachable(ex))
        {
            throw new LoginRefusedException(ex);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            // Opened just as the limit ran or the page was left: closed here, never handed to the next round.
            await Task.Run(() => opened.DisposeAsync().AsTask(), CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
        }

        view.Connection = opened;

        var monitor = new ServerLoadMonitor(view.Connection.ServerLoad, view.Tracker);
        await monitor.OpenAsync(step => Set(view, StatusOf(step)), cancellationToken);
        (view.Monitor, view.Environment, view.Sessions) = (monitor, monitor.Environment, monitor.Sessions);
    }

    private async Task LookAsync(ServerLoadView view, ServerLoadMonitor monitor, CancellationToken cancellationToken)
    {
        await monitor.LookAsync(step => Set(view, StatusOf(step)), cancellationToken);
        view.Sessions = monitor.Sessions;
    }

    /// <summary>
    /// Runs a look within <paramref name="timeout"/>. Past it, or when the page is left, the look is cancelled and the session
    /// closed: ODP.NET may wait for a break on a silent line until TCP gives up, closing ends the call at once. A session opened
    /// meanwhile is closed too – left behind, the look opened it after the page was gone, and nobody closed it (review 3.83.0, A3).
    /// </summary>
    /// <exception cref="LookTimedOutException">The look took too long; the session is closed.</exception>
    private async Task WithinLimitAsync(ServerLoadView view, Func<CancellationToken, Task> look, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = look(limit.Token);
        try
        {
            await work.WaitAsync(timeout, _time, cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // Said here: the linked source hears of the cancel only after this continuation may have disposed it.
            await limit.CancelAsync();
            await CloseAsync(view);
            try
            {
                await work;
            }
            catch (Exception ended) when (ended is OperationCanceledException or DatabaseException or RefusedException)
            {
                // ended by the close
            }

            await CloseAsync(view);
            cancellationToken.ThrowIfCancellationRequested();
            throw new LookTimedOutException(timeout);
        }
    }

    /// <param name="stop">The loop ends (no rights, login refused, baseline too slow): set last, so whoever sees it sees the rest too.</param>
    /// <param name="hint">What helps then (<see cref="ServerLoadView.StoppedHint"/>).</param>
    private async Task FailAsync(ServerLoadView view, ServerLoadStatus status, string error, bool stop = false, string? hint = null)
    {
        await CloseAsync(view);
        view.StoppedHint = hint;
        (view.Status, view.Error) = (status, error);
        view.Stopped = stop;
        Changed?.Invoke();
    }

    private async Task CloseAsync(ServerLoadView view)
    {
        var connection = view.Connection;
        (view.Connection, view.Monitor) = (null, null);
        if (connection is not null)
        {
            try
            {
                await Task.Run(() => connection.DisposeAsync().AsTask(), CancellationToken.None); // ODP.NET closes synchronously: never on the UI thread
            }
            catch (Exception ex) when (ex is DatabaseException or InvalidOperationException)
            {
                logger.LogDebug(ex, "Closing the server load session failed");
            }
        }
    }

    private static ServerLoadStatus StatusOf(ServerLoadStep step) =>
        step == ServerLoadStep.FullRead ? ServerLoadStatus.FullRead : ServerLoadStatus.Baseline;

    private void Set(ServerLoadView view, ServerLoadStatus status)
    {
        view.Status = status;
        Changed?.Invoke();
    }

    /// <summary>What to show for a failed read; null for a cancel that is not the timeout's (the page was left).</summary>
    private string? Failure(Exception ex, ConnectionProfile profile, CancellationTokenSource timeout)
    {
        switch (ex)
        {
            case OperationCanceledException when timeout.IsCancellationRequested:
                return ServerLoadText.ServerLoad_TimedOut;
            case OperationCanceledException:
                return null;
            case RefusedException or ServerLoadUnavailableException:
                return WithUser(ex.Message, profile);
            case DatabaseException:
                logger.LogWarning(ex, "Reading from the server load session failed");
                return ex.Message;
            default:
                return null;
        }
    }

    private static string WithUser(string message, ConnectionProfile profile) =>
        message.Replace("<user>", profile.User.ToUpperInvariant(), StringComparison.Ordinal);

    /// <summary>Opening the session was refused for another reason than the network (wrong password, locked account).</summary>
    private sealed class LoginRefusedException(DatabaseException inner) : DatabaseException(inner.Message, inner.ErrorCode, inner);

    private sealed class LookTimedOutException(TimeSpan limit) : Exception("The look at the server load timed out.")
    {
        public TimeSpan Limit => limit;
    }
}
