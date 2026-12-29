using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace FerretSharp.Core.Oracle;

/// <summary>Reads pages of table data. Read-only; writing comes with WP-09 (FlushAsync).</summary>
/// <param name="asOf">The SCN every table is read at (<see cref="IDataAccess.AsOf"/>, WP-78); null for now.</param>
public sealed class OracleDataAccess(OracleSession session, long? asOf = null) : IDataAccess
{
    public IDataAccess AsOf(long scn) => new OracleDataAccess(session, scn);

    /// <summary>
    /// A read of the table statements: never repeated in a new snapshot when it reads <c>AS OF SCN</c> – ORA-01555/01466 of a
    /// flashback query mean the undo does not reach back or the table was rewritten, a new snapshot fixes neither (WP-44).
    /// </summary>
    private Task<T> ReadAsync<T>(QuerySpec query, Func<DbDataReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(query.Sql, query.Parameters, read, OracleSession.WholeLobs, cancellationToken, repeatInNewSnapshot: asOf is null);

    /// <remarks>
    /// In a locked session the first page of a query starts a new snapshot (new query, filter, sort, F5 – current
    /// data); further pages stay in it, so paging neither repeats nor skips rows when data changes meanwhile.
    /// </remarks>
    public async Task<RowPage> ReadPageAsync(
        TableDetails table,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        PageSpec page,
        CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildSelect(table, filters, sorts, page, asOf);
        if (page.NewSnapshot ?? page.Offset == 0)
        {
            await session.RefreshSnapshotAsync(cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        TransactionInfo? read = null;
        var rows = await ReadAsync(new QuerySpec(query.Sql, query.Parameters), async (reader, ct) =>
        {
            read = session.Transaction; // while the session is held: another tab waiting for it starts a new snapshot right after (A24)
            var result = new List<RowData>(page.Limit);
            var oracle = OracleReading.Oracle(reader);
            // WP-86: the block in one fetch after the execute. With the default 256 KB, 500 rows of a table with 73 columns
            // (18 817 bytes a row at most) took 35 round trips, about 3 s over a VPN; now two.
            OracleReading.FetchRows(reader, page.Limit + 1);
            while (await reader.ReadAsync(ct))
            {
                result.Add(ReadRow(oracle, query, table));
            }

            return result;
        }, cancellationToken);

        // Read AS OF SCN, the rows are of that point, not of the snapshot (the time travel tab shows its own time).
        var snapshot = asOf is null && read is { Mode: TransactionMode.ReadOnly } transaction ? transaction.StartedAt : null;
        return new RowPage(rows, rows.Count < page.Limit, stopwatch.Elapsed, snapshot);
    }

    public async Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildCount(table, filters, asOf);
        return await ReadAsync(query, async (reader, ct) =>
        {
            await reader.ReadAsync(ct);
            return Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
        }, cancellationToken);
    }

    /// <remarks>Like <see cref="ReadPageAsync"/>: the first page starts a new snapshot in a locked session, later pages stay in it.</remarks>
    public async Task<SqlPage> ReadSqlAsync(QuerySpec query, int skip, int take, CancellationToken cancellationToken)
    {
        if (skip == 0)
        {
            await session.RefreshSnapshotAsync(cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        // Only a preview of each LOB comes with the row, its length too (review 3.40.0, A12): the page keeps nothing else.
        // Measured against Oracle 23, 500 rows with a 32 KB CLOB: 124 ms whole, 15 ms with the preview – both 2 round trips;
        // without any prefetch every LOB cost two round trips more.
        var (columns, rows, last) = await session.ExecuteReaderAsync(query.Sql, query.Parameters, async (reader, ct) =>
        {
            var oracle = OracleReading.Oracle(reader);
            var columns = SqlColumnsOf(oracle);
            OracleReading.FetchRows(reader, skip + take + 1); // WP-86: the page and the rows skipped to reach it, as in the grid
            for (var skipped = 0; skipped < skip; skipped++)
            {
                if (!await reader.ReadAsync(ct))
                {
                    return (columns, new List<IReadOnlyList<object?>>(), true);
                }
            }

            var rows = new List<IReadOnlyList<object?>>(Math.Min(take, 1000));
            var unreadable = new HashSet<int>();
            while (rows.Count < take && await reader.ReadAsync(ct))
            {
                rows.Add(ReadSqlRow(oracle, columns, unreadable));
            }

            // One row more tells whether this was the last page.
            return (columns, rows, rows.Count < take || !await reader.ReadAsync(ct));
        }, QueryBuilder.ClobPreviewLength, cancellationToken, longScan: query.LongScan);

        var snapshot = session.Transaction is { Mode: TransactionMode.ReadOnly } transaction ? transaction.StartedAt : null;
        return new SqlPage(columns, rows, last, stopwatch.Elapsed, snapshot);
    }

    public Task ReadAllAsync(
        TableDetails table,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        RowBlockHandler onBlock,
        CancellationToken cancellationToken) =>
        ReadTableAllAsync(table, QueryBuilder.BuildSelectAll(table, filters, sorts, asOf), onBlock, cancellationToken);

    public Task ReadColumnAllAsync(
        TableDetails table,
        IReadOnlyList<int> columns,
        RowFilter filters,
        IReadOnlyList<SortSpec> sorts,
        bool distinct,
        RowBlockHandler onBlock,
        CancellationToken cancellationToken) =>
        ReadTableAllAsync(table, QueryBuilder.BuildColumnValues(table, columns, filters, sorts, distinct, asOf), onBlock, cancellationToken);

    /// <summary>Every row of a query on a table, block by block (all rows WP-54, all values of a column WP-57).</summary>
    private Task ReadTableAllAsync(TableDetails table, SelectQuery query, RowBlockHandler onBlock, CancellationToken cancellationToken) =>
        session.ExecuteStreamingReaderAsync(query.Sql, query.Parameters, (reader, nested, ct) =>
            ReadBlocksAsync(reader, oracle => ReadRow(oracle, query, table), nested, onBlock, asOf, ct),
            OracleSession.WholeLobs, cancellationToken, repeatInNewSnapshot: asOf is null);

    public Task ReadSqlAllAsync(QuerySpec query, IReadOnlyList<string> columns, RowBlockHandler onBlock, CancellationToken cancellationToken) =>
        session.ExecuteStreamingReaderAsync(query.Sql, query.Parameters, (reader, nested, ct) =>
        {
            var oracle = OracleReading.Oracle(reader);
            var read = SqlColumnsOf(oracle);
            // The same statement, but the schema may have changed since (a column dropped, SELECT * picking up a new one):
            // the export's columns would no longer fit.
            if (!read.Select(c => c.Name).SequenceEqual(columns, StringComparer.Ordinal))
            {
                throw new RefusedException(DataText.ExportResultChanged);
            }

            var unreadable = new HashSet<int>();
            return ReadBlocksAsync(reader, r => new RowData(RowKey.None.Instance, ReadSqlRow(r, read, unreadable)), nested, onBlock, asOf: null, ct);
        }, QueryBuilder.ClobPreviewLength, cancellationToken);

    /// <summary>
    /// The rows of an open reader in blocks of <see cref="IDataAccess.BlockSize"/>, fetched in large portions (thousands of
    /// rows over a VPN); stops when <paramref name="onBlock"/> returns false. Before the first block leaves, the session may
    /// still repeat the query in a new snapshot (<see cref="OracleSession.NestedReader.HandingOn"/>).
    /// </summary>
    private static async Task<bool> ReadBlocksAsync(
        DbDataReader reader, Func<OracleDataReader, RowData> readRow, OracleSession.NestedReader nested, RowBlockHandler onBlock,
        long? asOf, CancellationToken cancellationToken)
    {
        OracleReading.FetchManyRows(reader);
        var oracle = OracleReading.Oracle(reader);
        var lookup = new NestedLookup(nested, asOf);
        var block = new List<RowData>(IDataAccess.BlockSize);
        while (await reader.ReadAsync(cancellationToken))
        {
            block.Add(readRow(oracle));
            if (block.Count < IDataAccess.BlockSize)
            {
                continue;
            }

            nested.HandingOn();
            if (!await onBlock(block, lookup, cancellationToken))
            {
                return false;
            }

            block = new List<RowData>(IDataAccess.BlockSize);
        }

        nested.HandingOn();
        return block.Count == 0 || await onBlock(block, lookup, cancellationToken);
    }

    /// <summary>The columns of a free query's result, with their origin (WP-48).</summary>
    private static List<SqlColumn> SqlColumnsOf(OracleDataReader reader)
    {
        var schema = reader.GetSchemaTable();
        return Enumerable.Range(0, reader.FieldCount)
            .Select(i => new SqlColumn(reader.GetName(i), ColumnOf(reader, i, schema?.Rows[i]), OriginOf(schema?.Rows[i]))).ToList();
    }

    /// <summary>
    /// A row of a free query; LOBs as in the table grid: a preview and the length (free queries cannot be rewritten to
    /// DBMS_LOB.SUBSTR like generated ones; the prefetch brings what is needed).
    /// </summary>
    /// <param name="unreadable">Columns whose type the driver cannot read, found by the rows before: their values are not tried again.</param>
    private static object?[] ReadSqlRow(OracleDataReader reader, IReadOnlyList<SqlColumn> columns, HashSet<int> unreadable)
    {
        var values = new object?[columns.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.IsDBNull(i) ? null
                : ColumnCategories.Of(columns[i].Column) switch
                {
                    ColumnCategory.Clob => ClobPreview(reader, i),
                    ColumnCategory.Blob => BlobLength(reader, i),
                    ColumnCategory.Unsupported => ReadUnsupported(reader, i, columns[i].Column, unreadable),
                    _ => ReadValue(reader, i, columns[i].Column),
                };
        }

        return values;
    }

    public async Task<ExecutionPlan> ExplainActualAsync(QuerySpec query, bool wholeResult, CancellationToken cancellationToken)
    {
        // Rights first: running a long query to find out afterwards that the plan cannot be read would waste the wait.
        try
        {
            await session.ExecuteReaderAsync(OraclePlans.RightsProbe, [], async (reader, ct) => await reader.ReadAsync(ct), cancellationToken);
        }
        catch (DatabaseException ex) when (ex.IsAny(OracleErrorCodes.MissingRights))
        {
            throw new PlanUnavailableException(OracleText.ActualPlanNoRights, ex);
        }

        var hinted = Plans.WithStatistics(query.Sql);
        await session.RefreshSnapshotAsync(cancellationToken); // a fresh run, like a new query in the grid
        // The rows are only counted: no LOB of them comes along (review 3.44.0, A6 – "whole result" fetched every CLOB/BLOB).
        var fetched = await session.ExecuteReaderAsync(hinted, query.Parameters, async (reader, ct) =>
        {
            long rows = 0;
            while ((wholeResult || rows < IDataAccess.ActualPlanPageSize) && await reader.ReadAsync(ct))
            {
                rows++;
            }

            return rows;
        }, lobPrefetch: 0, cancellationToken, repeatInNewSnapshot: asOf is null);

        var sqlId = Plans.SqlId(hinted);
        var (child, steps) = await OraclePlans.ReadActualAsync(session, sqlId, cancellationToken);
        return new ExecutionPlan(PlanSource.Actual, hinted, steps, sqlId, child, wholeResult, fetched);
    }

    /// <summary>
    /// A column of a free query as <see cref="ColumnInfo"/>, so it formats like a table column: the Oracle type name
    /// from the driver's type, precision and scale from the reader's schema.
    /// </summary>
    internal static ColumnInfo ColumnOf(OracleDataReader reader, int ordinal, System.Data.DataRow? schema)
    {
        int? Int(string name) => schema?[name] is int value ? value : schema?[name] is short small ? small : null;
        var precision = Int("NumericPrecision");
        var scale = Int("NumericScale");
        var size = Int("ColumnSize");
        // The driver calls a ROWID a VARCHAR2; Oracle does not sort it as a text (measured: 256 of 300 rows elsewhere).
        var dataType = schema?.Table.Columns.Contains("IsRowID") == true && schema["IsRowID"] is true ? "ROWID" : DataTypeName(reader.GetDataTypeName(ordinal), scale);
        // NUMBER without precision reports 0 (or 38) and scale -127/0: unknown, as ALL_TAB_COLUMNS would have it.
        if (dataType == "NUMBER" && precision is 0 or 38)
        {
            precision = null;
            scale = scale is 0 ? 0 : null;
        }

        return new ColumnInfo(reader.GetName(ordinal), dataType,
            OracleTypes.HasLength(dataType) ? size : null, CharSemantics: false,
            dataType is "NUMBER" ? precision : null, dataType is "NUMBER" or "FLOAT" ? (scale is < 0 ? null : scale) : scale,
            Nullable: schema?["AllowDBNull"] is not false, IsIdentity: false, Default: null, Position: ordinal + 1);
    }

    /// <summary>
    /// The origin the driver reports (WP-48): read on the client from the statement, without <c>CommandBehavior.KeyInfo</c>
    /// (that costs two round trips more and only adds whether a column is a key). Null for an expression.
    /// </summary>
    internal static SqlColumnOrigin? OriginOf(System.Data.DataRow? schema)
    {
        string? Text(string name) => schema?.Table.Columns.Contains(name) == true && schema[name] is string { Length: > 0 } text ? text : null;
        return Text("BaseColumnName") is { } column ? new SqlColumnOrigin(Text("BaseSchemaName"), Text("BaseTableName"), column) : null;
    }

    /// <summary>ODP.NET type names (<c>Decimal</c>, <c>TimeStampTZ</c>) as Oracle names (<c>NUMBER</c>, <c>TIMESTAMP(6) WITH TIME ZONE</c>).</summary>
    internal static string DataTypeName(string driverType, int? scale) => driverType switch
    {
        "Decimal" or "Int16" or "Int32" or "Int64" or "Byte" or "Double" or "Single" => "NUMBER",
        "BinaryDouble" => "BINARY_DOUBLE",
        "BinaryFloat" => "BINARY_FLOAT",
        "Varchar2" => "VARCHAR2",
        "NVarchar2" => "NVARCHAR2",
        "Char" => "CHAR",
        "NChar" => "NCHAR",
        "Date" => "DATE",
        "TimeStamp" => $"TIMESTAMP({scale ?? 6})",
        "TimeStampTZ" => $"TIMESTAMP({scale ?? 6}) WITH TIME ZONE",
        "TimeStampLTZ" => $"TIMESTAMP({scale ?? 6}) WITH LOCAL TIME ZONE",
        "IntervalDS" => "INTERVAL DAY TO SECOND",
        "IntervalYM" => "INTERVAL YEAR TO MONTH",
        "Raw" => "RAW",
        "LongRaw" => "LONG RAW",
        "Long" => "LONG",
        "Clob" => "CLOB",
        "NClob" => "NCLOB",
        "Blob" => "BLOB",
        "Boolean" => "BOOLEAN",
        "XmlType" => "XMLTYPE",
        _ => driverType.ToUpperInvariant(),
    };

    public async Task<DatabasePoint> CurrentPointAsync(bool exact, CancellationToken cancellationToken)
    {
        await session.RefreshSnapshotAsync(cancellationToken); // in a locked session: now, not the start of the last snapshot
        return await session.ExecuteReaderAsync(exact ? QueryBuilder.ExactScnSql : QueryBuilder.CurrentScnSql, [], ReadPointAsync, cancellationToken);
    }

    public async Task<DatabasePoint> PointBackAsync(TimeSpan back, CancellationToken cancellationToken)
    {
        await session.RefreshSnapshotAsync(cancellationToken);
        var seconds = Math.Round((decimal)Math.Max(0, back.TotalSeconds), 3);
        return await session.ExecuteReaderAsync(QueryBuilder.ScnBackSql, [new QueryParameter("p_back", seconds, OracleTypeHint.Number)],
            ReadPointAsync, cancellationToken);
    }

    private static async Task<DatabasePoint> ReadPointAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        await reader.ReadAsync(cancellationToken);
        return new DatabasePoint(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), reader.IsDBNull(1) ? "" : reader.GetString(1))
        {
            At = reader.FieldCount > 2 ? OracleReading.Oracle(reader).GetDateTimeOffset(2) : null,
        };
    }

    public async Task<TimeSpan?> UndoReachAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await session.ExecuteReaderAsync(QueryBuilder.UndoReachSql, [], async (reader, ct) =>
                await reader.ReadAsync(ct) && !reader.IsDBNull(0)
                    ? TimeSpan.FromSeconds(Convert.ToDouble(reader.GetValue(0), CultureInfo.InvariantCulture))
                    : (TimeSpan?)null, cancellationToken);
        }
        catch (DatabaseException ex) when (ex.IsAny(OracleErrorCodes.MissingRights))
        {
            return null; // a hint only: without the right it is left out
        }
    }

