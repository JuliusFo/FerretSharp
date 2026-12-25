using System.Globalization;
using System.Text;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// Builds the statements that write pending changes (v2, WP-09, docs/architecture.md 1.6): lock the row with
/// <c>SELECT … FOR UPDATE WAIT n</c> (returns its current values for the concurrency check), then UPDATE/DELETE by
/// row key or INSERT … RETURNING ROWID. Identifiers quoted, values always bound; nothing here runs anything.
/// </summary>
public static class DmlBuilder
{
    public const int DefaultLockWaitSeconds = 3;
    public const int MaxLockWaitSeconds = 60;
    public const string RowIdOutput = "p_rowid";

    /// <summary>
    /// Locks the row (waits at most <paramref name="waitSeconds"/>, then ORA-30006) and returns the columns in the
    /// given order – or its ROWID if none are asked for. No row means it was deleted meanwhile.
    /// </summary>
    public static QuerySpec Lock(TableDetails table, RowKey key, IReadOnlyList<int> columns, int waitSeconds)
    {
        if (waitSeconds is < 0 or > MaxLockWaitSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(waitSeconds), waitSeconds, $"0 to {MaxLockWaitSeconds} seconds.");
        }

        var parameters = new List<QueryParameter>();
        var select = columns.Count == 0 ? "ROWID" : string.Join(", ", columns.Select(c => OracleIdentifier.Quote(table.Columns[c].Name)));
        var sql = $"SELECT {select}\n  FROM {Target(table)}\n WHERE {KeyCondition(table, key, parameters)}\n   FOR UPDATE WAIT "
                  + waitSeconds.ToString(CultureInfo.InvariantCulture);
        return new QuerySpec(sql, parameters);
    }

    /// <summary>
    /// UPDATE by row key. One that changes the primary key the row is found by (<see cref="ChangesKey"/>) returns the
    /// row's ROWID in <see cref="RowIdOutput"/>: the row is read again by it for its new key. So does every update by
    /// ROWID: with ENABLE ROW MOVEMENT a new partition key moves the row to a new ROWID (R11 A11).
    /// </summary>
    public static QuerySpec Update(TableDetails table, RowKey key, IReadOnlyDictionary<int, object?> values)
    {
        if (values.Count == 0)
        {
            throw new ArgumentException("Nothing to change.", nameof(values));
        }

        var parameters = new List<QueryParameter>();
        var assignments = values.OrderBy(v => v.Key).Select(v => $"{OracleIdentifier.Quote(table.Columns[v.Key].Name)} = {Bind(table, v.Key, v.Value, parameters)}");
        var sql = new StringBuilder()
            .Append("UPDATE ").Append(Target(table))
            .Append("\n   SET ").AppendJoin(",\n       ", assignments)
            .Append("\n WHERE ").Append(KeyCondition(table, key, parameters));
        if (key is RowKey.RowId || (key is RowKey.PrimaryKey && ChangesKey(table, values.Keys)))
        {
            sql.Append("\nRETURNING ROWID INTO :").Append(RowIdOutput);
            parameters.Add(new QueryParameter(RowIdOutput, null, OracleTypeHint.RowId, Output: true));
        }

        return new QuerySpec(sql.ToString(), parameters);
    }

    /// <summary>Whether writing <paramref name="columns"/> changes the primary key the table's rows are found by.</summary>
    public static bool ChangesKey(TableDetails table, IEnumerable<int> columns) =>
        QueryBuilder.RowKeyOf(table) == RowKeyKind.PrimaryKey && columns.Any(c => table.PrimaryKey.Contains(table.Columns[c].Name));

    public static QuerySpec Delete(TableDetails table, RowKey key)
    {
        var parameters = new List<QueryParameter>();
        return new QuerySpec($"DELETE FROM {Target(table)}\n WHERE {KeyCondition(table, key, parameters)}", parameters);
    }

    /// <summary>
    /// Only the given (filled) columns, so defaults, identity values and triggers apply to the others. Returns the
    /// new ROWID in the output parameter <see cref="RowIdOutput"/>.
    /// </summary>
    public static QuerySpec Insert(TableDetails table, IReadOnlyDictionary<int, object?> values)
    {
        var parameters = new List<QueryParameter>();
        string columns, binds;
        if (values.Count == 0)
        {
            // Oracle has no DEFAULT VALUES clause: one column with DEFAULT gives every column its default.
            columns = OracleIdentifier.Quote(table.Columns[0].Name);
            binds = "DEFAULT";
        }
        else
        {
            var ordered = values.OrderBy(v => v.Key).ToList();
            columns = string.Join(", ", ordered.Select(v => OracleIdentifier.Quote(table.Columns[v.Key].Name)));
            binds = string.Join(", ", ordered.Select(v => Bind(table, v.Key, v.Value, parameters)));
        }

        parameters.Add(new QueryParameter(RowIdOutput, null, OracleTypeHint.RowId, Output: true));
        return new QuerySpec($"INSERT INTO {Target(table)} ({columns})\nVALUES ({binds})\nRETURNING ROWID INTO :{RowIdOutput}", parameters);
    }

    /// <summary>
    /// One INSERT of <paramref name="columns"/> for all <paramref name="rows"/> (array binding, WP-42): the columns listed even
    /// where a row's value is NULL – a copy keeps the NULL rather than taking the target's default. No <c>RETURNING</c>: the
    /// copy knows its keys.
    /// </summary>
    /// <param name="columns">Indexes into the table's columns.</param>
    /// <param name="rows">Per row the values of <paramref name="columns"/>, in their order.</param>
    public static BatchSpec InsertBatch(TableDetails table, IReadOnlyList<int> columns, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        if (columns.Count == 0 || rows.Count == 0 || rows.Any(r => r.Count != columns.Count))
        {
            throw new ArgumentException("At least one column and one row, a value per column in every row.", nameof(rows));
        }

        var parameters = columns.Select((column, i) => new BatchParameter(
            "v" + column.ToString(CultureInfo.InvariantCulture),
            [.. rows.Select(r => r[i])],
            OracleTypes.BindTypeOf(table.Columns[column].DataType))).ToList();
        var sql = $"INSERT INTO {Target(table)} ({string.Join(", ", columns.Select(c => OracleIdentifier.Quote(table.Columns[c].Name)))})"
                  + $"\nVALUES ({string.Join(", ", parameters.Select(p => ":" + p.Name))})";
        return new BatchSpec(sql, parameters, rows.Count);
    }

    /// <summary>The statements a flush would run, in order (for "Show changes as SQL"): the lock with the columns it compares.</summary>
    public static IReadOnlyList<QuerySpec> Describe(TableDetails table, IReadOnlyList<PendingOperation> operations, int waitSeconds)
    {
        var statements = new List<QuerySpec>();
        foreach (var operation in operations)
        {
            switch (operation.Kind)
            {
                case OperationKind.Insert:
                    statements.Add(Insert(table, operation.Values));
                    break;
                case OperationKind.Update:
                    statements.Add(Lock(table, operation.Key, operation.Expected.Keys.Order().ToList(), waitSeconds));
                    statements.Add(Update(table, operation.Key, operation.Values));
                    break;
                case OperationKind.Delete:
                    statements.Add(Lock(table, operation.Key, operation.Expected.Keys.Order().ToList(), waitSeconds));
                    statements.Add(Delete(table, operation.Key));
                    break;
            }
        }

        return statements;
    }

    private static string Target(TableDetails table) => OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name);

    private static string Bind(TableDetails table, int column, object? value, List<QueryParameter> parameters)
    {
        var name = "v" + column.ToString(CultureInfo.InvariantCulture);
        parameters.Add(new QueryParameter(name, value, OracleTypes.BindTypeOf(table.Columns[column].DataType)));
        return ":" + name;
    }

    /// <summary>PK columns (in key order) or ROWID; a row without key cannot be written.</summary>
    internal static string KeyCondition(TableDetails table, RowKey key, List<QueryParameter> parameters)
    {
        switch (key)
        {
            case RowKey.PrimaryKey pk when pk.Values.Count == table.PrimaryKey.Count:
                var conditions = new List<string>();
                for (var i = 0; i < pk.Values.Count; i++)
                {
                    var column = table.Columns.First(c => c.Name == table.PrimaryKey[i]);
                    if (pk.Values[i] is null)
                    {
                        throw new RefusedException(TextFormat.Format(QueryText.DmlPrimaryKeyNull, column.Name));
                    }

                    var name = "k" + i.ToString(CultureInfo.InvariantCulture);
                    parameters.Add(new QueryParameter(name, pk.Values[i], OracleTypes.BindTypeOf(column.DataType)));
                    conditions.Add($"{OracleIdentifier.Quote(column.Name)} = :{name}");
                }

                return string.Join(" AND ", conditions);
            case RowKey.RowId rowId:
                parameters.Add(new QueryParameter("k_rowid", rowId.Value, OracleTypeHint.Varchar2));
                return "ROWID = :k_rowid";
            default:
                throw new RefusedException(QueryText.DmlRowWithoutKey);
        }
    }
}
