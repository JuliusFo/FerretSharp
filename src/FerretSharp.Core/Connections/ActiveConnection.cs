using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Connections;

public enum ConnectionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Failed,
}

/// <param name="ErrorCode">e.g. <c>ORA-01017</c>; null for non-Oracle failures.</param>
public sealed record ConnectionError(string Message, string? ErrorCode)
{
    /// <summary>Every attempt to open the session ran past its limit (<see cref="SessionOpening.AttemptLimits"/>).</summary>
    public bool TimedOut { get; init; }

    /// <summary>
    /// As an exception, for a text shown with this error in it (the notice history keeps only its codes on Prod, WP-110). No
    /// lost session, whatever the code: there was none yet.
    /// </summary>
    public DatabaseException ToException() => new(Message, ErrorCode) { IsConnectionLost = false };
}

/// <summary>How an attempt to open the explorer session ended, seen from the thread pool (<see cref="ActiveConnection.SessionOpenEnded"/>).</summary>
/// <param name="Attempt">Which attempt (<see cref="SessionOpening"/>, 1-based): a hang given up on ends long after the next one.</param>
/// <param name="Synchronous">It had ended when the connector returned: the open blocked the thread it ran on.</param>
/// <param name="Error">Why no session opened (also a cancelled open); null if one did.</param>
public sealed record SessionOpenOutcome(int Attempt, TimeSpan Took, bool Synchronous, string? Error);

