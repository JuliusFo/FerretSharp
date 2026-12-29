using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>The last count of a relationship.</summary>
/// <param name="Examples">Keys without a parent, of this run of the app only (decision of the user: no values are kept).</param>
/// <param name="Before">The count before this one, if this run of the app made this one; null: nothing to compare with.</param>
public sealed record RelationResult(long Rows, long Values, DateTimeOffset At, IReadOnlyList<string> Examples, long? Before);

/// <summary>The values of an enum column no member stands for.</summary>
/// <param name="Values">The values themselves, of this run of the app only; null after a restart.</param>
public sealed record EnumResult(int Unknown, DateTimeOffset At, UnknownValues? Values);

/// <summary>The sequences of the schema.</summary>
/// <param name="Behind">Those for sure behind the highest key, by name.</param>
/// <param name="Findings">Every sequence with its numbers, of this run of the app only; null after a restart.</param>
public sealed record SequencesResult(IReadOnlyList<string> Behind, DateTimeOffset At, IReadOnlyList<SequenceFinding>? Findings);

/// <summary>
/// The data quality check of one connection (WP-43, ADR 0077): what there is to check, what is chosen, the run and what it found.
/// The run belongs to the connection, not to the report page: it goes on while the user is elsewhere and ends when the connection
/// does. One statement after the other on a session of its own (<see cref="ActiveConnection.CheckReads"/>). On the UI thread.
/// </summary>
public sealed class QualityService(ActiveConnection active, ClrModelManager models, QualityStore store, ILogger<QualityService> logger, TimeProvider? time = null) : IDisposable
{
    /// <summary>How long results may wait for being written while a run goes on: the app may be closed in the middle of one.</summary>
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, RelationResult> _relationResults = [];

    /// <summary>The same as it is kept, with what each result is about.</summary>
    private readonly Dictionary<string, RelationCount> _counted = [];
    private readonly Dictionary<(TableRef Table, string Column), EnumResult> _enumResults = [];

    /// <summary>Why an entry has no new result, by its item: the last run failed there.</summary>
    private readonly Dictionary<object, string> _errors = [];

    /// <summary>The relationships chosen the other way than <see cref="IsChosenByDefault"/>.</summary>
    private readonly HashSet<string> _switched = [];

    /// <summary>What a failed statement or the step of a run is about: a relationship's key, a column, or this for the sequences.</summary>
    private static readonly object SequencesItem = new();

    private (IReadOnlyList<ForeignKeyInfo> ForeignKeys, object? Template, CheckedRelations Relations)? _relations;
    private (ClrModelMapping Mapping, IReadOnlyList<CheckedColumn> Columns)? _columns;

    /// <summary>What the results are of; another database, login or schema starts anew.</summary>
    private (string Source, string Owner)? _loadedFor;
    private Task _loading = Task.CompletedTask;

    private CancellationTokenSource? _run;
    private CancellationTokenSource? _step;
    private bool _disposed;

    /// <summary>Something to show changed; on the UI thread.</summary>
    public event Action? Changed;

    /// <summary>The relationships to check, as the schema and the C# model know them now; none while not connected.</summary>
    public CheckedRelations Relations
    {
        get
        {
            if (active.Schema is not { } schema)
            {
                return CheckedRelations.None;
            }

            if (_relations is not { } known || !ReferenceEquals(known.ForeignKeys, schema.ForeignKeys) || !ReferenceEquals(known.Template, schema.AuditTemplate))
            {
                _relations = known = (schema.ForeignKeys, schema.AuditTemplate, CheckedRelations.Of(schema));
            }

            return known.Relations;
        }
    }

    /// <summary>The enum columns of the C# model; none without one.</summary>
    public IReadOnlyList<CheckedColumn> Columns
    {
        get
        {
            if (models.Mapping is not { } mapping)
            {
                return [];
            }

            if (_columns is not { } known || !ReferenceEquals(known.Mapping, mapping))
            {
                _columns = known = (mapping, CheckedColumns.Of(mapping));
            }

            return known.Columns;
        }
    }

    // ---- what is chosen (for as long as the connection is open) ----

    /// <summary>Tables are, views are not (decision of the user): reading a view may cost a lot.</summary>
    private static bool IsChosenByDefault(CheckedRelation relation) => relation.FromTable;

