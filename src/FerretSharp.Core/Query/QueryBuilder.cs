using System.Text;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>How a column appears in the select list.</summary>
public enum Projection
{
    /// <summary>The column itself.</summary>
    Value,

    /// <summary>Two result columns: first characters and total length (CLOB/NCLOB).</summary>
    ClobPreview,

    /// <summary>Length only (BLOB).</summary>
    BlobLength,

    /// <summary>0 for NULL, 1 otherwise (LONG, XMLTYPE, object types …).</summary>
    NullMarker,
}

public enum RowKeyKind
{
    PrimaryKey,
    RowId,
    None,
}

public sealed record ResultColumn(ColumnInfo Column, Projection Projection);

public sealed record QuerySpec(string Sql, IReadOnlyList<QueryParameter> Parameters)
{
    /// <summary>
    /// A scan that takes minutes, in a snapshot of its own: too old at its end (ORA-01555), it is told and not run again – that took up to
    /// four times as long on Prod with the same end (deep review 3.86.0 connection-sessions, A16).
    /// </summary>
    public bool LongScan { get; init; }
}

/// <param name="HasRowId">The first result column is the ROWID (tables and materialized views).</param>
public sealed record SelectQuery(
    string Sql,
    IReadOnlyList<QueryParameter> Parameters,
    IReadOnlyList<ResultColumn> Columns,
    RowKeyKind RowKey,
    bool HasRowId);

/// <summary>Invalid filters or sorts; <see cref="Errors"/> maps the filter index (or -1 for sorting) to a message.</summary>
public sealed class QueryValidationException(IReadOnlyDictionary<int, string> errors)
    : Connections.RefusedException(string.Join(" ", errors.Values))
{
    public IReadOnlyDictionary<int, string> Errors { get; } = errors;
}

/// <summary>
/// Builds the SELECT and COUNT statements for browsing a table. Identifiers come from the data dictionary and are
/// always quoted; values are always bind variables. The result order is deterministic (row key as tiebreaker),
/// so OFFSET/FETCH pages neither overlap nor leave gaps.
/// </summary>
public static partial class QueryBuilder
{
    public const int ClobPreviewLength = 200;
    public const int MaxInListSize = 1000; // ORA-01795

    /// <summary>
    /// Values of all rows of a filter together, each a bind: 10,000 take Oracle 3 s to parse, 20,000 10 s, 65,000 two minutes,
    /// beyond 65,535 it refuses with ORA-16951 (measured, deep review 3.83.0 read path, A17).
    /// </summary>
    public const int MaxFilterValues = 10_000;

    private const string Alias = "t";

    /// <summary>The select list of <see cref="BuildSelectStar"/>, also for showing it (settings).</summary>
    public const string StarSelect = "SELECT " + Alias + ".*";

    /// <summary>The primary key if its values are unique (or the table is a view), otherwise ROWID; views without a key: none.</summary>
    public static RowKeyKind RowKeyOf(TableDetails table) =>
        table.PrimaryKey.Count > 0 && (table.PrimaryKeyEnforced || table.Table.Kind == TableKind.View) ? RowKeyKind.PrimaryKey
        : table.Table.Kind != TableKind.View ? RowKeyKind.RowId
        : RowKeyKind.None;

    public static Projection ProjectionOf(ColumnInfo column) => ColumnCategories.Of(column) switch
    {
        ColumnCategory.Clob => Projection.ClobPreview,
        ColumnCategory.Blob => Projection.BlobLength,
        ColumnCategory.Long or ColumnCategory.Unsupported => Projection.NullMarker,
        _ => Projection.Value,
    };

    /// <summary>
    /// Validation errors keyed by filter index; empty if every filter that filters is usable. Rows of a disabled group are
    /// not checked, like disabled rows (WP-50).
    /// </summary>
    /// <param name="related">The tables of relation filters (WP-80); without them such a filter is an error.</param>
    public static IReadOnlyDictionary<int, string> Validate(TableDetails table, IReadOnlyList<FilterCondition> filters, RelatedTables? related = null)
    {
        var errors = new Dictionary<int, string>();
        var groups = FilterGroups.Of(filters);
        var values = 0;
        for (var i = 0; i < filters.Count; i++)
        {
            if (!FilterGroups.IsActive(filters[i], groups))
            {
                continue;
            }

            if (filters[i].Relation is { } relation)
            {
                values += relation.ActiveConditions.Sum(c => c.Values.Count);
                var problem = filters[i].Group is not null ? QueryText.RelationNotInGroup : RelationProblem(table, relation, related)?.Text;
                if ((problem ?? TooManyValues(values)) is { } text)
                {
                    errors[i] = text;
                }

                continue;
            }

            var column = table.Columns.FirstOrDefault(c => c.Name == filters[i].Column);
            var error = column is not null ? FilterRules.Validate(column, filters[i])
                : filters[i].Column.Length == 0 ? QueryText.FilterColumnMissing
                : TextFormat.Format(QueryText.ColumnDoesNotExist, filters[i].Column);
            values += filters[i].Values.Count;
            error ??= TooManyValues(values);
            if (error is not null)
            {
                errors[i] = error;
            }
        }

        return errors;

        static string? TooManyValues(int values) =>
            values > MaxFilterValues ? TextFormat.Format(QueryText.FilterTooManyValues, values, MaxFilterValues) : null;
    }

