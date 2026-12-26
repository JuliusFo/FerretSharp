using System.Globalization;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Oracle.OracleReading;

namespace FerretSharp.Core.Oracle;

/// <summary>The details views of one object (v1.7): info, constraints, indexes, dependencies, DDL.</summary>
public sealed partial class OracleSchemaReader
{
    // A materialized view is TABLE and MATERIALIZED VIEW in ALL_OBJECTS; its container table carries the statistics.
    // Its comment lives in ALL_MVIEW_COMMENTS.
    private const string ObjectInfoSql = """
        SELECT o.status, o.created, o.last_ddl_time,
               (SELECT c.comments FROM all_tab_comments c
                 WHERE c.owner = o.owner AND c.table_name = o.object_name AND ROWNUM = 1) AS table_comment,
               (SELECT c.comments FROM all_mview_comments c
                 WHERE c.owner = o.owner AND c.mview_name = o.object_name AND ROWNUM = 1) AS mview_comment,
               t.num_rows, t.last_analyzed, t.tablespace_name, t.partitioned, t.temporary
          FROM all_objects o
          LEFT JOIN all_tables t ON t.owner = o.owner AND t.table_name = o.object_name
         WHERE o.owner = :owner AND o.object_name = :name AND o.object_type = :object_type
        """;

    private const string ConstraintsSql = $"""
        {ConstraintsSelect}
           AND c.table_name = :name
         ORDER BY {ConstraintOrder}
        """;

    private const string ConstraintColumnsSql = $"""
        {ConstraintColumnsSelect} AND table_name = :name
         ORDER BY constraint_name, position
        """;

    private const string ReferencedColumnsSql = $"""
        {ReferencedColumnsSelect}
           AND c.table_name = :name
         ORDER BY c.constraint_name, rc.position
        """;

    private const string IndexesSql = $"""
        {IndexesSelect}
           AND table_name = :name
         ORDER BY index_name
        """;

    private const string IndexColumnsSql = $"""
        {IndexColumnsSelect}
           AND table_name = :name
         ORDER BY index_owner, index_name, column_position
        """;

    private const string IndexExpressionsSql = $"""
        {IndexExpressionsSelect}
           AND table_name = :name
        """;

    private const string ColumnStatisticsSql = """
        SELECT column_name, num_distinct, num_nulls, last_analyzed, histogram
          FROM all_tab_col_statistics
         WHERE owner = :owner AND table_name = :name
        """;

    // STANDARD/DBMS_STANDARD are referenced by everything and say nothing; a materialized view depends on its container table of the same
    // name – it does not use itself (R29).
    private const string UsesSql = """
        SELECT DISTINCT d.referenced_owner, d.referenced_name, d.referenced_type, o.status, NULL
          FROM all_dependencies d
          LEFT JOIN all_objects o
            ON o.owner = d.referenced_owner AND o.object_name = d.referenced_name AND o.object_type = d.referenced_type
         WHERE d.owner = :owner AND d.name = :name AND d.type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW')
           AND d.referenced_link_name IS NULL
           AND d.referenced_type <> 'NON-EXISTENT'
           AND NOT (d.referenced_owner = 'SYS' AND d.referenced_name IN ('STANDARD', 'DBMS_STANDARD'))
           AND NOT (d.referenced_owner = :owner AND d.referenced_name = :name)
         ORDER BY d.referenced_type, d.referenced_owner, d.referenced_name
        """;

    private const string UsedBySql = """
        SELECT DISTINCT d.owner, d.name, d.type, o.status, NULL
          FROM all_dependencies d
          LEFT JOIN all_objects o ON o.owner = d.owner AND o.object_name = d.name AND o.object_type = d.type
         WHERE d.referenced_owner = :owner AND d.referenced_name = :name
           AND d.referenced_type IN ('TABLE', 'VIEW', 'MATERIALIZED VIEW')
           AND NOT (d.owner = :owner AND d.name = :name AND d.type = 'MATERIALIZED VIEW')
         ORDER BY d.type, d.owner, d.name
        """;

