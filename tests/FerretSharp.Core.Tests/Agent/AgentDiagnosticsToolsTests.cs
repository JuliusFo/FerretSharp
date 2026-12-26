using System.Text.Json;
using FerretSharp.Core.Agent;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.ServerLoad;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// Milestone 4 of WP-99: the server's load and lock waits need "Schema and data" and go on Prod; SQL text never carries a string
/// literal, a session never its machine or OS user; the app's statements only with their own switch.
/// </summary>
public sealed class AgentDiagnosticsToolsTests
{
    private const string Owner = "APP";

    private readonly List<AgentConnection> _open = [];
    private readonly IAgentDiagnostics _load = Substitute.For<IAgentDiagnostics>();
    private readonly IAgentAppTrace _app = Substitute.For<IAgentAppTrace>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentToolbox Box
    {
        get
        {
            var connections = Substitute.For<IAgentConnections>();
            connections.Open.Returns(_ => _open.ToList());
            return new AgentToolbox(connections, appTrace: _app);
        }
    }

    public AgentDiagnosticsToolsTests()
    {
        _load.ReadTopStatementsAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        _load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _load.ReadBlockingSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);
    }

    private async Task<ConnectionProfile> OpenAsync(AgentAccess access = AgentAccess.Data, ConnectionKind? kind = null, string? hidden = null)
    {
        var schema = new SchemaCache(FakeDatabase.Reader(), Owner);
        await schema.LoadAsync(Ct);
        var profile = new ConnectionProfile(Guid.NewGuid(), "erp", kind ?? ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false,
            AgentAccess: access, AgentHiddenColumns: hidden);
        _open.Add(new AgentConnection(profile, schema, "19.0", null, null, null, Diagnostics: _load));
        return profile;
    }

    private static StatementRow Row(string sqlId, string? text, string? module = null) =>
        new(sqlId, 1, new StatementFigures(4, 2000, 8000, 100, 3, 40, 4, 500, 0, 0), new StatementInfo(sqlId, text, module, Owner), null);

    private static ActiveSession Session(int sid, int? blockedBy = null, bool active = true) =>
        new(sid, 77, "APP", "jdoe", @"CORP\PC-4711", "sqlplus@PC-4711 (TNS V1-V3)", "App@PC-4711", "fs:tag", "abc", active ? "enq: TX - row lock contention" : null,
            active ? "Application" : null, TimeSpan.FromSeconds(12), blockedBy, active);

    /// <summary>Decisions of the user 2026-12-04: rows released is needed; Prod and hidden columns do not keep it from running (no row is read).</summary>
    [Theory]
    [InlineData("schema only", false)]
    [InlineData("prod with hidden columns", true)]
    public async Task The_server_load_needs_rows_released_and_goes_on_prod(string connection, bool runs)
    {
        await (connection == "schema only" ? OpenAsync(AgentAccess.Schema) : OpenAsync(kind: ConnectionKind.Prod, hidden: "*.IBAN"));

        if (runs)
        {
            var load = await Box.ServerLoadAsync("erp", null, null, null, null, Ct);
            var locks = await Box.LockWaitsAsync("erp", Ct);
            Assert.Equal(("erp", "elapsed"), (load.Connection, load.SortedBy));
            Assert.Empty(locks.Waiting);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<AgentException>(() => Box.ServerLoadAsync("erp", null, null, null, null, Ct));
            await Assert.ThrowsAsync<AgentException>(() => Box.LockWaitsAsync("erp", Ct));
            Assert.Contains("Schema and data", refused.Message, StringComparison.Ordinal);
            await _load.DidNotReceive().ReadActiveSessionsAsync(Arg.Any<CancellationToken>());
        }
    }

    /// <summary>
    /// Decision of the user: SQL without its string literals – also a literal cut at 1000 bytes, a q-quote, a national one –
    /// and never a password after IDENTIFIED BY. Numbers stay (as in the log on Prod).
    /// </summary>
    [Theory]
    [InlineData("SELECT * FROM kunden WHERE name = 'Müller' AND id = 7", "SELECT * FROM kunden WHERE name = '***' AND id = 7")]
    [InlineData("SELECT * FROM kunden WHERE name = 'cut in the mid", "SELECT * FROM kunden WHERE name = '***'")]
    [InlineData("SELECT q'[it's]', N'x' FROM dual", "SELECT '***', '***' FROM dual")]
    [InlineData("ALTER USER app IDENTIFIED BY geheim", "ALTER USER app IDENTIFIED BY ***")]
    // Review of M4: comments carry what an app wrote into them – a path under the user's profile, a value.
    [InlineData("-- file: C:\\Users\\jdoe\\Shop\\Orders.cs:42\nSELECT 1 FROM dual", "/* *** */\nSELECT 1 FROM dual")]
    [InlineData("SELECT /* Order for max@firma.de */ id FROM t", "SELECT /* *** */ id FROM t")]
    [InlineData("UPDATE emp SET salary = 5400 WHERE id = 7", "UPDATE emp SET salary = *** WHERE id = ***")]
    public async Task Statement_texts_come_without_literals_and_passwords(string text, string expected)
    {
        // Numbers only where the connection hides columns (a number can be a value of one); the first cases keep theirs.
        await OpenAsync(hidden: text.Contains("salary", StringComparison.Ordinal) ? "*.SALARY" : null);
        _load.ReadTopStatementsAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([Row("a1", text, "sqlplus@PC-4711 (TNS V1-V3)")]);

        var statement = Assert.Single((await Box.ServerLoadAsync("erp", null, null, null, null, Ct)).Statements);

        Assert.Equal(expected, statement.Sql);
        Assert.Equal("sqlplus (TNS V1-V3)", statement.Module);
        Assert.Equal((8.0, 2.0, 2.0), (statement.ElapsedMs, statement.ElapsedMsPerExecution, statement.CpuMs));
    }

    [Fact]
    public async Task The_top_list_takes_the_agents_sort_filter_and_limit_within_bounds()
    {
        await OpenAsync();

        await Box.ServerLoadAsync("erp", "Buffer_Gets_Per_Execution", "app", "web", 500, Ct);
        var unknown = await Assert.ThrowsAsync<AgentException>(() => Box.ServerLoadAsync("erp", "fastest", null, null, null, Ct));

        var host = await Assert.ThrowsAsync<AgentException>(() => Box.ServerLoadAsync("erp", null, null, "@PC-47", null, Ct));

        // Review of M4: the module filter runs on the module as the agent sees it, without host – never spelling out the machine.
        await _load.Received(1).ReadTopStatementsAsync(
            TopStatementSort.BufferGetsPerExecution, new StatementFilter("app", "web") { AsAgentsSee = true }, AgentToolbox.MaxStatements, Arg.Any<CancellationToken>());
        Assert.Contains("elapsed_per_execution", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("cannot hold", host.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_rights_on_the_v_views_the_agent_learns_which_views_it_needs_but_no_role_to_grant()
    {
        await OpenAsync();
        _load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new ServerLoadUnavailableException("no rights"));

        var refused = await Assert.ThrowsAsync<AgentException>(() => Box.LockWaitsAsync("erp", Ct));

        // Review of M4: no advice to grant a role – it would open the views to run_select as well.
        Assert.Contains("V$SESSION", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ROLE", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Decision of the user: database user, program and module – never OS user or machine, not even inside the program's name.</summary>
    [Fact]
    public void A_session_reaches_the_agent_without_its_machine_or_os_user()
    {
        var json = JsonSerializer.Serialize(AgentSession.Of(Session(12, blockedBy: 9)));

        Assert.DoesNotContain("jdoe", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PC-4711", json, StringComparison.Ordinal);
        Assert.DoesNotContain("fs:tag", json, StringComparison.Ordinal);
        Assert.Equal(
            new AgentSession(12, "APP", "sqlplus (TNS V1-V3)", "App", "abc", "enq: TX - row lock contention", "Application", 12, 9, true),
            AgentSession.Of(Session(12, blockedBy: 9)));
    }

    [Theory]
    [InlineData("oracle@dbhost (J000)", "oracle (J000)")]
    [InlineData(@"C:\Users\jdoe\Tools\App.exe", "App.exe")]
    [InlineData("JDBC Thin Client", "JDBC Thin Client")]
    [InlineData("a@b@c", "a")]
    [InlineData("@host", null)]
    [InlineData("  ", null)]
    public void Program_and_module_lose_their_host_and_folder(string name, string? expected) =>
        Assert.Equal(expected, AgentSession.WithoutHost(name));

    /// <summary>Decision of the user 2026-12-04: a database user that names an OS account reaches agents as "(external user)".</summary>
    [Theory]
    [InlineData("OPS$JDOE", AgentSession.ExternalUser)]
    [InlineData("ops$jdoe", AgentSession.ExternalUser)]
    [InlineData("JDOE@CORP.LOCAL", AgentSession.ExternalUser)]
    [InlineData(@"CORP\JDOE", AgentSession.ExternalUser)]
    [InlineData("APP_OPS$", "APP_OPS$")]
    [InlineData("APP", "APP")]
    [InlineData(null, null)]
    public void A_database_user_naming_an_os_account_comes_as_external(string? user, string? expected) =>
        Assert.Equal(expected, AgentSession.DatabaseUser(user));

    /// <summary>Sessions and the schema of a top statement both pass through it.</summary>
    [Fact]
    public async Task Sessions_and_statements_of_an_external_user_do_not_name_it()
    {
        await OpenAsync();
        _load.ReadTopStatementsAsync(Arg.Any<TopStatementSort>(), Arg.Any<StatementFilter>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Row("a1", "SELECT 1 FROM dual") with { Info = new StatementInfo("a1", "SELECT 1 FROM dual", [new("APP", @"web@host1"), new("OPS$JDOE", null)]) }]);
        _load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns([AgentSession.Of(Session(12) with { User = "OPS$JDOE" })]);

        var json = JsonSerializer.Serialize(await Box.ServerLoadAsync("erp", null, null, null, null, Ct));

        Assert.DoesNotContain("JDOE", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("(external user)", json, StringComparison.Ordinal);
        Assert.DoesNotContain("host1", json, StringComparison.Ordinal);
    }

    /// <summary>An idle blocker (an open transaction) is not in the list of active sessions; it is read only if anyone waits.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lock_waits_name_the_waiting_and_their_blockers_also_idle_ones(bool anyWaits)
    {
        await OpenAsync();
        _load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns(
            anyWaits ? [AgentSession.Of(Session(12, blockedBy: 9)), AgentSession.Of(Session(13))] : [AgentSession.Of(Session(13))]);
        _load.ReadBlockingSessionsAsync(Arg.Any<CancellationToken>()).Returns([AgentSession.Of(Session(9, active: false))]);

        var locks = await Box.LockWaitsAsync("erp", Ct);

        Assert.Equal(anyWaits ? [12] : [], locks.Waiting.Select(s => s.Sid));
        Assert.Equal(anyWaits ? [(9, false)] : [], locks.Blockers.Select(s => (s.Sid, s.InCall)));
        await _load.Received(anyWaits ? 1 : 0).ReadBlockingSessionsAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>Deep review 3.84.0 outside input, OA3: other sessions and their SQL are not handed out either once the release is gone.</summary>
    [Fact]
    public async Task The_load_read_while_the_release_was_taken_back_is_not_handed_out()
    {
        await OpenAsync();
        var open = _open[0];
        _load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _open.Clear();
            return [];
        });

        await Assert.ThrowsAsync<AgentException>(() => Box.ServerLoadAsync("erp", null, null, null, null, Ct));
        _open.Add(open);
        await Assert.ThrowsAsync<AgentException>(() => Box.LockWaitsAsync("erp", Ct));
    }

    /// <summary>Decision of the user: the app's statements only with their own switch in Settings › Agents, off by default.</summary>
    [Theory]
    [InlineData(false, true, "App statements for agents")]
    [InlineData(true, false, "No app is attached")]
    public void The_app_statements_need_the_switch_and_an_attached_app(bool released, bool attached, string message)
    {
        _app.Released.Returns(released);
        _app.Recording.Returns(attached ? new AgentAppRecording("Shop", true, null, RecordingSnapshot.Empty, false) : null);

        var refused = Assert.Throws<AgentException>(() => Box.AppStatements(null, null));

        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The text without literals, an error only as its code (a RAISE_APPLICATION_ERROR text may carry values), the app's
    /// connection only if it is open and released.
    /// </summary>
    [Theory]
    [InlineData(AgentAccess.Data, "erp")]
    [InlineData(AgentAccess.Off, null)]
    public async Task App_statements_come_sorted_without_literals_and_error_texts(AgentAccess access, string? connection)
    {
        var profile = await OpenAsync(access);
        var at = DateTimeOffset.UnixEpoch;
        StatementTotals Totals(string text, int count, int ms, string? error = null) =>
            new(StatementOrigin.Linq, text, count, TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(ms), 1, error is null ? 0 : 1, error, null, 1, false, at, at, []);
        var snapshot = RecordingSnapshot.Empty with
        {
            Count = 12,
            Lost = 3,
            Statements = [Totals("SELECT 1 FROM dual", 10, 5), Totals("SELECT * FROM kunden WHERE name = 'Müller'", 2, 90, "ORA-20001: Kunde Müller gesperrt")],
        };
        _app.Released.Returns(true);
        _app.Recording.Returns(new AgentAppRecording("Shop", true, profile.Id, snapshot, false));

        var byTime = Box.AppStatements(null, null);
        var byCount = Box.AppStatements("count", 1);

        Assert.Equal((connection, 3), (byTime.Connection, byTime.Lost));
        Assert.Equal(["SELECT * FROM kunden WHERE name = '***'", "SELECT 1 FROM dual"], byTime.Statements.Select(s => s.Sql));
        Assert.Equal(("ORA-20001", 45.0), (byTime.Statements[0].LastError, byTime.Statements[0].AverageMs));
        Assert.DoesNotContain("Müller", JsonSerializer.Serialize(byTime), StringComparison.Ordinal);
        Assert.Equal(["SELECT 1 FROM dual"], byCount.Statements.Select(s => s.Sql));
        Assert.Throws<AgentException>(() => Box.AppStatements("slowest", null));
    }

    /// <summary>
    /// Decision of the user on review 3.75.0, A14: where the connection the app was recorded on hides columns, numbers are masked
    /// as in server_load – released or not; without a known connection the text stays as it is.
    /// </summary>
    [Theory]
    [InlineData("hides columns", AgentAccess.Data, "SELECT * FROM kunden WHERE id = ***")]
    [InlineData("hides columns, not released", AgentAccess.Off, "SELECT * FROM kunden WHERE id = ***")]
    [InlineData("hides nothing", AgentAccess.Data, "SELECT * FROM kunden WHERE id = 4711")]
    [InlineData("not open", AgentAccess.Data, "SELECT * FROM kunden WHERE id = 4711")]
    [InlineData("hides columns when saved, not open", AgentAccess.Data, "SELECT * FROM kunden WHERE id = ***")]
    public async Task App_statements_mask_numbers_where_the_app_s_connection_hides_columns(string connection, AgentAccess access, string sql)
    {
        var profile = await OpenAsync(access, hidden: connection.StartsWith("hides columns", StringComparison.Ordinal) ? "*.IBAN" : null);
        var at = DateTimeOffset.UnixEpoch;
        var snapshot = RecordingSnapshot.Empty with
        {
            Statements = [new(StatementOrigin.Linq, "SELECT * FROM kunden WHERE id = 4711", 1, TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(5), 1, 0, null, null, 1, false, at, at, [])],
        };
        _app.Released.Returns(true);
        var closed = connection.Contains("not open", StringComparison.Ordinal);
        _app.Recording.Returns(new AgentAppRecording(
            "Shop", true, closed ? Guid.NewGuid() : profile.Id, snapshot, HidesColumns: connection == "hides columns when saved, not open"));

        Assert.Equal(sql, Assert.Single(Box.AppStatements(null, null).Statements).Sql);
    }
}