    /// <param name="asOf">The SCN to read the table at (time travel, WP-78); null for now.</param>
    public static SelectQuery BuildSelect(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, long? asOf = null) =>
        Select(table, filters, sorts, page, asOf);

    /// <summary>
    /// Every row of <see cref="BuildSelect"/> in the same order, without paging: the export of all rows of a filter (WP-54)
    /// reads them through one cursor – a large OFFSET gets slower page by page.
    /// </summary>
    public static SelectQuery BuildSelectAll(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, long? asOf = null) =>
        Select(table, filters, sorts, page: null, asOf);

    /// <summary>
    /// The filter as a statement to read and go on with in the SQL editor ("SQL" in the filter bar): <c>SELECT t.*</c> with
    /// the same conditions and binds, ordered by the sorts and the row key – without ROWID in the select list, LOB
    /// projections and page. A table without primary key still ends its ORDER BY with <c>t.ROWID</c>: the SQL editor reads
    /// later pages by running the statement again, an order that is not total would repeat or skip rows (review of the
    /// change, decision of the user). A view without key is ordered by the sorts only.
    /// </summary>
    /// <param name="asOf">The SCN of a time travel tab (WP-78), written as a number: the SQL editor reads what the tab shows.</param>
    /// <param name="invisible">
    /// The tab shows every <c>INVISIBLE</c> column (WP-119), not only those of <see cref="TableDetails.ShownByDefault"/>: <c>t.*</c>
    /// leaves them out, those shown follow it by name.
    /// </param>
    public static QuerySpec BuildSelectStar(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, long? asOf = null, bool invisible = false)
    {
        var builder = new Builder(table);
        var sql = new StringBuilder()
            .Append(StarSelect)
            .Append(string.Concat(table.Columns.Where(c => c.IsInvisible && (invisible || table.ShownByDefault(c)))
                .Select(c => $", {Alias}.{OracleIdentifier.Quote(c.Name)}")))
            .Append("\n  FROM ").Append(OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name)).Append(AsOfText(asOf)).Append(' ').Append(Alias)
            .Append(builder.Where(filters, AsOfText(asOf)));
        var order = builder.OrderBy(sorts, keylessViewByAllColumns: false).ToList();
        if (order.Count > 0)
        {
            sql.Append("\n ORDER BY ").AppendJoin(", ", order);
        }

