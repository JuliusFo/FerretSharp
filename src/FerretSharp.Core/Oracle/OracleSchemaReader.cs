using System.Globalization;
using System.Data.Common;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Oracle.OracleReading;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// Reads schema metadata from the ALL_* views. Every query is restricted to one owner. Split by topic: the catalog
/// (this file: object list, synonyms, foreign keys, one table's columns and keys), object details
/// (<c>.ObjectDetails.cs</c>), the whole-schema snapshot (<c>.Snapshot.cs</c>) and diagnostics on the V$ views and
/// plans (<c>.Diagnostics.cs</c>). The select lists and their mapping to records live here, shared by the per-table
/// statements and the snapshot, so both always read the same.
/// </summary>
public sealed partial class OracleSchemaReader(OracleSession session) : ISchemaReader
{
    // Nested tables, secondary (domain index) tables, IOT overflow segments, recycle bin entries and
    // the container tables of materialized views are not interesting objects for browsing.
    private const string TablesSql = """
        SELECT object_name, object_kind FROM (
            SELECT t.table_name AS object_name, 'TABLE' AS object_kind
              FROM all_tables t
             WHERE t.owner = :owner
               AND t.nested = 'NO'
               AND t.secondary = 'N'
               AND t.dropped = 'NO'
               AND (t.iot_type IS NULL OR t.iot_type = 'IOT')
               AND NOT EXISTS (SELECT 1 FROM all_mviews m WHERE m.owner = t.owner AND m.mview_name = t.table_name)
            UNION ALL
            SELECT v.view_name, 'VIEW' FROM all_views v WHERE v.owner = :owner
            UNION ALL
            SELECT m.mview_name, 'MVIEW' FROM all_mviews m WHERE m.owner = :owner)
        """;

    // Views and mviews that need recompiling (e.g. a column of their table was dropped); tables are never invalid.
    private const string InvalidObjectsSql = """
        SELECT object_name FROM all_objects
         WHERE owner = :owner AND status = 'INVALID' AND object_type IN ('VIEW', 'MATERIALIZED VIEW')
        """;

    // Private synonyms of the schema and public synonyms; targets must be tables/views/mviews or PL/SQL units the
    // session can see (ALL_OBJECTS), outside the schema itself and outside Oracle-maintained schemas (filters thousands
    // of SYS synonyms). One query for both, so ALL_SYNONYMS is read once (WP-28). An mview shows up in ALL_OBJECTS as
    // TABLE and MATERIALIZED VIEW, a package as PACKAGE and PACKAGE BODY, hence MAX over a rank; the body only adds
    // its status.
    private const string SynonymsSql = """
        SELECT s.owner, s.synonym_name, s.table_owner, s.table_name,
               MAX(CASE o.object_type WHEN 'MATERIALIZED VIEW' THEN 3 WHEN 'VIEW' THEN 2 WHEN 'TABLE' THEN 1
                   WHEN 'PACKAGE' THEN 11 WHEN 'PROCEDURE' THEN 12 WHEN 'FUNCTION' THEN 13 ELSE 0 END) AS kind,
               MAX(CASE WHEN o.status = 'INVALID' AND o.object_type IN ('VIEW', 'MATERIALIZED VIEW') THEN 1 ELSE 0 END) AS invalid,
               MAX(CASE WHEN o.object_type IN ('PACKAGE', 'PROCEDURE', 'FUNCTION') THEN o.status END) AS unit_status,
               MAX(CASE WHEN o.object_type = 'PACKAGE BODY' THEN o.status END) AS body_status
          FROM all_synonyms s
          JOIN all_objects o
            ON o.owner = s.table_owner AND o.object_name = s.table_name
           AND o.object_type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW', 'PACKAGE', 'PACKAGE BODY', 'PROCEDURE', 'FUNCTION')
          JOIN all_users u
            ON u.username = s.table_owner AND u.oracle_maintained = 'N'
         WHERE s.db_link IS NULL
           AND (s.owner = :owner OR s.owner = 'PUBLIC')
           AND s.table_owner <> :owner
         GROUP BY s.owner, s.synonym_name, s.table_owner, s.table_name
        """;

