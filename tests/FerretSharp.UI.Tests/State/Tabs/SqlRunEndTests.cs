using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>What a run of the SQL editor leaves to follow (WP-94), also when an unexpected exception left it (WP-100).</summary>
public sealed class SqlRunEndTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static SqlRun Run(string sql) =>
        new(0, new SqlStatement(0, sql.Length, sql), SqlScript.Analyze(sql), new QuerySpec(sql, []), At);

    private const string Query = "SELECT * FROM kunden";
    private const string Update = "UPDATE kunden SET name = 'a'";
    private const string Ddl = "ALTER TABLE kunden ADD x NUMBER";
    private const string Block = "BEGIN p; END;";

    /// <summary>
    /// The run ended: a query wrote nothing, DML that changed rows wrote, a failed one did not; DDL changed the schema; a
    /// block wrote unless it failed before it ended the transaction, and one that ended it reloads the schema.
    /// </summary>
    [Theory]
    [InlineData("query", false, false, false)]
    [InlineData("update", true, false, false)]
    [InlineData("failed update", false, false, false)]
    [InlineData("ddl", false, true, true)]
    [InlineData("block", true, false, false)]
    [InlineData("failed block", false, false, false)]
    [InlineData("block that ended the transaction", true, false, true)]
    public void A_finished_run_follows_what_its_statements_did(string kind, bool wrote, bool schemaChanged, bool reloadSchema)
    {
        var error = new DatabaseException("ORA-00001");
        var run = kind switch
        {
            "query" => Run(Query),
            "update" => Run(Update) with { Changed = 1 },
            "failed update" => Run(Update) with { Error = error },
            "ddl" => Run(Ddl) with { SchemaChanged = true },
            "block" => Run(Block),
            "failed block" => Run(Block) with { Error = error },
            _ => Run(Block) with { Error = error, TransactionEnded = true },
        };

        Assert.Equal(new SqlRunEnd(wrote, schemaChanged, reloadSchema), SqlRunEnd.Of([Run(Query), run]));
    }

    /// <summary>
    /// WP-100: an exception left the run while a statement ran – it has no result, so it counts as having done what its kind
    /// can: DML or a block may have written, DDL or a block may have changed the schema; a query changes nothing. DDL that
    /// ran before still says it stays.
    /// </summary>
    [Theory]
    [InlineData(Query, false, false)]
    [InlineData(Update, true, false)]
    [InlineData(Ddl, false, true)]
    [InlineData(Block, true, true)]
    public void The_statement_in_flight_when_an_exception_left_the_run_counts_as_having_done_what_it_can(string sql, bool wrote, bool reloadSchema)
    {
        Assert.Equal(new SqlRunEnd(wrote, false, reloadSchema), SqlRunEnd.Of([Run(Query)], SqlScript.Analyze(sql)));
        Assert.Equal(new SqlRunEnd(wrote, true, true), SqlRunEnd.Of([Run(Ddl) with { SchemaChanged = true }], SqlScript.Analyze(sql)));
    }
}