        return new QuerySpec(sql.ToString(), builder.Parameters);
    }

    /// <summary>
    /// A table to read on in the SQL editor ("Open in the SQL editor" of the explorer menu, WP-70): <c>SELECT *</c> by the
    /// name the user knows it by, as code reads it – a public synonym or a name in <paramref name="sessionSchema"/> without
    /// owner, anything else with it. <paramref name="sessionSchema"/> is the login user's schema: a schema in the profile
    /// only changes what the explorer shows, Oracle still resolves unqualified names in the user's own (review of WP-70).
    /// A public synonym the explorer found for another <paramref name="shownSchema"/> is written as its real object: an
    /// object of the login user with the same name would come first.
    /// </summary>
    public static string SelectStarText(TableSummary table, string sessionSchema, string? shownSchema = null)
    {
        var (owner, name) = table.Synonym is { IsPublic: false } synonym ? (synonym.Owner, synonym.Name)
            : table.Synonym is { } publicSynonym && (shownSchema ?? sessionSchema) == sessionSchema ? (sessionSchema, publicSynonym.Name)
            : (table.Owner, table.Name);
        var from = owner == sessionSchema ? OracleIdentifier.QuoteIfNeeded(name) : OracleIdentifier.QualifyIfNeeded(owner, name);
        return $"SELECT *\n  FROM {from}";
    }

    /// <summary>
    /// The values of columns for every row of <see cref="BuildSelectAll"/> (copy the values of a column, WP-57, or of marked
    /// columns, WP-58): in the grid's order, or each value once (<paramref name="distinct"/>, for an IN list – one column only)
    /// ordered by the value – with DISTINCT, Oracle only sorts by what is selected. Only columns read as they are
    /// (<see cref="Projection.Value"/>).
    /// </summary>
    /// <param name="columns">Indexes into the table's columns, in the order of the result.</param>
    /// <exception cref="ArgumentException">
    /// A column is a LOB, LONG or a type read only as a marker; no column; DISTINCT over several columns.
    /// </exception>
    public static SelectQuery BuildColumnValues(
        TableDetails table, IReadOnlyList<int> columns, RowFilter filters, IReadOnlyList<SortSpec> sorts, bool distinct,
        long? asOf = null)
    {
        if (columns.Count == 0 || (distinct && columns.Count > 1))
        {
            throw new ArgumentException("One column for DISTINCT, at least one otherwise.", nameof(columns));
        }

        var infos = columns.Select(c => table.Columns[c]).ToList();
        if (infos.FirstOrDefault(i => ProjectionOf(i) != Projection.Value) is { } info)
        {
            throw new ArgumentException($"Column {info.Name} ({info.DataType}) is not read as a value.", nameof(columns));
        }

        var builder = new Builder(table);
        var refs = infos.Select(builder.Ref).ToList();
        var sql = new StringBuilder()
            .Append(distinct ? "SELECT DISTINCT " : "SELECT ").AppendJoin(", ", refs)
            .Append("\n  FROM ").Append(From(table, asOf, builder.Parameters))
            .Append(builder.Where(filters, AsOfBound(asOf)))
            .Append("\n ORDER BY ").AppendJoin(", ", distinct ? refs : builder.OrderBy(sorts));
        return new SelectQuery(sql.ToString(), builder.Parameters, [.. infos.Select(i => new ResultColumn(i, Projection.Value))], RowKeyKind.None, HasRowId: false);
    }

    private static SelectQuery Select(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec? page, long? asOf)
    {
        var builder = new Builder(table);
        var hasRowId = table.Table.Kind != TableKind.View;
        var columns = table.Columns.Select(c => new ResultColumn(c, ProjectionOf(c))).ToList();
        var select = SelectList(builder, columns, hasRowId);

        var sql = new StringBuilder()
            .Append("SELECT ").AppendJoin(",\n       ", select)
            .Append("\n  FROM ").Append(From(table, asOf, builder.Parameters))
            .Append(builder.Where(filters, AsOfBound(asOf)))
            .Append("\n ORDER BY ").AppendJoin(", ", builder.OrderBy(sorts));
        if (page is not null)
        {
            sql.Append("\nOFFSET :p_offset ROWS FETCH NEXT :p_limit ROWS ONLY");
            builder.Parameters.Add(new QueryParameter("p_offset", page.Offset, OracleTypeHint.Number));
            builder.Parameters.Add(new QueryParameter("p_limit", page.Limit, OracleTypeHint.Number));
        }

        return new SelectQuery(sql.ToString(), builder.Parameters, columns, RowKeyOf(table), hasRowId);
    }

    /// <summary>The row a ROWID points to, with the same result columns as <see cref="BuildSelect"/> (reload after INSERT).</summary>
    public static SelectQuery BuildSelectByRowId(TableDetails table, string rowId)
    {
        var builder = new Builder(table);
        var columns = table.Columns.Select(c => new ResultColumn(c, ProjectionOf(c))).ToList();
        var sql = new StringBuilder()
            .Append("SELECT ").AppendJoin(",\n       ", SelectList(builder, columns, hasRowId: true))
            .Append("\n  FROM ").Append(OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name)).Append(' ').Append(Alias)
            .Append("\n WHERE ").Append(Alias).Append(".ROWID = :p_rowid")
            .ToString();
        builder.Parameters.Add(new QueryParameter("p_rowid", rowId, OracleTypeHint.Varchar2));
        return new SelectQuery(sql, builder.Parameters, columns, RowKeyOf(table), HasRowId: true);
    }

    /// <summary>
    /// The whole value of one LOB column of one row (LOB editor, WP-10), found by its row key. The session fetches LOBs
    /// completely; the caller checks the length first (<see cref="Data.LobLimits"/>).
    /// </summary>
    public static QuerySpec BuildSelectLob(TableDetails table, Data.RowKey key, int column, long? asOf = null)
    {
        var parameters = new List<QueryParameter>();
        var from = From(table, asOf, parameters, alias: null);
        var sql = $"SELECT {OracleIdentifier.Quote(table.Columns[column].Name)}\n  FROM {from}"
                  + $"\n WHERE {DmlBuilder.KeyCondition(table, key, parameters)}";
        return new QuerySpec(sql, parameters);
    }

    /// <summary>
    /// Sizes the IN list of a lookup is filled up to (WP-31): every other count would be a statement of its own in the
    /// shared pool (a hard parse per count). The last key is repeated to fill.
    /// </summary>
    public static readonly IReadOnlyList<int> LookupSizes = [1, 10, 50, 100, 500];

    /// <summary>Keys of one lookup at most: one grid block.</summary>
    public static int MaxLookupKeys => LookupSizes[^1];

    /// <summary>
    /// Key and display values of the rows of <paramref name="target"/> whose key column holds one of
    /// <paramref name="keys"/> (display columns, WP-31; several in their order since WP-65). The keys are bound with the key
    /// column's type; the IN list is filled up to the next of <see cref="LookupSizes"/>.
    /// </summary>
    /// <exception cref="ArgumentException">No display column, no keys, more than <see cref="MaxLookupKeys"/>, or a NULL among them.</exception>
    public static QuerySpec BuildLookup(TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, long? asOf = null)
    {
        if (keys.Count == 0 || keys.Count > MaxLookupKeys || keys.Any(k => k is null))
        {
            throw new ArgumentException($"A lookup takes 1 to {MaxLookupKeys} keys, none of them NULL.", nameof(keys));
        }

        if (displayColumns.Count == 0)
        {
            throw new ArgumentException("A lookup reads at least one display column.", nameof(displayColumns));
        }

        // The IN list of a one-column key, as the rows a relationship leads to (review 3.54.0, B4: it was built here a second time).
        var parameters = new List<QueryParameter>();
        var where = KeyIn(target, [keyColumn], [.. keys.Select(k => (IReadOnlyList<object>)[k])], parameters);
        var keyRef = $"{Alias}.{OracleIdentifier.Quote(target.Columns[keyColumn].Name)}";
        var display = string.Join(", ", displayColumns.Select(c => $"{Alias}.{OracleIdentifier.Quote(target.Columns[c].Name)}"));
        var sql = $"SELECT {keyRef}, {display}"
                  + $"\n  FROM {From(target, asOf, parameters)}"
                  + $"\n WHERE {where}";
        return new QuerySpec(sql, parameters);
    }

    /// <summary>
    /// The rows of <paramref name="table"/> whose <paramref name="keyColumns"/> hold one of <paramref name="keys"/> – the rows a
    /// relationship leads to (WP-42, <see cref="Relations.RowTraversal"/>). One column: <c>t."C" IN (:k0, …)</c>; several: a tuple
    /// list <c>(t."A", t."B") IN ((:k0_0, :k0_1), …)</c>, which the filter model does not have; no columns: by ROWID. The list is
    /// filled up to the next of <see cref="LookupSizes"/> with the last key (one statement per size in the shared pool),
    /// ordered by the row key.
    /// </summary>
    /// <param name="keyColumns">Indexes into the table's columns; null for ROWIDs (one text per key).</param>
    /// <param name="wholeLobs">
    /// LOB columns as whole values (a copy writes them) instead of preview and length; LONG and types read only as a marker
    /// stay markers either way.
    /// </param>
    /// <exception cref="ArgumentException">No keys, more than <see cref="MaxLookupKeys"/>, a key of the wrong size or with a NULL.</exception>
    public static SelectQuery BuildRowsByKeys(
        TableDetails table, IReadOnlyList<int>? keyColumns, IReadOnlyList<IReadOnlyList<object>> keys, bool wholeLobs, long? asOf = null)
    {
        var width = keyColumns?.Count ?? 1;
        if (keys.Count == 0 || keys.Count > MaxLookupKeys || width == 0
            || keys.Any(k => k.Count != width || k.Any(v => v is null)))
        {
            throw new ArgumentException($"A lookup takes 1 to {MaxLookupKeys} keys of {width} values, none of them NULL.", nameof(keys));
        }

        var builder = new Builder(table);
        var hasRowId = table.Table.Kind != TableKind.View;
        var columns = table.Columns.Select(c => new ResultColumn(c, wholeLobs && ProjectionOf(c) is Projection.ClobPreview or Projection.BlobLength
            ? Projection.Value
            : ProjectionOf(c))).ToList();
        var sql = new StringBuilder()
            .Append("SELECT ").AppendJoin(",\n       ", SelectList(builder, columns, hasRowId))
            .Append("\n  FROM ").Append(From(table, asOf, builder.Parameters))
            .Append("\n WHERE ").Append(KeyIn(table, keyColumns, keys, builder.Parameters))
            .Append("\n ORDER BY ").AppendJoin(", ", builder.OrderBy([]))
            .ToString();
        return new SelectQuery(sql, builder.Parameters, columns, RowKeyOf(table), hasRowId);
    }

    /// <summary>
    /// <c>t."C" IN (:k0, …)</c>, <c>(t."A", t."B") IN ((:k0_0, :k0_1), …)</c> or <c>t.ROWID IN (…)</c> for
    /// <see cref="BuildRowsByKeys"/>; values bound with the column's type, filled up to the next of <see cref="LookupSizes"/>.
    /// </summary>
    /// <param name="prefix">Starts the bind names, so two lists can share a statement.</param>
    /// <param name="alias">The table or inline view the columns belong to.</param>
    /// <param name="rowId">How <paramref name="alias"/> names the ROWID (an inline view selects it under a name of its own).</param>
    internal static string KeyIn(
        TableDetails table, IReadOnlyList<int>? keyColumns, IReadOnlyList<IReadOnlyList<object>> keys, List<QueryParameter> parameters,
        string prefix = "k", string alias = Alias, string rowId = "ROWID")
    {
        var size = LookupSizes.First(s => s >= keys.Count);
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (keyColumns is null)
        {
            var rowIds = Enumerable.Range(0, size).Select(i =>
            {
                var name = prefix + i.ToString(invariant);
                parameters.Add(new QueryParameter(name, keys[Math.Min(i, keys.Count - 1)][0], OracleTypeHint.Varchar2));
                return ":" + name;
            });
            return $"{alias}.{rowId} IN ({string.Join(", ", rowIds)})";
        }

        var columns = keyColumns.Select(c => table.Columns[c]).ToList();
        var types = columns.Select(c => OracleTypes.BindTypeOf(c.DataType)).ToList();
        var tuples = Enumerable.Range(0, size).Select(i =>
        {
            var key = keys[Math.Min(i, keys.Count - 1)];
            var binds = columns.Select((_, c) =>
            {
                var name = columns.Count == 1 ? prefix + i.ToString(invariant) : $"{prefix}{i.ToString(invariant)}_{c.ToString(invariant)}";
                parameters.Add(new QueryParameter(name, key[c], types[c]));
                return ":" + name;
            });
            return columns.Count == 1 ? binds.Single() : $"({string.Join(", ", binds)})";
        }).ToList();
        var refs = columns.Select(c => $"{alias}.{OracleIdentifier.Quote(c.Name)}").ToList();
        return columns.Count == 1
            ? $"{refs[0]} IN ({string.Join(", ", tuples)})"
            : $"({string.Join(", ", refs)}) IN ({string.Join(", ", tuples)})";
    }

    /// <summary>The audit table's own row key as the inner view of <see cref="BuildAuditChanges"/> selects a ROWID.</summary>
    internal const string AuditRowId = "FS_RID";

    /// <summary>
    /// The rows of an audit table (WP-63) with their audit row keys <paramref name="rowKeys"/> against the version before each:
    /// the row key (primary key columns, or the ROWID as <see cref="AuditRowId"/>), the number of the version among those of
    /// its base row (1 = the first) and one character per compared column, <c>1</c> where it differs from the version before
    /// (<c>DECODE</c> holds two NULLs equal). The versions are numbered inside all rows of the base keys
    /// <paramref name="baseKeys"/> – before the audit rows are picked, so the version before counts even if the grid's filter
    /// leaves it out. The order is the template's column, then the ROWID (two rows of one instant stay apart).
    /// </summary>
    /// <exception cref="ArgumentException">No keys or more than <see cref="MaxLookupKeys"/> of either; nothing to compare; a view.</exception>
    public static QuerySpec BuildAuditChanges(
        TableDetails table, Audit.AuditVersions versions, IReadOnlyList<IReadOnlyList<object>> baseKeys, IReadOnlyList<IReadOnlyList<object>> rowKeys)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (baseKeys.Count == 0 || baseKeys.Count > MaxLookupKeys || rowKeys.Count == 0 || rowKeys.Count > MaxLookupKeys
            || versions.Compared.Count == 0 || table.Table.Kind == TableKind.View)
        {
            throw new ArgumentException($"Versions of a table are compared for 1 to {MaxLookupKeys} keys, over at least one column.", nameof(versions));
        }

        var builder = new Builder(table);
        var byPrimaryKey = RowKeyOf(table) == RowKeyKind.PrimaryKey;
        var partition = string.Join(", ", versions.KeyColumns.Select(i => builder.Ref(table.Columns[i])));
        var window = $"OVER (PARTITION BY {partition} ORDER BY {builder.Ref(table.Columns[versions.OrderColumn])}, {Alias}.ROWID)";
        var rowKey = byPrimaryKey
            ? table.PrimaryKey.Select(name => OracleIdentifier.Quote(name)).ToList()
            : [AuditRowId];
        var changed = string.Join("\n                 || ", versions.Compared.Select(i =>
        {
            var c = builder.Ref(table.Columns[i]);
            return $"DECODE({c}, LAG({c}) {window}, '0', '1')";
        }));

        var sql = new StringBuilder()
            .Append("SELECT ").AppendJoin(", ", rowKey.Select(c => "v." + c)).Append(", v.FS_N, v.FS_CHANGED")
            .Append("\n  FROM (SELECT ").AppendJoin(", ", byPrimaryKey ? rowKey.Select(c => $"{Alias}.{c}") : [$"{Alias}.ROWID AS {AuditRowId}"])
            .Append(",\n               ROW_NUMBER() ").Append(window).Append(" AS FS_N")
            .Append(",\n               ").Append(changed).Append(" AS FS_CHANGED")
            .Append("\n          FROM ").Append(OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name)).Append(' ').Append(Alias)
            .Append("\n         WHERE ").Append(KeyIn(table, versions.KeyColumns, baseKeys, builder.Parameters)).Append(") v")
            .Append("\n WHERE ").Append(KeyIn(table, byPrimaryKey ? [.. table.PrimaryKey.Select(table.IndexOf)] : null, rowKeys, builder.Parameters,
                prefix: "r", alias: "v", rowId: AuditRowId))
            .ToString();
        return new QuerySpec(sql, builder.Parameters);
    }

    private static List<string> SelectList(Builder builder, IReadOnlyList<ResultColumn> columns, bool hasRowId)
    {
        var select = new List<string>();
        if (hasRowId)
        {
            select.Add($"{Alias}.ROWID");
        }

        foreach (var column in columns)
        {
            var reference = builder.Ref(column.Column);
            select.AddRange(column.Projection switch
            {
                Projection.ClobPreview => [$"DBMS_LOB.SUBSTR({reference}, {ClobPreviewLength}, 1)", $"DBMS_LOB.GETLENGTH({reference})"],
                Projection.BlobLength => [$"DBMS_LOB.GETLENGTH({reference})"],
                Projection.NullMarker => [$"CASE WHEN {reference} IS NULL THEN 0 ELSE 1 END"],
                _ => [reference],
            });
        }

        return select;
    }

    public static QuerySpec BuildCount(TableDetails table, RowFilter filters, long? asOf = null)
    {
        var builder = new Builder(table);
        var from = From(table, asOf, builder.Parameters);
        var sql = $"SELECT COUNT(*)\n  FROM {from}{builder.Where(filters, AsOfBound(asOf))}";
        return new QuerySpec(sql, builder.Parameters);
    }

    /// <summary>
    /// The filter rows as a condition to go on with in SQL (switching a tab's filter bar to a SQL condition, WP-79): what
    /// <see cref="BuildSelect"/> puts after WHERE, with the values as literals and the columns by their plain names – the user
    /// reads and edits it. Empty if no row filters. A relation filter (WP-80) is its subquery; there the columns of
    /// the tab's table carry the alias the grid's statement gives it – a plain name would mean the subquery's own column.
    /// </summary>
    /// <exception cref="QueryValidationException">A filter row cannot be applied.</exception>
    public static string ConditionText(TableDetails table, RowFilter filters) =>
        string.Join("\nAND ", new Builder(table, alias: null, literals: true).Conditions(filters.Conditions, filters.Related));

    /// <param name="alias">
    /// The table's alias in the statement; several builders of one statement (WP-69) each have their own. Null for a condition
    /// shown to the user (<see cref="ConditionText"/>): plain column names, quoted only where needed.
    /// </param>
    /// <param name="parameters">The binds of the statement, shared by its builders so the names stay unique.</param>
    /// <param name="literals">Values as literals instead of binds: a view has no binds (WP-69).</param>
    /// <param name="plainNames">Names quoted only where needed also behind an alias (a subquery inside <see cref="ConditionText"/>).</param>
    private sealed partial class Builder(
        TableDetails table, string? alias = Alias, List<QueryParameter>? parameters = null, bool literals = false, bool plainNames = false)
    {
        public List<QueryParameter> Parameters { get; } = parameters ?? [];

        public string Ref(ColumnInfo column) =>
            alias is null ? OracleIdentifier.QuoteIfNeeded(column.Name) : $"{alias}.{Named(column.Name)}";

        private string Named(string name) => plainNames || alias is null ? OracleIdentifier.QuoteIfNeeded(name) : OracleIdentifier.Quote(name);

        /// <summary>The WHERE of the filter rows, or of a condition written in SQL (WP-79) in its own parentheses and lines.</summary>
        /// <exception cref="QueryValidationException">A filter row cannot be applied, or the condition cannot stand after WHERE.</exception>
        /// <param name="asOf">Behind the name of each table of a relation filter: the same point as the statement's own table (WP-80).</param>
        public string Where(RowFilter filter, string asOf = "")
        {
            if (filter.Sql is { } sql)
            {
                return WhereCondition.Problem(sql) is { } problem
                    ? throw new QueryValidationException(new Dictionary<int, string> { [0] = problem })
                    : "\n WHERE " + WhereCondition.Wrap(sql);
            }

            var conditions = Conditions(filter.Conditions, filter.Related, asOf);
            return conditions.Count == 0 ? "" : "\n WHERE " + string.Join("\n   AND ", conditions);
        }

        /// <summary>The terms of the filters (WP-50), each a condition of its own to join with AND.</summary>
        public List<string> Conditions(IReadOnlyList<FilterCondition> filters, RelatedTables? related = null, string asOf = "")
        {
            var errors = Validate(table, filters, related);
            if (errors.Count > 0)
            {
                throw new QueryValidationException(errors);
            }

            return FilterGroups.Terms(filters)
                .Select(term => term.Group is { } group
                    ? GroupCondition(group.Kind, term.Indexes.Select(i => filters[i]).ToList())
                    : filters[term.Indexes[0]] is { Relation: { } relation } ? RelationCondition(relation, related!, asOf)
                    : Condition(filters[term.Indexes[0]]))
                .ToList();
        }

        /// <summary>
        /// A filter group (WP-50). Each condition is a single term on its own (none ends in a bare AND or OR), so OR can
        /// join them. "None" follows C#'s <c>!(a || b)</c>: a row whose conditions are unknown (NULL) counts as "does not
        /// apply" and stays – <c>NOT (…)</c> would drop it. Only where the SQL of every condition is never unknown, the plain NOT.
        /// </summary>
        private string GroupCondition(FilterGroupKind kind, IReadOnlyList<FilterCondition> filters)
        {
            var any = string.Join(" OR ", filters.Select(Condition));
            return kind switch
            {
                FilterGroupKind.Any => filters.Count == 1 ? any : $"({any})",
                FilterGroupKind.None when filters.All(NeverUnknown) => $"NOT ({any})",
                FilterGroupKind.None => $"CASE WHEN {any} THEN 1 ELSE 0 END = 0",
                _ => throw new InvalidOperationException($"Unhandled filter group {kind}."),
            };
        }

        /// <summary>
        /// Whether the SQL of the condition itself is always true or false, never unknown: NULL checks, and "≠" on a
        /// nullable column (it says <c>OR c IS NULL</c>). Not the dictionary's NOT NULL: a view over an outer join, or a
        /// constraint ENABLE NOVALIDATE, can hold NULLs in such a column (review of WP-50).
        /// </summary>
        private bool NeverUnknown(FilterCondition filter) =>
            filter.Op is FilterOperator.IsNull or FilterOperator.IsNotNull
            || filter.Op == FilterOperator.NotEquals && table.Columns.First(c => c.Name == filter.Column).Nullable;

        /// <param name="keylessViewByAllColumns">
        /// A view without key is ordered by all its sortable columns as well (the grid's paging); otherwise by the sorts only.
        /// </param>
        public IEnumerable<string> OrderBy(IReadOnlyList<SortSpec> sorts, bool keylessViewByAllColumns = true)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sort in sorts)
            {
                var column = table.Columns.FirstOrDefault(c => c.Name == sort.Column);
                if (column is null || !ColumnCategories.IsSortable(ColumnCategories.Of(column)))
                {
                    throw new QueryValidationException(new Dictionary<int, string> { [-1] = TextFormat.Format(QueryText.ColumnNotSortable, sort.Column) });
                }

                if (used.Add(column.Name))
                {
                    yield return Ref(column) + (sort.Descending ? " DESC" : "");
                }
            }

            // Tiebreaker: makes the order total, so OFFSET/FETCH pages are stable.
            switch (RowKeyOf(table))
            {
                case RowKeyKind.PrimaryKey:
                    foreach (var name in table.PrimaryKey.Where(used.Add))
                    {
                        yield return $"{alias}.{OracleIdentifier.Quote(name)}";
                    }

                    break;
                case RowKeyKind.RowId:
                    yield return $"{alias}.ROWID";
                    break;
                case RowKeyKind.None when keylessViewByAllColumns:
                    // Views without a key: everything a row shows. Rows alike but for a LOB or an offset are ordered anew for every
                    // page otherwise – some come twice, others never (3,500 of 20,000; deep review 3.83.0 read path, A16). What is
                    // left are LOBs of one length that differ behind the preview. Costs a first page about four times its time.
                    foreach (var column in table.Columns.Where(c => ColumnCategories.IsSortable(ColumnCategories.Of(c)) && used.Add(c.Name)))
                    {
                        yield return Ref(column);
                    }

                    foreach (var hidden in table.Columns.SelectMany(NotSortedBy))
                    {
                        used.Add(hidden);
                        yield return hidden;
                    }

                    if (used.Count == 0)
                    {
                        yield return "1";
                    }

                    break;
            }
        }

        /// <summary>What a column shows but does not sort by: preview and length of a LOB, the zone of a time (it sorts by the instant).</summary>
        private IEnumerable<string> NotSortedBy(ColumnInfo column) => ColumnCategories.Of(column) switch
        {
            ColumnCategory.Clob => [$"DBMS_LOB.GETLENGTH({Ref(column)})", $"DBMS_LOB.SUBSTR({Ref(column)}, {ClobPreviewLength}, 1)"],
            ColumnCategory.Blob => [$"DBMS_LOB.GETLENGTH({Ref(column)})"],
            ColumnCategory.TimestampWithTimeZone when OracleTypes.HasTimeZone(column.DataType) => [$"TO_CHAR({Ref(column)}, 'TZR')"],
            _ => [],
        };

        private string Condition(FilterCondition filter)
        {
            var column = table.Columns.First(c => c.Name == filter.Column);
            var category = ColumnCategories.Of(column);
            var c = Ref(column);

            switch (filter.Op)
            {
                case FilterOperator.IsNull:
                    return $"{c} IS NULL";
                case FilterOperator.IsNotNull:
                    return $"{c} IS NOT NULL";
                case FilterOperator.Contains:
                    return Like(column, c, "%" + EscapeLike(filter.Values[0]) + "%");
                case FilterOperator.StartsWith:
                    return Like(column, c, EscapeLike(filter.Values[0]) + "%");
                case FilterOperator.EndsWith:
                    return Like(column, FilterSemantics.TrimsPadding(filter.Op, column) ? $"RTRIM({c})" : c, "%" + EscapeLike(filter.Values[0]));
            }

            if (category is ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone)
            {
                return DateCondition(column, c, filter);
            }

            switch (filter.Op)
            {
                case FilterOperator.Equals:
                    return $"{c} = {Bind(column, filter.Values[0])}";
                case FilterOperator.NotEquals:
                    return NotEqualsIncludingNull(column, c, $"{c} <> {Bind(column, filter.Values[0])}");
                case FilterOperator.Gt:
                    return $"{c} > {Bind(column, filter.Values[0])}";
                case FilterOperator.Gte:
                    return $"{c} >= {Bind(column, filter.Values[0])}";
                case FilterOperator.Lt:
                    return $"{c} < {Bind(column, filter.Values[0])}";
                case FilterOperator.Lte:
                    return $"{c} <= {Bind(column, filter.Values[0])}";
                case FilterOperator.Between:
                    return $"{c} BETWEEN {Bind(column, filter.Values[0])} AND {Bind(column, filter.Values[1])}";
                case FilterOperator.In:
                    var chunks = filter.Values.Chunk(MaxInListSize)
                        .Select(chunk => $"{c} IN ({string.Join(", ", chunk.Select(v => Bind(column, v)))})")
                        .ToList();
                    return chunks.Count == 1 ? chunks[0] : "(" + string.Join(" OR ", chunks) + ")";
                default:
                    throw new InvalidOperationException($"Unhandled operator {filter.Op}.");
            }
        }

        /// <summary>A date without time means the whole day (<see cref="DateRange"/>, the same as <c>LinqFilter</c>).</summary>
        private string DateCondition(ColumnInfo column, string c, FilterCondition filter)
        {
            if (filter.Op == FilterOperator.In)
            {
                var parts = filter.Values.Select(v => ParseDate(column, v)).Select(d => DateCondition(column, c, FilterOperator.Equals, d, null)).ToList();
                return parts.Count == 1 ? parts[0] : "(" + string.Join(" OR ", parts) + ")";
            }

            // Only bind what the condition uses: unused bind variables fail with ORA-01036.
            var second = filter.Op == FilterOperator.Between ? ParseDate(column, filter.Values[1]) : (FilterDate?)null;
            return DateCondition(column, c, filter.Op, ParseDate(column, filter.Values[0]), second);
        }

        private string DateCondition(ColumnInfo column, string c, FilterOperator op, FilterDate first, FilterDate? second)
        {
            var range = DateRange.Of(op, first, second) ?? throw new InvalidOperationException($"Unhandled operator {op}.");
            string Bound(DateBound? bound) => Add(column, bound!.Value.Of(first, second));
            return range.Comparison switch
            {
                DateComparison.Equal => $"{c} = {Bound(range.From)}",
                DateComparison.NotEqual => NotEqualsIncludingNull(column, c, $"{c} <> {Bound(range.From)}"),
                DateComparison.Greater => $"{c} > {Bound(range.From)}",
                DateComparison.GreaterOrEqual => $"{c} >= {Bound(range.From)}",
                DateComparison.Less => $"{c} < {Bound(range.From)}",
                DateComparison.LessOrEqual => $"{c} <= {Bound(range.From)}",
                DateComparison.Between => $"{c} BETWEEN {Bound(range.From)} AND {Bound(range.To)}",
                DateComparison.Within => $"({c} >= {Bound(range.From)} AND {c} < {Bound(range.To)})",
                DateComparison.Outside => NotEqualsIncludingNull(column, c, $"({c} < {Bound(range.From)} OR {c} >= {Bound(range.To)})"),
                DateComparison.Before => NotEqualsIncludingNull(column, c, $"{c} < {Bound(range.From)}"),
                DateComparison.Any => $"{c} IS NOT NULL",
                DateComparison.None => "1 = 0",
                _ => throw new InvalidOperationException($"Unhandled comparison {range.Comparison}."),
            };
        }

        private static FilterDate ParseDate(ColumnInfo column, string text)
        {
            ValueInput.TryParseFilterDate(column, text, out var value);
            return value;
        }

        /// <summary>Like C#/LINQ "!=": rows where the column is NULL count as "not equal".</summary>
        private static string NotEqualsIncludingNull(ColumnInfo column, string c, string condition) =>
            column.Nullable ? $"({condition} OR {c} IS NULL)" : condition;

        /// <summary>
        /// Case-insensitive; the bind value is already escaped and wrapped in wildcards. National for NCHAR/NVARCHAR2/NCLOB: in
        /// the database character set, characters it lacks became "?" and found nothing (review 3.31.0, A18; 3.40.0, A21).
        /// </summary>
        private string Like(ColumnInfo column, string c, string pattern) =>
            $"UPPER({c}) LIKE UPPER({Add(new QueryParameter(NextName(), pattern, OracleTypes.TextBindTypeOf(column.DataType, padded: false)))}) ESCAPE '\\'";

        private string Bind(ColumnInfo column, string text)
        {
            var category = ColumnCategories.Of(column);
            if (category == ColumnCategory.Number)
            {
                ValueInput.TryParseFilterNumber(column, text, out var number);
                return Add(new QueryParameter(NextName(), number, OracleTypeHint.Number));
            }

            if (category == ColumnCategory.Raw)
            {
                ValueInput.TryParseHex(text, out var bytes);
                return Add(new QueryParameter(NextName(), bytes, OracleTypeHint.Raw));
            }

            // The bind type of writing too (A18: NVARCHAR2/NCHAR were bound in the database character set here).
            return Add(new QueryParameter(NextName(), text, OracleTypes.TextBindTypeOf(column.DataType)));
        }

        /// <summary>
        /// A date of a filter: with an offset as TIMESTAMP WITH TIME ZONE (compared as the instant it names, WP-85), without
        /// one as DATE or TIMESTAMP – in the session's time zone, as Oracle takes a time without one.
        /// </summary>
        private string Add(ColumnInfo column, FilterDate date) =>
            Add(date.Offset is { } offset
                ? new QueryParameter(NextName(), new DateTimeOffset(date.Value, offset), OracleTypeHint.TimeStampTZ)
                : new QueryParameter(
                    NextName(),
                    date.Value,
                    ColumnCategories.Of(column) == ColumnCategory.Date ? OracleTypeHint.Date : OracleTypeHint.TimeStamp));

        private string Add(QueryParameter parameter)
        {
            if (literals)
            {
                return Literal(parameter);
            }

            Parameters.Add(parameter);
            return ":" + parameter.Name;
        }

        /// <summary>The value of a bind as a literal of its type (WP-69, a view): what the bind would compare with.</summary>
        private static string Literal(QueryParameter parameter) => (parameter.Value, parameter.Type) switch
        {
            (decimal number, _) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (Data.BigNumber big, _) => big.Invariant,
            (byte[] bytes, _) => $"HEXTORAW('{Convert.ToHexString(bytes)}')",
            (DateTime date, OracleTypeHint.Date) =>
                $"TO_DATE('{date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS')",
            (DateTime timestamp, _) =>
                $"TO_TIMESTAMP('{timestamp.ToString("yyyy-MM-dd HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS.FF7')",
            (DateTimeOffset stamp, _) =>
                $"TO_TIMESTAMP_TZ('{stamp.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", System.Globalization.CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS.FF7 TZH:TZM')",
            (string text, var type) => OracleLiteral.Text(text, national: type is OracleTypeHint.NVarchar2 or OracleTypeHint.NChar),
            _ => throw new InvalidOperationException($"No literal for a bind of type {parameter.Type}."),
        };

        private string NextName() => "p" + Parameters.Count;

        private static string EscapeLike(string value) => LikePattern.Escape(value);
    }
}
