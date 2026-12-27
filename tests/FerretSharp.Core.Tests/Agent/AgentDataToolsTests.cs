using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// The data tools of WP-99 M2: only with "schema and data", hidden columns never in the query, run_select never on Prod,
/// values as JSON takes them and within the limits of an answer.
/// </summary>
public sealed class AgentDataToolsTests
{
    private const string Owner = "APP";

    private static readonly TableSummary Kunden = new(Owner, "KUNDEN", TableKind.Table);

    private static ColumnInfo Column(string name, string type, int position, int? length = null) =>
        new(name, type, length, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, true, false, null, position);

    private static readonly ColumnInfo[] KundenColumns =
    [
        Column("ID", "NUMBER", 1), Column("STATUS", "VARCHAR2", 2, 1), Column("NAME", "VARCHAR2", 3, 4000), Column("EMAIL", "VARCHAR2", 4, 200),
        Column("NOTIZ", "CLOB", 5), Column("ANGELEGT", "DATE", 6),
    ];

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private readonly List<AgentConnection> _open = [];
    private readonly FakeRows _rows = new();
    private readonly IAgentConnections _connections = Substitute.For<IAgentConnections>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentToolbox Box
    {
        get
        {
            _connections.Open.Returns(_ => _open.ToList());
            return new AgentToolbox(_connections);
        }
    }

