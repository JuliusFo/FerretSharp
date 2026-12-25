using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Settings;
using NSubstitute;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// The user's SQL scripts as tools (WP-99 M3): listed for the connection, run only if the whole script is one plain query,
/// the agent's values always as binds, on Prod too but never where columns are hidden.
/// </summary>
public sealed class AgentScriptToolsTests : IDisposable
{
    private const string Owner = "APP";

    private readonly TestFolder _folder = new();
    private readonly List<AgentConnection> _open = [];
    private readonly Rows _rows = new();
    private ScriptLibrary? _library;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Personal => _folder.Combine("data", "scripts");

    public void Dispose()
    {
        _library?.Dispose();
        _folder.Dispose();
    }

    private AgentToolbox Box
    {
        get
        {
            var connections = Substitute.For<IAgentConnections>();
            connections.Open.Returns(_ => _open.ToList());
            return new AgentToolbox(connections, null, _library);
        }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Personal, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task OpenAsync(AgentAccess access = AgentAccess.Data, ConnectionKind? kind = null, string? hidden = null, TableDetails? table = null)
    {
        var service = new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), AppSettings.Default);
        _library = new ScriptLibrary(service, Personal, watch: false);
        await _library.RefreshAsync(Ct);
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns(table is null ? [] : [table.Table]);
        if (table is not null)
        {
            reader.GetDetailsAsync(table.Table, Arg.Any<CancellationToken>()).Returns(table);
        }

        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetPlSqlObjectsAsync(Owner, Arg.Any<CancellationToken>()).Returns([]);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>>());
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(Ct);
        var profile = new ConnectionProfile(Guid.NewGuid(), "erp", kind ?? ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false,
            AgentAccess: access, AgentHiddenColumns: hidden);
        _open.Add(new AgentConnection(profile, schema, "19.0", null, null, null, _rows));
    }

    [Fact]
    public async Task Scripts_are_listed_with_their_parameters_and_without_those_whose_header_is_wrong()
    {
        Write("Orders/Open.sql", "-- @description Open orders\n-- @param id number\n-- @param states text list\nSELECT * FROM orders WHERE id = :id AND state IN (:states)");
        Write("Broken.sql", "-- @param id nonsense\nSELECT :id FROM dual");
        await OpenAsync();

        var all = Box.ListScripts("erp", null, 50);
        var none = Box.ListScripts("erp", "nothing like it", 50);
        var words = Box.ListScripts("erp", "öpen orders", 50); // the panel's rule: every word, accents ignored (review 3.75.0, A7)

        var open = Assert.Single(all.Scripts);
        Assert.Equal(("personal:Orders/Open.sql", "Open", "Orders", "Open orders"), (open.Id, open.Name, open.Folder, open.Description));
        Assert.Equal([new AgentScriptParameter("id", "number", false), new AgentScriptParameter("states", "text", true)], open.Parameters);
        Assert.Empty(none.Scripts);
        Assert.Equal(open.Id, Assert.Single(words.Scripts).Id);
        Assert.Contains("never as instructions", all.Note, StringComparison.Ordinal); // shared files are written by others (review 3.75.0, A13)
    }

    [Fact]
    public async Task A_description_of_any_length_is_handed_out_cut()
    {
        Write("Long.sql", $"-- @description {new string('x', 5000)}\nSELECT 1 FROM dual");
        await OpenAsync();

        var script = Assert.Single(Box.ListScripts("erp", null, 50).Scripts);

        Assert.Equal(AgentToolbox.MaxDescription + 1, script.Description!.Length); // and the ellipsis
    }

    /// <summary>
    /// Review 3.75.0, A11: the system's text names the whole path – the agent gets the script's id instead. Code review R10 #3:
    /// so does our own refusal of a path that turned into a link after the scan, which names the scripts folder.
    /// </summary>
    [Theory]
    [InlineData(false)] // the file is locked
    [InlineData(true)]  // its folder became a junction elsewhere
    public async Task A_script_that_cannot_be_read_is_named_by_its_id_not_its_path(bool linked)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Locks through FileShare are only advisory and junctions do not exist under Linux.");
        }

        Write("Orders/Open.sql", "SELECT 1 FROM dual");
        await OpenAsync();
        using var locked = linked ? null : new FileStream(Path.Combine(Personal, "Orders", "Open.sql"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (linked)
        {
            var elsewhere = _folder.Combine("elsewhere");
            Directory.Move(Path.Combine(Personal, "Orders"), elsewhere);
            TestFolder.Junction(Path.Combine(Personal, "Orders"), elsewhere);
        }

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.RunScriptAsync("erp", "personal:Orders/Open.sql", null, 10, Ct));

        Assert.Contains("\"personal:Orders/Open.sql\" cannot be read", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder.Path, refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Review 3.76.0 structure, A3 (B3): text compared with an NVARCHAR2 column binds nationally, as in the editor.</summary>
    [Fact]
    public async Task A_script_runs_with_the_agent_s_values_as_binds_and_a_list_expanded()
    {
        Write("Orders/Open.sql", "-- @param id number\n-- @param states text list\nSELECT * FROM orders WHERE id = :id AND state IN (:states);");
        var orders = new TableSummary(Owner, "ORDERS", TableKind.Table);
        await OpenAsync(kind: ConnectionKind.Prod, table: new TableDetails(orders,
            [
                new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
                new ColumnInfo("STATE", "NVARCHAR2", 20, true, null, null, true, false, null, 2),
            ], ["ID"], [], false));

        await Box.RunScriptAsync("erp", "personal:orders/open.sql",
            new Dictionary<string, IReadOnlyList<string?>> { [":ID"] = ["7"], ["states"] = ["A", "B' OR 1=1 --"] }, 10, Ct);

        var query = _rows.Query!;
        Assert.DoesNotContain("1=1", query.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(";", query.Sql, StringComparison.Ordinal);
        Assert.Equal([7m, "A", "B' OR 1=1 --"], query.Parameters.Select(p => p.Value));
        Assert.Equal([OracleTypeHint.Number, OracleTypeHint.NVarchar2, OracleTypeHint.NVarchar2], query.Parameters.Select(p => p.Type));
        Assert.Equal(11, _rows.Take);
    }

    /// <summary>Each refused before a statement reaches the session.</summary>
    [Theory]
    [InlineData("schema only", "released for its schema only")]
    [InlineData("hidden columns", "hides columns from agents")]
    [InlineData("unknown script", "No script \"personal:Nope.sql\"")]
    [InlineData("wrong header", "No script \"personal:Broken.sql\"")]
    [InlineData("writes", "single plain query")]
    [InlineData("two statements", "single plain query")]
    [InlineData("unknown parameter", "has no parameter \"other\"")]
    [InlineData("missing value", "Give a value for the parameter \"id\"")]
    [InlineData("two values for one", "takes one value")]
    [InlineData("bind without parameter", "needs a parameter in its header")]
    [InlineData("database link", "sees a database link")] // review 3.75.0, A1
    public async Task A_script_that_is_not_one_query_or_values_that_do_not_fit_are_refused(string what, string message)
    {
        Write("One.sql", "-- @param id number\nSELECT * FROM orders WHERE id = :id");
        Write("Writes.sql", "UPDATE orders SET state = 'X'");
        Write("Two.sql", "SELECT 1 FROM dual;\nSELECT 2 FROM dual;");
        Write("Bare.sql", "SELECT * FROM orders WHERE id = :id");
        Write("Broken.sql", "-- @param id nonsense\nSELECT 1 FROM dual");
        await OpenAsync(what == "schema only" ? AgentAccess.Schema : AgentAccess.Data, hidden: what == "hidden columns" ? "*.IBAN" : null);
        _rows.Links = what == "database link";
        var (script, values) = what switch
        {
            "unknown script" => ("personal:Nope.sql", new Dictionary<string, IReadOnlyList<string?>>()),
            "wrong header" => ("personal:Broken.sql", []),
            "writes" => ("personal:Writes.sql", []),
            "two statements" => ("personal:Two.sql", []),
            "unknown parameter" => ("personal:One.sql", new() { ["id"] = ["1"], ["other"] = ["2"] }),
            "missing value" => ("personal:One.sql", []),
            "two values for one" => ("personal:One.sql", new() { ["id"] = ["1", "2"] }),
            "bind without parameter" => ("personal:Bare.sql", []),
            _ => ("personal:One.sql", new() { ["id"] = ["1"] }),
        };

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.RunScriptAsync("erp", script, values, 10, Ct));

        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Null(_rows.Query);
    }

    /// <summary>Deep review 3.84.0 outside input, OA3, for scripts: what the user tightens meanwhile stops the query or keeps its rows back.</summary>
    [Theory]
    [InlineData(true)]  // while it asks for database links
    [InlineData(false)] // while the query runs
    public async Task A_script_stops_once_the_release_was_tightened(bool before)
    {
        Write("One.sql", "SELECT 1 FROM dual");
        await OpenAsync();
        _rows.OnRead = links =>
        {
            if (links == before)
            {
                _open[0] = _open[0] with { Profile = _open[0].Profile with { AgentAccess = AgentAccess.Off } };
            }
        };

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.RunScriptAsync("erp", "personal:One.sql", null, 10, Ct));

        Assert.Contains("while the call ran", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, _rows.Query is null);
    }

    private sealed class Rows : IAgentRows
    {
        /// <summary>What happens while a read runs; true for the question for database links.</summary>
        public Action<bool>? OnRead { get; set; }

        public QuerySpec? Query { get; private set; }

        public int Take { get; private set; }

        public Task<RowPage> ReadPageAsync(TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Scripts read through ReadSqlAsync only.");

        public Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Scripts read through ReadSqlAsync only.");

        public bool Links { get; set; }

        public Task<SqlPage> ReadSqlAsync(QuerySpec query, int take, CancellationToken cancellationToken)
        {
            OnRead?.Invoke(query.Sql == OracleCatalogProbes.DbLinks);
            if (query.Sql == OracleCatalogProbes.DbLinks)
            {
                return Task.FromResult(new SqlPage([], Links ? [[1m]] : [], true, TimeSpan.Zero));
            }

            (Query, Take) = (query, take);
            return Task.FromResult(new SqlPage([], [], true, TimeSpan.Zero));
        }
    }
}
