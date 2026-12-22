using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <param name="Outputs">Output parameters by name (<c>RETURNING ROWID INTO :p_rowid</c>), as text.</param>
internal sealed record NonQueryResult(int Rows, IReadOnlyDictionary<string, object?> Outputs);

/// <summary>Values shown in <c>V$SESSION</c> (MODULE, ACTION, CLIENT_INFO) to identify who holds a session.</summary>
public sealed record SessionContext(string Module, string Action, string? ClientInfo = null);

/// <summary>
/// One long-lived Oracle connection (one per workspace). <see cref="OracleConnection"/> is not thread-safe, so all
/// commands are serialized (<see cref="ExclusiveAsync{T}"/>). <see cref="ExecuteReaderAsync{T}"/> refuses anything but
/// plain queries; writing goes only through the internal <see cref="ExecuteNonQueryAsync"/>, inside an explicit transaction,
/// and DDL only through the internal <see cref="ExecuteDdlAsync"/>, outside of any transaction.
/// Errors leave the session as <see cref="DatabaseException"/> (translated in one place, <see cref="ExclusiveAsync{T}"/>);
/// refusals as <see cref="RefusedException"/>; a disposed session cancels its callers.
/// </summary>
/// <remarks>
/// Transactions (ADR 0006, <c>OracleSession.Transactions.cs</c>): a locked session (<see cref="UseReadOnlySnapshotsAsync"/>)
/// always runs in a <c>SET TRANSACTION READ ONLY</c> transaction, so Oracle itself rejects DML. That statement must be the
/// first of an ODP.NET transaction – without one, ODP.NET commits after every statement and the read-only transaction ends
/// at once. DDL still runs in a read-only transaction (implicit commit), which is why the statement guards stay.
/// </remarks>
public sealed partial class OracleSession : IAsyncDisposable
{
    /// <summary>New snapshots tried per query before the error is reported (ORA-01466 waits 1, 2, 3 s).</summary>
    private const int MaxSnapshotRetries = 3;

    /// <summary>
    /// Characters of LONG columns fetched with the row (<c>ALL_TAB_COLUMNS.DATA_DEFAULT</c>, <c>ALL_VIEWS.TEXT</c>).
    /// Without it, ODP.NET returns no LONG data. 32767 is the driver's maximum; table data never selects LONG columns.
    /// </summary>
    internal const int LongFetchSize = 32767;

    /// <summary>How long disposing waits for a running command after cancelling it, before closing anyway.</summary>
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(10);

    private readonly OracleConnection _connection;

    /// <summary>Serializes all use of <see cref="_connection"/> and lets callers go when the session is disposed.</summary>
    private readonly SessionGate _gate;
    private long _lastRoundTrip = Environment.TickCount64;
    private volatile OracleCommand? _running;
    private long _cancelledAt;

    /// <summary>
    /// Since when a cancelled command still holds the session: normally milliseconds, over a path gone silent until TCP gives up
    /// – and every other call waits behind it (review 3.83.0, A5). Null if none does.
    /// </summary>
    public DateTimeOffset? CancelUnansweredSince =>
        Interlocked.Read(ref _cancelledAt) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    private OracleSession(OracleConnection connection)
    {
        _connection = connection;
        _gate = new SessionGate(Translate, () =>
        {
            _running = null;
            Interlocked.Exchange(ref _cancelledAt, 0);
            Interlocked.Exchange(ref _lastRoundTrip, Environment.TickCount64);
        });
    }

    public string ServerVersion => _connection.ServerVersion;

    /// <summary>A single plain query (SELECT/WITH, no FOR UPDATE) – the only kind the read path runs. See <see cref="StatementGuard"/>.</summary>
    internal static bool IsReadOnlyStatement(string sql) => StatementGuard.IsQuery(sql);

    /// <summary>
    /// A single INSERT, UPDATE, DELETE or MERGE (MERGE since the SQL editor, ADR 0014). Never DDL: it would commit
    /// implicitly, also inside a read-only transaction.
    /// </summary>
    internal static bool IsWriteStatement(string sql) => StatementGuard.IsWrite(sql);

    /// <summary>A single SELECT ending in FOR UPDATE WAIT n or FOR UPDATE NOWAIT – never one that waits forever.</summary>
    internal static bool IsLockStatement(string sql) => StatementGuard.IsLock(sql);

    /// <summary>A single DDL statement without TRUNCATE, PL/SQL and binds (WP-22, ADR 0019). See <see cref="StatementGuard.IsDdl"/>.</summary>
    internal static bool IsDdlStatement(string sql) => StatementGuard.IsDdl(sql);