    /// <summary>Of several schemas in one round trip (review 3.44.0, A17); <c>{0}</c> takes the owners' binds.</summary>
    private const string ForeignKeysSql = """
        SELECT c.constraint_name, c.table_name, cc.column_name, r.owner, r.table_name, rc.column_name, c.owner, c.status, c.validated
          FROM all_constraints c
          JOIN all_cons_columns cc
            ON cc.owner = c.owner AND cc.constraint_name = c.constraint_name AND cc.table_name = c.table_name
          JOIN all_constraints r
            ON r.owner = c.r_owner AND r.constraint_name = c.r_constraint_name
          JOIN all_cons_columns rc
            ON rc.owner = r.owner AND rc.constraint_name = r.constraint_name AND rc.position = cc.position
         WHERE c.owner IN ({0})
           AND c.constraint_type = 'R'
         ORDER BY c.owner, c.constraint_name, cc.position
        """;

    /// <inheritdoc cref="ForeignKeysSql"/>
    private const string PrimaryKeysSql = """
        SELECT c.table_name, cc.column_name, c.owner
          FROM all_constraints c
          JOIN all_cons_columns cc
            ON cc.owner = c.owner AND cc.constraint_name = c.constraint_name AND cc.table_name = c.table_name
         WHERE c.owner IN ({0})
           AND c.constraint_type = 'P'
           AND c.table_name NOT LIKE 'BIN$%'
         ORDER BY c.owner, c.table_name, cc.position
        """;

    /// <summary>
    /// Columns of the schema's objects named like the single-column primary key of one of its tables (WP-87). Only
    /// the names are compared here; which key name is unique and which column is related already decides
    /// <see cref="InferredRelations"/>.
    /// </summary>
    private const string KeyNamedColumnsSql = """
        SELECT c.table_name, c.column_name
          FROM all_tab_cols c
         WHERE c.owner = :owner
           AND c.user_generated = 'YES'
           AND c.table_name NOT LIKE 'BIN$%'
           AND c.column_name IN (
                 SELECT cc.column_name
                   FROM all_constraints k
                   JOIN all_cons_columns cc
                     ON cc.owner = k.owner AND cc.constraint_name = k.constraint_name AND cc.table_name = k.table_name
                  WHERE k.owner = :owner
                    AND k.constraint_type = 'P'
                    AND k.table_name NOT LIKE 'BIN$%'
                    AND NOT EXISTS (SELECT 1 FROM all_cons_columns c2
                                     WHERE c2.owner = k.owner AND c2.constraint_name = k.constraint_name AND c2.position > 1))
         ORDER BY c.table_name, c.column_name
        """;

    /// <summary>The statement with one bind per owner in its <c>IN ({0})</c>.</summary>
    private static (string Sql, QueryParameter[] Parameters) ForOwners(string sql, IReadOnlyList<string> owners)
    {
        ArgumentOutOfRangeException.ThrowIfZero(owners.Count);
        var parameters = owners.Select((owner, i) => new QueryParameter("o" + i.ToString(CultureInfo.InvariantCulture), owner)).ToArray();
        return (string.Format(CultureInfo.InvariantCulture, sql, string.Join(", ", parameters.Select(p => ":" + p.Name))), parameters);
    }

    // ---- shared select lists: one owner, narrowed to one table by the WHERE of the caller (…TableOrdinal is the table name) ----

    /// <summary>
    /// The column list of <see cref="ColumnsSelect"/>; the light variant of the snapshot replaces two of them. The identity
    /// column's generation (WP-42: ALWAYS takes no value) only for identity columns, 'YES' if the view has no row for it.
    /// </summary>
    private const string ColumnFields = """
        c.column_name, c.data_type, c.char_used, c.char_length, c.data_length, c.data_precision, c.data_scale,
               c.nullable,
               CASE c.identity_column WHEN 'YES' THEN NVL((SELECT ic.generation_type FROM all_tab_identity_cols ic
                                                           WHERE ic.owner = c.owner AND ic.table_name = c.table_name
                                                             AND ic.column_name = c.column_name), 'YES') END,
               c.data_default, c.column_id, cm.comments, c.virtual_column, c.default_on_null,
               c.table_name, c.hidden_column, c.default_length
        """;