    // Constraint names are unique per owner (names Oracle generated are left out, nobody types them); index names too, in a
    // namespace of their own – a table may be named like an index (ORA-00955 only between indexes). The table's own indexes
    // are the designer's to rename.
    private const string NamesElsewhereSql = """
        SELECT 'C', constraint_name
          FROM all_constraints
         WHERE owner = :owner AND table_name <> :name AND generated = 'USER NAME' AND constraint_name NOT LIKE 'BIN$%'
        UNION ALL
        SELECT 'I', index_name
          FROM all_indexes
         WHERE owner = :owner AND NOT (table_owner = :owner AND table_name = :name) AND index_name NOT LIKE 'BIN$%'
        """;

    // WP-67: N choosable, D default and Q quota (own schema only), U unlimited, I/S/T where the table's indexes, the owner's
    // indexes and tables lie, B the table's own tablespace, G a global temporary table. Partitioned and temporary objects
    // name no tablespace; LOB indexes follow their LOB.
    private const string TablespacesSql = """
        SELECT 'N', tablespace_name, 0 FROM user_tablespaces WHERE contents = 'PERMANENT' AND status = 'ONLINE'
        UNION ALL
        SELECT 'D', default_tablespace, 0 FROM user_users WHERE username = :owner
        UNION ALL
        SELECT 'Q', tablespace_name, 0 FROM user_ts_quotas WHERE max_bytes <> 0 AND USER = :owner
        UNION ALL
        SELECT 'U', privilege, 0 FROM session_privs WHERE privilege = 'UNLIMITED TABLESPACE'
        UNION ALL
        SELECT 'I', tablespace_name, COUNT(*)
          FROM all_indexes
         WHERE table_owner = :owner AND table_name = :name AND index_type <> 'LOB' AND tablespace_name IS NOT NULL AND dropped = 'NO'
         GROUP BY tablespace_name
        UNION ALL
        SELECT 'S', tablespace_name, COUNT(*)
          FROM all_indexes
         WHERE owner = :owner AND index_type <> 'LOB' AND tablespace_name IS NOT NULL AND dropped = 'NO'
         GROUP BY tablespace_name
        UNION ALL
        SELECT 'T', tablespace_name, COUNT(*)
          FROM all_tables
         WHERE owner = :owner AND tablespace_name IS NOT NULL AND temporary = 'N' AND dropped = 'NO'
         GROUP BY tablespace_name
        UNION ALL
        SELECT 'B', tablespace_name, 0 FROM all_tables WHERE owner = :owner AND table_name = :name AND tablespace_name IS NOT NULL
        UNION ALL
        SELECT 'G', table_name, 0 FROM all_tables WHERE owner = :owner AND table_name = :name AND temporary = 'Y'
        """;

    // A function call in a plain query: DBMS_METADATA only reads. Object type names use underscores here.
    private const string DdlSql = "SELECT DBMS_METADATA.GET_DDL(:object_type, :name, :owner) FROM DUAL";