    public bool IsChosen(CheckedRelation relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        return IsChosenByDefault(relation) != _switched.Contains(relation.Key);
    }

    public void Choose(IEnumerable<CheckedRelation> relations, bool chosen)
    {
        ArgumentNullException.ThrowIfNull(relations);
        foreach (var relation in relations)
        {
            if (IsChosenByDefault(relation) == chosen)
            {
                _switched.Remove(relation.Key);
            }
            else
            {
                _switched.Add(relation.Key);
            }
        }

        Changed?.Invoke();
    }

    public bool EnumsChosen { get; private set; } = true;

    public bool SequencesChosen { get; private set; } = true;

    public void ChooseEnums(bool chosen)
    {
        EnumsChosen = chosen;
        Changed?.Invoke();
    }

    public void ChooseSequences(bool chosen)
    {
        SequencesChosen = chosen;
        Changed?.Invoke();
    }

    /// <summary>Anything at all to check with what is chosen – not while a sequence is looked at: that would wait behind the first scan.</summary>
    public bool CanStart => Rechecking is null && active.IsConnected && active.Lost is null && active.Schema is not null && Items().Count > 0;

    // ---- what was found ----

    public RelationResult? ResultOf(CheckedRelation relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        return _relationResults.GetValueOrDefault(relation.Key);
    }

    public EnumResult? ResultOf(CheckedColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return _enumResults.GetValueOrDefault((column.Table.Ref, column.Column.Name));
    }

    public SequencesResult? Sequences { get; private set; }

    public string? ErrorOf(CheckedRelation relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        return _errors.GetValueOrDefault(relation.Key);
    }

    public string? ErrorOf(CheckedColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return _errors.GetValueOrDefault(ItemOf(column));
    }

    /// <summary>
    /// Why the last run ended before its end: no session opened for it. No error of the entry it was at, nor of any after it – each one tried
    /// again, 43 s apiece over a silent VPN, and hid its numbers of before (deep review 3.86.0 connection-sessions, A1).
    /// </summary>
    public string? Stopped { get; private set; }

    public string? SequencesError => _errors.GetValueOrDefault(SequencesItem);

    /// <summary>Relationships with orphans, enum columns with unknown values and sequences behind, among what is there to check now.</summary>
    public (int Relations, int Enums, int Sequences) Findings =>
        (Relations.All.Count(r => ResultOf(r) is { Rows: > 0 }), Columns.Count(c => ResultOf(c) is { Unknown: > 0 }), Sequences?.Behind.Count ?? 0);

    /// <summary>When something was checked last; null if nothing ever was.</summary>
    public DateTimeOffset? LastAt
    {
        get
        {
            var times = Relations.All.Select(r => ResultOf(r)?.At).Concat(Columns.Select(c => ResultOf(c)?.At)).Append(Sequences?.At).OfType<DateTimeOffset>().ToList();
            return times.Count == 0 ? null : times.Max();
        }
    }

    // ---- the run ----

    public bool Running => _run is not null;

    /// <summary>The step running, from 1.</summary>
    public int Step { get; private set; }

    public int Steps { get; private set; }

    /// <summary>When the run started, and when the step that runs did.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? StepStartedAt { get; private set; }

    /// <summary>How long the last complete run took; null before one, and after a cancelled one.</summary>
    public TimeSpan? Took { get; private set; }

    private object? _current;

    /// <summary>What the step that runs is about, as its row names it: the row itself may not be shown (review 3.86.0, A5).</summary>
    public string? CurrentName { get; private set; }

    private readonly HashSet<object> _waiting = [];

    public QualityProgress ProgressOf(CheckedRelation relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        return ProgressOf(relation.Key);
    }

    public QualityProgress ProgressOf(CheckedColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return ProgressOf(ItemOf(column));
    }

    public QualityProgress SequencesProgress => ProgressOf(SequencesItem);

    private QualityProgress ProgressOf(object item) =>
        item.Equals(_current) ? QualityProgress.Running : _waiting.Contains(item) ? QualityProgress.Waiting : QualityProgress.None;

    private static object ItemOf(CheckedColumn column) => (column.Table.Ref, column.Column.Name);

    /// <summary>Reads what was found before (once per database, login and schema of the connection).</summary>
    public Task LoadAsync() => Running ? Task.CompletedTask : LoadCoreAsync();

