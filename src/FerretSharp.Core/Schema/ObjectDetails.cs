using System.Text.RegularExpressions;

namespace FerretSharp.Core.Schema;

/// <summary>Overview of an object (header above the detail views). Loaded on demand.</summary>
/// <param name="Status"><c>ALL_OBJECTS.STATUS</c>: VALID, INVALID or N/A.</param>
/// <param name="NumRows">Row count of the last statistics gathering (<c>ALL_TABLES.NUM_ROWS</c>); null for views or without statistics.</param>
public sealed record ObjectInfo(
    string Status,
    DateTime? Created,
    DateTime? LastDdl,
    string? Comment,
    long? NumRows,
    DateTime? LastAnalyzed,
    string? Tablespace,
    bool Partitioned,
    bool Temporary)
{
    public bool IsInvalid => Status == "INVALID";
}

public enum ConstraintType
{
    PrimaryKey,
    Unique,
    ForeignKey,
    Check,

    /// <summary><c>WITH CHECK OPTION</c> of a view.</summary>
    ViewCheckOption,

    /// <summary><c>WITH READ ONLY</c> of a view.</summary>
    ViewReadOnly,
    Other,
}

/// <summary>How a kind of constraint is named – one rule for the designer, the constraints view and the plan (review 3.54.0, B5).</summary>
public static class ConstraintTypes
{
    /// <summary>As in DDL (<c>PRIMARY KEY</c>, <c>CHECK OPTION</c> …); null for <see cref="ConstraintType.Other"/>.</summary>
    public static string? Keyword(ConstraintType type) => type switch
    {
        ConstraintType.PrimaryKey => "PRIMARY KEY",
        ConstraintType.Unique => "UNIQUE",
        ConstraintType.ForeignKey => "FOREIGN KEY",
        ConstraintType.Check => "CHECK",
        ConstraintType.ViewCheckOption => "CHECK OPTION",
        ConstraintType.ViewReadOnly => "READ ONLY",
        _ => null,
    };

    /// <summary>The badge of a key (<c>PK</c>, <c>UK</c>, <c>FK</c>); <c>CHECK</c> for the rest.</summary>
    public static string Short(ConstraintType type) => type switch
    {
        ConstraintType.PrimaryKey => "PK",
        ConstraintType.Unique => "UK",
        ConstraintType.ForeignKey => "FK",
        _ => "CHECK",
    };
}

