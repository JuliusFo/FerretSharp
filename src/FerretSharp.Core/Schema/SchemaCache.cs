using System.Collections.Concurrent;
using FerretSharp.Core.Audit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Schema;

/// <summary>
/// Schema metadata for one connection: object list (own objects plus synonym targets) and foreign keys are loaded
/// up front, column details lazily per table (ALL_TAB_COLUMNS is slow on large databases). <see cref="RefreshAsync"/>
/// drops everything except relationships of other sources (<see cref="SetForeignKeys"/>).
/// </summary>
public sealed class SchemaCache(ISchemaReader reader, string owner)
{
    private readonly Lock _foreignKeyLock = new();
    private readonly Dictionary<FkSource, IReadOnlyList<ForeignKeyInfo>> _otherSources = [];
    private IReadOnlyList<ForeignKeyInfo> _declared = [];
    private ConcurrentDictionary<TableRef, Lazy<Task<TableDetails>>> _details = new();
    private ConcurrentDictionary<TableRef, bool> _failedDetails = new();
    private int _detailsRead;
    private ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>>> _columns = new(StringComparer.Ordinal);
    private int _columnsVersion;
    private Dictionary<TableRef, TableSummary> _byRef = [];
    private Dictionary<string, TableSummary> _bySynonym = [];
    private Dictionary<PlSqlRef, PlSqlObjectSummary> _plSqlByRef = [];
    private ILookup<TableRef, SynonymInfo> _otherOfTable = Array.Empty<OtherSynonym>().ToLookup(s => new TableRef(s.Owner, s.Name), s => s.Synonym);
    private ILookup<PlSqlRef, SynonymInfo> _otherOfUnit = Array.Empty<OtherSynonym>().ToLookup(s => new PlSqlRef(s.Owner, s.Name, default), s => s.Synonym);
    private volatile Relations _relations = Relations.Of([]);
    private Dictionary<TableRef, IReadOnlyList<string>> _primaryKeys = [];
    private IReadOnlyList<KeyNamedColumn> _keyNamed = [];
    private IReadOnlySet<TableRef> _auditSources = new HashSet<TableRef>();
    private Func<AuditTemplate?>? _auditTemplate;
    private AuditTemplate? _template;
    private int _templateAsked;
    private int _templateTaken;
    private AuditTables? _auditTables;

    public string Owner { get; } = owner;

    /// <summary>Own objects and synonym targets, one entry per real object, sorted by display name.</summary>
    public IReadOnlyList<TableSummary> Tables { get; private set; } = [];

    /// <summary>Own packages, procedures, functions and triggers plus synonym targets, one entry per unit, sorted by display name (WP-28).</summary>
    public IReadOnlyList<PlSqlObjectSummary> PlSqlObjects { get; private set; } = [];

    /// <summary>
    /// Declared foreign keys, then relationships of other sources that no declared one covers, then the ones inferred from
    /// column names (WP-87, <see cref="InferredRelations"/>) for columns none of them starts from.
    /// </summary>
    public IReadOnlyList<ForeignKeyInfo> ForeignKeys => _relations.All;

    /// <summary>
    /// The relationships with both ways to look them up, replaced as one: set one by one, a reader without the lock saw the new
    /// list with the old lookup (review WP-87). Who needs more than one of them takes <see cref="_relations"/> once.
    /// </summary>
    private sealed record Relations(
        IReadOnlyList<ForeignKeyInfo> All, ILookup<TableRef, ForeignKeyInfo> Outgoing, ILookup<TableRef, ForeignKeyInfo> Incoming)
    {
        public static Relations Of(IReadOnlyList<ForeignKeyInfo> all) => new(all, all.ToLookup(f => f.From), all.ToLookup(f => f.To));
    }

    /// <summary>
    /// Replaces the relationships of a source other than <see cref="FkSource.Declared"/> (the C# model's navigations).
    /// One that a declared foreign key already covers (same tables, same column pairs) is left out; this is checked
    /// again whenever the schema is reloaded.
    /// </summary>
    public void SetForeignKeys(FkSource source, IReadOnlyList<ForeignKeyInfo> foreignKeys)
    {
        if (source == FkSource.Declared)
        {
            throw new ArgumentException("Declared foreign keys come from the database.", nameof(source));
        }

        lock (_foreignKeyLock)
        {
            _otherSources[source] = foreignKeys;
            CombineForeignKeys();
        }
    }

    /// <summary>When the dictionary was read for what the cache holds now (also when it came from <see cref="Fill"/>).</summary>
    public DateTimeOffset? LoadedAt { get; private set; }

    /// <summary>
    /// Counts the reads that may tell something new to a view that asked the database itself: all but the check of a schema shown from the cache,
    /// for the view asked as late (deep review 3.86.0 schema-objects, A5).
    /// </summary>
    public int Reads { get; private set; }

    /// <summary>What the cache holds now, to keep for the next connect (WP-47); null before the first load.</summary>
    public SchemaState? State { get; private set; }

    /// <summary>
    /// Set while the lists come from a state read earlier (<see cref="Fill"/>, WP-47): when that state was read. Null once
    /// <see cref="LoadAsync(IProgress{string}?, CancellationToken)"/> read the schema.
    /// </summary>
    public DateTimeOffset? CachedAt { get; private set; }

