using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// The tools that act in the window (WP-99 M3): only where the connection allows it, checked against the table before the
/// window sees anything, proposals never on Prod and only by the full primary key.
/// </summary>
public sealed class AgentUiToolsTests
{
    private const string Owner = "APP";

    private static readonly TableSummary Kunden = new(Owner, "KUNDEN", TableKind.Table);
    private static readonly TableSummary Sicht = new(Owner, "V_KUNDEN", TableKind.View);

    private static ColumnInfo Column(string name, string type, int position, int? length = null, bool nullable = true) =>
        new(name, type, length, nullable, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, true, false, null, position);

    private static readonly ColumnInfo[] KundenColumns =
    [
        Column("ID", "NUMBER", 1, nullable: false), Column("STATUS", "VARCHAR2", 2, 1), Column("NAME", "VARCHAR2", 3, 4000), Column("EMAIL", "VARCHAR2", 4, 200),
        Column("NOTIZ", "CLOB", 5),
    ];

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private readonly List<AgentConnection> _open = [];
    private readonly IAgentUi _ui = Substitute.For<IAgentUi>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentToolbox Box
    {
        get
        {
            var connections = Substitute.For<IAgentConnections>();
            connections.Open.Returns(_ => _open.ToList());
            return new AgentToolbox(connections, _ui);
        }
    }

    public AgentUiToolsTests()
    {
        _ui.OpenTableAsync(Arg.Any<AgentTableRequest>(), Arg.Any<CancellationToken>()).Returns("opened");
        _ui.OpenSqlAsync(Arg.Any<AgentSqlRequest>(), Arg.Any<CancellationToken>()).Returns("put");
        _ui.ProposeChangesAsync(Arg.Any<AgentProposal>(), Arg.Any<CancellationToken>()).Returns("shown");
    }

