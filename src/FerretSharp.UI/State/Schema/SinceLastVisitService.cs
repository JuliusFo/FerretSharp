using System.Runtime.CompilerServices;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What changed in a connection's schema since the user last looked (WP-47), for the status bar and the dialog.</summary>
/// <param name="Schema">The schema cache it was found for: a later connect of the same connection has another one.</param>
/// <param name="Seen">The user looked at it (or dismissed it): the status bar shows it muted, the dialog still can.</param>
/// <param name="Dismissed">The user put it away: the status bar shows nothing more.</param>
public sealed record SinceLastVisitReport(Guid ConnectionId, SchemaCache Schema, SchemaChanges Changes, bool Seen, bool Dismissed = false);

/// <summary>
/// "Since your last visit" (WP-47, decisions of the user 2026-12-04): after connecting, reads the structure of the schema
/// on a session of its own (<see cref="SchemaCompareLoader"/>, as the schema comparison does), compares it with what the
/// user saw last (<see cref="SeenState"/>) and keeps the result per connection. The changes count until the user looks at
/// them (<see cref="MarkSeenAsync"/>). With a C# model, new entries of the model report count too, once the model is there.
/// The first visit only remembers what there is.
/// </summary>
public sealed class SinceLastVisitService(
    SchemaStateStore store,
    SchemaCompareLoader loader,
    ReportExceptionSource exceptions,
    ILogger<SinceLastVisitService> logger,
    TimeProvider? time = null)
{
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
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A report was found, changed, seen or gone; may fire on any thread.</summary>
    public event Action? Changed;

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
        // The life before the look at the schema: that it is still this connect's says so of both.
        if (!IsOn || scope.Active.Life is not { } life || scope.Profile is not { } profile || !ReferenceEquals(scope.Active.Schema, schema))
        {
            return;
        }

        var started = _time.GetTimestamp();
        var known = FreshOf(profile, schema.Owner, life);
        if ((known ?? await ReadAsync(scope, profile, schema, life, cancellationToken)) is not { } now)
        {
            return;
        }

        var took = (long)_time.GetElapsedTime(started).TotalMilliseconds;
        await CompareAsync(scope, profile, schema, now, known is null ? $"structure read in {took} ms" : "structure read before", cancellationToken);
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
    private SchemaSnapshot? FreshOf(ConnectionProfile profile, string owner, ConnectLife life)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            // A clock set back counts as too old, too: how long the connection was gone would be unknown.
            foreach (var (id, _) in _lastRead.Where(r => now - r.Value.Life.AnsweredAt is var gone && (gone < TimeSpan.Zero || gone >= FreshFor)).ToList())
            {
                _lastRead.Remove(id);
            }

            if (!_lastRead.TryGetValue(profile.Id, out var last) || !last.Profile.SameDatabase(profile) || !string.Equals(last.Snapshot.Owner, owner, StringComparison.Ordinal))
            {
                return null;
            }

            _lastRead[profile.Id] = last with { Life = life };
            return last.Snapshot;
        }
    }

    /// <summary>Reads the structure on a session of its own and keeps it for the next connect; null (logged) if it could not be read or is of no use any more.</summary>
    private async Task<SchemaSnapshot?> ReadAsync(
        ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, ConnectLife life, CancellationToken cancellationToken)
    {
        var owner = schema.Owner;
        var started = _time.GetTimestamp();
        SideResult side;
        using (var limit = new CancellationTokenSource(SnapshotLimit, _time))
        using (var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
        {
            // Disconnected or connected again: the snapshot is of no use any more, and its session should not stay open.
            void OnActiveChanged()
            {
                if (!ReferenceEquals(scope.Active.Schema, schema))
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

        lock (_lock)
        {
            _lastRead[profile.Id] = new LastRead(profile, now, life);
        }

        return now;
    }

    /// <summary>Compares <paramref name="now"/> with what the user saw last and makes the report.</summary>
    private async Task CompareAsync(
        ConnectionScope scope, ConnectionProfile profile, SchemaCache schema, SchemaSnapshot now, string howRead, CancellationToken cancellationToken)
    {
        var owner = schema.Owner;
        var units = SinceLastVisit.OwnUnits(schema.PlSqlObjects, owner);
        var source = SchemaStateStore.SourceOf(profile);
        SeenState? seen;
        try
        {
            seen = await ReadSeenAsync(profile.Id, owner, source, cancellationToken);
        }
        catch (IOException ex)
        {
            // Not a first visit: nothing is written, the next connect compares with what is in the file.
            logger.LogWarning(ex, "Changes since the last visit of {Connection} not checked: what was seen could not be read", profile.Name);
            return;
        }

        var firstVisit = seen is null;

        // Seen is the state read, not the clock: a change made while the structure was read counts next time (review WP-47).
        seen ??= new SeenState(owner, now.ReadAt, now, units, null);
        var changes = firstVisit
            ? new SchemaChanges(seen.SeenAt, [], [], [])
            : new SchemaChanges(seen.SeenAt, SinceLastVisit.ObjectChanges(seen.Snapshot, now), SinceLastVisit.PlSqlChanges(seen.PlSqlObjects, units), []);
        var entry = new Entry(profile.Id, profile, source, scope.Active, schema, scope.Models, seen, now, units)
        {
            Report = new SinceLastVisitReport(profile.Id, schema, changes, Seen: firstVisit),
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
        if (firstVisit)
        {
            await SaveSeenAsync(entry);
        }
    }

    /// <summary>A file held for a moment (a virus scanner, a backup) is asked for once more.</summary>
    private async Task<SeenState?> ReadSeenAsync(Guid connection, string owner, string source, CancellationToken cancellationToken)
    {
        try
        {
            return await store.ReadSeenAsync(connection, owner, source, cancellationToken);
        }
        catch (IOException)
        {
            await Task.Delay(SeenRetry, _time, cancellationToken);
            return await store.ReadSeenAsync(connection, owner, source, cancellationToken);
        }
    }

    /// <summary>
    /// The user looked at the changes (opened the dialog) or dismissed them: what was read on this connect becomes what was
    /// seen. The report stays for the dialog, marked as seen.
    /// </summary>
    public Task MarkSeenAsync(Guid connectionId) => MarkAsync(connectionId, dismissed: false);

    private async Task MarkAsync(Guid connectionId, bool dismissed)
    {
        Entry? entry;
        bool unseen;
        lock (_lock)
        {
            if (!_entries.TryGetValue(connectionId, out entry) || entry.Report.Seen && (!dismissed || entry.Report.Dismissed))
            {
                return;
            }

            // Both at once: after the file was written, the connection may have a new report, and that one was put away unseen (code review of R29, 8).
            unseen = !entry.Report.Seen;
            entry.Report = entry.Report with { Seen = true, Dismissed = entry.Report.Dismissed || dismissed };
            if (unseen)
            {
                entry.Baseline = new SeenState(entry.Schema.Owner, entry.Now.ReadAt, entry.Now, entry.Units,
                    entry.ModelNow?.Select(i => i.Key).ToList() ?? entry.Baseline.ModelIssues);
            }
        }

        Changed?.Invoke();
        if (unseen)
        {
            await SaveSeenAsync(entry);
        }
    }

    /// <summary>
    /// The user puts the report away: it counts as seen and the status bar no longer shows it. Only looking at it keeps it there – with
    /// the first click on an object in the dialog all the others were out of reach (deep review 3.84.0 schema-objects, A17).
    /// </summary>
    public Task DismissAsync(Guid connectionId) => MarkAsync(connectionId, dismissed: true);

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

    /// <summary>The model's entries count once a mapping is there; the model may load long after the schema.</summary>
    private void WatchModel(Entry entry)
    {
        void OnModelChanged()
        {
            if (entry.Models.State is { Phase: not ClrModelPhase.Loading, Mapping: { } mapping })
            {
                entry.StopWatchingModel();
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
            if (!_entries.TryGetValue(entry.ConnectionId, out var current) || !ReferenceEquals(current, entry))
            {
                return;
            }

            entry.ModelNow = issues;
            if (entry.Baseline.ModelIssues is null)
            {
                // No model seen before: what it reports now counts as seen, not as new.
                entry.Baseline = entry.Baseline with { ModelIssues = issues.Select(i => i.Key).ToList() };
                save = true;
            }
            else if (!entry.Report.Seen)
            {
                entry.Report = entry.Report with
                {
                    Changes = entry.Report.Changes with { ModelIssues = SinceLastVisit.NewModelIssues(entry.Baseline.ModelIssues, issues) },
                };
            }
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
            lock (_lock)
            {
                seen = (_entries.TryGetValue(entry.ConnectionId, out var current) ? current : entry).Baseline;
            }

            // Off the UI thread (the dialog marks seen from there): the snapshot is serialized, a few megabytes (review WP-47).
            if (!await Task.Run(() => store.SaveSeenAsync(entry.ConnectionId, seen, entry.Source, CancellationToken.None)))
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

    private sealed record LastRead(ConnectionProfile Profile, SchemaSnapshot Snapshot, ConnectLife Life);

    private sealed class Entry(
        Guid connectionId, ConnectionProfile profile, string source, ActiveConnection active, SchemaCache schema, ClrModelManager models, SeenState baseline,
        SchemaSnapshot now, IReadOnlyList<PlSqlObjectSummary> units)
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

        public SchemaSnapshot Now => now;

        public IReadOnlyList<PlSqlObjectSummary> Units => units;

        public IReadOnlyList<ModelIssue>? ModelNow { get; set; }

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