    /// <summary>The lists come from a state read earlier and are being checked against the database (<see cref="CachedAt"/>).</summary>
    public bool IsFromCache => CachedAt is not null;

    /// <summary>From the cache and the check against the database still runs (or has not started); false once it ended.</summary>
    public bool IsChecking => IsFromCache && !_checked.Task.IsCompleted;

    private TaskCompletionSource _checked = Done();

    private TaskCompletionSource _read = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes once the schema was read from the database, however late: after a check that failed, "Reload schema" or DDL reads it
    /// (deep review 3.84.0 schema-objects, A15). Never for a cache that is not read any more.
    /// </summary>
    public Task WhenRead => _read.Task;

    /// <summary>
    /// Completes when the lists no longer wait for a check against the database: at once, unless they came from
    /// <see cref="Fill"/>; then when the next load ended, read or failed (<see cref="EndCheck"/>). What builds on the
    /// schema (DDL) waits for it (decision of the user, WP-47).
    /// </summary>
    public Task WhenCheckedAsync(CancellationToken cancellationToken) => _checked.Task.WaitAsync(cancellationToken);

    /// <summary>Called with every state read from the database (WP-47: kept for the next connect); null for none.</summary>
    public Func<SchemaState, CancellationToken, Task>? Loaded { get; set; }