    // USER_GENERATED, not HIDDEN_COLUMN (WP-119, ADR 0072): INVISIBLE columns are hidden like the ones Oracle makes for itself –
    // function-based indexes, extended statistics, SET UNUSED, row archival, PERIOD FOR, object types –, which must not appear.
    private const string ColumnsSelect = $"""
        SELECT {ColumnFields}
          FROM all_tab_cols c
          LEFT JOIN all_col_comments cm
            ON cm.owner = c.owner AND cm.table_name = c.table_name AND cm.column_name = c.column_name
         WHERE c.owner = :owner AND c.user_generated = 'YES'
        """;

    private const int ColumnsTableOrdinal = 14;

    private const int ColumnsHiddenOrdinal = 15;

    private const int ColumnsDefaultLengthOrdinal = 16;

    // SEARCH_CONDITION is LONG (fetched up to InitialLONGFetchSize); it may be selected but not sorted on.
    private const string ConstraintsSelect = """
        SELECT c.constraint_name, c.constraint_type, c.search_condition, c.r_owner, r.table_name, c.delete_rule,
               c.status, c.validated, c.deferrable, c.deferred, c.generated, c.table_name
          FROM all_constraints c
          LEFT JOIN all_constraints r ON r.owner = c.r_owner AND r.constraint_name = c.r_constraint_name
         WHERE c.owner = :owner
        """;

    private const int ConstraintsTableOrdinal = 11;

    private const string ConstraintOrder = """
        CASE c.constraint_type WHEN 'P' THEN 1 WHEN 'U' THEN 2 WHEN 'R' THEN 3 WHEN 'C' THEN 4 ELSE 5 END, c.constraint_name
        """;

    private const string ConstraintColumnsSelect = "SELECT constraint_name, column_name FROM all_cons_columns WHERE owner = :owner";

    private const string ReferencedColumnsSelect = """
        SELECT c.constraint_name, rc.column_name
          FROM all_constraints c
          JOIN all_cons_columns rc ON rc.owner = c.r_owner AND rc.constraint_name = c.r_constraint_name
         WHERE c.owner = :owner AND c.constraint_type = 'R'
        """;

    // LOB indexes (SYS_IL…) belong to LOB columns and cannot be changed or used directly.
    private const string IndexesSelect = """
        SELECT owner, index_name, index_type, uniqueness, status, tablespace_name, partitioned, visibility, table_name
          FROM all_indexes
         WHERE table_owner = :owner AND index_type <> 'LOB'
        """;

    private const int IndexesTableOrdinal = 8;

    private const string IndexColumnsSelect = """
        SELECT index_owner, index_name, column_name, column_position, descend
          FROM all_ind_columns
         WHERE table_owner = :owner
        """;

    // COLUMN_EXPRESSION is LONG: function-based columns and descending columns ("NAME" DESC is stored as an expression).
    private const string IndexExpressionsSelect = """
        SELECT index_owner, index_name, column_position, column_expression
          FROM all_ind_expressions
         WHERE table_owner = :owner
        """;

    // ---- one table ----

    private const string ColumnsSql = $"""
        {ColumnsSelect}
           AND c.table_name = :name
         ORDER BY c.internal_column_id
        """;

    /// <summary>
    /// Keys, IOT flag and a view's text in one round trip (WP-86; before, one statement each). Rows of kind 'K': type, name,
    /// column, status, validated (in key order); 'I': the table's IOT_TYPE; 'V': the first 4000 bytes of the view's text
    /// (<c>TEXT_VC</c>) and its length in bytes – only a longer text is read again as LONG (<see cref="ViewDefinitionSql"/>).
    /// </summary>
    private const string KeysAndKindSql = """
        SELECT 'K', c.constraint_type, c.constraint_name, cc.column_name, c.status, c.validated, cc.position
          FROM all_constraints c
          JOIN all_cons_columns cc
            ON cc.owner = c.owner AND cc.constraint_name = c.constraint_name AND cc.table_name = c.table_name
         WHERE c.owner = :owner AND c.table_name = :name AND c.constraint_type IN ('P', 'U')
        UNION ALL
        SELECT 'I', iot_type, NULL, NULL, NULL, NULL, NULL FROM all_tables WHERE owner = :owner AND table_name = :name
        UNION ALL
        SELECT 'V', text_vc, NULL, NULL, NULL, NULL, text_length FROM all_views WHERE owner = :owner AND view_name = :name
         ORDER BY 1, 2, 3, 7
        """;

    /// <summary>Bytes of a view's text in <c>TEXT_VC</c>.</summary>
    private const int ViewTextVcBytes = 4000;