    public Task<ObjectInfo> GetObjectInfoAsync(TableSummary table, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(ObjectInfoSql, [new("owner", table.Owner), new("name", table.Name), new("object_type", table.Kind.ObjectType())], async (reader, ct) =>
        {
            if (!await reader.ReadAsync(ct))
            {
                return new ObjectInfo("N/A", null, null, null, null, null, null, false, false);
            }

            return new ObjectInfo(
                Status: reader.GetString(0),
                Created: Date(reader, 1),
                LastDdl: Date(reader, 2),
                Comment: (table.Kind == TableKind.MaterializedView ? Text(reader, 4) : null) ?? Text(reader, 3),
                NumRows: reader.IsDBNull(5) ? null : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
                LastAnalyzed: Date(reader, 6),
                Tablespace: Text(reader, 7),
                Partitioned: Text(reader, 8) == "YES",
                Temporary: Text(reader, 9) == "Y");
        }, cancellationToken);

    public async Task<IReadOnlyList<ConstraintInfo>> GetConstraintsAsync(TableRef table, CancellationToken cancellationToken)
    {
        QueryParameter[] parameters = [new("owner", table.Owner), new("name", table.Name)];
        var columns = await ReadNameListsAsync(ConstraintColumnsSql, parameters, cancellationToken);
        var referenced = await ReadNameListsAsync(ReferencedColumnsSql, parameters, cancellationToken);
        return await session.ReadListAsync(ConstraintsSql, parameters, reader => ReadConstraint(reader, columns, referenced), cancellationToken);
    }

    public async Task<IReadOnlyList<IndexInfo>> GetIndexesAsync(TableRef table, CancellationToken cancellationToken)
    {
        QueryParameter[] parameters = [new("owner", table.Owner), new("name", table.Name)];
        var columnsByIndex = await ReadIndexColumnsAsync(IndexColumnsSql, IndexExpressionsSql, parameters, many: false, cancellationToken);
        return await session.ReadListAsync(IndexesSql, parameters, reader => ReadIndex(reader, columnsByIndex), cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnStatistics>> GetColumnStatisticsAsync(TableRef table, CancellationToken cancellationToken) =>
        await session.ReadListAsync(ColumnStatisticsSql, [new("owner", table.Owner), new("name", table.Name)],
            reader => new ColumnStatistics(reader.GetString(0), Long(reader, 1), Long(reader, 2), Date(reader, 3), Text(reader, 4)),
            cancellationToken, many: true);

    public async Task<SchemaNames> GetNamesElsewhereAsync(TableRef table, CancellationToken cancellationToken)
    {
        var names = await session.ReadListAsync(NamesElsewhereSql, [new("owner", table.Owner), new("name", table.Name)],
            reader => (Kind: reader.GetString(0), Name: reader.GetString(1)), cancellationToken, many: true);
        return new SchemaNames(
            names.Where(n => n.Kind == "C").Select(n => n.Name).ToHashSet(StringComparer.Ordinal),
            names.Where(n => n.Kind == "I").Select(n => n.Name).ToHashSet(StringComparer.Ordinal));
    }

    public async Task<Tablespaces> GetTablespacesAsync(TableRef table, CancellationToken cancellationToken)
    {
        var rows = await session.ReadListAsync(TablespacesSql, [new("owner", table.Owner), new("name", table.Name)],
            reader => (Kind: reader.GetString(0), Name: reader.GetString(1), Count: Int(reader, 2) ?? 0), cancellationToken);
        List<string> Names(string kind) => rows.Where(r => r.Kind == kind).Select(r => r.Name).ToList();
        List<TablespaceUse> Uses(string kind) => rows.Where(r => r.Kind == kind).Select(r => new TablespaceUse(r.Name, r.Count)).ToList();
        var own = Names("D").FirstOrDefault();
        return new Tablespaces(
            Names("N").Order(StringComparer.Ordinal).ToList(),
            own,
            own is null || Names("U").Count > 0 ? null : Names("Q").ToHashSet(StringComparer.Ordinal),
            Uses("I"),
            Uses("S"),
            Uses("T"))
        {
            TableTablespace = Names("B").FirstOrDefault(),
            TemporaryTable = Names("G").Count > 0,
        };
    }

    public async Task<ObjectDependencies> GetDependenciesAsync(TableSummary table, CancellationToken cancellationToken)
    {
        QueryParameter[] parameters = [new("owner", table.Owner), new("name", table.Name)];
        var uses = await ReadDependenciesAsync(UsesSql, parameters, cancellationToken);
        var usedBy = await ReadDependenciesAsync(UsedBySql, parameters, cancellationToken);
        return new ObjectDependencies(uses, usedBy);
    }

    public Task<string> GetDdlAsync(TableSummary table, CancellationToken cancellationToken)
    {
        var objectType = table.Kind.ObjectType().Replace(' ', '_');
        return session.ExecuteReaderAsync(DdlSql, [new("object_type", objectType), new("name", table.Name), new("owner", table.Owner)], async (reader, ct) =>
            await reader.ReadAsync(ct) && !reader.IsDBNull(0) ? reader.GetString(0).Trim() : "", cancellationToken);
    }

    private async Task<IReadOnlyList<DependencyInfo>> ReadDependenciesAsync(
        string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken) =>
        await session.ReadListAsync(sql, parameters, reader =>
            new DependencyInfo(Text(reader, 0) ?? "", reader.GetString(1), reader.GetString(2), Text(reader, 3)) { Link = Text(reader, 4) }, cancellationToken);
}