/// <param name="Columns">Constrained columns in key order; empty for most check constraints on several columns.</param>
/// <param name="Condition">Check condition (<c>SEARCH_CONDITION</c>); null for other types.</param>
/// <param name="References">Referenced table of a foreign key.</param>
/// <param name="DeleteRule">CASCADE, SET NULL or NO ACTION for foreign keys.</param>
/// <param name="GeneratedName">Oracle named it (<c>SYS_C…</c>).</param>
public sealed record ConstraintInfo(
    string Name,
    ConstraintType Type,
    IReadOnlyList<string> Columns,
    string? Condition,
    TableRef? References,
    IReadOnlyList<string> ReferencedColumns,
    string? DeleteRule,
    bool Enabled,
    bool Validated,
    bool Deferrable,
    bool InitiallyDeferred,
    bool GeneratedName)
{
    private static readonly Regex NotNullCondition = new("""\A\s*"([^"]+)"\s+IS\s+NOT\s+NULL\s*\z""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The check Oracle creates for a <c>NOT NULL</c> column; shown with the columns, not as a constraint.</summary>
    public bool IsColumnNotNull => Type == ConstraintType.Check && GeneratedName && Condition is { } c && NotNullCondition.IsMatch(c);

    /// <summary>The column a check keeps NOT NULL, also one the user named (<c>CONSTRAINT NN_X NOT NULL</c>); null for any other constraint.</summary>
    public string? NotNullColumn => Type == ConstraintType.Check && Condition is { } c && NotNullCondition.Match(c) is { Success: true } match ? match.Groups[1].Value : null;

    /// <summary>A foreign key whose referenced table or columns the reader may not see: where it points to is not known.</summary>
    public bool IsUnresolved => Type == ConstraintType.ForeignKey && (References is null || ReferencedColumns.Count == 0);

    /// <summary>A foreign key's <c>ON DELETE</c> rule (<c>CASCADE</c>, <c>SET NULL</c>); null for none.</summary>
    public string? OnDelete => RuleOf(DeleteRule);

    /// <summary>A delete rule as the dictionary or a draft has it: <c>NO ACTION</c> and an empty one are none (null).</summary>
    public static string? RuleOf(string? rule) => string.IsNullOrEmpty(rule) || rule == "NO ACTION" ? null : rule;
}

/// <param name="Name">Column name, or the expression of a function-based index.</param>
/// <param name="IsExpression">True for a function-based column (not a plain column).</param>
public sealed record IndexColumn(string Name, bool IsExpression, bool Descending);

/// <param name="IndexType">e.g. NORMAL, BITMAP, FUNCTION-BASED NORMAL, IOT - TOP.</param>
/// <param name="Status">VALID or UNUSABLE; N/A for partitioned indexes (status per partition).</param>
public sealed record IndexInfo(
    string Owner,
    string Name,
    string IndexType,
    bool Unique,
    string Status,
    IReadOnlyList<IndexColumn> Columns,
    string? Tablespace,
    bool Partitioned,
    bool Visible)
{
    public bool IsUnusable => Status == "UNUSABLE";

    /// <summary>
    /// Oracle named it: <c>SYS_C…</c> for the index of a key, <c>SYS_AI_…</c> from automatic indexing and the like. Such
    /// indexes are matched by content and their names are never copied (schema comparison and DDL proposal alike).
    /// </summary>
    public bool GeneratedName => IsGenerated(Name);

    public static bool IsGenerated(string name) => name.StartsWith("SYS_", StringComparison.Ordinal);
}

/// <summary>
/// The optimizer statistics of one column (<c>ALL_TAB_COL_STATISTICS</c>, WP-92: the column inspector) as of the last
/// analysis – estimates, possibly old; null where Oracle has none.
/// </summary>
/// <param name="Histogram">NONE, FREQUENCY, HEIGHT BALANCED, TOP-FREQUENCY or HYBRID.</param>
public sealed record ColumnStatistics(string Column, long? Distinct, long? Nulls, DateTime? LastAnalyzed, string? Histogram);

/// <summary>An index with a column in it (WP-92): its 1-based place among the index's columns.</summary>
public sealed record IndexPosition(IndexInfo Index, int Position)
{
    /// <summary>The column leads the index and Oracle may use it to find rows by the column (<see cref="IndexAdvice.HasIndexFor"/>).</summary>
    public bool Leads => Position == 1 && Index.Visible && !Index.IsUnusable;
}

/// <param name="Type"><c>ALL_OBJECTS.OBJECT_TYPE</c>, e.g. TABLE, VIEW, PACKAGE BODY, SYNONYM.</param>
/// <param name="Status">VALID or INVALID; null if the object is not visible to the session.</param>
public sealed record DependencyInfo(string Owner, string Name, string Type, string? Status)
{
    public bool IsInvalid => Status == "INVALID";

    /// <summary>The database link the object is reached over; null for one of this database. It is not among the objects of the schema.</summary>
    public string? Link { get; init; }
}

/// <param name="Uses">Objects this one depends on (e.g. the tables of a view).</param>
/// <param name="UsedBy">Objects that depend on this one (views, packages, triggers, synonyms …).</param>
public sealed record ObjectDependencies(IReadOnlyList<DependencyInfo> Uses, IReadOnlyList<DependencyInfo> UsedBy);

public static class IndexAdvice
{
    /// <summary>
    /// Foreign keys without an index starting with their columns (in any order, ascending: <see cref="Backs"/>). Oracle then
    /// locks the whole child table when a parent row is deleted or its key updated, and every such check scans the child table.
    /// </summary>
    public static IReadOnlyList<ForeignKeyInfo> UnindexedForeignKeys(IEnumerable<ForeignKeyInfo> foreignKeys, IReadOnlyList<IndexInfo> indexes) =>
        foreignKeys.Where(fk => !indexes.Any(index => Backs(index, fk.FromColumns))).ToList();

    /// <summary>
    /// An index Oracle can use to find rows by the column: one that starts with it, visible and usable. Code that filters by
    /// a column without one (WP-40) may read the whole table; whether it does, only the plan tells.
    /// </summary>
    public static bool HasIndexFor(string column, IReadOnlyList<IndexInfo> indexes) =>
        indexes.Any(index => index.Visible && !index.IsUnusable && Covers(index, [column]));

    /// <summary>
    /// The indexes with <paramref name="column"/> as a plain column (not inside an expression), where it stands in each –
    /// those it leads first, then by place and name (WP-92, column inspector).
    /// </summary>
    public static IReadOnlyList<IndexPosition> PositionsOf(string column, IReadOnlyList<IndexInfo> indexes) =>
        indexes
            .Select(index => new IndexPosition(index, index.Columns.ToList().FindIndex(c => !c.IsExpression && c.Name == column) + 1))
            .Where(p => p.Position > 0)
            .OrderBy(p => p.Leads ? 0 : 1)
            .ThenBy(p => p.Position)
            .ThenBy(p => p.Index.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The index starts with <paramref name="columns"/> (in any order), so lookups by them can use it.</summary>
    public static bool Covers(IndexInfo index, IReadOnlyList<string> columns)
    {
        if (index.Columns.Count < columns.Count)
        {
            return false;
        }

        var leading = index.Columns.Take(columns.Count).ToList();
        return leading.All(c => !c.IsExpression) && leading.Select(c => c.Name).ToHashSet(StringComparer.Ordinal).SetEquals(columns);
    }

    /// <summary>
    /// The index <see cref="Covers"/> the columns with plain ascending ones – only such an index spares a foreign key the lock
    /// on the whole child table, and only such an index enforces a new primary or unique key. A descending column is a
    /// function-based one to Oracle: measured against Oracle 23 (WP-67), deleting a parent row still waits for the child
    /// table with <c>(FK DESC)</c>, and a new key creates an index of its own next to it.
    /// </summary>
    public static bool Backs(IndexInfo index, IReadOnlyList<string> columns) =>
        Covers(index, columns) && index.Columns.Take(columns.Count).All(c => !c.Descending);

    /// <summary>
    /// Oracle takes the index for a new primary or unique key on <paramref name="columns"/> instead of creating one: it
    /// <see cref="Backs"/> them, is no bitmap index, and a unique one has no further columns (measured against Oracle 23,
    /// WP-67 review: next to UNIQUE (A, B) a key on (A) gets an index of its own, as next to a bitmap index on (A, B)).
    /// </summary>
    public static bool BacksKey(IndexInfo index, IReadOnlyList<string> columns) =>
        Backs(index, columns) && !index.IndexType.Contains("BITMAP", StringComparison.Ordinal) && (!index.Unique || index.Columns.Count == columns.Count);
}

/// <summary>Names a table's new or renamed constraints and indexes cannot take (<see cref="ISchemaReader.GetNamesElsewhereAsync"/>).</summary>
/// <param name="Constraints">Constraints of the owner's other tables (named by a user).</param>
/// <param name="Indexes">
/// The owner's indexes of other tables: indexes have a namespace of their own (a table and an index may share a name), and
/// so does the index a new primary or unique key creates (review of R8).
/// </param>
public sealed record SchemaNames(IReadOnlySet<string> Constraints, IReadOnlySet<string> Indexes)
{
    public static readonly SchemaNames None = new(new HashSet<string>(), new HashSet<string>());
}