    /// <summary>Columns of one table fetched in one round trip (Oracle allows 1000; 4096 with MAX_COLUMNS = EXTENDED).</summary>
    private const int TableColumnsFetched = 1000;

    // TEXT and QUERY are LONG columns: fetched up to the session's InitialLONGFetchSize (32767 characters).
    private const string ViewDefinitionSql = "SELECT text FROM all_views WHERE owner = :owner AND view_name = :name";

    private const string MViewDefinitionSql = "SELECT query FROM all_mviews WHERE owner = :owner AND mview_name = :name";

    public async Task<IReadOnlyList<TableSummary>> GetTablesAsync(string owner, CancellationToken cancellationToken)
    {
        var invalid = (await session.ReadListAsync(InvalidObjectsSql, [new("owner", owner)], r => r.GetString(0), cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var tables = await session.ReadListAsync(TablesSql, [new("owner", owner)], reader =>
        {
            var kind = reader.GetString(1) switch
            {
                "VIEW" => TableKind.View,
                "MVIEW" => TableKind.MaterializedView,
                _ => TableKind.Table,
            };
            var name = reader.GetString(0);
            return new TableSummary(owner, name, kind) { IsInvalid = kind != TableKind.Table && invalid.Contains(name) };
        }, cancellationToken, many: true);

        tables.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return tables;
    }

    public async Task<SynonymTargets> GetSynonymTargetsAsync(string owner, CancellationToken cancellationToken)
    {
        var rows = await session.ReadListAsync(SynonymsSql, [new("owner", owner)], reader =>
        {
            var synonym = new SynonymInfo(reader.GetString(0), reader.GetString(1));
            var (targetOwner, name) = (reader.GetString(2), reader.GetString(3));
            object? target = Int(reader, 4) switch
            {
                3 => new TableSummary(targetOwner, name, TableKind.MaterializedView, synonym) { IsInvalid = Int(reader, 5) == 1 },
                2 => new TableSummary(targetOwner, name, TableKind.View, synonym) { IsInvalid = Int(reader, 5) == 1 },
                1 => new TableSummary(targetOwner, name, TableKind.Table, synonym),
                11 => new PlSqlObjectSummary(targetOwner, name, PlSqlKind.Package, Text(reader, 6) ?? "N/A", Text(reader, 7), synonym),
                12 => new PlSqlObjectSummary(targetOwner, name, PlSqlKind.Procedure, Text(reader, 6) ?? "N/A", null, synonym),
                13 => new PlSqlObjectSummary(targetOwner, name, PlSqlKind.Function, Text(reader, 6) ?? "N/A", null, synonym),
                _ => null, // only a package body is visible
            };
            return target;
        }, cancellationToken, many: true);

        return new SynonymTargets(rows.OfType<TableSummary>().ToList(), rows.OfType<PlSqlObjectSummary>().ToList());
    }

    public async Task<IReadOnlyList<ForeignKeyInfo>> GetForeignKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken)
    {
        var (sql, parameters) = ForOwners(ForeignKeysSql, owners);
        var rows = await session.ReadListAsync(sql, parameters, reader =>
            (Name: reader.GetString(0), Table: reader.GetString(1), Column: reader.GetString(2),
             RefOwner: reader.GetString(3), RefTable: reader.GetString(4), RefColumn: reader.GetString(5), Owner: reader.GetString(6),
             Enforced: reader.GetString(7) == "ENABLED" && reader.GetString(8) == "VALIDATED"), cancellationToken, many: true);

        return rows
            .GroupBy(r => (r.Owner, r.Name))
            .Select(g =>
            {
                var first = g.First();
                return new ForeignKeyInfo(
                    g.Key.Name,
                    new TableRef(g.Key.Owner, first.Table),
                    g.Select(r => r.Column).ToList(),
                    new TableRef(first.RefOwner, first.RefTable),
                    g.Select(r => r.RefColumn).ToList(),
                    FkSource.Declared) { Enforced = first.Enforced };
            })
            .ToList();
    }

    public async Task<IReadOnlyList<PrimaryKeyInfo>> GetPrimaryKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken)
    {
        var (sql, parameters) = ForOwners(PrimaryKeysSql, owners);
        var rows = await session.ReadListAsync(sql, parameters, reader =>
            (Table: reader.GetString(0), Column: reader.GetString(1), Owner: reader.GetString(2)), cancellationToken, many: true);

        return rows
            .GroupBy(r => new TableRef(r.Owner, r.Table))
            .Select(g => new PrimaryKeyInfo(g.Key, g.Select(r => r.Column).ToList()))
            .ToList();
    }