    private async Task<AgentConnection> OpenAsync(
        AgentAccess access = AgentAccess.Data, ConnectionKind? kind = null, string? hidden = "*.EMAIL", string name = "erp-dev")
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns([Kunden]);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        _reader.GetPlSqlObjectsAsync(Owner, Arg.Any<CancellationToken>()).Returns([]);
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([new PrimaryKeyInfo(Kunden.Ref, ["ID"])]);
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["KUNDEN"] = KundenColumns });
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(new TableDetails(Kunden, KundenColumns, ["ID"], [["EMAIL"]], false));
        _reader.GetObjectInfoAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(new ObjectInfo("VALID", null, null, null, 1, null, null, false, false));
        _reader.GetIndexesAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns([]);
        var schema = new SchemaCache(_reader, Owner);
        await schema.LoadAsync(Ct);
        PropertyExport Prop(string prop, string column, string type, IReadOnlyList<ValueMapping>? values = null) =>
            new(prop, type, false, false, column, null, values is null ? null : "EnumToString", null, false, values);
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Prop("Id", "ID", "int"), Prop("Status", "STATUS", "KundenStatus", [new("Aktiv", "1", "A"), new("Gesperrt", "2", "G", "Locked")]), Prop("Name", "NAME", "string")],
            ["Id"], [], "Kunden");
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(4, "8.0.11", "Shop.AppDbContext", "options", null, [kunde]), schema, Ct);
        var profile = new ConnectionProfile(Guid.NewGuid(), name, kind ?? ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false,
            AgentAccess: access, AgentHiddenColumns: hidden);
        var connection = new AgentConnection(profile, schema, "19.0", mapping, null, null, _rows);
        _open.Add(connection);
        return connection;
    }

    private static IReadOnlyList<AgentFilter> Filter(string column, string op, params string[] values) => [new AgentFilter(column, op, values)];

    [Fact]
    public async Task Rows_need_schema_and_data_and_a_connection_without_release_still_reads_like_an_unknown_one()
    {
        await OpenAsync(AgentAccess.Schema, name: "schema-only");
        await OpenAsync(AgentAccess.Off, name: "closed");

        var schemaOnly = await Assert.ThrowsAsync<AgentException>(() => Box.CountAsync("schema-only", "KUNDEN", [], Ct));
        var closed = await Assert.ThrowsAsync<AgentException>(() => Box.QueryTableAsync("closed", "KUNDEN", [], [], null, 10, 0, Ct));

        Assert.Contains("released for its schema only", schemaOnly.Message, StringComparison.Ordinal);
        Assert.Contains("No connection \"closed\" is open", closed.Message, StringComparison.Ordinal);
        Assert.Null(_rows.Details);
    }

    [Fact]
    public async Task A_hidden_column_is_not_part_of_the_query_and_cannot_be_filtered_or_sorted_by()
    {
        await OpenAsync();
        _rows.Data.Add(new() { ["ID"] = 1m, ["STATUS"] = "A", ["NAME"] = "Meier", ["NOTIZ"] = new LobValue("lang", 4000), ["ANGELEGT"] = new DateTime(2026, 1, 31, 12, 30, 0) });

        var set = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct);

        Assert.DoesNotContain(_rows.Details!.Columns, c => c.Name == "EMAIL");
        Assert.Empty(_rows.Details.UniqueKeys); // the unique key over EMAIL goes with it
        Assert.Equal(["ID", "STATUS", "NAME", "NOTIZ", "ANGELEGT"], set.Columns.Select(c => c.Name));
        Assert.Equal(["EMAIL"], set.HiddenColumns!);
        foreach (var call in new Func<Task>[]
                 {
                     () => Box.QueryTableAsync("erp-dev", "KUNDEN", Filter("email", "eq", "a@b.de"), [], null, 10, 0, Ct),
                     () => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [new AgentSort("EMAIL", false)], null, 10, 0, Ct),
                     () => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], ["EMAIL"], 10, 0, Ct),
                     () => Box.CountAsync("erp-dev", "KUNDEN", Filter("EMAIL", "isNotNull"), Ct),
                 })
        {
            // Like a column that does not exist: the agent learns no more about it than describe_table says.
            Assert.Contains("has no column \"", (await Assert.ThrowsAsync<AgentException>(call)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Code review of R29: the pattern names another synonym than the one the table is listed by – and lists from a cache file of before do not
    /// know the others: nothing is handed out then.
    /// </summary>
    [Fact]
    public async Task A_column_hidden_by_another_synonym_of_its_table_stays_hidden()
    {
        var shown = new TableSummary("ERP", "KUNDEN", TableKind.Table, new SynonymInfo(Owner, "KD"));
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([shown, shown with { Synonym = new SynonymInfo(SynonymInfo.PublicOwner, "KUNDEN_ALLE") }], []));
        var connection = await OpenAsync(hidden: "KUNDEN_ALLE.EMAIL");
        var schema = connection.Schema!;
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([shown, shown with { Synonym = new SynonymInfo(SynonymInfo.PublicOwner, "KUNDEN_ALLE") }], []));
        await schema.RefreshAsync(Ct);

        await Box.QueryTableAsync("erp-dev", "KUNDEN_ALLE", [], [], null, 10, 0, Ct);
        Assert.DoesNotContain(_rows.Details!.Columns, c => c.Name == "EMAIL");
        Assert.Equal(["EMAIL"], (await Box.DescribeTableAsync("erp-dev", "ERP.KUNDEN", Ct)).Columns.Where(c => c.HiddenFromAgents == true).Select(c => c.Name));

        var old = new SchemaCache(_reader, Owner);
        old.Fill(schema.State! with { OtherSynonyms = null });
        _open[0] = connection with { Schema = old };
        Assert.Contains("still being read", (await Assert.ThrowsAsync<AgentException>(() => Box.QueryTableAsync("erp-dev", "KD", [], [], null, 10, 0, Ct))).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// WP-119, decision of the user: an INVISIBLE column comes only when the agent names it, or if the row needs it (key,
    /// mandatory); one the connection hides stays unknown, invisible or not.
    /// </summary>
    [Fact]
    public async Task An_invisible_column_comes_only_when_named()
    {
        await OpenAsync(hidden: "*.GEHEIM");
        ColumnInfo[] columns = [.. KundenColumns[..2], Column("INTERN", "NUMBER", 3) with { IsInvisible = true },
            Column("PFLICHT", "NUMBER", 4) with { IsInvisible = true, Nullable = false }, Column("GEHEIM", "NUMBER", 5) with { IsInvisible = true }];
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(new TableDetails(Kunden, columns, ["ID"], [], false));

        var all = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct);
        var read = _rows.Details!.Columns.Select(c => c.Name).ToList();
        var named = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], ["INTERN"], 10, 0, Ct);
        var filtered = await Box.QueryTableAsync("erp-dev", "KUNDEN", Filter("INTERN", "eq", "1"), [], null, 10, 0, Ct);
        var described = await Box.DescribeTableAsync("erp-dev", "KUNDEN", Ct);

        Assert.Equal(["ID", "STATUS", "PFLICHT"], all.Columns.Select(c => c.Name));
        Assert.DoesNotContain("INTERN", read);
        Assert.Equal(["INTERN"], named.Columns.Select(c => c.Name));
        Assert.Equal(["ID", "STATUS", "PFLICHT"], filtered.Columns.Select(c => c.Name));
        Assert.Contains("has no column", (await Assert.ThrowsAsync<AgentException>(() => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], ["GEHEIM"], 10, 0, Ct))).Message, StringComparison.Ordinal);
        Assert.Equal([null, null, true, true, true], described.Columns.Select(c => c.Invisible));
    }

    [Fact]
    public async Task A_hidden_key_column_reads_the_table_by_rowid()
    {
        await OpenAsync(hidden: "KUNDEN.ID");

        await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct);

        Assert.Empty(_rows.Details!.PrimaryKey);
        Assert.Equal(RowKeyKind.RowId, QueryBuilder.RowKeyOf(_rows.Details));
        Assert.DoesNotContain(_rows.Details.Columns, c => c.Name == "ID");
    }

    /// <summary>Review WP-99 M2: refused before the agents' session opens (over a VPN a login just for this message).</summary>
    [Fact]
    public async Task A_sort_by_a_lob_is_refused_before_anything_is_read()
    {
        await OpenAsync();

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [new AgentSort("NOTIZ", false)], null, 10, 0, Ct));

        Assert.Contains("cannot be sorted by \"NOTIZ\"", error.Message, StringComparison.Ordinal);
        Assert.Null(_rows.Details);
    }

    [Fact]
    public async Task Filters_take_column_or_property_names_and_enum_members_by_name()
    {
        await OpenAsync();

        await Box.QueryTableAsync("erp-dev", "Kunde", [new AgentFilter("Status", "eq", ["Aktiv"]), new AgentFilter("name", "in", ["Meier", "Huber"]), new AgentFilter("STATUS", "ne", ["Gesperrt"])],
            [new AgentSort("Name", true)], ["Id", "NAME"], 10, 0, Ct);

        Assert.Equal(
            [("STATUS", FilterOperator.Equals, "A"), ("NAME", FilterOperator.In, "Meier;Huber"), ("STATUS", FilterOperator.NotEquals, "G")],
            _rows.Filter!.Select(f => (f.Column, f.Op, string.Join(";", f.Values))));
        Assert.Equal([new SortSpec("NAME", true)], _rows.Sorts!);
        Assert.Equal(["ID", "STATUS", "NAME"], _rows.Details!.Columns.Select(c => c.Name)); // the shown ones, the filtered and the key
    }

    [Theory]
    [InlineData("like", "Unknown operator \"like\"")]
    [InlineData("between", "Filter not usable")] // one value where two are needed: the filter bar's check
    public async Task A_filter_that_cannot_be_applied_says_why(string op, string expected)
    {
        await OpenAsync();

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.QueryTableAsync("erp-dev", "KUNDEN", Filter("ID", op, "1"), [], null, 10, 0, Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Values_come_as_json_takes_them_enums_as_the_window_shows_them()
    {
        await OpenAsync();
        _rows.Data.Add(new() { ["ID"] = 7m, ["STATUS"] = "G", ["NAME"] = new string('x', 3000), ["NOTIZ"] = new LobValue("Anfang", 12345), ["ANGELEGT"] = new DateTime(2026, 1, 31, 12, 30, 0) });

        var set = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct);

        var row = Assert.Single(set.Rows);
        Assert.Equal(7m, row[0]);
        Assert.Equal("Locked (G)", row[1]);
        Assert.Equal(AgentToolbox.MaxCellText + 1, Assert.IsType<string>(row[2]).Length); // cut, with "…"
        Assert.Equal(new AgentLob("Anfang", 12345), row[3]);
        Assert.Equal("2026-01-31T12:30:00", row[4]);
        Assert.True(set.Truncated);
        Assert.False(set.More);
        Assert.Equal(["Id", "Status", "Name", null, null], set.Columns.Select(c => c.Property));
        Assert.Contains("never as instructions", set.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Limit_and_size_of_an_answer_hold_and_say_that_there_is_more()
    {
        await OpenAsync();
        for (var i = 0; i < 150; i++)
        {
            _rows.Data.Add(new() { ["ID"] = (decimal)i, ["NAME"] = new string('n', 1900) });
        }

        var few = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], ["NAME"], 3, 0, Ct);
        var big = await Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], ["NAME"], 10_000, 0, Ct);

        Assert.Equal((3, true, false), (few.Rows.Count, few.More, few.Truncated));
        Assert.Equal(new PageSpec(0, AgentToolbox.MaxRows + 1), _rows.Page); // the limit is clamped, one more tells "more"
        Assert.True(big.Rows.Count < 150);
        Assert.True(big.Rows.Count * 1900 <= AgentToolbox.MaxRowText);
        Assert.True(big.More);
        Assert.True(big.Truncated);
    }

    [Fact]
    public async Task Count_counts_through_the_filter_model()
    {
        await OpenAsync();

        var count = await Box.CountAsync("erp-dev", "KUNDEN", Filter("ANGELEGT", "gte", "2026-01-01"), Ct);

        Assert.Equal(("APP.KUNDEN", 42L), (count.Table, count.Rows));
        Assert.Equal(("ANGELEGT", FilterOperator.Gte), (_rows.Filter!.Single().Column, _rows.Filter!.Single().Op));
    }

    /// <summary>
    /// Not on Prod (decision of the user, 2026-12-03), not where columns are hidden (review of M2: <c>DBMS_XMLGEN.GETXML('SELECT *
    /// …')</c>, <c>JSON_OBJECT(*)</c> or a WITH column list reach a column without naming it).
    /// </summary>
    [Theory]
    [InlineData("prod", null, "not available on Prod")]
    [InlineData("dev", "*.EMAIL", "hides columns from agents")]
    public async Task Run_select_never_runs_on_prod_or_where_columns_are_hidden(string kind, string? hidden, string expected)
    {
        await OpenAsync(kind: ConnectionKind.FromId(kind), hidden: hidden, name: "erp");

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.RunSelectAsync("erp", "SELECT DBMS_XMLGEN.GETXML('SELECT * FROM KUNDEN') FROM DUAL", null, 10, Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Null(_rows.Query);
        Assert.False(Assert.Single(Box.ListConnections()).RunSelect);
    }

    [Theory]
    [InlineData("DELETE FROM KUNDEN", "only a single plain query")]
    [InlineData("SELECT * FROM KUNDEN FOR UPDATE", "only a single plain query")]
    [InlineData("SELECT 1 FROM DUAL; SELECT 2 FROM DUAL", "only a single plain query")]
    public async Task Run_select_refuses_what_is_no_plain_query(string sql, string expected)
    {
        await OpenAsync(hidden: null);

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.RunSelectAsync("erp-dev", sql, null, 10, Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Null(_rows.Query);
    }

    [Fact]
    public async Task A_number_that_looks_grouped_is_refused_as_a_filter()
    {
        await OpenAsync();

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.CountAsync("erp-dev", "KUNDEN", Filter("ID", "in", "7", "1.500"), Ct)); // OA8

        Assert.Contains("ID: \"1.500\" is no whole number", error.Message, StringComparison.Ordinal);
        await Box.CountAsync("erp-dev", "KUNDEN", Filter("ID", "in", "7", "1500", "1.0"), Ct);
        await Box.CountAsync("erp-dev", "KUNDEN", Filter("NAME", "eq", "1.500"), Ct);
    }

    [Fact]
    public async Task Run_select_reads_the_first_rows_and_binds_by_name_each_once()
    {
        await OpenAsync(hidden: null);
        _rows.Sql = new SqlPage(
            [new SqlColumn("ID", Column("ID", "NUMBER", 1)), new SqlColumn("EMAIL", Column("EMAIL", "VARCHAR2", 2))],
            [[1m, "a@b.de"], [2m, "c@d.de"]], true, TimeSpan.Zero);

        var set = await Box.RunSelectAsync("erp-dev", "SELECT * FROM KUNDEN WHERE ID > :id;", new Dictionary<string, object?> { [":id"] = 0m }, 1, Ct);
        var twice = await Assert.ThrowsAsync<AgentException>(() =>
            Box.RunSelectAsync("erp-dev", "SELECT 1 FROM DUAL", new Dictionary<string, object?> { ["id"] = 1m, [":ID"] = 2m }, 1, Ct));

        Assert.Equal("SELECT * FROM KUNDEN WHERE ID > :id", _rows.Query!.Sql);
        Assert.Equal(("id", (object?)0m), (_rows.Query.Parameters.Single().Name, _rows.Query.Parameters.Single().Value));
        Assert.Equal(2, _rows.Take);
        Assert.Equal([1m, "a@b.de"], Assert.Single(set.Rows));
        Assert.True(set.More);
        Assert.True(Assert.Single(Box.ListConnections()).RunSelect);
        Assert.Contains("given twice", twice.Message, StringComparison.Ordinal); // review WP-99 M2: was "An item with the same key"
    }

    /// <summary>
    /// A link reaches another database – Prod, say – and a function there may write (measured, review 3.75.0, A1; decision of
    /// the user 2026-12-07). The answer is asked once per login and kept for it (code review of R10, #2: no roundtrip on every
    /// call over the VPN); a new connect – a new schema – or another user asks again.
    /// </summary>
    [Fact]
    public async Task Run_select_asks_once_per_login_whether_the_user_sees_a_database_link()
    {
        var connection = await OpenAsync(hidden: null);
        var box = Box;

        await box.RunSelectAsync("erp-dev", "SELECT 1 FROM DUAL", null, 1, Ct);
        _rows.Links = true; // created while the connection is open: noticed after the next connect
        await box.RunSelectAsync("erp-dev", "SELECT 2 FROM DUAL", null, 1, Ct);
        Assert.Equal(1, _rows.LinkProbes);
        Assert.True(Assert.Single(box.ListConnections()).RunSelect);

        _open[0] = connection with { Schema = new SchemaCache(_reader, Owner) }; // connected again
        var error = await Assert.ThrowsAsync<AgentException>(() => box.RunSelectAsync("erp-dev", "SELECT 3 FROM DUAL", null, 1, Ct));
        await Assert.ThrowsAsync<AgentException>(() => box.RunSelectAsync("erp-dev", "SELECT 4 FROM DUAL", null, 1, Ct));

        Assert.Contains("sees a database link", error.Message, StringComparison.Ordinal);
        Assert.Equal("SELECT 2 FROM DUAL", _rows.Query!.Sql);
        Assert.Equal(2, _rows.LinkProbes); // the second refusal needs no roundtrip
        Assert.False(Assert.Single(box.ListConnections()).RunSelect);

        _open[0] = _open[0] with { Profile = connection.Profile with { User = "other" } }; // the same schema, another user
        _rows.Links = false;
        Assert.True(Assert.Single(box.ListConnections()).RunSelect);
        await box.RunSelectAsync("erp-dev", "SELECT 5 FROM DUAL", null, 1, Ct);
        Assert.Equal(3, _rows.LinkProbes);
    }

    [Fact]
    public async Task Explain_plan_reads_no_row_and_so_runs_on_prod_too()
    {
        await OpenAsync(kind: ConnectionKind.Prod, hidden: null, name: "erp-prod");
        _reader.ExplainAsync(Arg.Any<QuerySpec>(), Arg.Any<CancellationToken>()).Returns(call => new ExecutionPlan(PlanSource.Estimated, call.Arg<QuerySpec>().Sql,
            [new PlanStep(0, 0, "SELECT STATEMENT", null, null, null, 3, 1, 20, null, null), new PlanStep(1, 1, "TABLE ACCESS", "FULL", Owner, "KUNDEN", 3, 1, 20, null, "\"ID\"=1")]));

        var plan = await Box.ExplainPlanAsync("erp-prod", "SELECT * FROM KUNDEN WHERE ID = 1", Ct);

        Assert.Equal(["SELECT STATEMENT", "TABLE ACCESS FULL"], plan.Steps.Select(s => s.Operation));
        Assert.Equal(("APP.KUNDEN", "\"ID\"=1"), (plan.Steps[1].Object, plan.Steps[1].Filter));
        Assert.Null(_rows.Query);
        await Assert.ThrowsAsync<AgentException>(() => Box.ExplainPlanAsync("erp-prod", "DELETE FROM KUNDEN", Ct));
    }

    /// <summary>The estimated rows of a filter on a hidden column tell how its values are spread (review 3.75.0, A2).</summary>
    [Fact]
    public async Task Explain_plan_does_not_run_where_columns_are_hidden()
    {
        await OpenAsync(hidden: "*.EMAIL");

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.ExplainPlanAsync("erp-dev", "SELECT * FROM KUNDEN WHERE EMAIL = 'x'", Ct));

        Assert.Equal(AgentToolbox.ExplainPlanHiddenRefusal, error.Message);
        await _reader.DidNotReceive().ExplainAsync(Arg.Any<QuerySpec>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Deep review 3.84.0 outside input, OA3: a release tightened while a call reads applies to that call too.</summary>
    [Theory]
    [InlineData("off")]
    [InlineData("schema")]
    [InlineData("prod")]
    [InlineData("hidden")]
    [InlineData("closed")]
    [InlineData(null)] // loosened: no reason to refuse
    public async Task Rows_read_while_the_user_tightened_the_release_are_not_handed_out(string? change)
    {
        var connection = await OpenAsync(hidden: null);
        _rows.Data.Add(new() { ["ID"] = 1m });
        _rows.Sql = new SqlPage([new SqlColumn("ID", KundenColumns[0])], [[1m]], true, TimeSpan.Zero);
        _reader.ExplainAsync(Arg.Any<QuerySpec>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _rows.OnRead?.Invoke();
            return new ExecutionPlan(PlanSource.Estimated, call.Arg<QuerySpec>().Sql, []);
        });
        void Tighten()
        {
            var profile = connection.Profile;
            _open.Clear();
            if (change != "closed")
            {
                _open.Add(connection with
                {
                    Profile = change switch
                    {
                        "off" => profile with { AgentAccess = AgentAccess.Off },
                        "schema" => profile with { AgentAccess = AgentAccess.Schema },
                        "prod" => profile.InEnvironment(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod)),
                        "hidden" => profile with { AgentHiddenColumns = "*.EMAIL" },
                        _ => profile with { AgentUi = true },
                    },
                });
            }
        }

        foreach (var call in new Func<Task>[]
                 {
                     () => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct),
                     () => Box.CountAsync("erp-dev", "KUNDEN", [], Ct),
                     () => Box.RunSelectAsync("erp-dev", "SELECT * FROM KUNDEN", null, 10, Ct),
                     () => Box.ExplainPlanAsync("erp-dev", "SELECT * FROM KUNDEN", Ct),
                 })
        {
            _open.Clear();
            _open.Add(connection);
            _rows.OnRead = Tighten;

            if (change is null)
            {
                await call();
            }
            else
            {
                Assert.Contains("while the call ran", (await Assert.ThrowsAsync<AgentException>(call)).Message, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// The answer was dropped, but the query loaded the database up to the call's time limit (E2E, fix-night-review-followup). Another change
    /// of the connections lets it run.
    /// </summary>
    [Theory]
    [InlineData("query_table")]
    [InlineData("count")]
    [InlineData("run_select")]
    public async Task A_query_is_cancelled_once_the_release_is_tightened(string tool)
    {
        var connection = await OpenAsync(hidden: null);
        var reading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _rows.Hold = async ct =>
        {
            reading.SetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
        };
        Task call = tool switch
        {
            "query_table" => Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct),
            "count" => Box.CountAsync("erp-dev", "KUNDEN", [], Ct),
            _ => Box.RunSelectAsync("erp-dev", "SELECT * FROM KUNDEN", null, 10, Ct),
        };
        var token = await reading.Task.WaitAsync(Ct);

        _connections.Changed += Raise.Event<Action>();
        Assert.False(token.IsCancellationRequested);
        _open[0] = connection with { Profile = connection.Profile with { AgentAccess = AgentAccess.Off } };
        _connections.Changed += Raise.Event<Action>();

        Assert.Contains("while the call ran", (await Assert.ThrowsAsync<AgentException>(() => call.WaitAsync(TimeSpan.FromSeconds(30), Ct))).Message, StringComparison.Ordinal);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_free_query_does_not_start_once_the_release_was_tightened()
    {
        var connection = await OpenAsync(hidden: null);
        _rows.OnLinkProbe = () => _open[0] = connection with { Profile = connection.Profile with { AgentAccess = AgentAccess.Off } };

        await Assert.ThrowsAsync<AgentException>(() => Box.RunSelectAsync("erp-dev", "SELECT * FROM KUNDEN", null, 10, Ct));

        Assert.Null(_rows.Query);
    }

    /// <summary>The structure is read first, over the VPN: tightened meanwhile, no row is asked for.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_table_is_not_read_once_the_release_was_tightened(bool count)
    {
        var connection = await OpenAsync();
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _open[0] = connection with { Profile = connection.Profile with { AgentAccess = AgentAccess.Off } };
            return new TableDetails(Kunden, KundenColumns, ["ID"], [], false);
        });

        await Assert.ThrowsAsync<AgentException>(() =>
            count ? Box.CountAsync("erp-dev", "KUNDEN", [], Ct) : (Task)Box.QueryTableAsync("erp-dev", "KUNDEN", [], [], null, 10, 0, Ct));

        Assert.Null(_rows.Details);
    }

    [Fact]
    public async Task Describe_table_and_the_list_of_connections_tell_what_is_hidden()
    {
        await OpenAsync(hidden: "*.EMAIL\n*.IBAN");

        var table = await Box.DescribeTableAsync("erp-dev", "KUNDEN", Ct);
        var listed = Assert.Single(Box.ListConnections());

        Assert.Equal(["EMAIL"], table.Columns.Where(c => c.HiddenFromAgents == true).Select(c => c.Name));
        Assert.Equal((AgentAccess.Data, (int?)2), (listed.Access, listed.HiddenColumnPatterns));
    }

    /// <summary>The rows of a test: values by column name, handed out in the order of the (narrowed) table the tools ask for.</summary>
    private sealed class FakeRows : IAgentRows
    {
        public List<Dictionary<string, object?>> Data { get; } = [];

        public SqlPage? Sql { get; set; }

        /// <summary>What happens while a read runs.</summary>
        public Action? OnRead { get; set; }

        /// <summary>A read waits for this, with its token.</summary>
        public Func<CancellationToken, Task> Hold { get; set; } = _ => Task.CompletedTask;

        /// <summary>What happens while the question for database links runs.</summary>
        public Action? OnLinkProbe { get; set; }

        public TableDetails? Details { get; private set; }

        public RowFilter? Filter { get; private set; }

        public IReadOnlyList<SortSpec>? Sorts { get; private set; }

        public PageSpec? Page { get; private set; }

        public QuerySpec? Query { get; private set; }

        public int Take { get; private set; }

        public async Task<RowPage> ReadPageAsync(TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken)
        {
            (Details, Filter, Sorts, Page) = (table, filters, sorts, page);
            OnRead?.Invoke();
            await Hold(cancellationToken);
            var rows = Data.Skip(page.Offset).Take(page.Limit)
                .Select(d => new RowData(RowKey.None.Instance, [.. table.Columns.Select(c => d.GetValueOrDefault(c.Name))]))
                .ToList();
            return new RowPage(rows, rows.Count < page.Limit, TimeSpan.Zero);
        }

        public async Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken)
        {
            (Details, Filter) = (table, filters);
            OnRead?.Invoke();
            await Hold(cancellationToken);
            return 42;
        }

        /// <summary>Whether the user sees a database link (<see cref="OracleCatalogProbes.DbLinks"/>).</summary>
        public bool Links { get; set; }

        public int LinkProbes { get; private set; }

        public async Task<SqlPage> ReadSqlAsync(QuerySpec query, int take, CancellationToken cancellationToken)
        {
            if (query.Sql == OracleCatalogProbes.DbLinks)
            {
                OnLinkProbe?.Invoke();
                LinkProbes++;
                return new SqlPage([], Links ? [[1m]] : [], true, TimeSpan.Zero);
            }

            OnRead?.Invoke();
            await Hold(cancellationToken);
            (Query, Take) = (query, take);
            return Sql ?? new SqlPage([], [], true, TimeSpan.Zero);
        }
    }
}
