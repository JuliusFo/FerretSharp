using System.Text.Json.Serialization;

namespace FerretSharp.Core.Schema;

public enum TableKind
{
    Table,
    View,
    MaterializedView,
}

public static class TableKinds
{
    /// <summary>
    /// <c>TABLE</c>, <c>VIEW</c> or <c>MATERIALIZED VIEW</c>: the <c>ALL_OBJECTS.OBJECT_TYPE</c> and the DDL keyword
    /// (review 3.70.0, B7: the switch stood five times).
    /// </summary>
    public static string ObjectType(this TableKind kind) => kind switch
    {
        TableKind.View => "VIEW",
        TableKind.MaterializedView => "MATERIALIZED VIEW",
        _ => "TABLE",
    };
}

/// <summary>Exact (case-sensitive) owner and object name as stored in the data dictionary.</summary>
public sealed record TableRef(string Owner, string Name)
{
    public override string ToString() => $"{Owner}.{Name}";
}

/// <summary>A name a query can read from (<see cref="ISchemaReader.GetExistingAsync"/>).</summary>
/// <param name="Target">What a synonym leads to; null for a table or view itself and for a synonym over a database link.</param>
public sealed record ExistingName(TableRef Name, TableRef? Target);

/// <summary>A private (owner = the browsed schema) or public synonym through which an object is reached.</summary>
public sealed record SynonymInfo(string Owner, string Name)
{
    public const string PublicOwner = "PUBLIC";

    public bool IsPublic => Owner == PublicOwner;
}

/// <summary>
/// Loaded for every object of the schema on connect. <see cref="Owner"/>/<see cref="Name"/> always denote the real
/// object; objects of other schemas reached through a synonym carry it in <see cref="Synonym"/>.
/// </summary>
public sealed record TableSummary(string Owner, string Name, TableKind Kind, SynonymInfo? Synonym = null)
{
    public TableRef Ref => new(Owner, Name);

    /// <summary>The name users know the object by: the synonym if there is one.</summary>
    public string DisplayName => Synonym?.Name ?? Name;

    /// <summary>
    /// <c>ALL_OBJECTS.STATUS = 'INVALID'</c> (views and materialized views): needs recompiling. Oracle tries that on the
    /// next use of a view; a view whose table lost a column then fails. An invalid materialized view still answers.
    /// </summary>
    public bool IsInvalid { get; init; }
}

/// <summary>A listed table or view with its columns in schema order, for the column search of the quick open box (WP-88).</summary>
public sealed record TableColumns(TableSummary Table, IReadOnlyList<ColumnInfo> Columns);

/// <summary>What the column search of the quick open box searches.</summary>
/// <param name="NotRead">Other schemas whose columns could not be read; their tables are not among <paramref name="Tables"/>.</param>
public sealed record SearchColumns(IReadOnlyList<TableColumns> Tables, IReadOnlyList<string> NotRead);