    /// <summary>Whether a table allows row movement (its ROWIDs may change without the row changing).</summary>
    internal const string RowMovementSql = "SELECT row_movement FROM all_tables WHERE owner = :p_owner AND table_name = :p_table";

    public async Task<DiffRead> ReadDiffAsync(TableDetails table, IReadOnlyList<FilterCondition> filters, long scn, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildDiff(table, filters, scn, DataDiff.ReadLimit);
        await session.RefreshSnapshotAsync(cancellationToken);
        var (rows, more) = await session.ExecuteReaderAsync(query.Sql, query.Parameters, async (reader, ct) =>
        {
            OracleReading.FetchManyRows(reader);
            var oracle = OracleReading.Oracle(reader);
            var read = new List<DiffSideRow>();
            while (await reader.ReadAsync(ct))
            {
                if (read.Count == DataDiff.ReadLimit - 1)
                {
                    return (read, true); // the last row only tells there are more
                }

                var now = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture) == QueryBuilder.DiffSideNow;
                read.Add(new DiffSideRow(now, ReadRow(oracle, query.Columns, query.Omitted, query.HasRowId, query.RowKey, table, firstOrdinal: 1)));
            }

            return (read, false);
        }, OracleSession.WholeLobs, cancellationToken, repeatInNewSnapshot: false);