    /// <summary>
    /// Shows a state read earlier (WP-47) without asking the database; <see cref="IsFromCache"/> until the next load. The
    /// caller makes sure it is this schema's (<see cref="SchemaState.Owner"/>).
    /// </summary>
    public void Fill(SchemaState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!string.Equals(state.Owner, Owner, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The state is of schema {state.Owner}, not {Owner}.", nameof(state));
        }

        Apply(state);
        CachedAt = state.ReadAt;
        if (_checked.Task.IsCompleted)
        {
            _checked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (_read.Task.IsCompleted)
        {
            _read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>
    /// The check against the database ended without a new state (connection lost, cancelled): what waits for it goes on with
    /// the lists as they are; <see cref="IsFromCache"/> stays, the next load ends it.
    /// </summary>
    public void EndCheck() => _checked.TrySetResult();

    public Task LoadAsync(CancellationToken cancellationToken) => LoadAsync(null, cancellationToken);

    /// <param name="progress">Each query before it runs (connecting shows the step): one after the other on the explorer session.</param>
    public async Task LoadAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(ConnectionText.Step_ReadingTables);
        var own = await reader.GetTablesAsync(Owner, cancellationToken);
        progress?.Report(ConnectionText.Step_ReadingSynonyms);
        var synonymTargets = await reader.GetSynonymTargetsAsync(Owner, cancellationToken);
        var tables = Merge(own, synonymTargets.Tables);
        progress?.Report(ConnectionText.Step_ReadingPlSql);
        var plSql = Merge(await reader.GetPlSqlObjectsAsync(Owner, cancellationToken), synonymTargets.PlSql);

        // Foreign keys and primary keys of every schema that contributes objects, so relationships work across synonyms too.
        var schemas = tables.Select(t => t.Owner).Prepend(Owner).Distinct(StringComparer.Ordinal).ToList();
        progress?.Report(TextFormat.Format(ConnectionText.Step_ReadingKeys, string.Join(", ", schemas)));
        var foreignKeys = (await reader.GetForeignKeysAsync(schemas, cancellationToken)).ToList();
        var primaryKeys = await reader.GetPrimaryKeysAsync(schemas, cancellationToken);
        progress?.Report(ConnectionText.Step_ReadingKeyNamedColumns);
        var keyNamed = await KeyNamedColumnsAsync(cancellationToken);

        var state = new SchemaState(Owner, DateTimeOffset.Now, tables, plSql, foreignKeys, primaryKeys, keyNamed, Others(synonymTargets, tables, plSql));
        Apply(state);
        Reads += IsChecking ? 0 : 1;
        CachedAt = null;
        _checked.TrySetResult();
        _read.TrySetResult();
        if (Loaded is { } loaded)
        {
            await loaded(state, cancellationToken);
        }
    }

    private static TaskCompletionSource Done()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }

    private void Apply(SchemaState state)
    {
        var primaryKeys = new Dictionary<TableRef, IReadOnlyList<string>>();
        foreach (var key in state.PrimaryKeys)
        {
            primaryKeys[key.Table] = key.Columns;
        }

        Tables = state.Tables;
        _byRef = state.Tables.ToDictionary(t => t.Ref);
        var others = state.OtherSynonyms ?? [];
        KnowsOtherSynonyms = state.OtherSynonyms is not null;
        _otherOfTable = others.Where(s => s.Kind is null).ToLookup(s => new TableRef(s.Owner, s.Name), s => s.Synonym);
        _otherOfUnit = others.Where(s => s.Kind is not null).ToLookup(s => new PlSqlRef(s.Owner, s.Name, s.Kind!.Value), s => s.Synonym);
        _bySynonym = SynonymsOf(state.Tables, _otherOfTable);
        PlSqlObjects = state.PlSqlObjects;
        _plSqlByRef = state.PlSqlObjects.ToDictionary(o => o.Ref);
        _primaryKeys = primaryKeys;
        lock (_foreignKeyLock)
        {
            _declared = state.ForeignKeys;
            _keyNamed = state.KeyNamedColumns ?? []; // a state kept by a version before WP-87: none until the next load
            CombineForeignKeys();
        }

        _details = new ConcurrentDictionary<TableRef, Lazy<Task<TableDetails>>>();
        _failedDetails = new ConcurrentDictionary<TableRef, bool>();
        ForgetColumns();
        RefreshAuditTemplate();
        LoadedAt = state.ReadAt;
        State = state;
    }

    private void CombineForeignKeys()
    {
        var declared = _declared.Select(PairsOf).ToHashSet();
        var all = _declared.ToList();
        foreach (var (_, foreignKeys) in _otherSources.OrderBy(s => s.Key))
        {
            foreach (var fk in foreignKeys)
            {
                if (declared.Add(PairsOf(fk)))
                {
                    all.Add(fk);
                }
            }
        }

        all.AddRange(InferredRelations.Infer(Owner, Tables, _primaryKeys, _keyNamed, all, _auditSources));
        _relations = Relations.Of(all);
    }

    /// <summary>A relationship by what it connects: both tables and the column pairs in a fixed order.</summary>
    internal static string PairsOf(ForeignKeyInfo fk) =>
        $"{fk.From}\0{fk.To}\0" + string.Join('\0', fk.FromColumns.Zip(fk.ToColumns, (from, to) => from + "\u0001" + to).Order(StringComparer.Ordinal));

    public Task RefreshAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <param name="progress">Each query before it runs, as <see cref="LoadAsync(IProgress{string}?, CancellationToken)"/> reports it.</param>
    public Task RefreshAsync(IProgress<string>? progress, CancellationToken cancellationToken) => LoadAsync(progress, cancellationToken);

    public TableSummary? Find(TableRef table) => _byRef.GetValueOrDefault(table);

    /// <summary>
    /// The object a synonym of that name leads to, a private synonym before a public one as Oracle resolves it; null if
    /// there is none. A lookup, not a search: the SQL editor's markers resolve every name after each pause in typing, and a
    /// database has thousands of public synonyms (review WP-108, 11).
    /// </summary>
    public TableSummary? FindSynonym(string name) => _bySynonym.GetValueOrDefault(name);

    /// <summary>Names a new table or view here cannot have: the schema's own tables, views and PL/SQL units and its private synonyms.</summary>
    /// <remarks>A public synonym takes no name of the schema, and what a synonym leads to has its name elsewhere.</remarks>
    public IEnumerable<string> NamesInUse => Tables.Where(t => t.Owner == Owner).Select(t => t.Name).Concat(PlSqlObjects.Where(u => u.Owner == Owner).Select(u => u.Name))
        .Concat(Tables.Select(t => t.Synonym).Concat(PlSqlObjects.Select(u => u.Synonym)).OfType<SynonymInfo>()
            .Concat(_otherOfTable.SelectMany(s => s)).Concat(_otherOfUnit.SelectMany(s => s)).Where(s => s.Owner == Owner).Select(s => s.Name));

    /// <summary>False for lists from a cache file of before R29: they do not say which further synonyms an object has.</summary>
    public bool KnowsOtherSynonyms { get; private set; }

    private static Dictionary<string, TableSummary> SynonymsOf(IReadOnlyList<TableSummary> tables, ILookup<TableRef, SynonymInfo> others)
    {
        var synonyms = new Dictionary<string, TableSummary>(StringComparer.Ordinal);
        foreach (var (synonym, table) in tables.Where(t => t.Synonym is not null)
            .SelectMany(t => others[t.Ref].Prepend(t.Synonym!).Select(s => (Synonym: s, Table: t))).OrderBy(s => s.Synonym.IsPublic))
        {
            synonyms.TryAdd(synonym.Name, table);
        }

        return synonyms;
    }

    /// <summary>The synonyms of a listed object besides the one it is shown by (<see cref="OtherSynonym"/>); mostly none.</summary>
    public IEnumerable<SynonymInfo> OtherSynonymsOf(TableRef table) => _otherOfTable[table];

    /// <inheritdoc cref="OtherSynonymsOf(TableRef)"/>
    public IEnumerable<SynonymInfo> OtherSynonymsOf(PlSqlRef unit) => _otherOfUnit[unit];

    /// <summary>What <see cref="Merge(IReadOnlyList{TableSummary}, IReadOnlyList{TableSummary})"/> leaves out: a second synonym of an object listed by another.</summary>
    private static IReadOnlyList<OtherSynonym> Others(SynonymTargets targets, IReadOnlyList<TableSummary> tables, IReadOnlyList<PlSqlObjectSummary> plSql)
    {
        var shownTables = tables.Where(t => t.Synonym is not null).ToDictionary(t => t.Ref, t => t.Synonym);
        var shownUnits = plSql.Where(u => u.Synonym is not null).ToDictionary(u => u.Ref, u => u.Synonym);
        return
        [
            .. targets.Tables.Where(t => t.Synonym is not null && shownTables.TryGetValue(t.Ref, out var shown) && shown != t.Synonym)
                .Select(t => new OtherSynonym(t.Synonym!, t.Owner, t.Name, null)),
            .. targets.PlSql.Where(u => u.Synonym is not null && shownUnits.TryGetValue(u.Ref, out var shown) && shown != u.Synonym)
                .Select(u => new OtherSynonym(u.Synonym!, u.Owner, u.Name, u.Kind)),
        ];
    }

    /// <summary>
    /// The name people know a table by here: the synonym it is reached through, its name in this schema, otherwise owner
    /// and name (another schema without synonym, or a table the cache does not list). Links, the relationship diagram and
    /// its Mermaid export all name tables so (WP-46 review: they had three versions of this rule).
    /// </summary>
    public string LabelOf(TableRef table) =>
        Find(table) is { Synonym: not null } summary ? summary.DisplayName
        : table.Owner == Owner ? table.Name
        : table.ToString();

    public PlSqlObjectSummary? FindPlSql(PlSqlRef unit) => _plSqlByRef.GetValueOrDefault(unit);

    /// <summary>The PL/SQL unit behind an object of the dependency list (a package body leads to its package); null for other objects.</summary>
    public PlSqlObjectSummary? FindPlSql(string owner, string name, string objectType) =>
        PlSqlKinds.Of(objectType) is { } kind ? FindPlSql(new PlSqlRef(owner, name, kind.Kind)) : null;

    /// <summary>
    /// Loads details once per table; a failed load is not cached. Callers share the load, so it does not run with any
    /// one caller's token: a cancelled caller (closed tab, abandoned completion) stops waiting, the others get the result.
    /// </summary>
    public async Task<TableDetails> GetDetailsAsync(TableSummary table, CancellationToken cancellationToken)
    {
        var (details, failed) = (_details, _failedDetails);
        var entry = details.GetOrAdd(table.Ref, _ => new Lazy<Task<TableDetails>>(() => Observed(ReadDetailsAsync(table, details, failed))));
        var load = entry.Value;
        try
        {
            return await load.WaitAsync(cancellationToken);
        }
        catch when (load.IsFaulted || load.IsCanceled)
        {
            details.TryRemove(new KeyValuePair<TableRef, Lazy<Task<TableDetails>>>(table.Ref, entry));
            throw;
        }
    }

    /// <summary>
    /// The details as the database has them now: a designer or a rollout check plans DDL on them, and one that cannot be taken
    /// back is not planned on columns read when the schema was (review 3.83.0 table-design, A12 – "check again" went on asking
    /// for a column someone had added meanwhile).
    /// </summary>
    public Task<TableDetails> RereadDetailsAsync(TableSummary table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        _details.TryRemove(table.Ref, out _);
        return GetDetailsAsync(table, cancellationToken);
    }

    /// <summary>
    /// The details of a table if they are already loaded; null if they were never asked for, are still loading or failed.
    /// Never starts a load: the SQL editor's markers (WP-108) use only what is there.
    /// </summary>
    public TableDetails? TryGetLoadedDetails(TableRef table) =>
        _details.TryGetValue(table, out var entry) && entry.IsValueCreated && entry.Value.IsCompletedSuccessfully ? entry.Value.Result : null;

    /// <summary>
    /// Whether the last read of the table's structure failed (not readable, connection gone). What the editor asks by itself
    /// (the enum hints, WP-108) does not read it again until a read succeeds or the schema is reloaded (review WP-108, 4).
    /// </summary>
    public bool DetailsFailed(TableRef table) => _failedDetails.ContainsKey(table);

    /// <summary>Counts the table structures read since the start: the SQL editor's markers judge more columns after a new one.</summary>
    public int DetailsRead => Volatile.Read(ref _detailsRead);

    /// <summary>
    /// Async, so even a reader that throws at once ends up in the task (the Lazy must not cache an exception). A failed read
    /// leaves the cache at once: a caller who stopped waiting (a time limit, review WP-108, 3) leaves none behind for the next.
    /// </summary>
    private async Task<TableDetails> ReadDetailsAsync(
        TableSummary table, ConcurrentDictionary<TableRef, Lazy<Task<TableDetails>>> details, ConcurrentDictionary<TableRef, bool> failed)
    {
        try
        {
            var read = await reader.GetDetailsAsync(table, CancellationToken.None);
            failed.TryRemove(table.Ref, out _);
            Interlocked.Increment(ref _detailsRead);
            return read;
        }
        catch
        {
            failed[table.Ref] = true;
            details.TryRemove(table.Ref, out _);
            throw;
        }
    }

    /// <summary>
    /// The load, its failure observed: callers who stopped waiting do not see it, and an unobserved failure would be logged
    /// as an error (review WP-108, 6). Those still waiting get it as before.
    /// </summary>
    private static Task<T> Observed<T>(Task<T> load)
    {
        load.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return load;
    }

    /// <summary>What <see cref="ISchemaReader.GetObjectStampsAsync"/> says of the schema now (WP-120).</summary>
    public Task<IReadOnlyList<ObjectStamp>> GetObjectStampsAsync(CancellationToken cancellationToken) => reader.GetObjectStampsAsync(Owner, cancellationToken);

    /// <summary>The PL/SQL units of the schema as they are now, without changing <see cref="PlSqlObjects"/>: the explorer stays as it is (WP-120).</summary>
    public Task<IReadOnlyList<PlSqlObjectSummary>> ReadPlSqlObjectsAsync(CancellationToken cancellationToken) => reader.GetPlSqlObjectsAsync(Owner, cancellationToken);

    // Detail views (not cached here: each tab keeps what it loaded until it is reloaded).

    public Task<ObjectInfo> GetObjectInfoAsync(TableSummary table, CancellationToken cancellationToken) =>
        reader.GetObjectInfoAsync(table, cancellationToken);

    public Task<IReadOnlyList<ConstraintInfo>> GetConstraintsAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetConstraintsAsync(table, cancellationToken);

    public Task<IReadOnlyList<IndexInfo>> GetIndexesAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetIndexesAsync(table, cancellationToken);

    /// <summary>The optimizer statistics of the table's columns (WP-92, column inspector); not cached.</summary>
    public Task<IReadOnlyList<ColumnStatistics>> GetColumnStatisticsAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetColumnStatisticsAsync(table, cancellationToken);

    public Task<SchemaNames> GetNamesElsewhereAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetNamesElsewhereAsync(table, cancellationToken);

    public Task<Tablespaces> GetTablespacesAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetTablespacesAsync(table, cancellationToken);

    public Task<ObjectDependencies> GetDependenciesAsync(TableSummary table, CancellationToken cancellationToken) =>
        reader.GetDependenciesAsync(table, cancellationToken);

    public Task<string> GetDdlAsync(TableSummary table, CancellationToken cancellationToken) =>
        reader.GetDdlAsync(table, cancellationToken);

    // Synonyms (WP-68), not cached: the views read them again after each change.

    public Task<IReadOnlyList<SynonymInfo>> GetSynonymsAsync(TableRef target, CancellationToken cancellationToken) =>
        reader.GetSynonymsAsync(target, cancellationToken);

    /// <summary>The private synonyms of this schema (<see cref="Owner"/>).</summary>
    public Task<IReadOnlyList<SchemaSynonym>> GetSchemaSynonymsAsync(CancellationToken cancellationToken) =>
        reader.GetSchemaSynonymsAsync(Owner, cancellationToken);

    public Task<string?> GetNameTakenAsync(string owner, string name, CancellationToken cancellationToken) =>
        reader.GetNameTakenAsync(owner, name, cancellationToken);

    /// <inheritdoc cref="ISchemaReader.GetExistingAsync"/>
    public Task<IReadOnlyList<ExistingName>> GetExistingAsync(IReadOnlyCollection<TableRef> names, CancellationToken cancellationToken) =>
        reader.GetExistingAsync(names, cancellationToken);

    // Object privileges (WP-71), not cached: the views read them again after each change.

    public Task<IReadOnlyList<ObjectGrant>> GetGrantsAsync(TableRef target, CancellationToken cancellationToken) =>
        reader.GetGrantsAsync(target, cancellationToken);

    /// <summary>The objects of this schema (<see cref="Owner"/>) with their privileges.</summary>
    public Task<IReadOnlyList<SchemaObjectGrants>> GetSchemaGrantsAsync(CancellationToken cancellationToken) =>
        reader.GetSchemaGrantsAsync(Owner, cancellationToken);

    public Task<IReadOnlyList<string>> GetUserNamesAsync(CancellationToken cancellationToken) =>
        reader.GetUserNamesAsync(cancellationToken);

    // PL/SQL views (WP-28), not cached either.

    public Task<PlSqlObjectInfo> GetPlSqlInfoAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        reader.GetPlSqlInfoAsync(unit, cancellationToken);

    public Task<PlSqlSource> GetSourceAsync(PlSqlObjectSummary unit, PlSqlPart part, CancellationToken cancellationToken) =>
        reader.GetSourceAsync(unit, part, cancellationToken);

    public Task<IReadOnlyList<PlSqlSubprogram>> GetSubprogramsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        reader.GetSubprogramsAsync(unit, cancellationToken);

    public Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        reader.GetErrorsAsync(unit, cancellationToken);

    public Task<IReadOnlyList<string>> GetTriggerColumnsAsync(string owner, string trigger, CancellationToken cancellationToken) =>
        reader.GetTriggerColumnsAsync(owner, trigger, cancellationToken);

    /// <summary>Enabled triggers on the table's DML, as owner and name (WP-42); not cached.</summary>
    public Task<IReadOnlyList<TableRef>> GetTableTriggersAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetTableTriggersAsync(table, cancellationToken);

    public Task<ObjectDependencies> GetDependenciesAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        reader.GetDependenciesAsync(unit, cancellationToken);

    /// <summary>Lines of the schema's own PL/SQL containing the text (owner filter: synonym targets are not searched).</summary>
    public Task<IReadOnlyList<SourceHit>> SearchSourceAsync(string text, int limit, CancellationToken cancellationToken) =>
        reader.SearchSourceAsync(Owner, text, limit, cancellationToken);

    public Task<IReadOnlyList<Data.LockHolder>?> GetLockHoldersAsync(TableRef table, CancellationToken cancellationToken) =>
        reader.GetLockHoldersAsync(table, cancellationToken);

    /// <summary>
    /// What a workspace's session is doing (WP-52); null without rights on the V$ views. The first refusal is remembered for
    /// this connection: the next statements ask no more (a new connection, after reconnecting, tries again).
    /// </summary>
    public async Task<Data.SessionActivity?> GetSessionActivityAsync(string sessionTag, CancellationToken cancellationToken)
    {
        if (SessionActivityUnavailable)
        {
            return null;
        }

        var activity = await reader.GetSessionActivityAsync(sessionTag, cancellationToken);
        SessionActivityUnavailable = activity is null;
        return activity;
    }

    /// <summary>The user may not read <c>V$SESSION</c>/<c>V$SESSION_LONGOPS</c> (seen once on this connection).</summary>
    public bool SessionActivityUnavailable { get; private set; }

    /// <summary>
    /// Columns of all objects of a schema in one query, by table name (without defaults and comments). Read once per owner
    /// until the next load (WP-88): the C# model comparison and the column search of the quick open box share them. Like
    /// <see cref="GetDetailsAsync"/> the read does not run with any one caller's token, and a failed read is not kept.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>> GetColumnsAsync(string owner, CancellationToken cancellationToken)
    {
        var columns = _columns;
        var entry = columns.GetOrAdd(owner, o => new Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>>(() => Observed(ReadColumnsAsync(o, columns))));
        var load = entry.Value;
        try
        {
            return await load.WaitAsync(cancellationToken);
        }
        catch when (load.IsFaulted || load.IsCanceled)
        {
            columns.TryRemove(new KeyValuePair<string, Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>>>(owner, entry));
            throw;
        }
    }

    /// <summary>
    /// Counts <see cref="ForgetColumns"/>: what a caller kept from <see cref="GetColumnsAsync"/> or
    /// <see cref="GetSearchColumnsAsync"/> is out of date once this changes.
    /// </summary>
    public int ColumnsVersion => _columnsVersion;

    /// <summary>
    /// Drops the columns read so far: the next <see cref="GetColumnsAsync"/> reads again. On every load of the schema, and
    /// when the C# model is loaded again (WP-88, review: a column added outside the app must reach the model after a build).
    /// A read running meanwhile finishes for its callers and is not kept.
    /// </summary>
    public void ForgetColumns()
    {
        _columns = new ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>>>(StringComparer.Ordinal);
        Interlocked.Increment(ref _columnsVersion);
    }

    /// <summary>
    /// The columns of the listed tables and views (own objects and synonym targets), for the column search of the quick open
    /// box (WP-88): read per owner through <see cref="GetColumnsAsync"/>, one owner after the other on the explorer session, the
    /// schema's own first. Another schema that cannot be read (one public synonym into a huge one is enough to run into the limit of a
    /// call) is left out and named – it took the columns of all others with it (deep review 3.84.0 schema-objects, A9).
    /// </summary>
    public async Task<SearchColumns> GetSearchColumnsAsync(CancellationToken cancellationToken)
    {
        var tables = Tables;
        var byOwner = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(StringComparer.Ordinal);
        var notRead = new List<string>();
        foreach (var owner in tables.Select(t => t.Owner).Distinct(StringComparer.Ordinal).OrderBy(o => o != Owner))
        {
            try
            {
                byOwner[owner] = await GetColumnsAsync(owner, cancellationToken);
            }
            catch (DatabaseException ex) when (owner != Owner && !Connections.ReconnectPolicy.IsUnreachable(ex))
            {
                notRead.Add(owner);
            }
        }

        return new SearchColumns(
            [
                .. tables
                    .Select(t => new TableColumns(t, byOwner.GetValueOrDefault(t.Owner)?.GetValueOrDefault(t.Name) ?? []))
                    .Where(t => t.Columns.Count > 0),
            ],
            notRead);
    }

    /// <summary>Async, so even a reader that throws at once ends up in the task (the Lazy must not cache an exception).</summary>
    /// <remarks>A failed read leaves the cache at once, also with nobody waiting any more (review 3.83.0, A25), as in <see cref="ReadDetailsAsync"/>.</remarks>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>> ReadColumnsAsync(
        string owner, ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>>> columns)
    {
        try
        {
            return await reader.GetColumnsAsync(owner, CancellationToken.None);
        }
        catch
        {
            columns.TryRemove(owner, out _);
            throw;
        }
    }

