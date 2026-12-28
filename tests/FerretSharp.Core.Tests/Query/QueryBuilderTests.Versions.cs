using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

/// <summary>The versions of one row (WP-124, ADR 0079).</summary>
public partial class QueryBuilderTests
{
    [Fact]
    public void The_versions_of_a_row_start_at_an_scn_are_found_by_the_key_and_limited_inside()
    {
        var query = QueryBuilder.BuildRowVersions(Kunden, new RowKey.PrimaryKey([7m]), 4711, 501);

        Assert.StartsWith("SELECT VERSIONS_STARTSCN,\n       FROM_TZ(VERSIONS_STARTTIME, TO_CHAR(SYSTIMESTAMP, 'TZR')),\n       VERSIONS_OPERATION,\n       t.\"KUNDE_ID\"", query.Sql, StringComparison.Ordinal);
        // No MINVALUE (rows without end after DDL) and no ORDER BY, which would collect them all before the limit (both measured).
        Assert.EndsWith("  FROM \"APP\".\"KUNDEN\" VERSIONS BETWEEN SCN :p_from AND MAXVALUE t\n WHERE \"KUNDE_ID\" = :k0\n   AND ROWNUM <= :p_limit", query.Sql, StringComparison.Ordinal);
        Assert.Equal([("p_from", 4711L), ("k0", 7m), ("p_limit", 501)], query.Parameters.Select(p => (p.Name, p.Value!)));
        AssertBindsMatch(query.Sql, query.Parameters);
        Assert.True(OracleSession.IsReadOnlyStatement(query.Sql));
    }

    [Theory]
    [InlineData(TableKind.View, true, true)]
    [InlineData(TableKind.Table, false, true)]
    [InlineData(TableKind.Table, true, false)] // disabled or not validated: the rows are addressed by ROWID (review of WP-124, 2)
    public void Without_a_primary_key_there_are_no_versions_to_read(TableKind kind, bool withKey, bool enforced)
    {
        var table = Kunden with { Table = Kunden.Table with { Kind = kind }, PrimaryKey = withKey ? Kunden.PrimaryKey : [], PrimaryKeyEnforced = enforced };

        Assert.False(RowHistory.Offered(table));
        Assert.Throws<ArgumentException>(() => QueryBuilder.BuildRowVersions(table, new RowKey.PrimaryKey([7m]), 4711, 501));
    }
}
