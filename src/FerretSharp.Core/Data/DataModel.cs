using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>Identifies a row for navigation (v1) and later for UPDATE/DELETE (v2). See docs/architecture.md 1.5.</summary>
public abstract record RowKey
{
    /// <summary>
    /// Compares by value: two keys with the same column values are equal. RAW values (<c>byte[]</c>, e.g. GUIDs as
    /// EF Core stores them) compare by content – every read returns a new array, and the change tracker must still
    /// find the row after a reload.
    /// </summary>
    public sealed record PrimaryKey(IReadOnlyList<object?> Values) : RowKey
    {
        public bool Equals(PrimaryKey? other) => other is not null && Values.SequenceEqual(other.Values, KeyValueComparer.Instance);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var value in Values)
            {
                hash.Add(value, KeyValueComparer.Instance);
            }

            return hash.ToHashCode();
        }
    }

    public sealed record RowId(string Value) : RowKey;

    public sealed record None : RowKey
    {
        public static readonly None Instance = new();
    }

    /// <summary>Key values: <c>byte[]</c> by content, everything else by <see cref="object.Equals(object, object)"/>.</summary>
    private sealed class KeyValueComparer : IEqualityComparer<object?>
    {
        public static readonly KeyValueComparer Instance = new();

        public new bool Equals(object? x, object? y) =>
            x is byte[] a && y is byte[] b ? a.AsSpan().SequenceEqual(b) : object.Equals(x, y);

        public int GetHashCode(object? value)
        {
            if (value is not byte[] bytes)
            {
                return value?.GetHashCode() ?? 0;
            }

            var hash = new HashCode();
            hash.AddBytes(bytes);
            return hash.ToHashCode();
        }
    }
}

/// <summary>A NUMBER that does not fit into <see cref="decimal"/> (up to 38 digits); kept as invariant text.</summary>
public sealed record BigNumber(string Invariant)
{
    public override string ToString() => Invariant;
}

/// <summary>
/// A TIMESTAMP(8/9) value of a primary key with all its digits (WP-85, review 3.31.0 A33): <see cref="DateTime"/> holds 7,
/// and a key without the last two found no row ("deleted meanwhile"). Only keys are read so; the row's values stay
/// <see cref="DateTime"/> (review 3.44.0, A12). Bound as such (<c>OracleParameters</c>).
/// </summary>
/// <param name="Second">Date and time to the whole second.</param>
/// <param name="Nanosecond">The fraction of the second, 0 to 999 999 999.</param>
public sealed record PreciseTimestamp(DateTime Second, int Nanosecond)
{
    /// <summary>A value typed or read as <see cref="DateTime"/> (7 digits).</summary>
    public static PreciseTimestamp Of(DateTime value)
    {
        var fraction = value.Ticks % TimeSpan.TicksPerSecond;
        return new PreciseTimestamp(value.AddTicks(-fraction), (int)fraction * 100);
    }

    /// <summary>
    /// A value of <paramref name="column"/> as a key holds it: a <see cref="DateTime"/> of a TIMESTAMP(8/9) as
    /// <see cref="PreciseTimestamp"/>, anything else unchanged – for keys built from other values (a foreign key's, written ones).
    /// </summary>
    public static object? AsKey(Schema.ColumnInfo column, object? value) =>
        value is DateTime time && Schema.ColumnCategories.LosesFractionsWhenRead(column) ? Of(time) : value;

    /// <summary>As <see cref="DateTime"/>: the last two digits cut off.</summary>
    public DateTime Value => Second.AddTicks(Nanosecond / 100);