    /// <summary>The estimated plan of a query (explorer session, ADR 0012).</summary>
    public Task<Query.ExecutionPlan> ExplainAsync(Query.QuerySpec query, CancellationToken cancellationToken) =>
        reader.ExplainAsync(query, cancellationToken);

    /// <summary>V$SQL figures and plan of a statement another program ran (explorer session, WP-33).</summary>
    public Task<Query.CursorInfo?> GetCursorAsync(string sql, CancellationToken cancellationToken) =>
        reader.GetCursorAsync(sql, cancellationToken);

    /// <summary>
    /// Relationships where <paramref name="table"/> references other tables, as the database and the C# model have them, and
    /// the ones inferred from column names (<see cref="ForeignKeyInfo.IsInferred"/>).
    /// </summary>
    public IEnumerable<ForeignKeyInfo> OutgoingOf(TableRef table) => _relations.Outgoing[table];

    /// <summary>
    /// The relationships to follow from rows of <paramref name="table"/> (grid, form, menus, names beside foreign keys):
    /// <see cref="OutgoingOf"/>, and for an audit table (WP-63, ADR 0036) its base table's too, copied onto its columns
    /// (<see cref="AuditRelation.Copied"/>; one of the base table to itself still points to the base table), and one to its
    /// base row (<see cref="AuditRelation.BaseRow"/>). Nothing else sees these: <see cref="OutgoingOf"/>,
    /// <see cref="IncomingOf"/>, <see cref="ForeignKeys"/> and the diagrams stay the database's – nothing leads into an
    /// audit table, and nothing takes a copy for a constraint.
    /// </summary>
    public IEnumerable<ForeignKeyInfo> LinksOf(TableRef table)
    {
        var relations = _relations;
        return AuditTablesNow(relations) is { } audit && audit.BaseOf.ContainsKey(table) ? audit.Outgoing(table) : relations.Outgoing[table];
    }