/// <summary>
/// The connection currently being browsed: opens the explorer session, loads the schema cache, attaches the
/// workspaces (each with its own data session, see <see cref="WorkspaceManager"/>) and records usage.
/// </summary>
/// <param name="time">The clock of the limits on opening the session (tests); the system's if null.</param>
/// <param name="auditTemplates">The audit template of the connection, for the schema's audit tables (WP-63); none in tests that do not need it.</param>
/// <param name="schemaStates">The schema as read last per connection (WP-47); null: every connect reads it (tests that do not need it).</param>
public sealed class ActiveConnection(
    ConnectionManager connections, IDatabaseConnector connector, RecentConnections recent, WorkspaceManager workspaces, TimeProvider? time = null,
    Audit.AuditTemplateSource? auditTemplates = null, SchemaStateStore? schemaStates = null)
    : IAsyncDisposable
{
    public const string ExplorerAction = "Explorer";

    /// <summary>Waiting for the previous attempt only counts as a step from this long (it is usually over at once).</summary>
    private static readonly TimeSpan NoticeableWait = TimeSpan.FromMilliseconds(100);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _stepLock = new();
    private readonly List<LoadStep> _steps = [];
    private CancellationTokenSource? _connectCts;
    private ExplorerSession? _explorer;

    /// <summary>The explorer session (tests give it up through it).</summary>
    internal ExplorerSession? Explorer => _explorer;
    private long _stepTimestamp;
    private DbMeasure? _measure;
    private DbUse _stepUsedBefore;

    /// <summary>Raised on every status change; may fire on a background thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised when <see cref="Step"/> changes; may fire on a background thread. Not <see cref="Changed"/>: on that the shell
    /// renders every mounted tab of every connection.
    /// </summary>
    public event Action? StepChanged;

    /// <summary>
    /// Raised on the thread pool when opening the explorer session has ended, also after a cancel. Not a step: the steps
    /// after it run on the caller's context, so a stuck UI thread held up the next one as well and the log could not tell it
    /// from a hanging open (2026-10-21, after sleep).
    /// </summary>
    public event Action<SessionOpenOutcome>? SessionOpenEnded;

    /// <summary>
    /// Raised on the caller's thread (also the UI thread) when the explorer session was given up (WP-101): a call did not answer its cancel. True if
    /// its limit cancelled it, false if its caller did. The next call opens a new session.
    /// </summary>
    public event Action<bool>? ExplorerGivenUp;

    /// <summary>The columns named like a key could not be read (review WP-87): the schema has no inferred relationships.</summary>
    public event Action<DatabaseException>? KeyNamedColumnsFailed;

    /// <summary>The schema as read last could not be shown although its file looked complete: it is read from the database.</summary>
    public event Action<Exception>? CachedSchemaUnusable;

    /// <summary>While connecting: what is being done right now, since <see cref="StepStartedAt"/>; null otherwise.</summary>
    public string? Step { get; private set; }

    public DateTimeOffset? StepStartedAt { get; private set; }

    /// <summary>When the current or last connect started.</summary>
    public DateTimeOffset? ConnectStartedAt { get; private set; }

    /// <summary>The steps of the last connect with their durations – also of a failed or cancelled one (logged by the UI).</summary>
    public IReadOnlyList<LoadStep> Steps { get; private set; } = [];

    public ConnectionStatus Status { get; private set; }

    public ConnectionProfile? Profile { get; private set; }

    public string? ServerVersion { get; private set; }

    public SchemaCache? Schema { get; private set; }

    /// <summary>The connect <see cref="Schema"/> belongs to, a new one per connect and after a long gap (<see cref="Answered"/>); null before the first. Stays after closing.</summary>
    public ConnectLife? Life { get; private set; }

    /// <summary>
    /// The measured action that holds the explorer session right now (WP-86): a tab whose structure waits behind the C# model
    /// reading the columns says so. Null if none, or the call is not measured.
    /// </summary>
    public DbAction? ExplorerHeldFor => _explorer?.Current?.HeldFor;

    /// <inheritdoc cref="ExplorerSession.IsIdle"/>
    public bool ExplorerIsIdle => _explorer?.IsIdle == true;

    public ConnectionError? Error { get; private set; }

    public bool IsConnected => Status == ConnectionStatus.Connected;

    /// <summary>The session for reads of the committed state beside the workspaces (WP-44, ADR 0047); open while connected.</summary>
    public ReadSession Reads { get; } = new(connections, connector, time);

    /// <summary>
    /// The session agents read rows on (WP-99 M2, ADR 0058): beside the workspaces and <see cref="Reads"/>, always in read-only
    /// snapshots, ACTION <see cref="ReadSession.AgentAction"/>; open while connected and an agent reads.
    /// </summary>
    public ReadSession AgentReads { get; } = new(connections, connector, time, ReadSession.AgentAction, readOnlySnapshots: true);

    /// <summary>
    /// The session watched tabs read on (WP-109): beside the workspaces and <see cref="Reads"/>, so a round neither waits behind
    /// a data diff nor sees a workspace's uncommitted work – one for all watched tabs of the connection, ACTION
    /// <see cref="ReadSession.WatchAction"/>; open while a tab is watched (<see cref="ReadSession.Hold"/>).
    /// </summary>
    public ReadSession WatchReads { get; } = new(connections, connector, time, ReadSession.WatchAction);

    /// <summary>
    /// The session the data quality check reads on (WP-43, decision of the user): its scans take minutes, and a data diff or a time
    /// travel tab on <see cref="Reads"/> would wait behind them. ACTION <see cref="ReadSession.CheckAction"/>; open while a check runs or a sequence is
    /// looked at again.
    /// </summary>
    public ReadSession CheckReads { get; } = new(connections, connector, time, ReadSession.CheckAction);

    /// <summary>The rows an agent may read, over <see cref="AgentReads"/>: the narrow read path of the agent tools.</summary>
    public Agent.IAgentRows AgentRows => _agentRows ??= new AgentRows(AgentReads);

    private Agent.IAgentRows? _agentRows;

    /// <summary>What an agent may read of the server's load (WP-99 M4), over <see cref="AgentReads"/> like <see cref="AgentRows"/>.</summary>
    public Agent.IAgentDiagnostics AgentDiagnostics => _agentDiagnostics ??= new AgentDiagnostics(AgentReads);

    private Agent.IAgentDiagnostics? _agentDiagnostics;

    /// <summary>
    /// A session of this connection was found gone (a statement or the keep-alive) while it counts as connected: its
    /// transactions are lost, the banner offers to connect again. Kept per connection (WP-24: a connection in the
    /// background can be lost while another one is shown); cleared when it connects again or disconnects.
    /// </summary>
    public DatabaseException? Lost { get; private set; }

    /// <summary>Records a lost session (first one wins); other errors are ignored. True if this changed <see cref="Lost"/>.</summary>
    public bool ReportLost(DatabaseException error)
    {
        if (!error.IsConnectionLost || !IsConnected || Lost is not null)
        {
            return false;
        }

        Lost = error;
        Changed?.Invoke();
        return true;
    }

    /// <summary>The last connect was cancelled, not failed: what waited for the connection no longer opens by itself.</summary>
    public bool ConnectCancelled { get; private set; }

    /// <summary>
    /// "Neu verbinden" was chosen, a <see cref="ConnectAsync"/> follows: the banner goes away right away, before the old
    /// sessions are closed, and the connection counts as connecting from here on. Still connected, the shell would restore
    /// the workspaces' tabs on the lost sessions in the gap until the connect task gets that far (CI on main after #241).
    /// Not connected, nothing changes: there is no banner, and the shell restores nothing anyway.
    /// </summary>
    public void BeginReconnect()
    {
        if (!IsConnected)
        {
            return;
        }

        // The status first: a session reporting its loss from here on is turned away as not connected. One that read the
        // status just before may still set Lost – harmless (no banner while connecting) and cleared again when connecting
        // starts; closing that gap would take a lock around ReportLost (review fix-reconnect-gap, K5).
        Status = ConnectionStatus.Connecting;
        Lost = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// Closes any current connection, then opens <paramref name="profile"/>. Failures end in <see cref="ConnectionStatus.Failed"/>;
    /// opening the session runs in attempts with growing limits (<see cref="SessionOpening"/>), each one a step of its own.
    /// </summary>
    /// <param name="byUser">
    /// The user asked for it: a login refused before is tried again. False for connecting again by itself – then it fails as
    /// refused, without a login (<see cref="ConnectionManager.RequireLoginAllowed"/>).
    /// </param>
    public async Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken, bool byUser = true)
    {
        CancelPendingConnect();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _connectCts = cts;

        var requested = Stopwatch.GetTimestamp();
        var startedAt = DateTimeOffset.Now;
        var free = _gate.Wait(0, CancellationToken.None);
        if (!free)
        {
            await _gate.WaitAsync(CancellationToken.None);
        }

        // Only a wait for the previous attempt: a busy machine alone showed one where there was none.
        var waited = free ? TimeSpan.Zero : Stopwatch.GetElapsedTime(requested);
        if (_disposed)
        {
            // Started late (a busy pool), after the connection was closed: nobody would close what it opens (review 3.83.0, A7).
            _gate.Release();
            return;
        }

        // As saved now: closing the sessions before may have taken seconds, and an environment marked as production meanwhile was
        // set back to the profile this call started with (review 3.83.0, A13).
        profile = connections.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile;
        using var measure = DbMeasure.Begin(DbAction.Connect); // WP-86: what each step did on the database
        try
        {
            BeginSteps(startedAt, waited, measure);
            // Connecting from here on, also while the old sessions close (side by side, some seconds over a silent VPN).
            ConnectCancelled = false;
            Set(ConnectionStatus.Connecting, profile);
            if (_explorer is not null)
            {
                StartStep(ConnectionText.Step_ClosingPrevious);
            }

            await CloseAsync();

            (ConnectionProfile Profile, string Password) Current()
            {
                var saved = connections.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile;
                return (saved, connections.GetPassword(saved.Id) ?? throw new DatabaseException(ConnectionText.NoPasswordSaved));
            }

            Task<IDatabaseConnection> OpenFirstAsync(ConnectionProfile to, string password)
            {
                StartStep(ConnectionText.Step_OpeningSession);
                return SessionOpening.OpenAsync(
                    (attempt, token) => OpenAsync(attempt, to, password, token),
                    time ?? TimeProvider.System,
                    attempt => StartStep(TextFormat.Format(ConnectionText.Step_OpeningSessionAgain, attempt, SessionOpening.AttemptLimits.Count)),
                    cts.Token);
            }

            IDatabaseConnection first;
            string password;
            if (byUser)
            {
                (profile, password) = Current();
                connections.AllowLogin(profile, password);
                first = await OpenFirstAsync(profile, password);
            }
            else
            {
                (first, profile, password) = await connections.LogInInTurnAsync(
                    Current, OpenFirstAsync, () => StartStep(ConnectionText.Step_WaitingForLogin), cts.Token);
            }

            connections.PasswordWorked(profile, password); // a password entered with "save" is saved only now (A11)
            var clock = time ?? TimeProvider.System;
            _explorer = new ExplorerSession(
                first, token => OwnSession.OpenAsync(connector, connections, profile, ExplorerAction, clock, readOnlySnapshots: false, token, inTurn: true), clock, WorkspaceAnswersAsync);
            _explorer.GivenUp += byLimit => ExplorerGivenUp?.Invoke(byLimit);

            // WP-86: the password works, so the active workspace's session opens beside the schema – not after it, in front
            // of the first tab. Closed again by CloseAsync if connecting fails.
            await workspaces.OpenAheadAsync(profile, cts.Token);
            var schema = new SchemaCache(_explorer.Schema, profile.EffectiveSchema);
            schema.KeyNamedColumnsFailed += ex => KeyNamedColumnsFailed?.Invoke(ex);
            schema.AuditTemplateFound += () =>
            {
                if (IsConnected && ReferenceEquals(Schema, schema))
                {
                    Changed?.Invoke(); // links of audit tables restored without it (review 3.84.0 saved-state, GS3)
                }
            };
            var template = Task.CompletedTask;
            if (auditTemplates is not null)
            {
                schema.UseAuditTemplate(() => auditTemplates.For(Profile).Template); // the profile as it is now: edited, it applies at once

                // Looked at here, where waiting blocks nobody: from the UI thread a file on a slow share gave no template, and the
                // audit tables had no relationships until the next read (code review of R19, 2).
                template = Task.Run(() => auditTemplates.For(profile), CancellationToken.None);
                await Task.WhenAny(template, Task.Delay(Audit.AuditTemplateSource.Fresh, cts.Token));
            }

            var late = !template.IsCompleted; // asked before: it may answer while the schema loads, after that asked for it
            await FillOrLoadAsync(schema, profile, cts.Token);
            if (late)
            {
                _ = template.ContinueWith(_ => schema.RefreshAuditTemplate(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }

            StartStep(ConnectionText.Step_RestoringWorkspaces);
            await workspaces.AttachAsync(profile, cts.Token);
            var explorer = _explorer;
            Reads.Attach(profile, () => LineGoneAsync(explorer));
            AgentReads.Attach(profile, () => LineGoneAsync(explorer));
            WatchReads.Attach(profile, () => LineGoneAsync(explorer));
            CheckReads.Attach(profile, () => LineGoneAsync(explorer));

            Life = new ConnectLife(clock.GetUtcNow());
            Schema = schema;
            ServerVersion = first.ServerVersion;
            _explorer.Limited = true; // connecting has a cancel of its own; a large schema may answer slowly there (review WP-101, 10)
            FinishSteps();
            SetSaved(ConnectionStatus.Connected, profile);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            FinishSteps();
            await CloseAsync();
            ConnectCancelled = true;
            Set(ConnectionStatus.Disconnected, null);
            return;
        }
        catch (OperationCanceledException)
        {
            // Nobody cancelled (WP-101): the driver or a session given up ended the connect – a failure to show, not a quiet
            // "disconnected" (review of fix-session-open-retry).
            FinishSteps();
            await CloseAsync();
            SetSaved(ConnectionStatus.Failed, profile, new ConnectionError(ConnectionText.ConnectEndedUnasked, null));
            return;
        }
        catch (DatabaseException ex)
        {
            FinishSteps();
            await CloseAsync();
            SetSaved(ConnectionStatus.Failed, profile, new ConnectionError(ex.Message, ex.ErrorCode) { TimedOut = ex is SessionOpenTimeoutException });
            return;
        }
        catch (Exception ex)
        {
            // Never leave the UI stuck in "Connecting".
            FinishSteps();
            await CloseAsync();
            SetSaved(ConnectionStatus.Failed, profile, new ConnectionError(ex.Message, null));
            return;
        }
        finally
        {
            if (ReferenceEquals(_connectCts, cts))
            {
                _connectCts = null;
            }

            _gate.Release();
        }

        await recent.MarkUsedAsync(profile.Id, CancellationToken.None);
    }

    /// <summary>
    /// The schema as read last for the connection (WP-47) if there is one to use – the background check against the database
    /// is the UI's (<see cref="SchemaCache.IsFromCache"/>); otherwise read now, as before. Every state read from the database
    /// is kept for the next connect.
    /// </summary>
    private async Task FillOrLoadAsync(SchemaCache schema, ConnectionProfile profile, CancellationToken cancellationToken)
    {
        if (schemaStates is null)
        {
            await schema.LoadAsync(new SyncProgress<string>(StartStep), cancellationToken);
            return;
        }

        var source = SchemaStateStore.SourceOf(profile);
        schema.Loaded = (state, token) => schemaStates.SaveAsync(profile.Id, state, source, token);
        if (schemaStates.UseCache)
        {
            StartStep(ConnectionText.Step_ReadingCachedSchema);
            if (await schemaStates.ReadAsync(profile.Id, schema.Owner, source, cancellationToken) is { } cached)
            {
                if (TryFill(schema, cached, out var problem))
                {
                    return;
                }

                CachedSchemaUnusable?.Invoke(problem);
            }
        }

        await schema.LoadAsync(new SyncProgress<string>(StartStep), cancellationToken);
    }

    /// <summary>
    /// The store hands out only complete states (<see cref="SchemaStateStore.IsComplete"/>); whatever slips through is read as before.
    /// Any exception: the file stays until the schema was read, and would keep the connection from opening every time (review WP-87).
    /// </summary>
    internal static bool TryFill(SchemaCache schema, SchemaState cached, [NotNullWhen(false)] out Exception? problem)
    {
        try
        {
            schema.Fill(cached);
            problem = null;
            return true;
        }
        catch (Exception ex)
        {
            problem = ex;
            return false;
        }
    }

    /// <summary>
    /// Cancels a running connect, off the calling thread: cancelling sends ODP.NET's break synchronously
    /// (<c>OracleCommand.Cancel</c>), which can stall over the VPN – the Cancel button must not freeze the window.
    /// </summary>
    public void CancelPendingConnect()
    {
        if (_connectCts is not { } cts)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // the connect ended meanwhile
            }
        });
    }

    /// <summary>
    /// Keep-alive: pings the explorer session and the open workspace sessions that have been idle for at least
    /// <paramref name="idleFor"/>. Returns the error if a session turned out to be gone; other failures are left to
    /// the next statement. A side session gone alone (<see cref="Reads"/>, <see cref="AgentReads"/>, <see cref="WatchReads"/>, <see cref="CheckReads"/>) is
    /// only dropped (<see cref="LineGoneAsync"/>). Does nothing while connecting or disconnecting.
    /// </summary>
    public async Task<DatabaseException?> PingIdleSessionsAsync(TimeSpan idleFor, CancellationToken cancellationToken)
    {
        ExplorerSession? held;
        ConnectLife? life;
        bool connected;
        if (!_gate.Wait(0))
        {
            return null;
        }

        try
        {
            connected = IsConnected;
            held = connected ? _explorer : null;
            life = Life;
        }
        finally
        {
            _gate.Release();
        }

        if (held is null)
        {
            return null;
        }

        // The explorer session replaces itself if it does not answer – not once the loss is told: each round logged in again behind the
        // banner. The others are pinged all the same (review WP-101, 3).
        if (Lost is null || held.Current is not null)
        {
            try
            {
                if (await held.PingIfIdleAsync(idleFor, cancellationToken))
                {
                    Answered(life);
                }
            }
            catch (DatabaseException ex) when (ex.IsConnectionLost)
            {
                return ex;
            }
            catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException)
            {
                // As below.
            }
        }

        foreach (var session in workspaces.OpenSessions())
        {
            try
            {
                if (await session.PingIfIdleAsync(idleFor, cancellationToken))
                {
                    Answered(life);
                }
            }
            catch (DatabaseException ex) when (ex.IsConnectionLost)
            {
                return ex;
            }
            catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException)
            {
                // Cancelled (timeout), closed meanwhile (disconnect, workspace closed) or another error: not a lost connection.
            }
        }

        foreach (var side in new[] { Reads, AgentReads, WatchReads, CheckReads })
        {
            if (await side.PingIfIdleAsync(idleFor, cancellationToken) is { } lost && await LineGoneAsync(held))
            {
                return lost;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a workspace's session answers or works. One in use counts, unless it left a cancel unanswered: then it hangs on the same
    /// silent line, and counted as alive the loss was never told (code review R37, second pass). Who asks meanwhile shares the answer: the
    /// ping of the first one made the session look in use to the second.
    /// </summary>
    private Task<bool> WorkspaceAnswersAsync()
    {
        lock (_askLock)
        {
            return _asking is { IsCompleted: false } running ? running : _asking = Task.Run(AskWorkspacesAsync);
        }
    }

    private readonly Lock _askLock = new();
    private Task<bool>? _asking;

    private async Task<bool> AskWorkspacesAsync()
    {
        var clock = time ?? TimeProvider.System;
        using var limit = new CancellationTokenSource(SessionWaits.CancelGrace, clock);
        var token = limit.Token;
        var answers = await Task.WhenAll(workspaces.OpenSessions().Select(async session =>
        {
            if (session.CancelUnansweredSince + SessionWaits.CancelGrace <= clock.GetUtcNow())
            {
                return false;
            }

            var ping = Task.Run(() => session.PingIfIdleAsync(TimeSpan.Zero, token), CancellationToken.None);
            try
            {
                if (await ping.WaitAsync(token) || session.CancelUnansweredSince is null)
                {
                    return true;
                }

                await Task.Delay(SessionWaits.CancelGrace, clock, CancellationToken.None); // a cancel just sent: answered within its grace, or not
                return session.CancelUnansweredSince is null;
            }
            catch (DatabaseException ex)
            {
                return !ex.IsConnectionLost;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                _ = ping.ContinueWith(left => _ = left.Exception, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                return false;
            }
        }));
        return answers.Contains(true);
    }

    /// <summary>
    /// The database answered in <paramref name="life"/>. After a gap too long for it (<see cref="ConnectLife.LongestGap"/>) a new one
    /// begins with this answer: what is read from here on counts again (deep review 3.86.0 connection-sessions, A17).
    /// </summary>
    private void Answered(ConnectLife? life)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        if (life?.Answered(now) == false && ReferenceEquals(Life, life))
        {
            Life = new ConnectLife(now);
        }
    }

    /// <summary>
    /// Asks the explorer session at once, for a caller that got no answer from it (<see cref="ExplorerSession.PingIfIdleAsync"/>): the loss
    /// if the line is gone, null if it answered, is in use or the connection closed.
    /// </summary>
    public async Task<DatabaseException?> FindLossAsync()
    {
        if (!IsConnected || _explorer is not { } explorer)
        {
            return null;
        }

        using var limit = new CancellationTokenSource(ConnectionKeepAlive.PingTimeout, time ?? TimeProvider.System);
        try
        {
            await explorer.PingIfIdleAsync(TimeSpan.Zero, limit.Token);
            return null;
        }
        catch (DatabaseException ex) when (ex.IsConnectionLost && ReferenceEquals(_explorer, explorer))
        {
            return ex;
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException)
        {
            return null; // refused, closed meanwhile or another error: not a lost connection
        }
    }

    /// <summary>
    /// A side session was lost: is the whole connection gone, or did only that session die (killed, its idle limit)? Asks the
    /// explorer session at once, so a line that broke is still reported without waiting for the next click. Only an answer clears
    /// it – also of a session opened in place of one given up: none within <see cref="SessionWaits.CancelGrace"/> counts as gone.
    /// </summary>
    /// <param name="explorer">The explorer session of the connect the side session belonged to.</param>
    private async Task<bool> LineGoneAsync(ExplorerSession explorer)
    {
        using var limit = new CancellationTokenSource(SessionWaits.CancelGrace, time ?? TimeProvider.System);
        var token = limit.Token;
        var ping = explorer.PingIfIdleAsync(TimeSpan.Zero, token);
        try
        {
            await ping.WaitAsync(token);
            return false; // it answered, or it is busy: the call running there tells its own loss
        }
        catch (DatabaseException ex) when (!ex.IsConnectionLost)
        {
            return false; // an answer as well
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException)
        {
            _ = ping.ContinueWith(left => _ = left.Exception, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return ReferenceEquals(_explorer, explorer) // connected again meanwhile: nothing to say about the new sessions
                && !(explorer.Current is null && await WorkspaceAnswersAsync()); // given up, and the next one takes its time to open
        }
    }

    public async Task DisconnectAsync()
    {
        CancelPendingConnect();
        await _gate.WaitAsync();
        try
        {
            await CloseAsync();
            Set(ConnectionStatus.Disconnected, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private volatile bool _disposed;

    /// <summary>
    /// Closed for good: a connect that starts later opens nothing (<see cref="ConnectAsync"/>), one under way is cancelled and
    /// waited for – closing beside it could overlook a session it had just opened (review 3.83.0, A7).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        CancelPendingConnect();
        await _gate.WaitAsync();
        try
        {
            await CloseAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Closes every session, side by side: over a silent VPN each takes some seconds, and one after another they held up
    /// disconnecting and the next connect for the sum of them (review 2026-12-21, M2).
    /// </summary>
    private async Task CloseAsync()
    {
        await Task.WhenAll(
            Reads.DetachAsync(), AgentReads.DetachAsync(), WatchReads.DetachAsync(), CheckReads.DetachAsync(), workspaces.DetachAsync(),
            _explorer?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        _explorer = null;
        Schema = null;
        ServerVersion = null;
    }

    /// <summary>One attempt; its end is reported (<see cref="SessionOpenEnded"/>), also after the connect has ended.</summary>
    private Task<IDatabaseConnection> OpenAsync(int attempt, ConnectionProfile profile, string password, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var opening = OwnSession.LogInAsync(connector, connections, profile, password, ExplorerAction, cancellationToken);
        var synchronous = opening.IsCompleted;
        _ = opening.ContinueWith(opened => SessionOpenEnded?.Invoke(new SessionOpenOutcome(
                attempt,
                Stopwatch.GetElapsedTime(started),
                synchronous,
                opened.IsCanceled ? "cancelled"
                : opened.Exception?.GetBaseException() is DatabaseException error ? error.LogText((Profile ?? profile).MasksValues) // as it is now: marked as production meanwhile
                : opened.Exception?.GetBaseException().Message)),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return opening;
    }

    /// <summary>A new connect: its steps start now; waiting for the previous attempt counts if it was noticeable.</summary>
    private void BeginSteps(DateTimeOffset startedAt, TimeSpan waited, DbMeasure measure)
    {
        lock (_stepLock)
        {
            _measure = measure;
            _steps.Clear();
            ConnectStartedAt = startedAt;
            if (waited >= NoticeableWait)
            {
                _steps.Add(new LoadStep(ConnectionText.Step_WaitingForPrevious, waited));
            }
        }
    }

    /// <summary>The previous step ends here (its duration is recorded), <paramref name="step"/> starts.</summary>
    private void StartStep(string step)
    {
        lock (_stepLock)
        {
            CloseStep();
            Step = step;
            StepStartedAt = DateTimeOffset.Now;
            _stepTimestamp = Stopwatch.GetTimestamp();
            _stepUsedBefore = _measure?.Use ?? DbUse.None;
        }

        StepChanged?.Invoke();
    }

    private void FinishSteps()
    {
        lock (_stepLock)
        {
            CloseStep();
            Steps = _steps.ToList();
            Step = null;
            StepStartedAt = null;
        }

        StepChanged?.Invoke();
    }

    private void CloseStep()
    {
        if (Step is { } step)
        {
            _steps.Add(new LoadStep(step, Stopwatch.GetElapsedTime(_stepTimestamp)) { Db = (_measure?.Use ?? DbUse.None) - _stepUsedBefore });
        }
    }

    /// <summary>
    /// The connection's profile was saved again (review of WP-66): name, group and paths apply at once – the group's audit
    /// template and work clone are looked up by the group's name –, as does an environment that became production; other
    /// changes the session works with only after a new connection (<see cref="ConnectionProfile.AppliesAtOnce"/>, the
    /// dialog offers it).
    /// </summary>
    public void UseSaved(ConnectionProfile saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        lock (_profileLock)
        {
            if (Profile is not { } current || current.Id != saved.Id || current == saved || !current.AppliesAtOnce(saved))
            {
                return;
            }

            Profile = saved;
        }

        Changed?.Invoke();
    }

    /// <summary>Saving a profile and the end of connecting both replace <see cref="Profile"/>, on different threads.</summary>
    private readonly Lock _profileLock = new();

    /// <summary>
    /// The end of connecting: the profile saved meanwhile (<see cref="UseSaved"/>, review of WP-66) if the session it opened is
    /// the same, else the one it started with.
    /// </summary>
    private void SetSaved(ConnectionStatus status, ConnectionProfile started, ConnectionError? error = null)
    {
        lock (_profileLock)
        {
            Profile = Profile is { } now && now.Id == started.Id && started.AppliesAtOnce(now) ? now : started;
            (Status, Error, Lost) = (status, error, null);
        }

        Changed?.Invoke();
    }

    private void Set(ConnectionStatus status, ConnectionProfile? profile, ConnectionError? error = null)
    {
        Status = status;
        Profile = profile;
        Error = error;
        Lost = null;
        Changed?.Invoke();
    }
}