    private Task LoadCoreAsync()
    {
        if (active.Schema is not { } schema || active.Profile is not { } profile)
        {
            return Task.CompletedTask;
        }

        var of = (SchemaStateStore.SourceOf(profile), schema.Owner);
        return _loadedFor == of ? _loading : _loading = ReadAsync(profile.Id, of);
    }

    private async Task ReadAsync(Guid connection, (string Source, string Owner) of)
    {
        _loadedFor = of;
        _relationResults.Clear();
        _counted.Clear();
        _enumResults.Clear();
        _errors.Clear();
        (Sequences, Took, Stopped) = (null, null, null);
        var state = await store.ReadAsync(connection, of.Source, of.Owner, CancellationToken.None);
        if (_disposed || _loadedFor != of)
        {
            return;
        }

        foreach (var r in state.Relations)
        {
            _counted[r.Key] = r;
            _relationResults[r.Key] = new(r.Rows, r.Values, r.At, [], null);
        }

        foreach (var e in state.Enums)
        {
            _enumResults[(e.Table, e.Column)] = new(e.Unknown, e.At, null);
        }

        Sequences = state.Sequences is { } s ? new(s.Behind, s.At, null) : null;
        Changed?.Invoke();
    }

    /// <summary>The sequence <see cref="RecheckAsync"/> looks at now; null if none. What offers a statement waits for it.</summary>
    public string? Rechecking { get; private set; }

    private CancellationTokenSource? _recheck;

    /// <summary>
    /// Looks at one sequence again: before it is set anew – the numbers of the check may be hours old, and a start worked out from them set a
    /// sequence back that somebody had moved on since (review WP-43, 1) – and after. On the session of the check; beside a run, which may hold that
    /// one for minutes, on that of the short reads.
    /// </summary>
    /// <returns>
    /// The finding as it is now; null in it if the sequence is gone. An error also if its highest key could not be read: nothing is known then, and
    /// what the check found stays. Cancelled while another sequence is looked at.
    /// </returns>
    public async Task<DbResult<SequenceFinding?>> RecheckAsync(ShellState shell, string sequence)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (_recheck is not null || active.Schema is not { } schema || active.Profile is not { } profile)
        {
            return new(null, null, Cancelled: true);
        }