    /// <summary>ISO notation with all nine digits.</summary>
    public override string ToString() =>
        Second.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "."
        + Nanosecond.ToString("D9", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>CLOB: first characters plus total length. BLOB: length only (<see cref="Preview"/> is null).</summary>
public sealed record LobValue(string? Preview, long Length)
{
    /// <summary>
    /// The grid form of a whole LOB value (a text or bytes from the LOB editor, WP-10): preview and length like a
    /// loaded row. Anything else is returned unchanged.
    /// </summary>
    public static object? FromContent(object? value) => value switch
    {
        string text => new LobValue(text.Length > Query.QueryBuilder.ClobPreviewLength ? text[..Query.QueryBuilder.ClobPreviewLength] : text, text.Length),
        byte[] bytes => new LobValue(null, bytes.Length),
        _ => value,
    };
}

/// <summary>
/// A date or time .NET cannot hold, as the driver writes it (review 3.83.0, A5): a TIMESTAMP WITH TIME ZONE whose UTC time lies
/// before the year 1 or after 9999 (<c>0001-01-01 00:00 +01:00</c>, what .NET stores for an unset time) or whose offset has
/// seconds, a date before Christ. Shown and copied, not edited – one such value made the whole table unreadable.
/// </summary>
public sealed record OutOfRangeTime(string Text)
{
    public override string ToString() => Text;
}

/// <summary>Value of a column that is only checked for NULL (LONG, XMLTYPE, object types …).</summary>
public sealed record NotNullMarker(string DataType);

public sealed record RowData(RowKey Key, IReadOnlyList<object?> Values)
{
    /// <summary>
    /// The same row of the database, read twice: by key; rows without one (a view, a result of the SQL editor) by their
    /// values, as <see cref="RowKey.PrimaryKey"/> compares them (RAW by content).
    /// </summary>
    public bool IsSameRow(RowData other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Key is RowKey.None || other.Key is RowKey.None
            ? new RowKey.PrimaryKey(Values) == new RowKey.PrimaryKey(other.Values)
            : Key == other.Key;
    }
}

/// <param name="IsLastPage">Fewer rows than requested were returned.</param>
/// <param name="DataAsOf">Start of the read-only snapshot the page was read in (locked profiles); null otherwise.</param>
public sealed record RowPage(IReadOnlyList<RowData> Rows, bool IsLastPage, TimeSpan Elapsed, DateTimeOffset? DataAsOf = null);

/// <summary>Looks up display values (WP-31): through the workspace's data access, or within a whole read (WP-54).</summary>
public interface IRowLookup
{
    /// <summary>
    /// Key and display values of the rows of <paramref name="target"/> whose key column holds one of <paramref name="keys"/>
    /// (display columns, WP-31, several since WP-65; <see cref="QueryBuilder.BuildLookup"/>). In the workspace's session, so
    /// it sees the workspace's own uncommitted rows; it does not start a new read-only snapshot. Keys without a row are not
    /// returned.
    /// </summary>
    Task<IReadOnlyList<LookupRow>> LookupAsync(
        TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, CancellationToken cancellationToken);
}

/// <summary>
/// One block of a whole read (<see cref="IDataAccess.ReadAllAsync"/>, WP-54) for its consumer, with a lookup that runs in the
/// same session while the read is open. False stops the read (an Excel sheet is full).
/// </summary>
public delegate Task<bool> RowBlockHandler(IReadOnlyList<RowData> rows, IRowLookup lookup, CancellationToken cancellationToken);

public interface IDataAccess : IRowLookup
{
    /// <summary>Reads one page; values are in <see cref="TableDetails.Columns"/> order.</summary>
    /// <exception cref="QueryValidationException">A filter or sort cannot be applied.</exception>
    Task<RowPage> ReadPageAsync(
        TableDetails table,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        PageSpec page,
        CancellationToken cancellationToken);

    Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken);

    /// <summary>
    /// The whole value of a LOB column (LOB editor, WP-10): text for CLOB/NCLOB, bytes for BLOB, null for NULL. Read in
    /// the workspace's session, so it includes the workspace's own uncommitted changes.
    /// </summary>
    Task<LobRead> ReadLobAsync(TableDetails table, RowKey key, int column, CancellationToken cancellationToken);

    /// <summary>
    /// A query FerretSharp did not build (LINQ console, ADR 0011): run as it is – only plain queries pass the session's
    /// read-only tripwire – and read rows <paramref name="skip"/> to <paramref name="skip"/> + <paramref name="take"/>.
    /// Later pages run the query again and skip rows: wrapping it (<c>SELECT * FROM (…)</c>) fails on the duplicate column
    /// names of EF's joins.
    /// </summary>
    /// <exception cref="InvalidOperationException">The statement is not a plain query.</exception>
    Task<SqlPage> ReadSqlAsync(QuerySpec query, int skip, int take, CancellationToken cancellationToken);

    /// <summary>
    /// The actual plan of a query (ADR 0012): runs it once more with <c>GATHER_PLAN_STATISTICS</c> – fetching the first
    /// <see cref="ActualPlanPageSize"/> rows, or all of them – and reads the cursor's plan with the run's numbers from
    /// <c>V$SQL_PLAN_STATISTICS_ALL</c>. Read only; in the workspace's snapshot or transaction.
    /// </summary>
    /// <exception cref="PlanUnavailableException">No rights on V$SQL / V$SQL_PLAN_STATISTICS_ALL, or the cursor is gone.</exception>
    Task<ExecutionPlan> ExplainActualAsync(QuerySpec query, bool wholeResult, CancellationToken cancellationToken);

    /// <summary>
    /// Every row of a table's query – filters and sort order as in the grid, LOBs as preview – handed to
    /// <paramref name="onBlock"/> in blocks of <see cref="BlockSize"/> (the export of all rows of a filter, WP-54). One
    /// cursor instead of pages: a large OFFSET gets slower page by page. Read in the session as it stands – no new snapshot
    /// in a locked workspace, so the rows are those of the grid's snapshot – and not repeated in a new one: a snapshot that
    /// becomes unusable meanwhile (ORA-01555) is reported. The session is busy until the read ends.
    /// </summary>
    /// <exception cref="QueryValidationException">A filter or sort cannot be applied.</exception>
    Task ReadAllAsync(
        TableDetails table,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        RowBlockHandler onBlock,
        CancellationToken cancellationToken);

    /// <summary>
    /// Every row of a free query (SQL editor), like <see cref="ReadAllAsync"/>: run once more, values as
    /// <see cref="ReadSqlAsync"/> reads them, rows without key.
    /// </summary>
    /// <param name="columns">The column names the result had: a query that now returns other columns is refused.</param>
    /// <exception cref="Connections.RefusedException">The query returns other columns than <paramref name="columns"/>.</exception>
    Task ReadSqlAllAsync(QuerySpec query, IReadOnlyList<string> columns, RowBlockHandler onBlock, CancellationToken cancellationToken);

    /// <summary>
    /// The values of columns for every row of a table's query (copy the values of a column, WP-57, or of marked columns,
    /// WP-58; <see cref="QueryBuilder.BuildColumnValues"/>), read like <see cref="ReadAllAsync"/>: one cursor in the session
    /// as it stands. Each row holds the values of <paramref name="columns"/> in their order, without key.
    /// </summary>
    /// <param name="columns">Indexes into the table's columns.</param>
    /// <param name="distinct">Each value once, ordered by the value (an IN list, one column); otherwise in the grid's order.</param>
    /// <exception cref="QueryValidationException">A filter or sort cannot be applied.</exception>
    Task ReadColumnAllAsync(
        TableDetails table,
        IReadOnlyList<int> columns,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        bool distinct,
        RowBlockHandler onBlock,
        CancellationToken cancellationToken);

    /// <summary>
    /// The rows of a table whose key columns hold one of the keys – the rows a relationship leads to (WP-42,
    /// <see cref="QueryBuilder.BuildRowsByKeys"/>), in statements of at most <see cref="QueryBuilder.MaxLookupKeys"/> keys. In
    /// the workspace's session, so it sees the workspace's own uncommitted rows; values as the grid reads them, LOBs whole if
    /// asked for. A key that finds no row returns nothing; one that finds several returns all of them.
    /// </summary>
    /// <param name="keyColumns">Indexes into the table's columns; null for ROWIDs (one text per key).</param>
    /// <param name="keys">Distinct keys, values in the order of <paramref name="keyColumns"/>, none NULL.</param>
    /// <param name="wholeLobs">LOB columns as whole values (a copy writes them), not as preview and length.</param>
    /// <param name="maxRows">
    /// Stops reading after this many rows of all statements together; null for all. A caller with a limit passes one more
    /// than it takes, to tell that there were more (WP-60: a customer with 50 000 orders is not read whole over the VPN).
    /// </param>
    Task<IReadOnlyList<RowData>> ReadByKeysAsync(
        TableDetails table,
        IReadOnlyList<int>? keyColumns,
        IReadOnlyList<IReadOnlyList<object>> keys,
        bool wholeLobs,
        int? maxRows,
        CancellationToken cancellationToken);

    /// <summary>
    /// What is read next is the state of now: in a locked session its snapshot begins anew, as with a new query in the grid. For what reads
    /// again by keys (the record diagram's F5 showed the old rows; deep review 3.84.0 relations, A8).
    /// </summary>
    Task RefreshSnapshotAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The rows of an audit table against the version before each (WP-63, <see cref="QueryBuilder.BuildAuditChanges"/>): one
    /// entry per row that has a base key, in statements of at most <see cref="QueryBuilder.MaxLookupKeys"/> rows. In the
    /// workspace's session like a lookup: it does not start a new read-only snapshot.
    /// </summary>
    /// <param name="rows">Rows of the audit table as the grid read them.</param>
    /// <param name="started">
    /// Runs when a statement gets the session – not while it waits behind another caller (review of R8: the highlighting's
    /// time limit counted the wait); null if nobody times it.
    /// </param>
    Task<IReadOnlyList<Audit.AuditRowChange>> ReadAuditChangesAsync(
        TableDetails table, Audit.AuditVersions versions, IReadOnlyList<RowData> rows, Action? started, CancellationToken cancellationToken);

    /// <summary>
    /// The database's current SCN with the database it belongs to, the start of a data diff (WP-44). <paramref name="exact"/>
    /// reads <c>V$DATABASE.CURRENT_SCN</c> (<see cref="QueryBuilder.ExactScnSql"/>, WP-78); otherwise mapped from the time
    /// without rights (<see cref="QueryBuilder.CurrentScnSql"/>), so it may lie a few seconds back.
    /// </summary>
    /// <exception cref="Connections.DatabaseException">
    /// <paramref name="exact"/> without SELECT on <c>V$DATABASE</c> (ORA-00942, ORA-01031).
    /// </exception>
    Task<DatabasePoint> CurrentPointAsync(bool exact, CancellationToken cancellationToken);

    /// <summary>
    /// The SCN of a time <paramref name="back"/> before now on the database's clock (WP-78, <see cref="QueryBuilder.ScnBackSql"/>),
    /// with the database it belongs to.
    /// </summary>
    /// <exception cref="Connections.DatabaseException">Too far back for Oracle to map the time to an SCN (ORA-08180).</exception>
    Task<DatabasePoint> PointBackAsync(TimeSpan back, CancellationToken cancellationToken);

    /// <summary>
    /// How far back the undo reaches about (WP-78, <see cref="QueryBuilder.UndoReachSql"/>); null without SELECT on
    /// <c>V$UNDOSTAT</c> or without a value. A hint, no promise.
    /// </summary>
    Task<TimeSpan?> UndoReachAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The same read path with every table read as it was at <paramref name="scn"/> (time travel and restoring rows, WP-78,
    /// ADR 0048): pages, counts, whole reads, LOBs, rows by key and lookups – each statement names its table
    /// <c>AS OF SCN</c>. Still only reads; on the same session. Not for diffs, audit versions or free queries.
    /// </summary>
    IDataAccess AsOf(long scn);

    /// <summary>
    /// The rows of a table's filter that differ between <paramref name="scn"/> and now (WP-44, <see cref="QueryBuilder.BuildDiff"/>),
    /// at most <see cref="DataDiff.ReadLimit"/> – compared in the database, only the differing rows come over the line. Reads the
    /// committed state: on a session of its own, never a workspace's (that one would see its own flushed changes). For a table
    /// keyed by ROWID also whether it allows row movement.
    /// </summary>
    /// <exception cref="QueryValidationException">A filter cannot be applied.</exception>
    /// <exception cref="Connections.DatabaseException">
    /// No right to read the table as of then (ORA-01031), the undo does not reach back (ORA-01555, ORA-08181), the table was
    /// changed by DDL since (ORA-01466) – <see cref="DataDiffErrors"/> explains them.
    /// </exception>
    Task<DiffRead> ReadDiffAsync(TableDetails table, IReadOnlyList<FilterCondition> filters, long scn, CancellationToken cancellationToken);

    /// <summary>
    /// The committed versions a row had since <paramref name="fromScn"/> (WP-124, <see cref="QueryBuilder.BuildRowVersions"/>), at most
    /// <see cref="RowHistory.MaxVersions"/>. Never the session's own uncommitted changes; <see cref="RowHistory.ReadAsync"/> chooses the start.
    /// In a locked session up to its snapshot, which <see cref="PointBackAsync"/> – asked for the start just before – began anew.
    /// </summary>
    /// <exception cref="Connections.DatabaseException">As <see cref="ReadDiffAsync"/>; <see cref="DataDiffErrors.ExplainHistory"/> explains them.</exception>
    Task<RowVersionsRead> ReadRowVersionsAsync(TableDetails table, RowKey.PrimaryKey key, long fromScn, CancellationToken cancellationToken);

    /// <summary>How long ago the table was last changed by DDL (<see cref="QueryBuilder.SinceDdlSql"/>); null if the dictionary does not show it.</summary>
    Task<TimeSpan?> SinceDdlAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>Rows fetched for the actual plan unless the whole result is wanted: one grid page.</summary>
    public const int ActualPlanPageSize = 500;

    /// <summary>Rows per block of <see cref="ReadAllAsync"/>: a grid block.</summary>
    public const int BlockSize = 500;
}

/// <summary>A result column of a free query; <see cref="Column"/> is derived from the driver's type, for formatting.</summary>
/// <param name="Origin">Where the driver says the column was read from; null for expressions (WP-48).</param>
public sealed record SqlColumn(string Name, ColumnInfo Column, SqlColumnOrigin? Origin = null);

/// <summary>
/// The origin of a result column as ODP.NET reports it (<c>BaseSchemaName</c>, <c>BaseTableName</c>, <c>BaseColumnName</c>).
/// The driver reads the statement on the client: the table is the name as written (a synonym, a view), the owner only if
/// written, and a quoted alias (EF Core's <c>"a"</c>) comes back as the alias. A hint for <see cref="Query.SqlResultOrigins"/>,
/// never a fact (protocol of WP-48).
/// </summary>
/// <param name="Table">Table, view, synonym or alias as written; null if the driver names none (<c>WITH</c>, <c>USING</c>).</param>
/// <param name="Column">The column's dictionary name (<c>KUNDE_ID</c> behind <c>KUNDE_ID AS ID</c>).</param>
public sealed record SqlColumnOrigin(string? Owner, string? Table, string Column);

/// <param name="Rows">Values in <paramref name="Columns"/> order (LOBs whole, <see cref="BigNumber"/> beyond 28 digits).</param>
/// <param name="DataAsOf">Start of the read-only snapshot (locked workspaces); null otherwise.</param>
public sealed record SqlPage(
    IReadOnlyList<SqlColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, bool IsLastPage, TimeSpan Elapsed, DateTimeOffset? DataAsOf = null);

/// <summary>A row found by <see cref="IRowLookup.LookupAsync"/>: its key and the display columns' values in their order, as read (like grid values).</summary>
public sealed record LookupRow(object Key, IReadOnlyList<object?> Values);

/// <summary>Result of <see cref="IDataAccess.ReadLobAsync"/>; <see cref="Found"/> is false if the row is gone.</summary>
public sealed record LobRead(bool Found, object? Value);

/// <summary>
/// An SCN with the database it belongs to (WP-78): <c>DB_NAME/CON_NAME/CON_DBID</c>. A start point or time travel tab of another
/// database – a profile switched to another one, a test database set up anew under the same name – is dropped.
/// </summary>
public sealed record DatabasePoint(long Scn, string Database)
{
    /// <summary>
    /// The time asked for on the database's clock (<see cref="IDataAccess.PointBackAsync"/>); null for the point of now. What is told beside
    /// times of the database is told on its clock, too: that of the PC may be minutes off (review of WP-124, 1).
    /// </summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>Sizes of whole LOB values FerretSharp handles (characters for CLOB, bytes for BLOB).</summary>
public static class LobLimits
{
    /// <summary>Edited as text in the dialog up to this length (the user's decision); larger only via file.</summary>
    public const long MaxEditLength = 10 * 1024 * 1024;

    /// <summary>Loaded at all (to save to a file or compare) up to this length.</summary>
    public const long MaxLoadLength = 100 * 1024 * 1024;
}
