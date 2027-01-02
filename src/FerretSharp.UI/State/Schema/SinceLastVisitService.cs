using System.Runtime.CompilerServices;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What changed in a connection's schema since the user last looked (WP-47), for the status bar and the dialog.</summary>
/// <param name="Schema">The schema cache it was found for: a later connect of the same connection has another one.</param>
/// <param name="Seen">The user looked at it (or dismissed it): the status bar shows it muted, the dialog still can.</param>
/// <param name="Dismissed">The user put it away: the status bar shows nothing more.</param>
public sealed record SinceLastVisitReport(Guid ConnectionId, SchemaCache Schema, SchemaChanges Changes, bool Seen, bool Dismissed = false)
{
    /// <summary>What was read when the changes were found: who looks at them has seen this, not what a check found meanwhile (WP-120).</summary>
    internal LastReadState? Read { get; init; }
}

/// <summary>
/// "Since your last visit" (WP-47, decisions of the user 2026-12-04): after connecting, reads the structure of the schema
/// on a session of its own (<see cref="SchemaCompareLoader"/>, as the schema comparison does), compares it with what the
/// user saw last (<see cref="SeenState"/>) and keeps the result per connection. The changes count until the user looks at
/// them (<see cref="MarkSeenAsync"/>). With a C# model, new entries of the model report count too, once the model is there.
/// The first visit only remembers what there is.
/// <para>
/// WP-120 (ADR 0078): each check is also compared with the one before (<see cref="LastReadState"/>), and what differs goes into the
/// history of the connection. A cheap query (<see cref="ObjectStamps"/>) says first whether the structure has to be read at all – after
/// connecting, and while the connection is open (<see cref="CheckAgainAsync"/>, called by <see cref="SchemaWatch"/>).
/// </para>
/// </summary>
public sealed class SinceLastVisitService(
    SchemaStateStore store,
    SchemaHistoryStore history,
    SchemaCompareLoader loader,
    ReportExceptionSource exceptions,
    ILogger<SinceLastVisitService> logger,
    TimeProvider? time = null)
{
    /// <summary>How long the cheap query may take. It runs on the explorer session: a click there waits behind it.</summary>
    public static readonly TimeSpan StampLimit = TimeSpan.FromSeconds(20);

    /// <summary>Between two reads of the structure while the connection is open: what moves often is read in one go.</summary>
    public static readonly TimeSpan BetweenReads = TimeSpan.FromMinutes(30);

    /// <summary>How long reading the structure may take; then the check gives up (a hint is not worth a session for longer).</summary>
    public static readonly TimeSpan SnapshotLimit = TimeSpan.FromMinutes(5);

    /// <summary>After this a file that could not be read is asked for again.</summary>
    public static readonly TimeSpan SeenRetry = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();

    /// <summary>The structure read last per connection, in memory only; those of a connection gone for <see cref="FreshFor"/> go with the next check.</summary>
    private readonly Dictionary<Guid, LastRead> _lastRead = [];
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly ConditionalWeakTable<SchemaCache, object> _started = [];
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>One check per connection at a time: one while it is open and one of the next connect would each write the same change into the history.</summary>
    private readonly Dictionary<Guid, SemaphoreSlim> _checking = [];

    /// <summary>When the schema of a connect was last asked about.</summary>
    private readonly ConditionalWeakTable<SchemaCache, Checks> _checks = [];

    /// <summary>
    /// When the structure of a connection was last read, also in vain (<see cref="TimeProvider.GetTimestamp"/>), and how often in a row it took too long:
    /// over a line too slow for <see cref="SnapshotLimit"/> it was read for nothing every half an hour (deep review 3.86.0 schema-objects, A22).
    /// </summary>
    private readonly Dictionary<Guid, (long At, int TooSlow)> _structureRead = [];

    /// <summary>DDL that ran here. Inside the lock.</summary>
    private readonly OwnDdlNotes _own = new();

    /// <summary>What the file of the state read last holds, as far as it was written in this run. Weak: a structure is megabytes, and a connection may be gone for good.</summary>
    private readonly Dictionary<Guid, (WeakReference<SchemaSnapshot> Snapshot, IReadOnlyList<PlSqlObjectSummary> PlSqlObjects)> _inFile = [];

    /// <summary>Counts the entries of this run per connection.</summary>
    private readonly Dictionary<Guid, int> _historyVersion = [];

    /// <summary>Entries the history file did not take (locked for the moment): before the next one.</summary>
    private readonly Dictionary<Guid, List<SchemaHistoryEntry>> _unwritten = [];
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A report was found, changed, seen or gone; may fire on any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// A check found the connection gone; may fire on any thread. As <see cref="ConnectionKeepAlive.ConnectionLost"/>: only in the log, without
    /// the keep-alive the banner came with the next click (review 3.86.0, A11).
    /// </summary>
    public event Action<ActiveConnection, DatabaseException>? ConnectionLost;

    /// <summary>Whether the setting is on (read at each use).</summary>
    public bool IsOn => store.UseSinceLastVisit;

    /// <summary>The report of the connection's current schema; null if there is none (yet), or for another connect.</summary>
    public SinceLastVisitReport? ReportOf(Guid connectionId, SchemaCache? schema)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(connectionId, out var entry) && ReferenceEquals(entry.Schema, schema) ? entry.Report : null;
        }
    }

    /// <summary>
    /// Whether the work after this connect (check of a cached schema, then <see cref="CheckAsync"/>) is still to start: true
    /// once per schema cache, i.e. per connect – for all shells, the service is one per app (review WP-47).
    /// </summary>
    public bool TryStart(SchemaCache schema) => _started.TryAdd(schema, schema);

    /// <summary>Whether <see cref="TryStart"/> was true for <paramref name="schema"/> already.</summary>
    public bool HasStarted(SchemaCache schema) => _started.TryGetValue(schema, out _);

    /// <summary>
    /// Reads the structure and compares it (once per connect; the shell calls it after the schema is current). Failures are
    /// logged only – the feature is a hint, connecting does not depend on it. Reading gives up after
    /// <see cref="SnapshotLimit"/>, and when the connection is disconnected or connected again meanwhile (review WP-47).
    /// </summary>
    public async Task CheckAsync(ConnectionScope scope, SchemaCache schema, CancellationToken cancellationToken)
    {
        if (!IsOn)
        {
            // Switched on later, the connection still open is due at once (review WP-120, K2): its turn after connecting is over.
            var off = _checks.GetOrCreateValue(schema);
            (off.Asked, off.Moved) = (_time.GetTimestamp(), true);
            return;
        }

        // The life before the look at the schema: that it is still this connect's says so of both.
        if (scope.Active.Life is not { } life || scope.Profile is not { } profile || !ReferenceEquals(scope.Active.Schema, schema))
        {
            return;
        }

        var turn = TurnOf(profile.Id);
        await turn.WaitAsync(cancellationToken);
        try
        {
            await CheckConnectAsync(scope, profile, schema, life, cancellationToken);
        }
        finally
        {
            _checks.GetOrCreateValue(schema).Asked = _time.GetTimestamp();
            turn.Release();
        }
    }

    private async Task CheckConnectAsync(ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, ConnectLife life, CancellationToken cancellationToken)
    {
        var (owner, source) = (schema.Owner, SchemaStateStore.SourceOf(profile));
        var began = _time.GetTimestamp();
        var at = _time.GetLocalNow();
        var stamps = await StampsAsync(scope.Active, profile, schema, cancellationToken);
        var units = SinceLastVisit.OwnUnits(schema.PlSqlObjects, owner);
        if (stamps is { Count: > 0 } && !ObjectStamps.Agree(stamps, units))
        {
            // Listed at another moment, on connecting or long before: what came in between is in the stamps and would never be missed.
            if (await UnitsAsync(scope.Active, profile, schema, cancellationToken) is { } listed)
            {
                units = listed;
            }
            else
            {
                stamps = null;
            }
        }

        var fresh = FreshOf(profile, owner, life);
        LastReadState? last;
        SeenState? seen;
        try
        {
            last = fresh ?? await OnceMoreAsync(() => store.ReadLastAsync(profile.Id, owner, source, cancellationToken), cancellationToken);
            seen = await OnceMoreAsync(() => store.ReadSeenAsync(profile.Id, owner, source, cancellationToken), cancellationToken);
        }
        catch (IOException ex)
        {
            // Not a first visit: nothing is written, the next connect compares with what is in the file.
            logger.LogWarning(ex, "Changes since the last visit of {Connection} not checked: what was seen could not be read", profile.Name);
            return;
        }

        LastReadState now;
        string how;
        var structureChecked = true;
        if (last is not null && ObjectStamps.Compare(last.Stamps, stamps) is { Known: true, Structure: false })
        {
            // Decision of the user (2026-12-28): nothing moved since the structure was read, so it is not read again.
            now = last with { CheckedAt = at, PlSqlObjects = units, Stamps = stamps };
            structureChecked = !last.Snapshot.Partial; // see CheckOpenAsync
            how = "structure unchanged";
        }
        else if (fresh is not null)
        {
            // With the old stamps: what moved meanwhile, the check while the connection is open finds (one connection at a time).
            now = fresh with { PlSqlObjects = units };
            structureChecked = false;
            _checks.GetOrCreateValue(schema).Moved = ObjectStamps.Compare(fresh.Stamps, stamps).Structure;
            how = "structure read before";
        }
        else
        {
            var started = _time.GetTimestamp();
            NoteRead(profile.Id);
            if (await ReadAsync(scope, profile, schema, cancellationToken) is not { } structure)
            {
                return;
            }

            (at, now) = (structure.ReadAt, new LastReadState(owner, structure.ReadAt, structure, units, stamps));
            how = $"structure read in {(long)_time.GetElapsedTime(started).TotalMilliseconds} ms";
        }

        lock (_lock)
        {
            _lastRead[profile.Id] = new LastRead(profile, now, life);
        }

        // Before WP-120 only what was seen was kept: the changes since then are the first entry.
        var before = last ?? (seen is null ? null : new LastReadState(owner, seen.SeenAt, seen.Snapshot, seen.PlSqlObjects, null));
        var found = await RememberAsync(profile, source, before, now, at, began, structureChecked);
        var taken = seen is null ? null : SeenNow(seen, found, before!, now);
        await ReportAsync(scope, profile, schema, now, taken, save: seen is null || !ReferenceEquals(taken, seen), source, how);
    }

    /// <summary>
    /// How long ago the schema was last asked about on this connect, successfully or not; the longest time if a check is due at once (something
    /// moved while the connection was gone, or the setting was off), as soon as the structure may be read. Null before <see cref="CheckAsync"/> ended.
    /// </summary>
    internal TimeSpan? SinceAsked(Guid connection, SchemaCache schema) =>
        !_checks.TryGetValue(schema, out var checks) || checks.Asked is not { } asked ? null
        : checks.Moved && MayRead(connection) ? TimeSpan.MaxValue
        : _time.GetElapsedTime(asked);

    /// <summary>When the structure on this connect was last found to be the one of the history; null if it was not.</summary>
    public DateTimeOffset? CheckedAt(Guid connectionId)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(connectionId, out var entry) ? entry.Now.CheckedAt : null;
        }
    }

    /// <summary>
    /// Asks the open connection whether something moved since the last check, and only then reads what (WP-120, stage 2). Failures are
    /// logged only. A check of the same connection that still runs is not waited for.
    /// </summary>
    public async Task CheckAgainAsync(ConnectionScope scope, SchemaCache schema, CancellationToken cancellationToken)
    {
        if (!IsOn || scope.Active.Life is not { } life || scope.Profile is not { } profile || !ReferenceEquals(scope.Active.Schema, schema))
        {
            return;
        }

        var turn = TurnOf(profile.Id);
        if (!await turn.WaitAsync(0, cancellationToken))
        {
            return;
        }

        var checks = _checks.GetOrCreateValue(schema);
        checks.Moved &= !MayRead(profile.Id);
        try
        {
            Entry? entry;
            lock (_lock)
            {
                ForgetOld();
                entry = _entries.TryGetValue(profile.Id, out var current) && ReferenceEquals(current.Schema, schema) ? current : null;
            }

            if (entry is not null)
            {
                await CheckOpenAsync(scope, profile, schema, entry, life, cancellationToken);
            }
            else if (MayRead(profile.Id))
            {
                await CheckConnectAsync(scope, profile, schema, life, cancellationToken); // the check after connecting failed
            }
        }
        finally
        {
            checks.Asked = _time.GetTimestamp();
            turn.Release();
        }
    }

    private async Task CheckOpenAsync(
        ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, Entry entry, ConnectLife life, CancellationToken cancellationToken)
    {
        var before = entry.Now;
        var began = _time.GetTimestamp();
        var at = _time.GetLocalNow();
        var stamps = await StampsAsync(scope.Active, profile, schema, cancellationToken);
        if (stamps is not { Count: > 0 })
        {
            return; // not known: reading the structure every half an hour to find out would cost more than it is worth
        }

        // Without those of the reading (the query failed then) anything may have moved since: read once more, with them.
        var move = before.Stamps is { Count: > 0 } ? ObjectStamps.Compare(before.Stamps, stamps) : new StampMove(true, true, true);
        if (move.Structure && !MayRead(profile.Id))
        {
            return; // the next checks see it, too
        }

        if (!move.Structure && !move.Units)
        {
            logger.LogDebug("Schema of {Connection} unchanged, asked in {Ms} ms", profile.Name, (long)_time.GetElapsedTime(began).TotalMilliseconds);
            lock (_lock)
            {
                Keep(before with { CheckedAt = at, Stamps = stamps });

                // A login that sees only a part is not told of every object that moved (an index of another schema): own DDL on it is still to be found.
                _own.Compared(profile.Id, began, unitsOnly: before.Snapshot.Partial);
            }

            if (HasUnwritten(profile.Id))
            {
                await KeepAsync(profile, entry.Source, null, entry.Now); // it waited for the next change (deep review 3.86.0 schema-objects, A11)
            }

            return;
        }

        var structure = before.Snapshot;
        if (move.Structure)
        {
            NoteRead(profile.Id);
            if (await ReadAsync(scope, profile, schema, cancellationToken) is not { } read)
            {
                return;
            }

            (structure, at) = (read, read.ReadAt);
        }

        var units = move.Units ? await UnitsAsync(scope.Active, profile, schema, cancellationToken) : before.PlSqlObjects;
        if (units is null || !ReferenceEquals(scope.Active.Schema, schema))
        {
            return;
        }

        var now = new LastReadState(schema.Owner, at, structure, units, stamps);
        var found = await RememberAsync(profile, entry.Source, before, now, at, began, structureChecked: move.Structure || !before.Snapshot.Partial);
        var save = false;

        // Compared outside the lock, the status bar asks for the report on the UI thread; the user may have looked meanwhile. Also without
        // anything found: a unit valid again takes its line out of a report not looked at (review WP-120, M1). One looked at stays as it was.
        for (var done = false; !done;)
        {
            SeenState seen;
            IReadOnlyList<ModelIssue>? model;
            lock (_lock)
            {
                (seen, model) = (entry.Baseline, entry.ModelNow);
            }

            var taken = SeenNow(seen, found, before, now);
            var changes = ChangesOf(taken, now, model);
            lock (_lock)
            {
                if (ReferenceEquals(entry.Baseline, seen) && ReferenceEquals(entry.ModelNow, model))
                {
                    save = !ReferenceEquals(taken, seen);
                    entry.Baseline = taken;
                    entry.Report = entry.Report is { Seen: true, Changes.Count: > 0 } && changes.Count == 0 ? entry.Report : ReportOf(entry, changes, now); // looked at, it stays until something is new (A4)
                    Keep(now);
                    done = true;
                }
            }
        }

        Changed?.Invoke();

        logger.LogInformation("Schema of {Connection} moved ({What}): {Count} changes; checked in {Ms} ms", profile.Name,
            move.Structure ? "structure" : "PL/SQL", (found?.Objects.Count ?? 0) + (found?.Units.Count ?? 0), (long)_time.GetElapsedTime(began).TotalMilliseconds);
        if (save)
        {
            await SaveSeenAsync(entry);
        }

        void Keep(LastReadState state)
        {
            entry.Now = state;
            _lastRead[profile.Id] = new LastRead(profile, state, life);
        }
    }

    /// <summary>What the user saw, with what is no news taken over: changes of <paramref name="found"/> made here, and what is valid again. The same object if there is nothing.</summary>
    private static SeenState SeenNow(SeenState seen, SchemaHistoryEntry? found, LastReadState before, LastReadState now)
    {
        var (snapshot, units) = SinceLastVisit.InSameSight(seen.Snapshot, seen.PlSqlObjects, now.Snapshot, now.PlSqlObjects);
        seen = ReferenceEquals(snapshot, seen.Snapshot) ? seen : seen with { Snapshot = snapshot, PlSqlObjects = units };
        return SinceLastVisit.WithRecovered(
            found is not null && (found.Objects.Any(o => o.Own) || found.Units.Any(u => u.Own))
                ? OwnChanges.TakeOver(seen, found, before.Snapshot, now.Snapshot, before.PlSqlObjects, now.PlSqlObjects)
                : seen,
            now.Snapshot, now.PlSqlObjects);
    }

    private static SchemaChanges ChangesOf(SeenState seen, LastReadState now, IReadOnlyList<ModelIssue>? model) =>
        new(seen.SeenAt, SinceLastVisit.ObjectChanges(seen.Snapshot, now.Snapshot), SinceLastVisit.PlSqlChanges(seen.PlSqlObjects, now.PlSqlObjects, now.Snapshot.Partial),
            model is null ? [] : SinceLastVisit.NewModelIssues(seen.ModelIssues, model));

    /// <summary>Not seen, also without a change: entries of a C# model that loads later belong into it.</summary>
    private static SinceLastVisitReport ReportOf(Entry entry, SchemaChanges changes, LastReadState now) =>
        new(entry.ConnectionId, entry.Schema, changes, Seen: false) { Read = now };

    /// <summary>Per connection, not per connect: a VPN that drops every few minutes would read a busy schema each time (review WP-120, K3).</summary>
    private bool MayRead(Guid connection)
    {
        lock (_lock)
        {
            return !_structureRead.TryGetValue(connection, out var read) || _time.GetElapsedTime(read.At) >= BetweenReads * (1 << Math.Min(read.TooSlow, 4));
        }
    }

    private void NoteRead(Guid connection)
    {
        lock (_lock)
        {
            _structureRead[connection] = (_time.GetTimestamp(), _structureRead.GetValueOrDefault(connection).TooSlow);
        }
    }

    private void NoteReadEnded(Guid connection, bool tooSlow)
    {
        lock (_lock)
        {
            var read = _structureRead.GetValueOrDefault(connection);
            _structureRead[connection] = read with { TooSlow = tooSlow ? read.TooSlow + 1 : 0 };
        }
    }

    /// <summary>The units as they are now – not the list of the explorer, which stays until the user reloads it; null (logged) if they could not be read.</summary>
    private async Task<IReadOnlyList<PlSqlObjectSummary>?> UnitsAsync(ActiveConnection active, ConnectionProfile profile, SchemaCache schema, CancellationToken cancellationToken)
    {
        try
        {
            return SinceLastVisit.OwnUnits(await schema.ReadPlSqlObjectsAsync(cancellationToken), schema.Owner);
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            NotChecked(active, profile, schema, ex);
            return null;
        }
    }

    private SemaphoreSlim TurnOf(Guid connection)
    {
        lock (_lock)
        {
            return _checking.TryGetValue(connection, out var turn) ? turn : _checking[connection] = new(1, 1);
        }
    }

    /// <summary>The cheap query; null (logged) if it failed – then nothing is known.</summary>
    private async Task<IReadOnlyList<ObjectStamp>?> StampsAsync(ActiveConnection active, ConnectionProfile profile, SchemaCache schema, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(StampLimit, _time);
        using var asking = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            return await schema.GetObjectStampsAsync(asking.Token);
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // No answer in time says nothing of the line; without the keep-alive nobody else would ask (deep review 3.86.0
            // connection-sessions, A14).
            NotChecked(active, profile, schema, limit.IsCancellationRequested && await active.FindLossAsync() is { } lost ? lost : ex);
            return null;
        }
    }

    private void NotChecked(ActiveConnection active, ConnectionProfile profile, SchemaCache schema, Exception ex)
    {
        logger.LogInformation("Whether the schema of {Connection} moved is not known: {Error}", profile.Name,
            ex is DatabaseException error ? error.LogText(profile.MasksValues) : "no answer in time, or disconnected");
        if (ex is DatabaseException { IsConnectionLost: true } lost && ReferenceEquals(active.Schema, schema)) // not of a connect before
        {
            ConnectionLost?.Invoke(active, lost);
        }
    }

    /// <summary>
    /// DDL ran here, on the schema path (WP-22): what it changed is the user's own, no news. Also while the setting is off: switched on again,
    /// the next check found it as somebody else's (deep review 3.86.0 schema-objects, A10).
    /// </summary>
    public void NoteOwnDdl(ConnectionProfile on, string statement)
    {
        if (OwnDdl.Of(statement) is not { Count: > 0 } changed)
        {
            return;
        }

        var at = _time.GetTimestamp();
        lock (_lock)
        {
            _own.Note(on, changed, at);
        }
    }

    /// <summary>
    /// Writes what differs from the check before into the history, then what was read as the state to compare with next – the other way
    /// round, a crash between the two would lose the change; so it stands there twice at worst.
    /// </summary>
    /// <param name="began">When the check began (<see cref="TimeProvider.GetTimestamp"/>): DDL that ran since may not be in it.</param>
    /// <param name="structureChecked">The structure is that of now, not one of a connect before taken over unasked.</param>
    /// <returns>What was found; null if nothing differs, or there was no check before.</returns>
    private async Task<SchemaHistoryEntry?> RememberAsync(
        ConnectionProfile profile, string source, LastReadState? before, LastReadState now, DateTimeOffset at, long began, bool structureChecked)
    {
        SchemaHistoryEntry? found = null;
        if (before is not null)
        {
            var (snapshot, unitsBefore) = SinceLastVisit.InSameSight(before.Snapshot, before.PlSqlObjects, now.Snapshot, now.PlSqlObjects);
            before = ReferenceEquals(snapshot, before.Snapshot) ? before : before with { Snapshot = snapshot, PlSqlObjects = unitsBefore };
            var objects = ReferenceEquals(before.Snapshot, now.Snapshot) ? [] : SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(before.Snapshot, now.Snapshot), now.Owner);
            var units = SinceLastVisitRows.Of(SinceLastVisit.PlSqlChanges(before.PlSqlObjects, now.PlSqlObjects, now.Snapshot.Partial));
            if (objects.Count + units.Count > 0)
            {
                IReadOnlyList<OwnDdl> own;
                lock (_lock)
                {
                    own = _own.For(profile);
                }

                found = OwnChanges.Mark(new(now.Owner, source, before.CheckedAt, at, objects, units) { Partial = now.Snapshot.Partial }, own,
                    before.Snapshot, now.Snapshot, before.PlSqlObjects);
            }
        }

        lock (_lock)
        {
            _own.Compared(profile.Id, began, unitsOnly: !structureChecked);
        }

        await KeepAsync(profile, source, found, now);
        return found;
    }

    /// <summary>
    /// The entry into the history, then the state to compare with next; also what an earlier check could not write. The state only if the file
    /// does not hold it, but for the time and the stamps of units: a VPN dropped for a moment wrote the structures of all connections anew,
    /// dozens of megabytes (deep review 3.86.0 schema-objects, A19).
    /// </summary>
    private async Task KeepAsync(ConnectionProfile profile, string source, SchemaHistoryEntry? found, LastReadState now)
    {
        if (!await WriteHistoryAsync(profile, found))
        {
            return;
        }

        lock (_lock)
        {
            if (_inFile.TryGetValue(profile.Id, out var file) && file.Snapshot.TryGetTarget(out var snapshot) && ReferenceEquals(snapshot, now.Snapshot) && file.PlSqlObjects.SequenceEqual(now.PlSqlObjects))
            {
                return;
            }
        }

        if (await store.SaveLastAsync(profile.Id, now, source, CancellationToken.None))
        {
            lock (_lock)
            {
                _inFile[profile.Id] = (new(now.Snapshot), now.PlSqlObjects);
            }
        }
        else
        {
            logger.LogWarning("The structure of {Connection} read last could not be saved", profile.Name);
        }
    }

    /// <summary>Whether the history file did not take an entry yet; the state read last waits for it, too.</summary>
    private bool HasUnwritten(Guid connection)
    {
        lock (_lock)
        {
            return _unwritten.GetValueOrDefault(connection) is { Count: > 0 };
        }
    }

    /// <summary>Adds the entry behind those the file did not take before; false if one of them is still not in it.</summary>
    private async Task<bool> WriteHistoryAsync(ConnectionProfile profile, SchemaHistoryEntry? entry)
    {
        List<SchemaHistoryEntry> waiting;
        lock (_lock)
        {
            waiting = [.. _unwritten.GetValueOrDefault(profile.Id) ?? [], .. entry is null ? [] : new[] { entry }];
        }

        var written = 0;
        try
        {
            while (written < waiting.Count && await history.TryAddAsync(profile.Id, waiting[written], CancellationToken.None))
            {
                written++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The schema history of {Connection} could not be written", profile.Name);
        }

        lock (_lock)
        {
            _unwritten[profile.Id] = waiting[written..];
            if (entry is not null)
            {
                _historyVersion[profile.Id] = _historyVersion.GetValueOrDefault(profile.Id) + 1;
            }
        }

        return written == waiting.Count;
    }

    /// <summary>Another one since the history was read: there is a new entry. <see cref="Changed"/> comes for every connection and every look.</summary>
    public int HistoryVersion(Guid connectionId)
    {
        lock (_lock)
        {
            return _historyVersion.GetValueOrDefault(connectionId);
        }
    }

    /// <summary>The history of the connection, newest first, with what its file did not take yet.</summary>
    /// <returns>Known is false if there is a file that cannot be read now, or a newer FerretSharp's.</returns>
    public async Task<(IReadOnlyList<SchemaHistoryEntry> Entries, bool Known)> HistoryAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (stored, known) = await history.TryLoadAsync(connectionId, cancellationToken);
        lock (_lock)
        {
            return ([.. Enumerable.Reverse(_unwritten.GetValueOrDefault(connectionId) ?? []), .. stored], known);
        }
    }

    /// <summary>
    /// How long a connection may have been gone for the structure read last to serve it again (decision of the user, deep
    /// review 3.84.0 long-run, LB3): after a dropped VPN every connection read its whole structure again, all at once. Counted
    /// from the last answer of the database (<see cref="ConnectLife"/>), not from the reading: that was hours ago when the VPN
    /// drops at noon. What others changed meanwhile shows with the first connect after a longer break.
    /// </summary>
    public static readonly TimeSpan FreshFor = ConnectLife.LongestGap;

    /// <summary>
    /// The structure read last for the same database, login and schema, if the connection was not gone for too long; from now on
    /// it belongs to this connect (<paramref name="life"/>). Forgets all that are too old.
    /// </summary>
    private LastReadState? FreshOf(ConnectionProfile profile, string owner, ConnectLife life)
    {
        lock (_lock)
        {
            ForgetOld();
            if (!_lastRead.TryGetValue(profile.Id, out var last) || !last.Profile.SameDatabase(profile) || !string.Equals(last.Read.Owner, owner, StringComparison.Ordinal))
            {
                return null;
            }

            _lastRead[profile.Id] = last with { Life = life };
            return last.Read;
        }
    }

    /// <summary>
    /// Whole structures of connections gone for too long. Also with each check of an open connection: only with the next connect, those
    /// disconnected in the morning stayed until the app ended (deep review 3.86.0 connection-sessions, A11). Inside the lock.
    /// </summary>
    private void ForgetOld()
    {
        var now = _time.GetUtcNow();

        // A clock set back counts as too old, too: how long the connection was gone would be unknown.
        foreach (var (id, _) in _lastRead.Where(r => now - r.Value.Life.AnsweredAt is var gone && (gone < TimeSpan.Zero || gone >= FreshFor)).ToList())
        {
            _lastRead.Remove(id);
        }
    }

    /// <summary>How many whole structures are held for connects to come (tests).</summary>
    internal int StructuresKept
    {
        get
        {
            lock (_lock)
            {
                return _lastRead.Count;
            }
        }
    }

    /// <summary>The connection was deleted: nothing of it is asked for any more.</summary>
    public void Forget(Guid connectionId)
    {
        lock (_lock)
        {
            _lastRead.Remove(connectionId);
            _inFile.Remove(connectionId);
            _unwritten.Remove(connectionId);
            _structureRead.Remove(connectionId);
            _checking.Remove(connectionId); // a check still running holds its own turn
        }
    }

    /// <summary>Reads the structure on a session of its own; null (logged) if it could not be read or is of no use any more.</summary>
    private async Task<SchemaSnapshot?> ReadAsync(
        ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, CancellationToken cancellationToken)
    {
        if (loader.SavedProfile(profile.Id)?.SameDatabase(profile) == false)
        {
            // Read with the connection as saved now: minutes on another database, for nothing (deep review 3.86.0 connection-sessions, A19).
            logger.LogInformation("Changes since the last visit of {Connection} not checked: edited since it connected", profile.Name);
            return null;
        }

        var owner = schema.Owner;
        var started = _time.GetTimestamp();
        SideResult side;
        using (var limit = new CancellationTokenSource(SnapshotLimit, _time))
        using (var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
        {
            // Disconnected or connected again: the snapshot is of no use any more, and its session should not stay open. While it connects
            // again the schema of before is still there (deep review 3.86.0 connection-sessions, A10).
            void OnActiveChanged()
            {
                if (!scope.Active.IsConnected || !ReferenceEquals(scope.Active.Schema, schema))
                {
                    try
                    {
                        reading.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // read already
                    }
                }
            }

            scope.Active.Changed += OnActiveChanged;
            try
            {
                OnActiveChanged(); // disconnected before the watch began
                side = (await loader.LoadAsync([new CompareSide(profile.Id)], null, reading.Token))[0];
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (limit.IsCancellationRequested)
                {
                    NoteReadEnded(profile.Id, tooSlow: true);
                }

                logger.LogInformation("Changes since the last visit of {Connection} not checked: {Reason} after {Ms} ms", profile.Name,
                    limit.IsCancellationRequested ? "reading the structure took too long" : "disconnected",
                    (long)_time.GetElapsedTime(started).TotalMilliseconds);
                return null;
            }
            finally
            {
                scope.Active.Changed -= OnActiveChanged;
            }
        }

        if (side.Snapshot is not null)
        {
            NoteReadEnded(profile.Id, tooSlow: false); // a lost connection says nothing of the line
        }

        if (side.Snapshot is not { } now || !string.Equals(now.Owner, owner, StringComparison.Ordinal))
        {
            logger.LogInformation("Changes since the last visit of {Connection} not checked: {Error}", profile.Name, side.Error?.LogText(profile.MasksValues) ?? "other schema");
            return null;
        }

        if (side.ReadWith?.SameDatabase(profile) != true)
        {
            // Read with the connection as saved now: edited since it connected, that is another database (code review of R35).
            logger.LogInformation("Changes since the last visit of {Connection} not checked: edited meanwhile", profile.Name);
            return null;
        }

        if (!ReferenceEquals(scope.Active.Schema, schema))
        {
            return null; // connected again meanwhile: that connect checks for itself
        }

        return now;
    }

    /// <summary>Compares <paramref name="now"/> with what the user saw last and makes the report.</summary>
    private async Task ReportAsync(
        ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, LastReadState now, SeenState? before, bool save, string source, string howRead)
    {
        var firstVisit = before is null;

        // Seen is the state read, not the clock: a change made while the structure was read counts next time (review WP-47).
        var seen = before ?? new SeenState(now.Owner, now.CheckedAt, now.Snapshot, now.PlSqlObjects, null);
        var changes = firstVisit
            ? new SchemaChanges(seen.SeenAt, [], [], [])
            : ChangesOf(seen, now, null);
        var entry = new Entry(profile.Id, profile, source, scope.Active, schema, scope.Models, seen, now)
        {
            Report = new SinceLastVisitReport(profile.Id, schema, changes, Seen: firstVisit) { Read = now },
        };

        Entry? replaced;
        lock (_lock)
        {
            _entries.TryGetValue(profile.Id, out replaced);
            _entries[profile.Id] = entry;
        }

        replaced?.Stop();
        logger.LogInformation("Changes since the last visit of {Connection} ({Since}): {Count}, {HowRead}", profile.Name, seen.SeenAt, changes.Count, howRead);
        Changed?.Invoke();
        WatchModel(entry);
        entry.WatchConnection(() => Forget(entry));
        if (save)
        {
            await SaveSeenAsync(entry); // the first visit, or with the user's own changes taken over
        }
    }

    /// <summary>A file held for a moment (a virus scanner, a backup) is asked for once more.</summary>
    private async Task<T?> OnceMoreAsync<T>(Func<Task<T?>> read, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await read();
        }
        catch (IOException)
        {
            await Task.Delay(SeenRetry, _time, cancellationToken);
            return await read();
        }
    }

    /// <summary>
    /// The user looked at the changes (opened the dialog) or dismissed them: what was read on this connect becomes what was
    /// seen. The report stays for the dialog, marked as seen.
    /// </summary>
    /// <param name="shown">The report the user looked at; a check may have found more since, which stays new. Null: the one of now.</param>
    public Task MarkSeenAsync(Guid connectionId, SinceLastVisitReport? shown = null) => MarkAsync(connectionId, dismissed: false, shown);

    private async Task MarkAsync(Guid connectionId, bool dismissed, SinceLastVisitReport? shown)
    {
        Entry? entry;
        bool unseen;
        lock (_lock)
        {
            if (!_entries.TryGetValue(connectionId, out entry) || entry.Report.Seen && (!dismissed || entry.Report.Dismissed)
                || shown is not null && !ReferenceEquals(shown.Schema, entry.Schema)) // of a connect before: nothing of this one was looked at (A24)
            {
                return;
            }

            if (shown?.Read is { } looked && !ReferenceEquals(looked, entry.Report.Read))
            {
                // A check found more since: that is still new.
                unseen = true;
                entry.Baseline = SeenOf(entry, looked);
                entry.Report = ReportOf(entry, ChangesOf(entry.Baseline, entry.Now, entry.ModelNow), entry.Now);
            }
            else
            {
                // Both at once: after the file was written, the connection may have a new report, and that one was put away unseen (code review of R29, 8).
                unseen = !entry.Report.Seen;
                entry.Report = entry.Report with { Seen = true, Dismissed = entry.Report.Dismissed || dismissed };
                if (unseen)
                {
                    entry.Baseline = SeenOf(entry, entry.Now);
                }
            }
        }

        Changed?.Invoke();
        if (unseen)
        {
            await SaveSeenAsync(entry);
        }
    }

    private static SeenState SeenOf(Entry entry, LastReadState read) =>
        new(read.Owner, read.CheckedAt, read.Snapshot, read.PlSqlObjects, entry.ModelNow?.Select(i => i.Key).ToList() ?? entry.Baseline.ModelIssues);

    /// <summary>
    /// The user puts the report away: it counts as seen and the status bar no longer shows it. Only looking at it keeps it there – with
    /// the first click on an object in the dialog all the others were out of reach (deep review 3.84.0 schema-objects, A17).
    /// </summary>
    public Task DismissAsync(Guid connectionId, SinceLastVisitReport? shown = null) => MarkAsync(connectionId, dismissed: true, shown);

    /// <summary>
    /// The connect of <paramref name="entry"/> ended (disconnected, connected again): its report and its watches go – the
    /// connection's next connect makes a report of its own (review WP-47).
    /// </summary>
    private void Forget(Entry entry)
    {
        if (ReferenceEquals(entry.Active.Schema, entry.Schema))
        {
            return;
        }

        bool removed;
        lock (_lock)
        {
            removed = _entries.TryGetValue(entry.ConnectionId, out var current) && ReferenceEquals(current, entry) && _entries.Remove(entry.ConnectionId);
        }

        entry.Stop();
        if (removed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The model's entries count once a mapping is there; the model may load long after the schema, and again after each build: listened to only
    /// once, what the user had mended counted until the next connect (deep review 3.86.0 schema-objects, A4).
    /// </summary>
    private void WatchModel(Entry entry)
    {
        ClrModelMapping? taken = null;
        void OnModelChanged()
        {
            if (entry.Models.State is { Phase: not ClrModelPhase.Loading, Mapping: { } mapping } && !ReferenceEquals(Interlocked.Exchange(ref taken, mapping), mapping))
            {
                ModelTaken = TakeAsync(entry, mapping);
            }
        }

        entry.Watch(OnModelChanged);
        OnModelChanged();
    }

    private async Task TakeAsync(Entry entry, ClrModelMapping mapping)
    {
        IReadOnlyList<ModelIssue> issues;
        try
        {
            // Not on the UI thread: it does not wait for a file on a slow share, and without its exceptions what the report
            // reports was kept as seen (code review of R19, 2).
            issues = await Task.Run(() => ModelReportIssues.Of(ModelReport.Build(mapping, entry.Schema, exceptions.For(entry.Profile).Exceptions)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A hint, not a reason to fail: the model report page shows what is wrong with the model.
            logger.LogWarning(ex, "Model entries for the changes since the last visit of {Connection} not read", entry.Profile.Name);
            return;
        }

        var save = false;
        lock (_lock)
        {
            if (!_entries.TryGetValue(entry.ConnectionId, out var current) || !ReferenceEquals(current, entry)
                || entry.Models.State.Mapping is { } latest && !ReferenceEquals(latest, mapping))
            {
                return; // of a connect that is over, or of a model read again meanwhile
            }

            entry.ModelNow = issues;
            if (entry.Baseline.ModelIssues is null)
            {
                // No model seen before: what it reports now counts as seen, not as new.
                entry.Baseline = entry.Baseline with { ModelIssues = issues.Select(i => i.Key).ToList() };
                save = true;
            }
            else
            {
                // Mended is no news, but the same entry coming back is: it goes from what was seen.
                var there = issues.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
                if (entry.Baseline.ModelIssues.Any(k => !there.Contains(k)))
                {
                    entry.Baseline = entry.Baseline with { ModelIssues = [.. entry.Baseline.ModelIssues.Where(there.Contains)] };
                    save = true;
                }

                var added = SinceLastVisit.NewModelIssues(entry.Baseline.ModelIssues, issues);

                // Of a table the user changed here it is by that change, and no news either (decision of the user, 2026-12-28).
                var changedHere = _own.Tables(entry.Profile, entry.ModelSince);
                if (added.Where(i => i.Table is { } table && changedHere.Contains(table)).ToList() is { Count: > 0 } own)
                {
                    entry.Baseline = entry.Baseline with { ModelIssues = [.. entry.Baseline.ModelIssues, .. own.Select(i => i.Key)] };
                    added = [.. added.Except(own)];
                    save = true;
                }

                if (!entry.Report.Seen)
                {
                    entry.Report = entry.Report with { Changes = entry.Report.Changes with { ModelIssues = added } };
                }
                else if (added.Count > 0)
                {
                    // Looked at before the model was there: only its entries are new now (A4).
                    entry.Report = ReportOf(entry, ChangesOf(entry.Baseline, entry.Now, issues), entry.Now);
                }
            }

            entry.ModelTaken(_time.GetTimestamp());
        }

        Changed?.Invoke();
        if (save)
        {
            await SaveSeenAsync(entry);
        }
    }

    /// <summary>
    /// The entries of the model last taken over, and what was seen of them saved. Tests wait for it: asking the file until it holds them, they
    /// kept it open just when it was to be replaced.
    /// </summary>
    internal Task ModelTaken { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Writes what was seen of the entry's connection. One write at a time, and the state is taken after waiting (review
    /// WP-47): two writes in flight could otherwise end with the older one in the file. Never throws: a cache file that
    /// cannot be written only means the changes count again next time.
    /// </summary>
    private async Task SaveSeenAsync(Entry entry)
    {
        await _writing.WaitAsync();
        try
        {
            SeenState seen;
            string source;
            lock (_lock)
            {
                var current = _entries.GetValueOrDefault(entry.ConnectionId) ?? entry;
                (seen, source) = (current.Baseline, current.Source); // of one and the same: the connection may point elsewhere by now
            }

            // Off the UI thread (the dialog marks seen from there): the snapshot is serialized, a few megabytes (review WP-47).
            if (!await Task.Run(() => store.SaveSeenAsync(entry.ConnectionId, seen, source, CancellationToken.None)))
            {
                logger.LogWarning("What was seen of {Connection} could not be saved", entry.Profile.Name);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "What was seen of {Connection} could not be saved", entry.Profile.Name);
        }
        finally
        {
            _writing.Release();
        }
    }

    private sealed record LastRead(ConnectionProfile Profile, LastReadState Read, ConnectLife Life);

    private sealed class Checks
    {
        /// <summary>The last check ended; null while the one after connecting is still to come.</summary>
        public long? Asked { get; set; }

        /// <summary>The structure moved while the connection was gone, or the setting was off: the next look does not wait.</summary>
        public bool Moved { get; set; }
    }

    private sealed class Entry(
        Guid connectionId, ConnectionProfile profile, string source, ActiveConnection active, SchemaCache schema, ClrModelManager models, SeenState baseline,
        LastReadState now)
    {
        private Action? _watching;
        private Action? _watchingConnection;

        public Guid ConnectionId => connectionId;

        public ConnectionProfile Profile => profile;

        /// <summary>The database and login it was read from (<see cref="SchemaStateStore.SourceOf"/>).</summary>
        public string Source => source;

        public ActiveConnection Active => active;

        public SchemaCache Schema => schema;

        public ClrModelManager Models => models;

        public SeenState Baseline { get; set; } = baseline;

        /// <summary>What the last check found (WP-120: a check while the connection is open replaces it).</summary>
        public LastReadState Now { get; set; } = now;

        public IReadOnlyList<ModelIssue>? ModelNow { get; set; }

        /// <summary>From when on DDL that ran here may still show in the model's entries.</summary>
        public long ModelSince { get; private set; } = long.MinValue;

        private (DateTimeOffset? Schema, long At) _modelTaken = (null, long.MinValue);

        /// <summary>
        /// The model was compared with the schema as it is. Only the reading after next has surely seen what ran before now: a build of the model
        /// between DDL and the reading of the schema used the DDL up (code review of R38, K11).
        /// </summary>
        public void ModelTaken(long now)
        {
            if (schema.LoadedAt is var read && read != _modelTaken.Schema)
            {
                ModelSince = _modelTaken.At;
                _modelTaken = (read, now);
            }
        }

        public required SinceLastVisitReport Report { get; set; }

        public void Watch(Action changed)
        {
            _watching = changed;
            models.Changed += changed;
        }

        public void StopWatchingModel()
        {
            if (Interlocked.Exchange(ref _watching, null) is { } changed)
            {
                models.Changed -= changed;
            }
        }

        public void WatchConnection(Action changed)
        {
            _watchingConnection = changed;
            active.Changed += changed;
            changed(); // disconnected before the watch began
        }

        public void Stop()
        {
            StopWatchingModel();
            if (Interlocked.Exchange(ref _watchingConnection, null) is { } changed)
            {
                active.Changed -= changed;
            }
        }
    }
}