        using var cancel = _recheck = new CancellationTokenSource();
        var reads = Running ? active.Reads : active.CheckReads;
        using var hold = Running ? null : reads.Hold(); // closed again with it
        Rechecking = sequence;
        Changed?.Invoke();
        try
        {
            DatabaseException? unread = null;
            var read = await shell.RunDbAsync(logger, active, () => QualityReads.SequencesAsync(reads, schema.Owner, sequence, error => unread = error, cancel.Token), cancel.Token);
            if (read.Succeeded && unread is not null)
            {
                read = await shell.RunDbAsync<IReadOnlyList<SequenceFinding>>(logger, active, () => throw unread); // logged and shown like any failed statement
            }

            if (read.Value is not { } found)
            {
                return new(null, read.Error, read.Cancelled) { MaskValues = read.MaskValues, Source = read.Source };
            }

            var now = found.FirstOrDefault();
            await ReplaceAsync(sequence, now, profile, schema);
            return new(now, null, false);
        }
        finally
        {
            (_recheck, Rechecking) = (null, null);
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The sequence was set anew: it stands at its new start from here on, without waiting for the next look – one given up, or the page left, kept
    /// it behind although it was corrected (review WP-43, third pass).
    /// </summary>
    public async Task CorrectedAsync(string sequence)
    {
        if (active.Schema is { } schema && active.Profile is { } profile
            && Sequences?.Findings?.FirstOrDefault(f => f.Sequence.Sequence.Name == sequence) is { StartWith: { } start } finding)
        {
            await ReplaceAsync(sequence, finding with { Sequence = finding.Sequence with { Sequence = finding.Sequence.Sequence with { LastNumber = start } } }, profile, schema);
            Changed?.Invoke();
        }
    }

    /// <param name="now">Null: the sequence is gone.</param>
    private async Task ReplaceAsync(string sequence, SequenceFinding? now, ConnectionProfile profile, SchemaCache schema)
    {
        if (Sequences is { Findings: { } findings } known)
        {
            var updated = findings.Select(f => f.Sequence.Sequence.Name == sequence ? now : f).OfType<SequenceFinding>().ToList();
            Sequences = known with { Findings = updated, Behind = BehindOf(updated) };
            await SaveAsync(profile, schema);
        }
    }

    /// <summary>Nobody waits for the look at a sequence any more.</summary>
    public void CancelRecheck() => CancelOffThread.Run(_recheck);

    private static IReadOnlyList<string> BehindOf(IReadOnlyList<SequenceFinding> findings) => [.. findings.Where(f => f.IsBehind).Select(f => f.Sequence.Sequence.Name)];

    /// <summary>On the pool; a table that cannot be read stands in its finding, and in the log like every failed statement.</summary>
    private Task<IReadOnlyList<SequenceFinding>> ReadSequencesAsync(ReadSession reads, string owner, string? name, CancellationToken cancellationToken) =>
        QualityReads.SequencesAsync(reads, owner, name, error => QueryErrorLog.Log(logger, error, active.Profile), cancellationToken);

    /// <summary>Checks everything chosen, one after the other; does nothing while a run goes on. Failures stay with their entry.</summary>
    public async Task StartAsync(ShellState shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (Running || active.Schema is not { } schema || active.Profile is not { } profile)
        {
            return;
        }

        var items = Items();
        if (items.Count == 0)
        {
            return;
        }

        using var run = _run = new CancellationTokenSource();
        using var hold = active.CheckReads.Hold(); // open for the whole run, closed with it
        (Step, Steps, StartedAt, Took, Stopped) = (0, items.Count, _time.GetUtcNow(), null, null);
        _waiting.UnionWith(items.Select(i => i.Item));
        var saved = _time.GetTimestamp();
        var complete = true;
        active.Changed += EndIfGone;
        try
        {
            await LoadCoreAsync(); // the numbers before are part of what a run shows
            foreach (var (item, name, check) in items)
            {
                if (run.IsCancellationRequested || Gone())
                {
                    complete = false;
                    break;
                }

                using var step = _step = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
                (Step, _current, CurrentName, StepStartedAt) = (Step + 1, item, name, _time.GetUtcNow());
                _waiting.Remove(item);
                Changed?.Invoke();

                var error = await check(shell, step.Token);
                _step = null;
                if (error is not null && Gone())
                {
                    // Lost, or refused while the connection is opened again: no error of this entry, nor of any after it (review 3.86.0, A1).
                    complete = false;
                    break;
                }

                if (error is { Length: > 0 } && active.CheckReads.OpenFailed)
                {
                    (complete, Stopped) = (false, error);
                    break;
                }

                if (error is null)
                {
                    _errors.Remove(item);
                }
                else if (error.Length > 0)
                {
                    _errors[item] = error;
                }
                else if (!run.IsCancellationRequested)
                {
                    complete = false; // skipped: what was found before stays
                }

                if (_time.GetElapsedTime(saved) > SaveEvery)
                {
                    saved = _time.GetTimestamp();
                    await SaveAsync(profile, schema);
                }
            }

            complete &= !run.IsCancellationRequested;
        }
        finally
        {
            active.Changed -= EndIfGone;
            Took = complete ? _time.GetUtcNow() - StartedAt : null;
            (_run, _step, _current, CurrentName, StartedAt, StepStartedAt) = (null, null, null, null, null, null);
            _waiting.Clear();
            await SaveAsync(profile, schema);
            Changed?.Invoke();
        }

        // Connecting again: the schema stays until every session is closed, the reads are refused at once.
        bool Gone() => !active.IsConnected || active.Lost is not null || !ReferenceEquals(active.Schema, schema);

        // A scan on a line dropped without a word waits for an answer that never comes, and the keep-alive skips a session in use: what
        // it finds out on the others ends the step, too (deep review 3.86.0 connection-sessions, A6). On any thread.
        void EndIfGone()
        {
            if (Gone())
            {
                CancelOffThread.Run(run);
            }
        }
    }

    /// <summary>Ends the run; what it found until then stays.</summary>
    public void Cancel() => CancelOffThread.Run(_run);

    /// <summary>
    /// Leaves entry <paramref name="step"/> (<see cref="Step"/> as it was shown) and goes on with the next. Not the one after it: a double
    /// click skipped two (deep review 3.86.0 connection-sessions, A18).
    /// </summary>
    public void Skip(int step)
    {
        if (step == Step)
        {
            CancelOffThread.Run(_step);
        }
    }

    /// <summary>The run's work: what it is about, its name, and the check – null if it has a result, the error to show, or an empty text if it was cancelled.</summary>
    private List<(object Item, string Name, Func<ShellState, CancellationToken, Task<string?>> Check)> Items()
    {
        var items = new List<(object, string, Func<ShellState, CancellationToken, Task<string?>>)>();
        items.AddRange(Relations.All.Where(IsChosen).Select(r => ((object)r.Key, QualityRows.Describe(r.Relation), (Func<ShellState, CancellationToken, Task<string?>>)((shell, ct) => CheckAsync(shell, r, ct)))));
        if (EnumsChosen)
        {
            items.AddRange(Columns.Select(c => (ItemOf(c), $"{c.Table.DisplayName}.{c.Column.Name}", (Func<ShellState, CancellationToken, Task<string?>>)((shell, ct) => CheckAsync(shell, c, ct)))));
        }

        if (SequencesChosen)
        {
            items.Add((SequencesItem, ModelViewText.Quality_Sequences, CheckSequencesAsync));
        }

        return items;
    }

    private async Task<string?> CheckAsync(ShellState shell, CheckedRelation relation, CancellationToken cancellationToken)
    {
        var read = await shell.RunDbAsync(logger, active,
            () => active.CheckReads.ReadAsync((data, ct) => QualityReads.OrphansAsync(data, relation.Relation, ct), cancellationToken), cancellationToken);
        if (read.Value is not { } orphans)
        {
            return read.Error?.Display ?? "";
        }

        var (of, at) = (relation.Relation, _time.GetUtcNow());
        _relationResults[relation.Key] = new(orphans.Rows, orphans.Values, at, orphans.Examples, _relationResults.GetValueOrDefault(relation.Key)?.Rows);
        _counted[relation.Key] = new(of.From, of.FromColumns, of.To, of.ToColumns, orphans.Rows, orphans.Values, at);
        return null;
    }

    private async Task<string?> CheckAsync(ShellState shell, CheckedColumn column, CancellationToken cancellationToken)
    {
        var read = await shell.RunDbAsync(logger, active,
            () => active.CheckReads.ReadAsync((data, ct) => QualityReads.UnknownValuesAsync(data, column.Table.Ref, column.Column, column.Values, ct), cancellationToken), cancellationToken);
        if (read.Value is not { } unknown)
        {
            return read.Error?.Display ?? "";
        }

        _enumResults[(column.Table.Ref, column.Column.Name)] = new(unknown.Shown.Count, _time.GetUtcNow(), unknown);
        return null;
    }

    private async Task<string?> CheckSequencesAsync(ShellState shell, CancellationToken cancellationToken)
    {
        var owner = active.Schema?.Owner ?? "";
        var read = await shell.RunDbAsync(logger, active, () => ReadSequencesAsync(active.CheckReads, owner, null, cancellationToken), cancellationToken);
        if (read.Value is not { } findings)
        {
            return read.Error?.Display ?? "";
        }

        Sequences = new(BehindOf(findings), _time.GetUtcNow(), findings);
        return null;
    }

    /// <summary>
    /// Everything known, also what this run did not check or the model does not relate right now (it may not be loaded) – except of tables
    /// that are gone.
    /// </summary>
    private async Task SaveAsync(ConnectionProfile profile, SchemaCache schema)
    {
        var saved = await store.SaveAsync(profile.Id, SchemaStateStore.SourceOf(profile), schema.Owner, new QualityState(
            [.. _counted.Values.Where(c => schema.Find(c.From) is not null)],
            [.. _enumResults.Where(e => schema.Find(e.Key.Table) is not null).Select(e => new EnumCount(e.Key.Table, e.Key.Column, e.Value.Unknown, e.Value.At))],
            Sequences is { } s ? new(s.Behind, s.At) : null), CancellationToken.None);
        if (!saved)
        {
            logger.LogWarning("The results of the data quality check of {Connection} could not be saved", profile.Name); // after a restart the numbers before are back
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
        CancelRecheck();
    }
}

/// <summary>Where a run is with an entry.</summary>
public enum QualityProgress
{
    None,
    Waiting,
    Running,
}