    public static async Task<OracleSession> OpenAsync(string connectionString, SessionContext context, CancellationToken cancellationToken)
    {
        var connection = new OracleConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);

            // ODP.NET derives NLS settings from the Windows locale; German Windows gives NLS_SORT=GERMAN, which sorts
            // digits after letters and cannot use B-tree indexes. Browsing needs a predictable, machine-independent order.
            var globalization = connection.GetSessionInfo();
            globalization.Sort = "BINARY";
            globalization.Comparison = "BINARY";
            connection.SetSessionInfo(globalization);

            connection.ModuleName = context.Module;
            connection.ActionName = ToSessionAttribute(context.Action);
            connection.ClientInfo = ToSessionAttribute(context.ClientInfo ?? string.Empty);
            DbMeasure.CountSessionOpened(); // WP-86
            return new OracleSession(connection);
        }
        catch (OracleException ex) when (ex.Number == OracleErrorCodes.UserCancelled)
        {
            await connection.DisposeAsync();
            throw new OperationCanceledException("Opening the session was cancelled.", ex, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Changes ACTION in <c>V$SESSION</c> (e.g. after renaming a workspace); sent with the next round trip.</summary>
    public Task SetActionAsync(string action, CancellationToken cancellationToken) =>
        ExclusiveAsync(() =>
        {
            _connection.ActionName = ToSessionAttribute(action);
            return Task.CompletedTask;
        }, cancellationToken);

    /// <summary>
    /// Makes a value safe for ACTION/CLIENT_INFO: ASCII only, at most 64 characters. ODP.NET (managed, 23.26) breaks
    /// the session when these attributes contain non-ASCII characters – the next round trip fails with ORA-12537 and
    /// the connection is gone (integration test). Workspace names like "Prüfung" are common, so umlauts are
    /// transliterated (ä → ae), accents dropped (é → e) and anything else replaced by '?'.
    /// </summary>
    internal static string ToSessionAttribute(string value)
    {
        const int maxLength = 64;
        var result = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormC))
        {
            result.Append(c switch
            {
                'ä' => "ae",
                'ö' => "oe",
                'ü' => "ue",
                'Ä' => "Ae",
                'Ö' => "Oe",
                'Ü' => "Ue",
                'ß' => "ss",
                '–' or '—' => "-",
                < '\u0080' when !char.IsControl(c) => c.ToString(),
                _ when char.IsLowSurrogate(c) => "", // the high surrogate already became '?'
                _ when char.IsHighSurrogate(c) => "?",
                _ when c.ToString().Normalize(NormalizationForm.FormD)[0] is var b and < '\u0080' && !char.IsControl(b) => b.ToString(),
                _ => "?",
            });
            if (result.Length >= maxLength)
            {
                break;
            }
        }

        return result.Length > maxLength ? result.ToString(0, maxLength) : result.ToString();
    }

    /// <summary>The statement of <see cref="PingAsync"/>; the settings show it.</summary>
    public const string PingSql = "SELECT 1 FROM DUAL";

    /// <summary>Round trip with <see cref="PingSql"/>.</summary>
    public async Task<TimeSpan> PingAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        await ExecuteReaderAsync(PingSql, [], (reader, ct) => reader.ReadAsync(ct), cancellationToken);
        return stopwatch.Elapsed;
    }

    /// <summary>
    /// Keep-alive: pings only if the session has been idle for at least <paramref name="idleFor"/>. A session that is
    /// running a statement or already closed is left alone. False if it did not ping.
    /// </summary>
    public async Task<bool> PingIfIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken)
    {
        var idle = TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastRoundTrip));
        if (_gate.IsClosed || _gate.IsBusy || idle < idleFor)
        {
            return false;
        }

        await PingAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Runs a query and hands the open reader to <paramref name="read"/>. Cancelling the token cancels the
    /// statement on the server; the session stays usable afterwards.
    /// </summary>
    /// <remarks>
    /// In a locked session, a query that fails because the snapshot cannot serve it (<see cref="OracleErrorCodes.SnapshotUnusable"/>)
    /// is retried in a new snapshot (up to <see cref="MaxSnapshotRetries"/> times); <paramref name="read"/> must therefore not keep state across calls.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The statement is not a plain query (see <see cref="IsReadOnlyStatement"/>).</exception>
    public Task<T> ExecuteReaderAsync<T>(
        string sql,
        IReadOnlyList<QueryParameter> parameters,
        Func<DbDataReader, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken) =>
        ExecuteReaderAsync(sql, parameters, read, WholeLobs, cancellationToken);

    /// <summary>Whole LOBs come with each row (<see cref="OracleCommand.InitialLOBFetchSize"/> = -1).</summary>
    internal const int WholeLobs = -1;

    /// <inheritdoc cref="ExecuteReaderAsync{T}(string, IReadOnlyList{QueryParameter}, Func{DbDataReader, CancellationToken, Task{T}}, CancellationToken)"/>
    /// <param name="lobPrefetch">
    /// Characters or bytes of each LOB that come with the row; the length always comes along (review 3.40.0, A12: the SQL
    /// editor keeps a preview only, but fetched every LOB whole – also of the rows it skips to reach a page).
    /// </param>
    /// <param name="entered">
    /// Runs once the call holds the gate, before the statement (again for a repeat in a new snapshot): a time limit of the
    /// statement itself starts here, not while it waits behind another caller (review of R8, audit highlighting).
    /// </param>
    /// <param name="repeatInNewSnapshot">
    /// False for a read whose errors a new snapshot cannot fix: a flashback query (WP-44) fails with ORA-01555/01466 because
    /// the undo does not reach back or the table was rewritten – repeated, the whole diff ran up to four times on Prod
    /// (review of WP-44).
    /// </param>
    internal async Task<T> ExecuteReaderAsync<T>(
        string sql,
        IReadOnlyList<QueryParameter> parameters,
        Func<DbDataReader, CancellationToken, Task<T>> read,
        int lobPrefetch,
        CancellationToken cancellationToken,
        Action? entered = null,
        bool repeatInNewSnapshot = true)
    {
        GuardReadOnly(sql);
        return await ReadInSnapshotAsync(_ =>
        {
            entered?.Invoke();
            return ReadCoreAsync(sql, parameters, read, cancellationToken, lobPrefetch);
        }, cancellationToken, repeatInNewSnapshot);
    }

    /// <summary>
    /// Tripwire of every read: ExecuteReader would run DML just as well, and without a transaction ODP.NET commits it at once.
    /// One place for the plain reader, the streaming reader and its nested reads (review 3.44.0, B2: it stood there three times).
    /// </summary>
    /// <exception cref="InvalidOperationException">The statement is not a plain query (see <see cref="IsReadOnlyStatement"/>).</exception>
    internal static void GuardReadOnly(string sql)
    {
        if (!IsReadOnlyStatement(sql))
        {
            throw new InvalidOperationException("Only read-only queries (SELECT/WITH without FOR UPDATE) run this way.");
        }
    }

    /// <summary>
    /// Runs a read in the session's gate; in a locked session one the snapshot cannot serve is repeated in a new snapshot
    /// (<see cref="ShouldRetry"/>). <paramref name="read"/> gets the <see cref="NestedReader"/> of its attempt – the plain
    /// reader ignores it. One loop for both readers (review 3.44.0, B2).
    /// </summary>
    private Task<T> ReadInSnapshotAsync<T>(Func<NestedReader, Task<T>> read, CancellationToken cancellationToken, bool repeat = true) =>
        ExclusiveAsync(async () =>
        {
            if (_readOnlySnapshots && _open is null)
            {
                // An earlier snapshot restart failed (lost connection, cancelled): a locked session never reads in autocommit.
                await RestartSnapshotCoreAsync(cancellationToken);
            }

            for (var attempt = 1; ; attempt++)
            {
                var nested = new NestedReader(this);
                try
                {
                    return await read(nested);
                }
                catch (OracleStatementException ex) when (repeat && ShouldRetry(_readOnlySnapshots, nested.HandedOn, attempt, ex.Oracle?.Number))
                {
                    // A snapshot taken within about a second of the DDL is still too old for it (ORA-01466).
                    if (ex.Oracle!.Number == OracleErrorCodes.DefinitionChanged)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    }

                    await RestartSnapshotCoreAsync(cancellationToken);
                }
                finally
                {
                    nested.End();
                }
            }
        }, cancellationToken);

    /// <summary>
    /// Whether a read that failed with <paramref name="oracleError"/> runs again in a new snapshot: only in a locked session,
    /// only for the errors of an unusable snapshot, at most <see cref="MaxSnapshotRetries"/> times – and never once rows were
    /// handed on (<paramref name="handedOn"/>): an export would write them a second time (review 3.44.0, C4).
    /// </summary>
    internal static bool ShouldRetry(bool readOnlySnapshots, bool handedOn, int attempt, int? oracleError) =>
        readOnlySnapshots && !handedOn && attempt <= MaxSnapshotRetries && oracleError is { } number && OracleErrorCodes.SnapshotUnusable.Contains(number);

    /// <summary>
    /// Rolls back an open transaction first: nothing uncommitted may survive by accident. A running command (grid page,
    /// keep-alive ping) is cancelled and finishes before the connection closes – <see cref="OracleConnection"/> is not
    /// thread-safe. Callers – the one whose command runs and those waiting for the session – get an
    /// <see cref="OperationCanceledException"/> at once. Takes at most <see cref="DisposeWait"/>: a command that ignores the
    /// cancel (a VPN that went silent) is left behind, and its connection closes in the background.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_gate.IsClosed)
        {
            return;
        }

        await _gate.BeginCloseAsync();
        CancelRunningCommand();
        if (!await _gate.EnterAfterCloseAsync(DisposeWait))
        {
            // ODP.NET closes synchronously, and on a connection that went silent it blocks until TCP gives up – never on
            // the caller's (UI) thread. Closing ends the session; Oracle rolls back.
            _ = Task.Run(async () =>
            {
                try
                {
                    await _connection.DisposeAsync();
                }
                catch (Exception ex) when (ex is OracleException or InvalidOperationException or ObjectDisposedException)
                {
                    // the connection is gone either way
                }
            });
            return;
        }

        // Rollback and close in the background as well, within the same limit (review 3.31.0, A7): ODP.NET has no DisposeAsync
        // of its own – DbConnection's closes synchronously, and on a connection that went silent while idle that blocked the
        // caller (the UI thread when disconnecting) until TCP gave up. An error closing it changes nothing (ST-9).
        var closing = Task.Run(async () =>
        {
            try
            {
                await EndTransactionQuietlyAsync();
            }
            finally
            {
                try
                {
                    await _connection.DisposeAsync();
                }
                catch (Exception ex) when (ex is OracleException or InvalidOperationException or ObjectDisposedException)
                {
                    // the connection is gone either way
                }

                _gate.Release();
            }
        });

        try
        {
            await closing.WaitAsync(DisposeWait);
        }
        catch (TimeoutException)
        {
            // left behind: it closes in the background
        }
    }

    /// <summary>
    /// Every use of the connection: takes the gate (once the session is disposed, the call is abandoned like a cancelled
    /// one – also for callers that were already waiting), runs <paramref name="body"/>, translates Oracle errors into
    /// <see cref="DatabaseException"/> – the one place they are translated – and releases the gate. See <see cref="SessionGate"/>.
    /// </summary>
    /// <remarks>
    /// WP-86: the time a call waits for the gate counts for the measure of its action, and while it holds the gate the session
    /// names that action (<see cref="HeldFor"/>).
    /// </remarks>
    private Task<T> ExclusiveAsync<T>(Func<Task<T>> body, CancellationToken cancellationToken)
    {
        var measure = DbMeasure.Current;
        if (measure is null && !_gate.IsBusy)
        {
            return _gate.RunAsync(body, cancellationToken);
        }

        var waitStarted = Stopwatch.GetTimestamp();
        return _gate.RunAsync(async () =>
        {
            DbMeasure.CountWait(Stopwatch.GetElapsedTime(waitStarted));
            _heldFor = measure?.Action;
            try
            {
                return await body();
            }
            finally
            {
                _heldFor = null;
            }
        }, cancellationToken);
    }

    private DbAction? _heldFor;

    /// <summary>The action whose call holds the session now, if it is measured (WP-86: a tab waits for the C# model).</summary>
    public DbAction? HeldFor => _heldFor;

    private Task ExclusiveAsync(Func<Task> body, CancellationToken cancellationToken) =>
        ExclusiveAsync(async () =>
        {
            await body();
            return true;
        }, cancellationToken);

    /// <summary>
    /// One command: cancelling <paramref name="cancellationToken"/> cancels it on the server (ORA-01013 becomes
    /// <see cref="OperationCanceledException"/>); other Oracle errors carry the statement. Caller holds the gate.
    /// </summary>
    private async Task<T> RunAsync<T>(
        string sql, IReadOnlyList<QueryParameter> parameters, Func<OracleCommand, CancellationToken, Task<T>> run, CancellationToken cancellationToken,
        int lobPrefetch = WholeLobs)
    {
        await using var command = CreateCommand(sql, parameters, lobPrefetch);
        DbMeasure.CountStatement(); // WP-86

        // ODP.NET sends the break synchronously, and over a silent VPN it blocks: whoever cancels the token (a click on
        // "Cancel", closing a view – the UI thread) froze with it (review 3.40.0, A3). ODP.NET only ever sees a token that
        // is cancelled on a pool thread – its own registrations (async calls) included.
        using var background = new CancellationTokenSource();
        var trace = StartTrace(command);
        await using var forward = cancellationToken.Register(() =>
        {
            Interlocked.CompareExchange(ref _cancelledAt, DateTimeOffset.UtcNow.Ticks, 0);
            CancelInBackground(background);
        });
        var cancelRegistration = background.Token.Register(static t => ((CommandTrace)t!).Cancel(), trace);
        var ended = "with an error";
        try
        {
            var result = await run(command, background.Token);
            ended = "normally";
            return result;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            ended = "cancelled";
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (OracleException ex) when (ex.Number == OracleErrorCodes.UserCancelled
                                         || (cancellationToken.IsCancellationRequested && OracleErrorCodes.IsCancel(ex.Number, ex.Message)))
        {
            ended = "with ORA-01013";
            throw new OperationCanceledException("The statement was cancelled.", ex, cancellationToken);
        }
        catch (OracleException ex)
        {
            ended = $"with {OracleErrorCodes.Code(ex.Number)}";
            throw new OracleStatementException(sql, parameters, ex);
        }
        finally
        {
            // A break may still be sent until the registration is gone (disposing waits for one under way): note both.
            trace.Returned();
            await cancelRegistration.DisposeAsync();
            trace.Ended(ended);

            // Disposing the command leaves its parameters alone; a LOB bind (LOB editor) may hold a temporary LOB that
            // would otherwise stay in TEMP until the finalizer runs – in sessions that live for hours.
            foreach (OracleParameter parameter in command.Parameters)
            {
                parameter.Dispose();
            }
        }
    }

    /// <summary>A query; the reader goes to <paramref name="read"/>. Caller holds the gate.</summary>
    private Task<T> ReadCoreAsync<T>(
        string sql, IReadOnlyList<QueryParameter> parameters, Func<DbDataReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken,
        int lobPrefetch = WholeLobs) =>
        RunAsync(sql, parameters, async (command, ct) =>
        {
            var oracle = (OracleDataReader)await command.ExecuteReaderAsync(ct);
            oracle.SuppressGetDecimalInvalidCastException = true; // NUMBER(38) exceeds decimal
            await using var reader = new CountingReader(oracle);
            try
            {
                return await read(reader, ct);
            }
            finally
            {
                reader.Count(); // WP-86: rows and fetches for the measure of the action, while the reader is open
            }
        }, cancellationToken, lobPrefetch);

    /// <summary>Commands join the connection's open transaction by themselves (integration test).</summary>
    private OracleCommand CreateCommand(string sql, IReadOnlyList<QueryParameter> parameters, int lobPrefetch = WholeLobs)
    {
        // After a fatal error (ORA-03113 …) ODP.NET closes the connection; report that like the error itself.
        if (_connection.State != ConnectionState.Open)
        {
            throw new OracleStatementException(sql, parameters, null);
        }

        var command = _connection.CreateCommand();
        command.BindByName = true;
        command.InitialLONGFetchSize = LongFetchSize;
        // Whole LOBs come with the row (LOB editor, locked rows of the concurrency check). Grid queries never select a
        // LOB column itself, only a preview and its length (QueryBuilder); the SQL editor takes a preview (A12).
        command.InitialLOBFetchSize = lobPrefetch;
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(OracleParameters.From(parameter));
        }

        _running = command; // cancelled by DisposeAsync
        return command;
    }

    /// <summary>
    /// Cancels the running command on a pool thread – "Disconnect session" runs on the UI thread, and
    /// <see cref="OracleCommand.Cancel"/> blocks while the connection does not answer (review 3.40.0, A3).
    /// </summary>
    private void CancelRunningCommand()
    {
        if (_running is not { } running)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                running.Cancel();
            }
            catch (Exception ex) when (ex is OracleException or InvalidOperationException or ObjectDisposedException)
            {
                // the command already finished
            }
        });
    }

    /// <summary>Cancels <paramref name="source"/> on a pool thread, and with it what is registered on its token (<see cref="RunAsync"/>).</summary>
    private static void CancelInBackground(CancellationTokenSource source) => _ = Task.Run(() =>
    {
        try
        {
            source.Cancel();
        }
        catch (Exception ex) when (ex is OracleException or InvalidOperationException or ObjectDisposedException or AggregateException)
        {
            // the command finished meanwhile (the source is disposed with it), or its cancel failed: it ends either way
        }
    });
}
