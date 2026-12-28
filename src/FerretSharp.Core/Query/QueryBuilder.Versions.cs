using System.Text;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

// The committed versions of one row (WP-124, ADR 0079): Flashback Version Query, on the undo the database still holds.
public static partial class QueryBuilder
{
    /// <summary>Columns of <see cref="BuildRowVersions"/> before those of the table: SCN, time and operation of the version.</summary>
    internal const int VersionColumns = 3;

    /// <summary>
    /// How long ago a table was changed by DDL, in seconds on the database's clock (WP-124). <c>LAST_DDL_TIME</c> also moves with a
    /// grant or an index, which would not stop a flashback query: later than needed then. Both are wall clock times: across a change of the
    /// clock the distance is an hour off, <see cref="RowHistory.ReadAsync"/> asks for shorter periods then.
    /// </summary>
    internal const string SinceDdlSql =
        "SELECT (SYSDATE - last_ddl_time) * 86400 FROM all_objects WHERE owner = :p_owner AND object_name = :p_table AND object_type = 'TABLE'";

    /// <summary>
    /// The versions a row had since <paramref name="fromScn"/>: per version the SCN and time it began and the operation
    /// (<c>I</c>, <c>U</c>, <c>D</c>; all NULL for the one there was at the start), then the table's columns as the grid reads them.
    /// Found by the primary key, so a deleted row and one inserted again are found too; a ROWID may belong to another row by now.
    /// <para>
    /// The lower bound is an SCN, never <c>MINVALUE</c>: after DDL that ends flashback on the table, <c>MINVALUE</c> returned
    /// the same row without end (measured, Oracle 23: 885 MB of temp for one row), and versions were missing without any DDL. With an SCN
    /// Oracle reports ORA-01466 or ORA-01555 instead. For the same reason the rows are limited inside and ordered by the caller:
    /// a sort would first collect them all.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">A view, or a table without a primary key.</exception>
    public static SelectQuery BuildRowVersions(TableDetails table, RowKey.PrimaryKey key, long fromScn, int limit)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (table.Table.Kind == TableKind.View || RowKeyOf(table) != RowKeyKind.PrimaryKey)
        {
            throw new ArgumentException("Only rows of a table with a primary key have versions to read.", nameof(table));
        }

        var builder = new Builder(table);
        var columns = table.Columns.Select(c => new ResultColumn(c, ProjectionOf(c))).ToList();
        builder.Parameters.Add(new QueryParameter("p_from", fromScn, OracleTypeHint.Number));
        var where = DmlBuilder.KeyCondition(table, key, builder.Parameters);
        builder.Parameters.Add(new QueryParameter("p_limit", limit, OracleTypeHint.Number));
        var sql = new StringBuilder()
            // The time is one of the server without a zone: with the server's own offset it is a point in time.
            .Append("SELECT VERSIONS_STARTSCN,\n       FROM_TZ(VERSIONS_STARTTIME, TO_CHAR(SYSTIMESTAMP, 'TZR')),\n       VERSIONS_OPERATION,\n       ")
            .AppendJoin(",\n       ", SelectList(builder, columns, hasRowId: false))
            .Append("\n  FROM ").Append(OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name))
            .Append(" VERSIONS BETWEEN SCN :p_from AND MAXVALUE ").Append(Alias)
            .Append("\n WHERE ").Append(where)
            .Append("\n   AND ROWNUM <= :p_limit")
            .ToString();
        return new SelectQuery(sql, builder.Parameters, columns, RowKeyKind.PrimaryKey, HasRowId: false);
    }
}