    public async Task<IReadOnlyList<KeyNamedColumn>> GetKeyNamedColumnsAsync(string owner, CancellationToken cancellationToken) =>
        await session.ReadListAsync(KeyNamedColumnsSql, [new QueryParameter("owner", owner)], reader =>
            new KeyNamedColumn(new TableRef(owner, reader.GetString(0)), reader.GetString(1)), cancellationToken, many: true);

    public async Task<TableDetails> GetDetailsAsync(TableSummary table, CancellationToken cancellationToken)
    {
        QueryParameter[] parameters = [new("owner", table.Owner), new("name", table.Name)];

        var columns = InOrder((await ReadColumnsByTableAsync(ColumnsSql, parameters, many: false, cancellationToken)).Values.SingleOrDefault(), table.Kind);
        var rows = await session.ReadListAsync(KeysAndKindSql, parameters, reader => reader.GetString(0) switch
        {
            "K" => new KindRow(Key: (Type: reader.GetString(1), Name: reader.GetString(2), Column: reader.GetString(3),
                Enforced: reader.GetString(4) == "ENABLED" && reader.GetString(5) == "VALIDATED", Enabled: reader.GetString(4) == "ENABLED")),
            "I" => new KindRow(IotType: Text(reader, 1)),
            _ => new KindRow(ViewText: Text(reader, 1), ViewBytes: Long(reader, 6) ?? 0),
        }, cancellationToken);
        var allKeys = rows.Where(r => r.Key is not null).Select(r => r.Key!.Value).ToList();

        // A key over a column the list leaves out (one Oracle made itself) cannot address rows – the table could not even be
        // opened. Without it the table uses ROWID (review 3.31.0, A17).
        var listed = columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var unusable = allKeys.Where(k => !listed.Contains(k.Column)).Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
        var keys = allKeys.Where(k => !unusable.Contains(k.Name)).ToList();

        var isIot = table.Kind == TableKind.Table && rows.Any(r => r.IotType == "IOT");

        var primaryKey = keys.Where(k => k.Type == "P").Select(k => k.Column).ToList();
        var uniqueKeys = keys
            .Where(k => k.Type == "U")
            .GroupBy(k => k.Name)
            .Select(g => (IReadOnlyList<string>)g.Select(k => k.Column).ToList())
            .ToList();

        var (definition, truncated) = table.Kind switch
        {
            // TEXT_VC holds the whole text up to 4000 bytes; only a longer one costs a round trip of its own.
            TableKind.View when rows.FirstOrDefault(r => r.ViewBytes > 0) is { ViewText: { } text, ViewBytes: <= ViewTextVcBytes } =>
                (text.Trim(), false),
            TableKind.View when rows.Any(r => r.ViewBytes > 0) => await ReadLongDefinitionAsync(ViewDefinitionSql, parameters, cancellationToken),
            TableKind.MaterializedView => await ReadLongDefinitionAsync(MViewDefinitionSql, parameters, cancellationToken),
            _ => (null, false),
        };

        return new TableDetails(table, columns, primaryKey, uniqueKeys, isIot, definition, truncated)
        {
            PrimaryKeyEnforced = keys.Where(k => k.Type == "P").All(k => k.Enforced),
            EnabledUniqueKeys = [.. keys.Where(k => k.Type == "U" && k.Enabled).GroupBy(k => k.Name).Select(g => (IReadOnlyList<string>)[.. g.Select(k => k.Column)])],
        };
    }

    /// <summary>One row of <see cref="KeysAndKindSql"/>.</summary>
    private sealed record KindRow(
        (string Type, string Name, string Column, bool Enforced, bool Enabled)? Key = null, string? IotType = null, string? ViewText = null, long ViewBytes = 0);

    /// <summary>A view's or materialized view's text from its LONG column; truncated if it fills the fetch size.</summary>
    private Task<(string? Text, bool Truncated)> ReadLongDefinitionAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(sql, parameters, async (reader, ct) =>
        {
            if (!await reader.ReadAsync(ct) || reader.IsDBNull(0))
            {
                return ((string?)null, false);
            }

            // TEXT_LENGTH counts bytes, so compare with the fetch limit instead (multi-byte text would look truncated).
            var raw = reader.GetString(0);
            return (raw.Trim(), raw.Length >= OracleSession.LongFetchSize);
        }, cancellationToken);