    private async Task OpenAsync(bool ui = true, ConnectionKind? kind = null, string? hidden = "*.EMAIL", string name = "erp-dev")
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns([Kunden, Sicht]);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        _reader.GetPlSqlObjectsAsync(Owner, Arg.Any<CancellationToken>()).Returns([]);
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([new PrimaryKeyInfo(Kunden.Ref, ["ID"])]);
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["KUNDEN"] = KundenColumns, ["V_KUNDEN"] = KundenColumns });
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(ci =>
            ci.Arg<TableSummary>().Kind == TableKind.View
                ? new TableDetails(Sicht, KundenColumns, [], [], false)
                : new TableDetails(Kunden, KundenColumns, ["ID"], [], false));
        var schema = new SchemaCache(_reader, Owner);
        await schema.LoadAsync(Ct);
        PropertyExport Prop(string prop, string column, string type, IReadOnlyList<ValueMapping>? values = null) =>
            new(prop, type, false, false, column, null, values is null ? null : "EnumToString", null, false, values);
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Prop("Id", "ID", "int"), Prop("Status", "STATUS", "KundenStatus", [new("Aktiv", "1", "A"), new("Gesperrt", "2", "G")]), Prop("Name", "NAME", "string")],
            ["Id"], [], "Kunden");
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(4, "8.0.11", "Shop.AppDbContext", "options", null, [kunde]), schema, Ct);
        var profile = new ConnectionProfile(Guid.NewGuid(), name, kind ?? ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false,
            AgentAccess: AgentAccess.Schema, AgentHiddenColumns: hidden, AgentUi: ui);
        _open.Add(new AgentConnection(profile, schema, "19.0", mapping, null, null));
    }

    private static AgentChangeInput Change(string op, (string Column, string? Text)[]? key = null, params (string Column, string? Text)[] values) =>
        new(op, key?.Select(k => new AgentNamedValue(k.Column, k.Text)).ToList(), [.. values.Select(v => new AgentNamedValue(v.Column, v.Text))]);

    [Fact]
    public async Task Acting_in_the_window_needs_the_connection_s_own_permission()
    {
        await OpenAsync(ui: false);

        foreach (var call in new Func<Task>[]
                 {
                     () => Box.OpenTabAsync("erp-dev", "KUNDEN", [], [], Ct),
                     () => Box.PutSqlInEditorAsync("erp-dev", "SELECT 1 FROM dual", Ct),
                     () => Box.ProposeChangesAsync("erp-dev", "KUNDEN", [Change("delete", [("ID", "1")])], null, Ct),
                 })
        {
            Assert.Contains("does not let agents act in the window", (await Assert.ThrowsAsync<AgentException>(call)).Message, StringComparison.Ordinal);
        }

        Assert.Empty(_ui.ReceivedCalls());
        Assert.Null(Assert.Single(Box.ListConnections()).ActInWindow);
    }

    [Fact]
    public async Task A_tab_gets_checked_filters_with_enum_members_as_values_and_no_hidden_column()
    {
        await OpenAsync();

        var done = await Box.OpenTabAsync("erp-dev", "Kunde", [new AgentFilter("Status", "eq", ["Gesperrt"])], [new AgentSort("NAME", true)], Ct);
        var hidden = await Assert.ThrowsAsync<AgentException>(() => Box.OpenTabAsync("erp-dev", "KUNDEN", [new AgentFilter("EMAIL", "isNull", [])], [], Ct));

        Assert.Equal("opened", done.Message);
        await _ui.Received(1).OpenTableAsync(
            Arg.Is<AgentTableRequest>(r => r.Table == Kunden.Ref && r.Filters.Single().Column == "STATUS" && r.Filters.Single().Values.Single() == "G"
                                           && r.Sorts.Single() == new SortSpec("NAME", true)),
            Arg.Any<CancellationToken>());
        Assert.Contains("has no column \"EMAIL\"", hidden.Message, StringComparison.Ordinal);
        Assert.True(Assert.Single(Box.ListConnections()).ActInWindow);
    }

    /// <summary>Review 3.75.0, B2: the tab had its own copy of the narrowing, without the case of every column hidden.</summary>
    [Fact]
    public async Task A_table_whose_every_column_is_hidden_opens_no_tab()
    {
        await OpenAsync(hidden: "KUNDEN.*");

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.OpenTabAsync("erp-dev", "KUNDEN", [], [], Ct));

        Assert.Contains("hides every column", refused.Message, StringComparison.Ordinal);
        await _ui.DidNotReceive().OpenTableAsync(Arg.Any<AgentTableRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_proposal_goes_to_the_window_by_the_key_in_its_order_with_enum_members_as_values()
    {
        await OpenAsync();

        await Box.ProposeChangesAsync("erp-dev", "KUNDEN",
            [Change("update", [("id", "7")], ("Status", "Gesperrt"), ("NAME", "")), Change("insert", null, ("ID", "8"), ("NAME", "Neu")), Change("delete", [("ID", "9")])],
            "  Sperren wie besprochen ", Ct);

        await _ui.Received(1).ProposeChangesAsync(Arg.Is<AgentProposal>(p =>
                p.Table == Kunden.Ref && p.KeyColumns.SequenceEqual(new[] { "ID" }) && p.Reason == "Sperren wie besprochen"
                && p.Rows[0].Kind == AgentChangeKind.Update && p.Rows[0].Key!.Single() == "7"
                && p.Rows[0].Values.SequenceEqual(new[] { new AgentProposedValue("STATUS", "G"), new AgentProposedValue("NAME", null) })
                && p.Rows[1].Kind == AgentChangeKind.Insert && p.Rows[1].Key == null
                && p.Rows[2].Kind == AgentChangeKind.Delete && p.Rows[2].Values.Count == 0),
            Arg.Any<CancellationToken>());
    }

    /// <summary>Each refused before the window sees the proposal.</summary>
    [Theory]
    [InlineData("prod", "not available on Prod")]
    [InlineData("view", "only a table with a primary key")]
    [InlineData("no key", "the key needs ID")]
    [InlineData("key of an insert", "an insert has no key")]
    [InlineData("key changed", "a proposal does not change keys")]
    [InlineData("lob", "a proposal does not set LOBs")]
    [InlineData("hidden", "has no column \"EMAIL\"")]
    [InlineData("key hidden", "its key is hidden from agents")]
    [InlineData("twice", "the row is changed twice")]
    [InlineData("not a number", "Change 1: ID:")]
    [InlineData("values of a delete", "a delete takes the key only")]
    [InlineData("unknown op", "op must be update, insert or delete")]
    [InlineData("bidi in a value", "Change 1: NAME holds the invisible character U+202E")]
    [InlineData("control in a key", "Change 1: ID holds the invisible character U+0007")]
    [InlineData("zero width in the reason", "The reason holds the invisible character U+200B")]
    [InlineData("tag in the reason", "The reason holds the invisible character U+E0041")]
    [InlineData("filler in a value", "Change 1: NAME holds the invisible character U+3164")] // deep review 3.84.0 outside input, OA7
    [InlineData("line separator in a key", "Change 1: ID holds the invisible character U+2028")]
    [InlineData("grouped number", "Change 1: ID: \"1.500\" is no whole number")] // OA8
    [InlineData("grouped key", "Change 1: ID: \"1.500\" is no whole number")]
    [InlineData("lone surrogate", "Change 1: NAME holds a broken character")]
    [InlineData("too large", "more than 200000 characters")]
    public async Task A_proposal_that_does_not_fit_the_table_is_refused(string what, string message)
    {
        await OpenAsync(kind: what == "prod" ? ConnectionKind.Prod : ConnectionKind.Dev, hidden: what == "key hidden" ? "*.ID" : "*.EMAIL");
        var (table, changes) = what switch
        {
            "prod" => ("KUNDEN", new[] { Change("delete", [("ID", "1")]) }),
            "view" => ("V_KUNDEN", [Change("delete", [("ID", "1")])]),
            "no key" => ("KUNDEN", [Change("update", [], ("NAME", "x"))]),
            "key of an insert" => ("KUNDEN", [Change("insert", [("ID", "1")], ("NAME", "x"))]),
            "key changed" => ("KUNDEN", [Change("update", [("ID", "1")], ("ID", "2"))]),
            "lob" => ("KUNDEN", [Change("update", [("ID", "1")], ("NOTIZ", "x"))]),
            "hidden" => ("KUNDEN", [Change("update", [("ID", "1")], ("EMAIL", "x"))]),
            "key hidden" => ("KUNDEN", [Change("insert", null, ("NAME", "x"))]),
            "twice" => ("KUNDEN", [Change("delete", [("ID", "1")]), Change("update", [("ID", "1")], ("NAME", "x"))]),
            "not a number" => ("KUNDEN", [Change("insert", null, ("ID", "abc"))]),
            "values of a delete" => ("KUNDEN", [Change("delete", [("ID", "1")], ("NAME", "x"))]),
            "bidi in a value" => ("KUNDEN", [Change("update", [("ID", "1")], ("NAME", "Rechnung\u202Efdp.exe"))]),
            "control in a key" => ("KUNDEN", [Change("delete", [("ID", "1\u0007")])]),
            "filler in a value" => ("KUNDEN", [Change("update", [("ID", "1")], ("NAME", "Meier\u3164"))]),
            "line separator in a key" => ("KUNDEN", [Change("delete", [("ID", "1\u2028")])]),
            "grouped number" => ("KUNDEN", [Change("insert", null, ("ID", "1.500"))]),
            "grouped key" => ("KUNDEN", [Change("delete", [("ID", "1.500")])]),
            "zero width in the reason" or "tag in the reason" => ("KUNDEN", [Change("delete", [("ID", "1")])]),
            "lone surrogate" => ("KUNDEN", [Change("update", [("ID", "1")], ("NAME", "Kunde\uD800"))]),
            "too large" => ("KUNDEN", [.. Enumerable.Range(1, AgentToolbox.MaxProposedRows).Select(i => Change("update", [("ID", $"{i}")], ("NAME", new string('x', 2000))))]),
            _ => ("KUNDEN", [Change("upsert", [("ID", "1")])]),
        };

        // A tag character (U+E0041, invisible "A") comes as a surrogate pair \u2013 checked by code point (second review of M3).
        var reason = what switch
        {
            "zero width in the reason" => "Doppelte\u200BKunden",
            "tag in the reason" => "Doppelte Kunden\U000E0041",
            _ => null,
        };
        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.ProposeChangesAsync("erp-dev", table, changes, reason, Ct));

        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Empty(_ui.ReceivedCalls());
    }

    [Fact]
    public async Task Sql_goes_into_the_editor_as_given_and_a_window_s_refusal_reaches_the_agent()
    {
        await OpenAsync();
        _ui.OpenSqlAsync(Arg.Any<AgentSqlRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<string>(new AgentException("5 tabs opened by agents are open already")));

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.PutSqlInEditorAsync("erp-dev", "  UPDATE kunden SET name = 'x'  ", Ct));

        Assert.Contains("5 tabs", refused.Message, StringComparison.Ordinal);
        await _ui.Received(1).OpenSqlAsync(Arg.Is<AgentSqlRequest>(r => r.Sql == "UPDATE kunden SET name = 'x'"), Arg.Any<CancellationToken>());
        // What the window tells the user (deep review 3.84.0 outside input, OA12): the second statement stands far to the right.
        await Assert.ThrowsAsync<AgentException>(() => Box.PutSqlInEditorAsync(
            "erp-dev", $"SELECT * FROM kunden;{new string(' ', 400)}DELETE FROM kunden; SELECT 1 FROM dual FOR UPDATE; -- end", Ct));
        await _ui.Received(1).OpenSqlAsync(Arg.Is<AgentSqlRequest>(r => r.Statements == 3 && r.NotQueries == 2), Arg.Any<CancellationToken>());
        await Assert.ThrowsAsync<AgentException>(() => Box.PutSqlInEditorAsync("erp-dev", new string('x', AgentToolbox.MaxEditorSql + 1), Ct));
        await _ui.ReceivedWithAnyArgs(2).OpenSqlAsync(default!, Ct);
    }
}