/// <param name="DataType">Oracle type name as in <c>ALL_TAB_COLUMNS.DATA_TYPE</c>, e.g. <c>VARCHAR2</c> or <c>TIMESTAMP(6)</c>.</param>
/// <param name="Length">Character length for character types (CHAR semantics) or byte length for RAW.</param>
/// <param name="CharSemantics">True if the length is in characters (<c>VARCHAR2(50 CHAR)</c>).</param>
/// <param name="Comment">Column comment (<c>ALL_COL_COMMENTS</c>).</param>
/// <param name="IsVirtual">Virtual column: computed from <see cref="Default"/>, which then holds the expression.</param>
/// <param name="DefaultOnNull"><c>DEFAULT ON NULL</c>: the default also replaces an explicit NULL.</param>
/// <param name="IdentityAlways">
/// An identity column <c>GENERATED ALWAYS</c>: Oracle refuses any value for it (ORA-32795), a copy cannot keep its key (WP-42).
/// </param>
/// <param name="IsInvisible">
/// <c>INVISIBLE</c> (WP-119): <c>SELECT *</c> and an INSERT without column list leave the column out, named it works like any
/// other. Every reader of a column list gets it; who does not want to show it asks <see cref="TableDetails.ShownByDefault"/>.
/// </param>
/// <param name="DefaultNotRead">
/// The column has a default, but <see cref="Default"/> does not hold its text: the read of a whole schema leaves the LONG out
/// (<see cref="ISchemaReader.GetColumnsAsync"/>).
/// </param>
public sealed record ColumnInfo(
    string Name,
    string DataType,
    int? Length,
    bool CharSemantics,
    int? Precision,
    int? Scale,
    bool Nullable,
    bool IsIdentity,
    string? Default,
    int Position,
    string? Comment = null,
    bool IsVirtual = false,
    bool DefaultOnNull = false,
    bool IdentityAlways = false,
    bool IsInvisible = false,
    bool DefaultNotRead = false)
{
    /// <summary>The type as shown to the user, e.g. <c>VARCHAR2(50 CHAR)</c>, <c>NUMBER(12,2)</c>, <c>DATE</c> (<see cref="OracleTypes.DisplayType"/>).</summary>
    [JsonIgnore]
    public string DisplayType => OracleTypes.DisplayType(this);

    /// <summary>
    /// An INSERT has to give a value: NOT NULL, and nothing fills the column by itself. A default taken away with
    /// <c>DEFAULT NULL</c> stays in the dictionary as the text <c>null</c> and fills nothing.
    /// </summary>
    [JsonIgnore]
    public bool NeedsValue => !Nullable && !IsIdentity && !IsVirtual && !DefaultOnNull && !DefaultNotRead
        && (string.IsNullOrWhiteSpace(Default) || Default.Trim().Equals("NULL", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// An application can do without knowing the column (WP-119, decision of the user): it is invisible and an insert does not
    /// need it. The C# model does not miss a property for it, and none is suggested.
    /// </summary>
    [JsonIgnore]
    public bool CanStayUnknown => IsInvisible && !NeedsValue;
}

/// <summary>Lazily loaded per table.</summary>
/// <param name="Columns">
/// All columns the user made: of a table the visible ones in column order, then the <c>INVISIBLE</c> ones (WP-119); of a view
/// in the order of its query, invisible ones in their place.
/// </param>
/// <param name="Definition">SELECT behind a view or materialized view; null for tables.</param>
/// <param name="DefinitionTruncated">The definition is longer than what could be fetched.</param>
public sealed record TableDetails(
    TableSummary Table,
    IReadOnlyList<ColumnInfo> Columns,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<IReadOnlyList<string>> UniqueKeys,
    bool IsIndexOrganized,
    string? Definition = null,
    bool DefinitionTruncated = false)
{
    /// <summary>
    /// The primary key is enabled and validated, so its values are unique. A disabled key (or <c>ENABLE NOVALIDATE</c>)
    /// may hold duplicates: a table then addresses its rows by ROWID (review 3.31.0, A2). Constraints of views are never
    /// enforced; a (read-only) view keeps its declared key as its row identity.
    /// </summary>
    public bool PrimaryKeyEnforced { get; init; } = true;

    /// <summary>
    /// The unique keys Oracle checks for every row written; a disabled one refuses nothing (deep review 3.83.0 copy-export-restore, A44).
    /// All of <see cref="UniqueKeys"/> unless said otherwise.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> EnabledUniqueKeys { get => field ?? UniqueKeys; init; }

    /// <summary>
    /// Whether a column is shown without being asked for (WP-119, decision of the user): every visible one, an invisible one
    /// only if the row makes no sense without it – it is part of the primary key, or a new row needs a value in it.
    /// </summary>
    public bool ShownByDefault(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return !column.IsInvisible || PrimaryKey.Contains(column.Name, StringComparer.Ordinal) || (Table.Kind == TableKind.Table && column.NeedsValue);
    }

    /// <summary>The columns a tab shows, as indexes into <see cref="Columns"/> in their order: those of <see cref="ShownByDefault"/>, or all.</summary>
    /// <param name="invisible">The user asked for the invisible ones too.</param>
    public IReadOnlyList<int> ShownColumns(bool invisible) =>
        [.. Enumerable.Range(0, Columns.Count).Where(i => invisible || ShownByDefault(Columns[i]))];

    /// <summary>The position of a column by its exact dictionary name in <see cref="Columns"/>; -1 if the table has none.</summary>
    public int IndexOf(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (Columns[i].Name == column)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>Where a relationship comes from.</summary>
public enum FkSource
{
    /// <summary>A foreign key constraint in the database.</summary>
    Declared,

    /// <summary>
    /// Worked out from names, no constraint and nothing the user keeps: an audit table's base row (WP-63,
    /// <see cref="ForeignKeyInfo.Audit"/>) or an inferred relationship (WP-87, <see cref="ForeignKeyInfo.IsInferred"/>).
    /// </summary>
    Convention,

    /// <summary>A relationship of the linked project's EF Core model without a constraint in the database (WP-12).</summary>
    ClrModel,
}

/// <summary>How an audit table got a relationship (WP-63, <see cref="SchemaCache.OutgoingOf"/>).</summary>
public enum AuditRelation
{
    /// <summary>One of its base table's: the audit table holds copies of the base table's columns.</summary>
    Copied,

    /// <summary>To its base row: the base table's primary key, the same columns in both tables.</summary>
    BaseRow,
}

/// <summary>A (possibly composite) relationship; columns are listed in matching order.</summary>
public sealed record ForeignKeyInfo(
    string Name,
    TableRef From,
    IReadOnlyList<string> FromColumns,
    TableRef To,
    IReadOnlyList<string> ToColumns,
    FkSource Source)
{
    /// <summary>
    /// Set on the relationships an audit table gets from its base table (WP-63): they exist for reading – no constraint, no
    /// index advice, no code –, and only from the audit table, never into it.
    /// </summary>
    public AuditRelation? Audit { get; init; }

    /// <summary>
    /// Inferred from a column name (WP-87, ADR 0068): the column is named like the single-column primary key of exactly one
    /// other table, and neither a constraint nor the C# model relates it. Navigable like any relationship, ranked last, and
    /// never a way for a script's <c>@target</c> (scripts write; a guess must not decide which rows they hit).
    /// </summary>
    /// <remarks>An audit table's copy of an inferred relationship (<see cref="AuditRelation.Copied"/>) is one too; only its base row is not.</remarks>
    [JsonIgnore]
    public bool IsInferred => Source == FkSource.Convention && Audit != AuditRelation.BaseRow;

    /// <summary>
    /// A declared constraint that is ENABLED and VALIDATED: every row with values in <see cref="FromColumns"/> has its parent
    /// (WP-69, an INNER JOIN loses no row). False for every other source – they guarantee nothing.
    /// </summary>
    public bool Enforced { get; init; }
}

/// <summary>The primary key of a table (enabled or not): its columns in key order.</summary>
public sealed record PrimaryKeyInfo(TableRef Table, IReadOnlyList<string> Columns);

/// <summary>
/// A column of an object of the schema whose name is also the name of a single-column primary key there (WP-87): what
/// relationships are inferred from (<see cref="InferredRelations"/>). The key columns themselves are among them.
/// </summary>
public sealed record KeyNamedColumn(TableRef Table, string Column);

public interface ISchemaReader
{
    /// <summary>Tables, views and materialized views of <paramref name="owner"/>, sorted by name.</summary>
    Task<IReadOnlyList<TableSummary>> GetTablesAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Tables, views, materialized views and PL/SQL units (packages, procedures, functions) of other (non-Oracle)
    /// schemas that <paramref name="owner"/> reaches through its private synonyms or public synonyms, limited to
    /// objects the session may access. No DB-link synonyms.
    /// </summary>
    Task<SynonymTargets> GetSynonymTargetsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>Packages, procedures, functions and triggers of <paramref name="owner"/>, sorted by name (WP-28).</summary>
    Task<IReadOnlyList<PlSqlObjectSummary>> GetPlSqlObjectsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Every table, index, view, materialized view and PL/SQL unit of <paramref name="owner"/> the session may see, with its status and the time of
    /// its last DDL (WP-120): one round trip that tells whether the structure has to be read again (<see cref="ObjectStamps"/>).
    /// </summary>
    Task<IReadOnlyList<ObjectStamp>> GetObjectStampsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>Status and dates of a PL/SQL unit (both parts of a package), its AUTHID or, for a trigger, event and table.</summary>
    Task<PlSqlObjectInfo> GetPlSqlInfoAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken);

    /// <summary>
    /// Source of one part from <c>ALL_SOURCE</c>, one entry per line. Empty if the part does not exist or the session may
    /// not see it (another schema's package body needs the DEBUG privilege on it).
    /// </summary>
    Task<PlSqlSource> GetSourceAsync(PlSqlObjectSummary unit, PlSqlPart part, CancellationToken cancellationToken);

    /// <summary>The procedures and functions of a unit with their parameters (<c>ALL_ARGUMENTS</c>), overloads separately; empty for a trigger.</summary>
    Task<IReadOnlyList<PlSqlSubprogram>> GetSubprogramsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken);

    /// <summary>
    /// The columns of its table a trigger references (ALL_TRIGGER_COLS: :new/:old in the body, UPDATE OF; not those of
    /// the WHEN clause), distinct, in dictionary form, ordered by name; empty if it references none, there is no such
    /// trigger or it is not VALID (an invalid trigger's entries can name the wrong columns).
    /// </summary>
    Task<IReadOnlyList<string>> GetTriggerColumnsAsync(string owner, string trigger, CancellationToken cancellationToken);

    /// <summary>
    /// The enabled triggers on the table's DML (<c>ALL_TRIGGERS</c>), owner and name of each, by name (WP-42: they fire on a
    /// copy into the table). Empty if there are none or the session may not see them.
    /// </summary>
    Task<IReadOnlyList<TableRef>> GetTableTriggersAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>Compile errors and warnings of both parts (<c>ALL_ERRORS</c>), specification first.</summary>
    Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken);

    /// <summary>Dependencies of a PL/SQL unit in both directions, limited to objects the session may see.</summary>
    Task<ObjectDependencies> GetDependenciesAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken);

    /// <summary>
    /// Lines of the schema's PL/SQL source containing <paramref name="text"/> (ignoring case), at most
    /// <paramref name="limit"/>, by object and line. Scans all source of the schema.
    /// </summary>
    Task<IReadOnlyList<SourceHit>> SearchSourceAsync(string owner, string text, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// All declared foreign keys whose referencing table belongs to one of <paramref name="owners"/> – the schemas in one
    /// round trip (review 3.44.0, A17: one each, one after the other, over the VPN).
    /// </summary>
    Task<IReadOnlyList<ForeignKeyInfo>> GetForeignKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken);

    /// <summary>The primary keys of all tables of <paramref name="owners"/> (base tables of FK jumps), in one round trip.</summary>
    Task<IReadOnlyList<PrimaryKeyInfo>> GetPrimaryKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken);

    /// <summary>
    /// The visible columns of the objects of <paramref name="owner"/> named like a single-column primary key of a table of
    /// <paramref name="owner"/> (WP-87), in one round trip; by table and column.
    /// </summary>
    Task<IReadOnlyList<KeyNamedColumn>> GetKeyNamedColumnsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// The sequences of <paramref name="owner"/>, its number columns that are a key on their own and the triggers that fill one from a sequence
    /// (WP-43, <see cref="Quality.KeySequences"/>). Three round trips; without sequences one.
    /// </summary>
    Task<Quality.SequenceFacts> GetSequencesAsync(string owner, CancellationToken cancellationToken);

    /// <summary>Only the sequences of <paramref name="owner"/> with their numbers, in one round trip: a second look at them.</summary>
    Task<IReadOnlyList<Quality.SequenceInfo>> GetSequenceNumbersAsync(string owner, CancellationToken cancellationToken);

    Task<TableDetails> GetDetailsAsync(TableSummary table, CancellationToken cancellationToken);

    /// <summary>Status, dates, comment and statistics of one object.</summary>
    Task<ObjectInfo> GetObjectInfoAsync(TableSummary table, CancellationToken cancellationToken);

    /// <summary>All constraints of the object, primary key first.</summary>
    Task<IReadOnlyList<ConstraintInfo>> GetConstraintsAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>Indexes on the table (without LOB indexes), by name.</summary>
    Task<IReadOnlyList<IndexInfo>> GetIndexesAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>
    /// The optimizer statistics of the table's columns (<c>ALL_TAB_COL_STATISTICS</c>, WP-92), one round trip; empty for a
    /// view or a table never analyzed.
    /// </summary>
    Task<IReadOnlyList<ColumnStatistics>> GetColumnStatisticsAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>
    /// Names a constraint or index of <paramref name="table"/> cannot take because another object of its owner has them – Oracle
    /// wants them unique in the schema (ORA-02264, ORA-00955; review 3.54.0, A14). One round trip.
    /// </summary>
    Task<SchemaNames> GetNamesElsewhereAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>
    /// The tablespaces to create <paramref name="table"/> and its indexes in (WP-67): those to choose from, the owner's
    /// default and quotas (own schema only), where the table's and the owner's indexes and tables lie. One round trip; a new
    /// table has no indexes yet.
    /// </summary>
    Task<Tablespaces> GetTablespacesAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>Dependencies in both directions, limited to objects the session may see.</summary>
    Task<ObjectDependencies> GetDependenciesAsync(TableSummary table, CancellationToken cancellationToken);

    /// <summary>
    /// The private and public synonyms on an object (table, view, PL/SQL unit; WP-68), private ones first, without those over
    /// a database link. Only those the session may see.
    /// </summary>
    Task<IReadOnlyList<SynonymInfo>> GetSynonymsAsync(TableRef target, CancellationToken cancellationToken);

    /// <summary>
    /// The private synonyms of <paramref name="owner"/> with their targets and whether those are there (WP-68), by name. For
    /// another schema than the login user's, Oracle shows only those whose target the session may access.
    /// </summary>
    Task<IReadOnlyList<SchemaSynonym>> GetSchemaSynonymsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// The type of the object that already has <paramref name="name"/> where a synonym of <paramref name="owner"/> would go
    /// (<c>PUBLIC</c> for a public one) – tables, views, sequences, PL/SQL, types and synonyms share that namespace
    /// (ORA-00955); null if the name is free as far as the session can see.
    /// </summary>
    Task<string?> GetNameTakenAsync(string owner, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Which of these names a table, view or synonym has that the session can use, listed by <see cref="GetTablesAsync"/> and
    /// <see cref="GetSynonymTargetsAsync"/> or not. A public synonym comes with the owner <see cref="SynonymInfo.PublicOwner"/>, whatever
    /// owner was asked for.
    /// </summary>
    Task<IReadOnlyList<ExistingName>> GetExistingAsync(IReadOnlyCollection<TableRef> names, CancellationToken cancellationToken);

    /// <summary>
    /// The object privileges on a table, view, sequence or PL/SQL unit (WP-71), the column grants of one privilege as one
    /// entry. On another schema's object only those the session takes part in (grantor, grantee, enabled role, PUBLIC).
    /// </summary>
    Task<IReadOnlyList<ObjectGrant>> GetGrantsAsync(TableRef target, CancellationToken cancellationToken);

    /// <summary>
    /// Every object of <paramref name="owner"/> a privilege can be granted on (tables, views, materialized views,
    /// sequences, packages, procedures, functions) with its privileges as in <see cref="GetGrantsAsync"/>, by name.
    /// </summary>
    Task<IReadOnlyList<SchemaObjectGrants>> GetSchemaGrantsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>The users of the database by name (WP-71: whom a privilege can go to); roles are not among them.</summary>
    Task<IReadOnlyList<string>> GetUserNamesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// DDL from <c>DBMS_METADATA.GET_DDL</c>. Other schemas need <c>SELECT_CATALOG_ROLE</c>; without it Oracle
    /// answers ORA-31603 (object not found).
    /// </summary>
    Task<string> GetDdlAsync(TableSummary table, CancellationToken cancellationToken);

    /// <summary>
    /// Sessions (other than this one) holding locks on the table – for the lock conflict dialog. Null if the user
    /// may not read <c>V$LOCKED_OBJECT</c>/<c>V$SESSION</c> (needs <c>SELECT_CATALOG_ROLE</c> or grants).
    /// </summary>
    Task<IReadOnlyList<Data.LockHolder>?> GetLockHoldersAsync(TableRef table, CancellationToken cancellationToken);

    /// <summary>
    /// What the session with this tag is doing (WP-52, ADR 0027): the lock it waits for and its latest long operation, from
    /// <c>V$SESSION</c>/<c>V$SESSION_LONGOPS</c>. <see cref="Data.SessionActivity.None"/> if there is nothing to say or the
    /// session is not visible; null if the user may not read the V$ views.
    /// </summary>
    Task<Data.SessionActivity?> GetSessionActivityAsync(string sessionTag, CancellationToken cancellationToken);

    /// <summary>
    /// The columns of every table, view and materialized view of a schema in one query (C# model comparison, where one
    /// query per table costs minutes over a slow network). Table name → columns in column order, without
    /// <see cref="ColumnInfo.Comment"/> and the text of <see cref="ColumnInfo.Default"/> (<see cref="ColumnInfo.DefaultNotRead"/> says there is one).
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>> GetColumnsAsync(string owner, CancellationToken cancellationToken);

    /// <summary>
    /// The structure of a whole schema for the schema comparison (WP-20): tables, views and materialized views with
    /// columns, constraints and indexes, in a few queries for the whole schema (not one per table: slow over a VPN).
    /// </summary>
    /// <param name="progress">The step being read ('Spalten', 'Constraints' …); may be called on any thread.</param>
    Task<Compare.SchemaSnapshot> ReadSnapshotAsync(string owner, IProgress<string>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// The optimizer's estimated plan of a query (ADR 0012), without running it and without bind values. On the
    /// explorer session, which has no transaction: Oracle refuses EXPLAIN PLAN in a read-only one.
    /// </summary>
    Task<Query.ExecutionPlan> ExplainAsync(Query.QuerySpec query, CancellationToken cancellationToken);

    /// <summary>
    /// What the shared pool knows about a statement another program ran (WP-33): <c>V$SQL</c> figures and the plan of the
    /// child used last, found by the SQL_ID of the exact text; null if the statement is not (or no longer) there. On the
    /// explorer session; nothing is run.
    /// </summary>
    /// <exception cref="Query.PlanUnavailableException">No read access to the V$ views.</exception>
    Task<Query.CursorInfo?> GetCursorAsync(string sql, CancellationToken cancellationToken);

    /// <summary>
    /// The same for a statement known by its SQL_ID (the server load, WP-75): its whole text from <c>V$SQLSTATS</c>, then
    /// figures and plan; null if it left the shared pool.
    /// </summary>
    /// <exception cref="Query.PlanUnavailableException">No read access to the V$ views.</exception>
    Task<Query.CursorInfo?> GetCursorByIdAsync(string sqlId, CancellationToken cancellationToken);
}