    // ---- reading the shared select lists ----

    /// <summary>
    /// Columns as <see cref="TableDetails.Columns"/> has them, from their internal order (WP-119): of a table the visible ones by
    /// their column id – not the internal order once one was made visible again –, then the invisible ones, whose positions go
    /// on counting. A view keeps the internal order: its column list has to fit its query. A
    /// materialized view has no invisible column (Oracle 23 refuses every way to one: ORA-54042, ORA-42067, ORA-00907).
    /// </summary>
    private static IReadOnlyList<ColumnInfo> InOrder(IReadOnlyList<ColumnInfo>? read, TableKind kind)
    {
        if (read is null)
        {
            return [];
        }

        var last = read.Where(c => !c.IsInvisible).Select(c => c.Position).DefaultIfEmpty().Max();
        var numbered = read.Select(c => c.IsInvisible ? c with { Position = ++last } : c).ToList();
        return kind == TableKind.View ? numbered : [.. numbered.OrderBy(c => c.Position)];
    }

    /// <summary>Columns by table name in internal order (statements over <see cref="ColumnFields"/>); <see cref="InOrder"/> sorts them.</summary>
    private Task<Dictionary<string, List<ColumnInfo>>> ReadColumnsByTableAsync(
        string sql, IReadOnlyList<QueryParameter> parameters, bool many, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(sql, parameters, async (reader, ct) =>
        {
            if (many)
            {
                FetchManyRows(reader);
            }
            else
            {
                FetchRows(reader, TableColumnsFetched); // DATA_DEFAULT is LONG: seven rows to a default fetch (WP-86)
            }

            var result = new Dictionary<string, List<ColumnInfo>>(StringComparer.Ordinal);
            while (await reader.ReadAsync(ct))
            {
                var list = ListOf(result, reader.GetString(ColumnsTableOrdinal));
                list.Add(ReadColumn(reader));
            }

            return result;
        }, cancellationToken);

    /// <summary>One row over <see cref="ColumnFields"/>.</summary>
    private static ColumnInfo ReadColumn(DbDataReader reader)
    {
        var dataType = reader.GetString(1);
        var charSemantics = !reader.IsDBNull(2) && reader.GetString(2) == "C";
        var charLength = Int(reader, 3);
        var dataLength = Int(reader, 4);
        int? length = dataType switch
        {
            "VARCHAR2" or "CHAR" => charSemantics ? charLength : dataLength,
            "NVARCHAR2" or "NCHAR" => charLength,
            "RAW" => dataLength,
            _ => null,
        };

        var defaultText = reader.IsDBNull(9) ? null : reader.GetString(9).Trim() is { Length: > 0 } d ? d : null;
        return new ColumnInfo(
            Name: reader.GetString(0),
            DataType: dataType,
            Length: length,
            CharSemantics: charSemantics,
            Precision: Int(reader, 5),
            Scale: Int(reader, 6),
            Nullable: reader.GetString(7) == "Y",
            IsIdentity: !reader.IsDBNull(8),
            Default: defaultText,
            Position: Int(reader, 10) ?? 0, // an invisible column has none: InOrder
            Comment: Text(reader, 11),
            IsVirtual: Text(reader, 12) == "YES",
            DefaultOnNull: Text(reader, 13) == "YES",
            IdentityAlways: Text(reader, 8) == "ALWAYS",
            IsInvisible: Text(reader, ColumnsHiddenOrdinal) == "YES",
            DefaultNotRead: defaultText is null && Int(reader, ColumnsDefaultLengthOrdinal) > 0);
    }

    /// <summary>One row of <see cref="ConstraintsSelect"/>; the column lists are keyed by constraint name.</summary>
    private static ConstraintInfo ReadConstraint(
        DbDataReader reader, Dictionary<string, IReadOnlyList<string>> columns, Dictionary<string, IReadOnlyList<string>> referenced)
    {
        var name = reader.GetString(0);
        var type = reader.GetString(1) switch
        {
            "P" => ConstraintType.PrimaryKey,
            "U" => ConstraintType.Unique,
            "R" => ConstraintType.ForeignKey,
            "C" => ConstraintType.Check,
            "V" => ConstraintType.ViewCheckOption,
            "O" => ConstraintType.ViewReadOnly,
            _ => ConstraintType.Other,
        };
        return new ConstraintInfo(
            Name: name,
            Type: type,
            Columns: columns.GetValueOrDefault(name) ?? [],
            Condition: type == ConstraintType.Check ? Text(reader, 2)?.Trim() : null,
            References: Text(reader, 3) is { } refOwner && Text(reader, 4) is { } refTable ? new TableRef(refOwner, refTable) : null,
            ReferencedColumns: referenced.GetValueOrDefault(name) ?? [],
            DeleteRule: type == ConstraintType.ForeignKey ? Text(reader, 5) : null,
            Enabled: Text(reader, 6) == "ENABLED",
            Validated: Text(reader, 7) == "VALIDATED",
            Deferrable: Text(reader, 8) == "DEFERRABLE",
            InitiallyDeferred: Text(reader, 9) == "DEFERRED",
            GeneratedName: Text(reader, 10) == "GENERATED NAME");
    }

    /// <summary>Index columns by (index owner, index name), expressions and descending columns resolved.</summary>
    private async Task<ILookup<(string Owner, string Index), IndexColumn>> ReadIndexColumnsAsync(
        string columnsSql, string expressionsSql, IReadOnlyList<QueryParameter> parameters, bool many, CancellationToken cancellationToken)
    {
        var columns = await session.ReadListAsync(columnsSql, parameters, reader =>
            (Owner: reader.GetString(0), Index: reader.GetString(1), Column: reader.GetString(2), Position: Int(reader, 3) ?? 0,
             Descending: Text(reader, 4) == "DESC"), cancellationToken, many);

        var expressions = (await session.ReadListAsync(expressionsSql, parameters, reader =>
                (Key: (Owner: reader.GetString(0), Index: reader.GetString(1), Position: Int(reader, 2) ?? 0), Expression: Text(reader, 3)),
                cancellationToken))
            .Where(e => e.Expression is not null)
            .ToDictionary(e => e.Key, e => e.Expression!.Trim());

        return columns.ToLookup(c => (c.Owner, c.Index), c =>
            expressions.TryGetValue((c.Owner, c.Index, c.Position), out var expression)
                ? IndexColumnOf(expression, c.Descending)
                : new IndexColumn(c.Column, false, c.Descending));
    }

    /// <summary>One row of <see cref="IndexesSelect"/>.</summary>
    private static IndexInfo ReadIndex(DbDataReader reader, ILookup<(string Owner, string Index), IndexColumn> columnsByIndex)
    {
        var owner = reader.GetString(0);
        var name = reader.GetString(1);
        return new IndexInfo(
            Owner: owner,
            Name: name,
            IndexType: reader.GetString(2),
            Unique: Text(reader, 3) == "UNIQUE",
            Status: Text(reader, 4) ?? "N/A",
            Columns: columnsByIndex[(owner, name)].ToList(),
            Tablespace: Text(reader, 5),
            Partitioned: Text(reader, 6) == "YES",
            Visible: Text(reader, 7) != "INVISIBLE");
    }

    /// <summary>A descending column is stored as the quoted column name ("NAME"); anything else is a real expression.</summary>
    private static IndexColumn IndexColumnOf(string expression, bool descending) =>
        expression.Length > 2 && expression[0] == '"' && expression[^1] == '"' && expression.IndexOf('"', 1) == expression.Length - 1
            ? new IndexColumn(expression[1..^1], false, descending)
            : new IndexColumn(expression, true, descending);

    /// <summary>Two-column rows (key, value) as value lists by key, in row order.</summary>
    private async Task<Dictionary<string, IReadOnlyList<string>>> ReadNameListsAsync(
        string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken, bool many = false) =>
        (await session.ReadListAsync(sql, parameters, reader => (Key: reader.GetString(0), Value: reader.GetString(1)), cancellationToken, many))
            .GroupBy(r => r.Key)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(r => r.Value).ToList());

    private static List<T> ListOf<T>(Dictionary<string, List<T>> lists, string key)
    {
        if (!lists.TryGetValue(key, out var list))
        {
            lists[key] = list = [];
        }

        return list;
    }
}