        var rowMovement = query.RowKey == RowKeyKind.RowId && table.Table.Kind == TableKind.Table
            && await session.ExecuteReaderAsync(RowMovementSql,
                [new QueryParameter("p_owner", table.Table.Owner, OracleTypeHint.Varchar2), new QueryParameter("p_table", table.Table.Name, OracleTypeHint.Varchar2)],
                async (reader, ct) => await reader.ReadAsync(ct) && !reader.IsDBNull(0) && reader.GetString(0) == "ENABLED", cancellationToken);
        return new DiffRead(rows, more, query.Omitted, query.RowKey, rowMovement);
    }

    public async Task<RowVersionsRead> ReadRowVersionsAsync(TableDetails table, RowKey.PrimaryKey key, long fromScn, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildRowVersions(table, key, fromScn, RowHistory.MaxVersions + 1);
        return await session.ExecuteReaderAsync(query.Sql, query.Parameters, async (reader, ct) =>
        {
            OracleReading.FetchRows(reader, RowHistory.MaxVersions + 1); // WP-86, as a block of the grid (review 3.86.0, A9)
            var oracle = OracleReading.Oracle(reader);
            var versions = new List<RowVersion>();
            while (await reader.ReadAsync(ct))
            {
                if (versions.Count == RowHistory.MaxVersions)
                {
                    return new RowVersionsRead(versions, true); // the last row only tells there are more
                }

                var kind = (reader.IsDBNull(2) ? null : reader.GetString(2)) switch
                {
                    "I" => RowVersionKind.Inserted,
                    "U" => RowVersionKind.Changed,
                    "D" => RowVersionKind.Deleted,
                    _ => RowVersionKind.Existing,
                };
                versions.Add(new RowVersion(
                    kind,
                    reader.IsDBNull(0) ? null : Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? null : oracle.GetDateTimeOffset(1),
                    ReadRow(oracle, query.Columns, omitted: null, query.HasRowId, query.RowKey, table, QueryBuilder.VersionColumns)));
            }

            return new RowVersionsRead(versions, false);
        }, OracleSession.WholeLobs, cancellationToken, repeatInNewSnapshot: false);
    }

    public Task<TimeSpan?> SinceDdlAsync(TableRef table, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(QueryBuilder.SinceDdlSql,
            [new QueryParameter("p_owner", table.Owner, OracleTypeHint.Varchar2), new QueryParameter("p_table", table.Name, OracleTypeHint.Varchar2)],
            async (reader, ct) => await reader.ReadAsync(ct) && !reader.IsDBNull(0)
                ? TimeSpan.FromSeconds(Convert.ToDouble(reader.GetValue(0), CultureInfo.InvariantCulture))
                : (TimeSpan?)null, cancellationToken);

    public async Task<LobRead> ReadLobAsync(TableDetails table, RowKey key, int column, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildSelectLob(table, key, column, asOf);
        return await ReadAsync(query, async (reader, ct) =>
        {
            if (!await reader.ReadAsync(ct))
            {
                return new LobRead(false, null);
            }

            // The session fetches LOBs completely: CLOB/NCLOB come as string, BLOB as byte[].
            return new LobRead(true, reader.IsDBNull(0) ? null : reader.GetValue(0));
        }, cancellationToken);
    }

    public Task RefreshSnapshotAsync(CancellationToken cancellationToken) => session.RefreshSnapshotAsync(cancellationToken);

    public async Task<IReadOnlyList<RowData>> ReadByKeysAsync(
        TableDetails table, IReadOnlyList<int>? keyColumns, IReadOnlyList<IReadOnlyList<object>> keys, bool wholeLobs, int? maxRows,
        CancellationToken cancellationToken)
    {
        var rows = new List<RowData>();
        foreach (var chunk in keys.Chunk(QueryBuilder.MaxLookupKeys))
        {
            if (rows.Count >= maxRows)
            {
                break;
            }

            var query = QueryBuilder.BuildRowsByKeys(table, keyColumns, chunk, wholeLobs, asOf);
            var room = maxRows - rows.Count;
            rows.AddRange(await ReadAsync(new QuerySpec(query.Sql, query.Parameters), async (reader, ct) =>
            {
                OracleReading.FetchRows(reader, Math.Min(chunk.Length, room ?? int.MaxValue) + 1); // WP-86, as a block of the grid (review 3.83.0, A19)
                var found = new List<RowData>();
                while (found.Count < (room ?? int.MaxValue) && await reader.ReadAsync(ct))
                {
                    found.Add(ReadRow(OracleReading.Oracle(reader), query, table));
                }

                return found;
            }, cancellationToken));
        }

        return rows;
    }

    public async Task<IReadOnlyList<Audit.AuditRowChange>> ReadAuditChangesAsync(
        TableDetails table, Audit.AuditVersions versions, IReadOnlyList<RowData> rows, Action? started, CancellationToken cancellationToken)
    {
        // A row without its base key (NULL in a copy of it) has no versions to compare; a new row has no key yet.
        var usable = rows.Where(r => r.Key is RowKey.PrimaryKey or RowKey.RowId && versions.KeyColumns.All(i => r.Values[i] is not null)).ToList();
        var byPrimaryKey = QueryBuilder.RowKeyOf(table) == RowKeyKind.PrimaryKey;
        var keyColumns = table.PrimaryKey.Select(table.IndexOf).ToList();
        var changes = new List<Audit.AuditRowChange>();
        foreach (var chunk in usable.Chunk(QueryBuilder.MaxLookupKeys))
        {
            IReadOnlyList<IReadOnlyList<object>> baseKeys =
                [.. chunk.Select(r => new RowKey.PrimaryKey([.. versions.KeyColumns.Select(i => r.Values[i])])).Distinct().Select(k => k.Values.Select(v => v!).ToList())];
            IReadOnlyList<IReadOnlyList<object>> rowKeys = [.. chunk.Select(r => r.Key switch
            {
                RowKey.PrimaryKey key => (IReadOnlyList<object>)[.. key.Values.Select(v => v!)],
                RowKey.RowId rowId => [rowId.Value],
                _ => throw new InvalidOperationException("Rows without a key were left out."),
            })];
            var query = QueryBuilder.BuildAuditChanges(table, versions, baseKeys, rowKeys);
            changes.AddRange(await session.ExecuteReaderAsync(query.Sql, query.Parameters, async (reader, ct) =>
            {
                var oracle = OracleReading.Oracle(reader);
                var found = new List<Audit.AuditRowChange>();
                while (await reader.ReadAsync(ct))
                {
                    // As ReadRow keys the rows asked for: a TIMESTAMP(8/9) with all digits (review of WP-85, the marks found no row).
                    RowKey key = byPrimaryKey
                        ? new RowKey.PrimaryKey([.. keyColumns.Select((c, i) => ReadKeyValue(oracle, i, table.Columns[c]))])
                        : new RowKey.RowId(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                    var at = byPrimaryKey ? keyColumns.Count : 1;
                    var first = Convert.ToInt64(reader.GetValue(at), CultureInfo.InvariantCulture) == 1;
                    var flags = first || reader.IsDBNull(at + 1) ? "" : reader.GetString(at + 1);
                    found.Add(new Audit.AuditRowChange(key, first, Enumerable.Range(0, Math.Min(flags.Length, versions.Compared.Count))
                        .Where(j => flags[j] == '1').Select(j => versions.Compared[j]).ToHashSet()));
                }

                return found;
            }, OracleSession.WholeLobs, cancellationToken, started));
        }

        return changes;
    }

    public async Task<IReadOnlyList<LookupRow>> LookupAsync(
        TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildLookup(target, keyColumn, displayColumns, keys, asOf);
        return await ReadAsync(query, LookupReader(target, keyColumn, displayColumns), cancellationToken);
    }

    private static Func<DbDataReader, CancellationToken, Task<IReadOnlyList<LookupRow>>> LookupReader(
        TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns)
    {
        var key = target.Columns[keyColumn];
        var display = displayColumns.Select(c => target.Columns[c]).ToList();
        return async (reader, ct) =>
        {
            var oracle = OracleReading.Oracle(reader);
            var rows = new List<LookupRow>();
            while (await reader.ReadAsync(ct))
            {
                var values = new object?[display.Count];
                for (var i = 0; i < display.Count; i++)
                {
                    values[i] = reader.IsDBNull(i + 1) ? null : ReadValue(oracle, i + 1, display[i]);
                }

                rows.Add(new LookupRow(ReadValue(oracle, 0, key)!, values));
            }

            return rows;
        };
    }

    /// <summary>Lookups while a whole read is open (WP-54): on its connection, inside the gate it holds.</summary>
    private sealed class NestedLookup(OracleSession.NestedReader nested, long? asOf) : IRowLookup
    {
        public Task<IReadOnlyList<LookupRow>> LookupAsync(
            TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, CancellationToken cancellationToken)
        {
            var query = QueryBuilder.BuildLookup(target, keyColumn, displayColumns, keys, asOf);
            return nested.ReadAsync(query.Sql, query.Parameters, LookupReader(target, keyColumn, displayColumns), cancellationToken);
        }
    }

    internal static RowData ReadRow(OracleDataReader reader, SelectQuery query, TableDetails table) =>
        ReadRow(reader, query.Columns, omitted: null, query.HasRowId, query.RowKey, table, firstOrdinal: 0);

    /// <param name="omitted">Columns not in the result (a diff, WP-44): NULL in the row.</param>
    /// <param name="firstOrdinal">Where the row's columns start (a diff's side comes first).</param>
    private static RowData ReadRow(
        OracleDataReader reader, IReadOnlyList<ResultColumn> columns, IReadOnlySet<int>? omitted, bool hasRowId, RowKeyKind rowKey, TableDetails table,
        int firstOrdinal)
    {
        var ordinal = firstOrdinal;
        string? rowId = null;
        if (hasRowId)
        {
            rowId = Convert.ToString(reader.GetValue(ordinal++), CultureInfo.InvariantCulture);
        }

        var values = new object?[columns.Count];
        var keyValues = rowKey == RowKeyKind.PrimaryKey ? new Dictionary<int, object>() : null;
        for (var i = 0; i < columns.Count; i++)
        {
            if (omitted?.Contains(i) == true)
            {
                continue;
            }

            var column = columns[i];
            switch (column.Projection)
            {
                case Projection.ClobPreview:
                    var preview = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
                    var clobLength = reader.IsDBNull(ordinal + 1) ? (long?)null : Convert.ToInt64(reader.GetValue(ordinal + 1), CultureInfo.InvariantCulture);
                    values[i] = clobLength is null ? null : new LobValue(preview ?? "", clobLength.Value);
                    ordinal += 2;
                    break;
                case Projection.BlobLength:
                    values[i] = reader.IsDBNull(ordinal) ? null : new LobValue(null, Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture));
                    ordinal++;
                    break;
                case Projection.NullMarker:
                    values[i] = Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture) == 0 ? null : new NotNullMarker(column.Column.DataType);
                    ordinal++;
                    break;
                default:
                    values[i] = reader.IsDBNull(ordinal) ? null : ReadValue(reader, ordinal, column.Column);
                    if (keyValues is not null && values[i] is not null && ColumnCategories.LosesFractionsWhenRead(column.Column)
                        && table.PrimaryKey.Contains(column.Column.Name))
                    {
                        keyValues[i] = ReadKeyValue(reader, ordinal, column.Column)!; // the key keeps all digits (WP-85)
                    }

                    ordinal++;
                    break;
            }
        }

        RowKey key = rowKey switch
        {
            RowKeyKind.PrimaryKey => new RowKey.PrimaryKey(
                table.PrimaryKey.Select(name => IndexOf(table, name) is var index && keyValues!.TryGetValue(index, out var exact) ? exact : values[index]).ToList()),
            RowKeyKind.RowId when rowId is not null => new RowKey.RowId(rowId),
            _ => RowKey.None.Instance,
        };

        return new RowData(key, values);
    }

    /// <summary>
    /// The first characters and the length of a CLOB/NCLOB, from what the prefetch brought (no round trip).
    /// <see cref="OracleClob.Length"/> counts bytes of UTF-16, two per character.
    /// </summary>
    private static LobValue ClobPreview(OracleDataReader reader, int ordinal)
    {
        using var clob = reader.GetOracleClob(ordinal);
        var characters = clob.Length / 2;
        var buffer = new char[(int)Math.Min(characters, QueryBuilder.ClobPreviewLength)];
        var read = buffer.Length == 0 ? 0 : clob.Read(buffer, 0, buffer.Length);
        return new LobValue(new string(buffer, 0, read), characters);
    }

    /// <summary>A locked LOB against what the row should hold: whole only where that can be equal (<see cref="IWriteSession.LockAsync"/>).</summary>
    internal static object? ReadLobToCompare(OracleDataReader reader, int ordinal, ColumnInfo column, object? expected)
    {
        var lob = ColumnCategories.Of(column) == ColumnCategory.Blob ? BlobLength(reader, ordinal) : ClobPreview(reader, ordinal);
        return expected switch
        {
            string text when text.Length == lob.Length => ReadValue(reader, ordinal, column),
            byte[] bytes when bytes.Length == lob.Length => ReadValue(reader, ordinal, column),
            _ => lob,
        };
    }

    private static LobValue BlobLength(OracleDataReader reader, int ordinal)
    {
        using var blob = reader.GetOracleBlob(ordinal);
        return new LobValue(null, blob.Length);
    }

    /// <summary>
    /// A value of a type the grid only shows (measured, Oracle 23, driver 23.26): XMLTYPE, JSON and a nested cursor come as text; an
    /// object type or a collection throws for want of a .NET type (ORA-50071) and becomes a marker, as in a table – it broke the
    /// whole query (review 3.83.0 SQL run, A9) –; a VECTOR is an array, shown as Oracle writes it.
    /// </summary>
    private static object ReadUnsupported(OracleDataReader reader, int ordinal, ColumnInfo column, HashSet<int> unreadable)
    {
        if (!unreadable.Contains(ordinal))
        {
            try
            {
                return reader.GetValue(ordinal) switch
                {
                    Array numbers and not byte[] => "[" + string.Join(",", numbers.Cast<object>().Select(n => Convert.ToString(n, CultureInfo.InvariantCulture))) + "]",
                    var value => value,
                };
            }
            catch (InvalidOperationException)
            {
                unreadable.Add(ordinal);
            }
        }

        return new NotNullMarker(column.DataType);
    }

    internal static object? ReadValue(OracleDataReader reader, int ordinal, ColumnInfo column)
    {
        try
        {
            return ReadExact(reader, ordinal, column);
        }
        catch (Exception ex) when (ColumnCategories.Of(column) is ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone
            && ex is ArgumentException or InvalidCastException or OverflowException or OracleTypeException)
        {
            return new OutOfRangeTime(OutOfRangeText(reader, ordinal, column));
        }
    }

    /// <summary>
    /// A time beyond .NET's from the driver's parts – its own text has the year with two digits. Measured (Oracle 23, driver
    /// 23.26): <c>0001-01-01 00:00 +01:00</c> comes with the year 0, which Oracle does not have; of
    /// <c>9999-12-31 23:59:59 -05:00</c> the driver gives nothing at all, then the type stands for it.
    /// </summary>
    private static string OutOfRangeText(OracleDataReader reader, int ordinal, ColumnInfo column)
    {
        try
        {
            switch (ColumnCategories.Of(column))
            {
                case ColumnCategory.Date:
                    var date = reader.GetOracleDate(ordinal);
                    return Text(date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second);
                case ColumnCategory.Timestamp:
                    var time = reader.GetOracleTimeStamp(ordinal);
                    return Text(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second);
                case ColumnCategory.TimestampWithTimeZone when !OracleTypeMapper.IsLocalTimeZone(column):
                    var zoned = reader.GetOracleTimeStampTZ(ordinal);
                    return $"{Text(zoned.Year, zoned.Month, zoned.Day, zoned.Hour, zoned.Minute, zoned.Second)} {zoned.TimeZone}";
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidCastException or OverflowException or OracleTypeException)
        {
            // Not even the parts.
        }

        return $"‹{column.DataType}›";

        static string Text(int year, int month, int day, int hour, int minute, int second) =>
            string.Create(CultureInfo.InvariantCulture, $"{day:00}.{month:00}.{(year == 0 ? 1 : year):0000} {hour:00}:{minute:00}:{second:00}");
    }

    private static object? ReadExact(OracleDataReader reader, int ordinal, ColumnInfo column)
    {
        switch (ColumnCategories.Of(column))
        {
            case ColumnCategory.Number when OracleTypes.IsDecimalNumber(column.DataType):
                return ExactNumber.Of(NormalizeDecimalSeparator(reader.GetOracleDecimal(ordinal).ToString()));
            case ColumnCategory.Timestamp:
                return reader.GetOracleTimeStamp(ordinal).Value;
            case ColumnCategory.TimestampWithTimeZone when OracleTypeMapper.IsLocalTimeZone(column):
                // Stored in the database's time zone, read in the session's: a time without offset, as Oracle shows it.
                return reader.GetOracleTimeStampLTZ(ordinal).Value;
            case ColumnCategory.TimestampWithTimeZone:
                var tz = reader.GetOracleTimeStampTZ(ordinal);
                return new DateTimeOffset(DateTime.SpecifyKind(tz.Value, DateTimeKind.Unspecified), tz.GetTimeZoneOffset());
            case ColumnCategory.Interval:
                return reader.GetOracleValue(ordinal).ToString();
            default:
                return reader.GetValue(ordinal);
        }
    }

    /// <summary>
    /// A primary key value as every read keys a row (<see cref="RowKey"/>): a TIMESTAMP(8/9) with all its digits, everything
    /// else as <see cref="ReadValue"/>. Every read that compares its keys with rows of the grid takes it (review of WP-85).
    /// </summary>
    private static object? ReadKeyValue(OracleDataReader reader, int ordinal, ColumnInfo column) =>
        reader.IsDBNull(ordinal) ? null
        : ReadValue(reader, ordinal, column) is var value && value is DateTime && ColumnCategories.LosesFractionsWhenRead(column)
            ? ReadPreciseTimestamp(reader, ordinal, column)
        : value; // also a time beyond .NET's: it has no parts a DateTime could be made of (deep review 3.83.0 read path, A22)

    /// <summary>A TIMESTAMP(8/9) (also WITH LOCAL TIME ZONE) with all nine digits – for keys only (<see cref="PreciseTimestamp"/>).</summary>
    private static PreciseTimestamp ReadPreciseTimestamp(OracleDataReader reader, int ordinal, ColumnInfo column)
    {
        var (year, month, day, hour, minute, second, nanosecond) = OracleTypeMapper.IsLocalTimeZone(column)
            ? reader.GetOracleTimeStampLTZ(ordinal) is var ltz ? (ltz.Year, ltz.Month, ltz.Day, ltz.Hour, ltz.Minute, ltz.Second, ltz.Nanosecond) : default
            : reader.GetOracleTimeStamp(ordinal) is var ts ? (ts.Year, ts.Month, ts.Day, ts.Hour, ts.Minute, ts.Second, ts.Nanosecond) : default;
        return new PreciseTimestamp(new DateTime(year, month, day, hour, minute, second), nanosecond);
    }

    /// <summary>
    /// <c>OracleDecimal.ToString()</c> uses the current culture ("1,5" on German Windows) but never group separators,
    /// so a comma can only be the decimal separator.
    /// </summary>
    internal static string NormalizeDecimalSeparator(string text) =>
        text.Contains(',', StringComparison.Ordinal) ? text.Replace(',', '.') : text;

    private static int IndexOf(TableDetails table, string column) =>
        table.IndexOf(column) is >= 0 and var index ? index : throw new InvalidOperationException($"Primary key column {column} not in column list.");
}