    /// <summary>
    /// Where the audit template of the connection comes from (WP-63): which table is the audit table of which follows its
    /// naming rule. Asked when the schema loads and on <see cref="RefreshAuditTemplate"/> – never per lookup: the file may
    /// sit on a share over the VPN, and lookups run while the grid renders.
    /// </summary>
    public void UseAuditTemplate(Func<AuditTemplate?> template) => _auditTemplate = template;

    /// <summary>
    /// Raised (on the loading thread) when the columns named like a key could not be read (review WP-87): the schema loads
    /// without inferred relationships instead of failing – they are an extra. That includes the explorer session's limit
    /// (an error without code: on a large schema the check after a start from the cache would hang each time otherwise);
    /// only a cancel or a lost connection still ends loading.
    /// </summary>
    public event Action<DatabaseException>? KeyNamedColumnsFailed;

    /// <returns>After a failure the columns known before, null for none: an empty list went into the cache as if there were none.</returns>
    private async Task<IReadOnlyList<KeyNamedColumn>?> KeyNamedColumnsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await reader.GetKeyNamedColumnsAsync(Owner, cancellationToken);
        }
        catch (DatabaseException ex) when (!ex.IsConnectionLost)
        {
            KeyNamedColumnsFailed?.Invoke(ex);
            return State?.KeyNamedColumns;
        }
    }

    /// <summary>
    /// Whether a relationship like <paramref name="foreignKey"/> that is not there is really gone. False while what it is worked out
    /// from could not be read: the columns named like a key for an inferred one, the audit template for an audit table's (review 3.84.0
    /// saved-state, GS3). The C# model's are the caller's to know.
    /// </summary>
    public bool KnowsRelationsLike(ForeignKeyInfo foreignKey)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);
        return (foreignKey.Audit is null || _auditTemplate is null || _template is not null)
            && (!foreignKey.IsInferred || State is not { KeyNamedColumns: null });
    }

    /// <summary>
    /// An audit template could be used where there was none before: links that waited for it follow now (on the thread of
    /// <see cref="RefreshAuditTemplate"/>).
    /// </summary>
    public event Action? AuditTemplateFound;

    /// <summary>
    /// Asks for the audit template again (a table tab loads: an edited template counts from then on, as in the audit line).
    /// Other audit tables than before change the inferred relationships too: an audit table is never their source.
    /// </summary>
    public void RefreshAuditTemplate()
    {
        var asked = Interlocked.Increment(ref _templateAsked);
        var asNow = _auditTemplate?.Invoke(); // outside the lock: the file may sit on a share over the VPN
        bool found;
        lock (_foreignKeyLock)
        {
            if (asked < _templateTaken)
            {
                return; // a later question was answered first (A54)
            }

            found = _template is null && asNow is not null;
            (_templateTaken, _template) = (asked, asNow);

            // From the tables under the lock: a load applying newer tables meanwhile is not undone with the old ones (review WP-87).
            IReadOnlySet<TableRef> audit = _template is { } template
                ? AuditStatus.Pairs(template, Tables.Where(t => t.Kind == TableKind.Table && t.Synonym is null).Select(t => t.Ref)).Keys.ToHashSet()
                : new HashSet<TableRef>();
            if (!audit.SetEquals(_auditSources))
            {
                _auditSources = audit;
                CombineForeignKeys();
            }
        }

        if (found)
        {
            AuditTemplateFound?.Invoke();
        }
    }

    /// <summary>The audit template as last asked (<see cref="RefreshAuditTemplate"/>); null without one or if it cannot be used.</summary>
    public AuditTemplate? AuditTemplate => _template;

    /// <summary>The base table of an audit table by the template's names (WP-63); null for any other table or without a template.</summary>
    public TableRef? AuditBaseOf(TableRef table) => AuditTablesNow(_relations)?.BaseOf.GetValueOrDefault(table);

    /// <summary>The audit tables of the current template, table list and relationships; built again when one of them changed.</summary>
    private AuditTables? AuditTablesNow(Relations relations)
    {
        if (_template is not { } template)
        {
            return null;
        }

        var current = _auditTables;
        if (current is not null && ReferenceEquals(current.Template, template) && ReferenceEquals(current.Tables, Tables)
            && ReferenceEquals(current.ForeignKeys, relations.All))
        {
            return current;
        }

        var own = Tables.Where(t => t.Kind == TableKind.Table && t.Synonym is null).Select(t => t.Ref);
        current = new AuditTables(template, Tables, relations.All, AuditStatus.Pairs(template, own), relations.Outgoing, PrimaryKeyOf);
        _auditTables = current;
        return current;
    }

    /// <summary>Audit table → base table, and the relationships each audit table gets from its base table (built on first look).</summary>
    private sealed class AuditTables(
        AuditTemplate template, IReadOnlyList<TableSummary> tables, IReadOnlyList<ForeignKeyInfo> foreignKeys,
        IReadOnlyDictionary<TableRef, TableRef> baseOf, ILookup<TableRef, ForeignKeyInfo> outgoing, Func<TableRef, IReadOnlyList<string>> primaryKeyOf)
    {
        private readonly ConcurrentDictionary<TableRef, IReadOnlyList<ForeignKeyInfo>> _outgoing = new();

        public AuditTemplate Template => template;

        public IReadOnlyList<TableSummary> Tables => tables;

        public IReadOnlyList<ForeignKeyInfo> ForeignKeys => foreignKeys;

        public IReadOnlyDictionary<TableRef, TableRef> BaseOf => baseOf;

        public IReadOnlyList<ForeignKeyInfo> Outgoing(TableRef audit) => _outgoing.GetOrAdd(audit, _ =>
        {
            var baseTable = baseOf[audit];
            var own = outgoing[audit].ToList(); // declared on the audit table itself (rare): kept
            var copied = outgoing[baseTable].Select(fk => fk with { From = audit, Audit = AuditRelation.Copied });
            var key = primaryKeyOf(baseTable);
            IEnumerable<ForeignKeyInfo> baseRow = key.Count == 0
                ? []
                : [new ForeignKeyInfo(baseTable.Name, audit, key, baseTable, key, FkSource.Convention) { Audit = AuditRelation.BaseRow }];
            return [.. own, .. baseRow, .. copied];
        });
    }

    /// <summary>Relationships where other tables reference <paramref name="table"/>.</summary>
    public IEnumerable<ForeignKeyInfo> IncomingOf(TableRef table) => _relations.Incoming[table];

    /// <summary>
    /// The primary key columns of <paramref name="table"/> (enabled or not; a view's declarative key too); empty for a table
    /// without one or one outside the loaded schemas.
    /// </summary>
    public IReadOnlyList<string> PrimaryKeyOf(TableRef table) => _primaryKeys.GetValueOrDefault(table) ?? [];

    /// <summary>
    /// Relationships into the base tables of <paramref name="table"/> that reach its rows too, by their shared primary key
    /// (<see cref="BaseTables"/>).
    /// </summary>
    public IReadOnlyList<InheritedReference> InheritedIncomingOf(TableRef table)
    {
        var relations = _relations;
        return BaseTables.ReferencesOf(table, PrimaryKeyOf, t => relations.Outgoing[t], t => relations.Incoming[t]);
    }

    /// <summary>
    /// Own objects win over synonyms to them; several synonyms for the same object collapse into one entry,
    /// preferring a private synonym over a public one.
    /// </summary>
    internal static IReadOnlyList<TableSummary> Merge(IReadOnlyList<TableSummary> own, IReadOnlyList<TableSummary> synonymTargets) =>
        Merge(own, synonymTargets, t => t.Ref, t => t.Synonym, t => t.DisplayName, t => t.Owner);

    /// <summary>The same for PL/SQL units.</summary>
    internal static IReadOnlyList<PlSqlObjectSummary> Merge(IReadOnlyList<PlSqlObjectSummary> own, IReadOnlyList<PlSqlObjectSummary> synonymTargets) =>
        Merge(own, synonymTargets, o => o.Ref, o => o.Synonym, o => o.DisplayName, o => o.Owner);

    private static IReadOnlyList<T> Merge<T, TKey>(
        IReadOnlyList<T> own, IReadOnlyList<T> synonymTargets,
        Func<T, TKey> key, Func<T, SynonymInfo?> synonym, Func<T, string> displayName, Func<T, string> owner) where TKey : notnull
    {
        var ownRefs = own.Select(key).ToHashSet();
        var viaSynonym = synonymTargets
            .Where(t => !ownRefs.Contains(key(t)))
            .GroupBy(key)
            .Select(g => g.OrderBy(t => synonym(t)?.IsPublic ?? false).ThenBy(displayName, StringComparer.Ordinal).First());

        return own.Concat(viaSynonym)
            .OrderBy(displayName, StringComparer.Ordinal)
            .ThenBy(owner, StringComparer.Ordinal)
            .ToList();
    }
}
