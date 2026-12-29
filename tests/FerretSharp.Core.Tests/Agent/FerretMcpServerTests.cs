using System.IO.Pipelines;
using System.Text.Json;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Mcp;
using FerretSharp.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>
/// The MCP server of WP-99 as an agent meets it: the SDK's own client over a pair of in-memory streams, as the app's pipe
/// carries them. What the tools answer is <see cref="AgentToolboxTests"/>; here the protocol, the errors and the log.
/// </summary>
public sealed class FerretMcpServerTests
{
    private static readonly string[] ExpectedTools =
        [
            "list_connections", "find_objects", "describe_table", "paths_between", "get_ddl", "plsql_source", "search_plsql", "model_report", "column_usage",
            "query_table", "count", "run_select", "explain_plan", "list_scripts", "run_script", "open_tab", "put_sql_in_editor", "propose_changes",
            "server_load", "lock_waits", "app_statements",
        ];

    /// <summary>WP-99 M3: these act in the window (a tab, SQL in an editor, a proposal the user answers) – never a write.</summary>
    private static readonly string[] WindowTools = ["open_tab", "put_sql_in_editor", "propose_changes"];

    private readonly AgentCallLog _log = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();

    private async Task<AgentToolbox> ToolboxAsync()
    {
        var reader = _reader;
        reader.GetTablesAsync("APP", Arg.Any<CancellationToken>()).Returns([new TableSummary("APP", "KUNDEN", TableKind.Table)]);
        reader.GetSynonymTargetsAsync("APP", Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetPlSqlObjectsAsync("APP", Arg.Any<CancellationToken>()).Returns([]);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        var schema = new SchemaCache(reader, "APP");
        await schema.LoadAsync(Ct);
        var profile = new ConnectionProfile(Guid.NewGuid(), "erp-dev", ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false,
            AgentAccess: AgentAccess.Schema);
        var connections = Substitute.For<IAgentConnections>();
        connections.Open.Returns([new AgentConnection(profile, schema, "19.0", null, null, null)]);
        return new AgentToolbox(connections);
    }

    /// <summary>Starts the server on in-memory streams and connects the SDK's client to it.</summary>
    private async Task<(McpClient Client, Task Server, CancellationTokenSource Stop)> ConnectAsync(TimeProvider? time = null)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var server = new FerretMcpServer(await ToolboxAsync(), _log, time: time).RunAsync(toServer.Reader.AsStream(), toClient.Writer.AsStream(), stop.Token);
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), cancellationToken: Ct);
        return (client, server, stop);
    }

    [Fact]
    public async Task An_agent_sees_read_only_tools_and_gets_json_and_the_log_counts_it_as_long_as_it_is_connected()
    {
        var (client, server, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var tools = await client.ListToolsAsync(cancellationToken: Ct);
                var result = await client.CallToolAsync("list_connections", new Dictionary<string, object?>(), cancellationToken: Ct);

                Assert.Equal(ExpectedTools, tools.Select(t => t.Name));
                Assert.All(tools, t => Assert.Equal(
                    ((bool?)!WindowTools.Contains(t.Name), (bool?)false),
                    (t.ProtocolTool.Annotations?.ReadOnlyHint, t.ProtocolTool.Annotations?.DestructiveHint)));
                Assert.NotEqual(true, result.IsError);
                using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
                Assert.Equal(("erp-dev", "schema"), (json.RootElement[0].GetProperty("name").GetString(), json.RootElement[0].GetProperty("access").GetString()));
                Assert.Equal((1, 1), (_log.Sessions, _log.Total));
            }

            // Switching the server off ends the session quietly (the in-memory streams stay open when the client goes).
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        Assert.Equal(0, _log.Sessions);
    }

    /// <summary>
    /// WP-100: an answer is read as text, not as HTML – umlauts, quotes and angle brackets come as they are. Code review:
    /// invisible format characters (bidi override, zero width) stay escaped, the model reads the escape, not the character.
    /// </summary>
    [Fact]
    public void An_answer_keeps_umlauts_and_signs_as_they_are_and_escapes_what_json_must_or_hides()
    {
        var text = FerretMcpServer.AnswerText(new { Comment = "Kunde für O'Brien <A+B> & \"C\"\n\u202Eabc\u200B" });

        Assert.Equal("{\"comment\":\"Kunde für O'Brien <A+B> & \\\"C\\\"\\n\\u202Eabc\\u200B\"}", text);

        // Review 3.86.0, A10: what shows as nothing or as a blank, as in an error – a filler, the empty Braille pattern, tags, a variation selector.
        Assert.Equal("{\"comment\":\"a\\u3164b\\u2800c\\uDB40\\uDC41 \\uD83D\\uDE00 ❤\\uFE0F\"}", FerretMcpServer.AnswerText(new { Comment = "a\u3164b\u2800c\U000E0041 😀 ❤\uFE0F" }));
    }

    [Theory]
    [InlineData("describe_table", "{\"connection\":\"erp-prod\",\"table\":\"KUNDEN\"}", "No connection \"erp-prod\" is open", "KUNDEN")]
    [InlineData("find_objects", "{\"connection\":\"erp-dev\",\"query\":\"KUN\",\"limit\":\"ten\"}", "\"limit\" must be an integer", "KUN")]
    // WP-99 M2: the log names the filtered columns, never a value, and a query without its literals; WP-100: nor its numbers
    // and comments.
    [InlineData("query_table", "{\"connection\":\"erp-dev\",\"table\":\"KUNDEN\",\"filters\":[{\"column\":\"NAME\",\"op\":\"eq\",\"value\":\"Meier\"}]}", "released for its schema only", "KUNDEN (NAME)")]
    [InlineData("run_select", "{\"connection\":\"erp-dev\",\"sql\":\"SELECT * FROM KUNDEN WHERE NAME = 'Meier'\"}", "released for its schema only", "SELECT * FROM KUNDEN WHERE NAME = '***'")]
    [InlineData("run_select", "{\"connection\":\"erp-dev\",\"sql\":\"SELECT * FROM KUNDEN WHERE ID = 4711 /* Meier */\"}", "released for its schema only", "SELECT * FROM KUNDEN WHERE ID = *** /* *** */")]
    [InlineData("explain_plan", "{\"connection\":\"erp-prod\",\"sql\":\"SELECT * FROM KUNDEN WHERE ID = 4711\"}", "No connection \"erp-prod\" is open", "SELECT * FROM KUNDEN WHERE ID = ***")]
    [InlineData("count", "{\"connection\":\"erp-dev\",\"table\":\"KUNDEN\",\"filters\":[{\"column\":\"NAME\",\"op\":\"eq\",\"value\":{\"x\":1}}]}", "must hold strings, numbers or booleans", null)]
    [InlineData("run_select", "{\"connection\":\"erp-dev\",\"sql\":\"SELECT 1 FROM DUAL\",\"binds\":{\"id\":1,\"id\":2}}", "The bind \"id\" is given twice", "SELECT *** FROM DUAL")]
    public async Task A_call_that_cannot_be_answered_comes_back_as_a_tool_error_and_is_logged_with_its_subject(
        string tool, string arguments, string message, string? subject)
    {
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var args = JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!;

                var result = await client.CallToolAsync(tool, args, cancellationToken: Ct);

                Assert.True(result.IsError);
                Assert.Contains(message, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
                var call = Assert.Single(_log.Calls);
                Assert.Equal((tool, subject), (call.Tool, call.Subject));
                Assert.Contains(message, call.Error, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Review WP-99: the SDK answers requests of one session concurrently – an agent could send many data dictionary queries at
    /// once over the connections the window works on. One call at a time per agent; the next waits within its time limit.
    /// </summary>
    [Fact]
    public async Task An_agent_s_calls_run_one_after_the_other()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<SourceHit>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, most = 0, arrived = 0;
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            Interlocked.Increment(ref arrived);
            try
            {
                return await gate.Task;
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        });
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var calls = Enumerable.Range(0, 3).Select(i => client.CallToolAsync(
                    "search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = $"KUNDEN_{i}" }, cancellationToken: Ct).AsTask()).ToList();
                await Wait.UntilAsync(() => Volatile.Read(ref arrived) > 0, "the first call reached the database");
                await Task.Delay(300, Ct); // room for a second call to start alongside (it did before the fix)
                gate.SetResult([]);

                var results = await Task.WhenAll(calls);

                Assert.All(results, r => Assert.NotEqual(true, r.IsError));
                Assert.Equal((3, 1), (Volatile.Read(ref arrived), Volatile.Read(ref most)));
            }
        }
    }

    /// <summary>
    /// Review WP-99, second pass: a call that hangs (a silent VPN, a driver that ignores the cancel) holds the agent's next
    /// calls – those say so instead of blaming their own database.
    /// </summary>
    [Fact]
    public async Task A_call_waiting_behind_a_hanging_one_says_so_when_its_time_is_up()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<SourceHit>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Interlocked.Increment(ref arrived);
            return gate.Task; // ignores the cancel, as a hanging driver call
        });
        var time = new CountingTimeProvider();
        var (client, _, stop) = await ConnectAsync(time);
        using (stop)
        {
            await using (client)
            {
                var first = client.CallToolAsync("search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = "KUNDEN" }, cancellationToken: Ct).AsTask();
                await Wait.UntilAsync(() => Volatile.Read(ref arrived) == 1, "the first call reached the database");
                var second = client.CallToolAsync("find_objects", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["query"] = "KUN" }, cancellationToken: Ct).AsTask();
                await Wait.UntilAsync(() => time.Timers == 2, "the second call started its time limit");

                time.Advance(FerretMcpServer.CallTimeout + TimeSpan.FromSeconds(1));
                var waited = await second;
                gate.SetResult([]);

                Assert.True(waited.IsError);
                Assert.Contains("an earlier call of yours is still running", Assert.IsType<TextContentBlock>(Assert.Single(waited.Content)).Text, StringComparison.Ordinal);
                Assert.NotEqual(true, (await first).IsError); // it ignored the cancel and answered late
            }
        }
    }

    /// <summary>
    /// Review WP-99 M2: the agents share one session per connection; a call of another agent that gave up resets it, and the
    /// read on it ends at once – that is no timeout of this call.
    /// </summary>
    [Fact]
    public async Task A_call_whose_session_closed_under_it_says_so_instead_of_a_timeout()
    {
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<SourceHit>>(new OperationCanceledException()));
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var result = await client.CallToolAsync("search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = "KUNDEN" }, cancellationToken: Ct);

                Assert.True(result.IsError);
                Assert.Contains("the session it read on was closed", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Deep review 3.84.0 outside input, OA5: in the dock a call given up looked like one that was answered.</summary>
    [Fact]
    public async Task A_call_the_agent_gives_up_is_logged_as_cancelled()
    {
        var arrived = 0;
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            Interlocked.Increment(ref arrived);
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return [];
        });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var server = new FerretMcpServer(await ToolboxAsync(), _log);
        var call = server.CallAsync(new CallToolRequestParams
        {
            Name = "search_plsql",
            Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"connection\":\"erp-dev\",\"text\":\"KUNDEN\"}"),
        }, cancel.Token);
        await Wait.UntilAsync(() => Volatile.Read(ref arrived) == 1, "the call reached the database");

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.StartsWith("Cancelled", Assert.Single(_log.Calls).Error, StringComparison.Ordinal);
    }

    /// <summary>The agent's process ends while its query runs: it went on up to the time limit (E2E, fix-night-review-followup).</summary>
    [Fact]
    public async Task A_query_ends_with_the_agent_that_asked_for_it()
    {
        var reading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            reading.SetResult(call.Arg<CancellationToken>());
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return [];
        });
        var toServer = new Pipe();
        var toClient = new Pipe();
        var server = new FerretMcpServer(await ToolboxAsync(), _log).RunAsync(toServer.Reader.AsStream(), toClient.Writer.AsStream(), Ct);
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), cancellationToken: Ct);
        var call = client.CallToolAsync("search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = "KUNDEN" }, cancellationToken: Ct).AsTask();
        var token = await reading.Task.WaitAsync(Ct);

        await toServer.Writer.CompleteAsync(); // as the pipe does once the relay's process is gone

        await server.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await Wait.UntilAsync(() => token.IsCancellationRequested && _log.Calls.Count == 1, "the query was cancelled and the call logged");
        Assert.StartsWith("Cancelled", Assert.Single(_log.Calls).Error, StringComparison.Ordinal);
        await client.DisposeAsync();
        // Mostly nobody answers any more; the server's last answer may still get out before the SDK sees the end (red release run of 3.85.0).
        Assert.True(await Record.ExceptionAsync(() => call) is not null || (await call).IsError == true, "the call neither failed nor reported an error");
    }

    /// <summary>Review 3.83.0, A22: hidden and reversed text of the database is marked in an error as it is in an answer.</summary>
    [Fact]
    public async Task Invisible_characters_in_an_error_are_shown()
    {
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<SourceHit>>(new DatabaseException("ORA-20001: Kunde\u202Eabc\U000E0041", "ORA-20001")));
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var result = await client.CallToolAsync("search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = "KUNDEN" }, cancellationToken: Ct);

                Assert.Contains("ORA-20001: Kunde\\u202Eabc\\uDB40\\uDC41", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Review WP-99: an argument is a name or a search text – a longer one is refused before any tool reads it.</summary>
    [Theory]
    [InlineData(1000, false)]
    [InlineData(1001, true)]
    public async Task A_text_argument_longer_than_a_name_is_refused(int length, bool refused)
    {
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var result = await client.CallToolAsync(
                    "find_objects", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["query"] = new string('K', length) }, cancellationToken: Ct);

                Assert.Equal(refused, result.IsError == true);
                Assert.Equal(refused, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text.Contains("longer than 1000", StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Deep review 3.84.0 outside input, OA11: the limit of a free query stood in the way of the editor's larger one.</summary>
    [Theory]
    [InlineData("put_sql_in_editor", "does not let agents act in the window")]
    [InlineData("run_select", "\"sql\" is longer than 20000 characters")]
    public async Task A_script_for_the_editor_may_be_longer_than_a_free_query(string tool, string message)
    {
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var result = await client.CallToolAsync(
                    tool, new Dictionary<string, object?> { ["connection"] = "erp-dev", ["sql"] = "SELECT 1 FROM dual --" + new string('x', 30_000) }, cancellationToken: Ct);

                Assert.Contains(message, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Deep review 3.84.0 outside input, OA10: the SDK reads a message of any size into the memory of the app, where the user's
    /// open transactions live (measured: 64 MB without a line end, all of it read).
    /// </summary>
    [Fact]
    public async Task A_message_without_end_ends_the_session()
    {
        var endless = new EndlessStream(64 * 1024 * 1024);

        await new FerretMcpServer(await ToolboxAsync(), _log).RunAsync(endless, Stream.Null, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.InRange(endless.Taken, FerretMcpServer.MaxMessageBytes, FerretMcpServer.MaxMessageBytes + 1024 * 1024);
        Assert.Equal(0, _log.Sessions);
    }

    /// <summary>OA10: a client in a loop does not queue calls without end behind one that hangs.</summary>
    [Fact]
    public async Task Calls_beyond_the_most_that_may_wait_are_refused_at_once()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<SourceHit>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ => gate.Task);
        var server = new FerretMcpServer(await ToolboxAsync(), _log);
        Task<CallToolResult> Call() => server.CallAsync(new CallToolRequestParams
        {
            Name = "search_plsql",
            Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"connection\":\"erp-dev\",\"text\":\"KUNDEN\"}"),
        }, Ct);
        var calls = Enumerable.Range(0, FerretMcpServer.MaxWaiting + 1).Select(_ => Call()).ToList(); // one runs, the others wait

        var refused = await Call();
        gate.SetResult([]);

        Assert.True(refused.IsError);
        Assert.Contains("calls of yours are waiting", Assert.IsType<TextContentBlock>(Assert.Single(refused.Content)).Text, StringComparison.Ordinal);
        Assert.All(await Task.WhenAll(calls), r => Assert.NotEqual(true, r.IsError));
        Assert.NotEqual(true, (await Call()).IsError); // counted down again
    }

    /// <summary>One line without an end, up to <paramref name="length"/> bytes.</summary>
    private sealed class EndlessStream(long length) : MemoryStream
    {
        public long Taken { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Min(buffer.Length, length - Taken);
            buffer.Span[..count].Fill((byte)'a');
            Taken += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    /// <summary>E2E WP-99: what the agent sends is foreign input – the call log keeps it as one short line.</summary>
    [Fact]
    public async Task A_name_the_agent_sends_is_kept_as_one_short_line()
    {
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var name = "erp\nprod" + new string('x', 500);

                await client.CallToolAsync("describe_table", new Dictionary<string, object?> { ["connection"] = name, ["table"] = $"K\r\nUND{new string(' ', 300)}EN\u202E\u3164\U000E0041" }, cancellationToken: Ct);

                var call = Assert.Single(_log.Calls);
                Assert.StartsWith("erp prod", call.Connection, StringComparison.Ordinal);
                Assert.Equal(201, call.Connection!.Length); // 200 and the ellipsis
                Assert.Equal("K UND EN\\u202E\\u3164\\uDB40\\uDC41", call.Subject);
                Assert.DoesNotContain('\n', call.Error!);
            }
        }
    }

    /// <summary>Review WP-99 M1-9: an unknown tool name goes into the error (and the SDK's log) as one short line too.</summary>
    [Fact]
    public async Task An_unknown_tool_name_comes_back_as_one_line()
    {
        var (client, _, stop) = await ConnectAsync();
        using (stop)
        {
            await using (client)
            {
                var error = await Assert.ThrowsAsync<McpProtocolException>(() =>
                    client.CallToolAsync("drop_table\r\nINFO forged entry", new Dictionary<string, object?>(), cancellationToken: Ct).AsTask());

                Assert.Contains("Unknown tool \"drop_table INFO forged entry\"", error.Message, StringComparison.Ordinal);
                Assert.Empty(_log.Calls);
            }
        }
    }

    /// <summary>
    /// Review 3.75.0, A11: an error the agent did not cause reaches it without what the driver or the system adds – server and
    /// port of a network error, the path of a file; Oracle's text of a failed statement stays (it names what the agent sent).
    /// </summary>
    [Theory]
    [InlineData("network", "ORA-50201: the database could not be reached")]
    [InlineData("driver login", "ORA-50127: the login failed.")] // code review R37, 6: no network error any more, but the driver's text
    [InlineData("open timed out", "the database could not be reached")] // review WP-101, 12: no code, the driver's last error
    [InlineData("lost", "the database could not be reached")]
    [InlineData("only its session lost", "the database could not be reached")]
    [InlineData("statement", "ORA-00942: table or view LINK_SECRET does not exist")]
    [InlineData("refused", "The connection is not open.")]
    [InlineData("bug", "an unexpected error (IOException).")]
    public async Task An_error_the_agent_did_not_cause_reaches_it_without_server_or_path(string kind, string expected)
    {
        Exception ex = kind switch
        {
            "network" => new DatabaseException("Failed to connect to db-prod.example:1521", "ORA-50201"),
            "driver login" => new DatabaseException(@"No entry found for db-prod.example in wallet located by C:\Users\someone\wallet", "ORA-50127"),
            "open timed out" => new SessionOpenTimeoutException(SessionOpening.AttemptLimits, "Failed to connect to db-prod.example:1521"),
            "lost" => new DatabaseException("Failed to connect to db-prod.example:1521", null,
                new SessionOpenTimeoutException(SessionOpening.AttemptLimits, "Failed to connect to db-prod.example:1521")) { IsConnectionLost = true },
            "only its session lost" => new DatabaseException("closed db-prod.example:1521", null,
                new DatabaseException("closed db-prod.example:1521") { IsConnectionLost = true }),
            "statement" => new DatabaseException("table or view LINK_SECRET does not exist", "ORA-00942"),
            "refused" => new RefusedException("The connection is not open."),
            _ => new IOException(@"C:\Users\someone\secret.sql is locked"),
        };

        _reader.SearchSourceAsync("APP", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<SourceHit>>(ex));
        var (client, _, stop) = await ConnectAsync();
        string message;
        using (stop)
        {
            await using (client)
            {
                var result = await client.CallToolAsync("search_plsql", new Dictionary<string, object?> { ["connection"] = "erp-dev", ["text"] = "KUNDEN" }, cancellationToken: Ct);
                message = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text.Replace("FerretSharp could not answer: ", "", StringComparison.Ordinal);
            }
        }

        Assert.StartsWith(expected, message, StringComparison.Ordinal);
        Assert.DoesNotContain("db-prod", message, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", message, StringComparison.Ordinal);
    }

    /// <summary>Review 3.75.0, A12: the log file names a connection the user has, never the agent's text.</summary>
    [Theory]
    [InlineData("erp-dev", "erp-dev")]
    [InlineData(" ERP-DEV ", "erp-dev")]
    [InlineData("Meier, Hauptstr. 5", null)]
    [InlineData(null, null)]
    public async Task The_log_names_only_a_connection_that_is_open(string? sent, string? logged)
    {
        var toolbox = await ToolboxAsync();

        Assert.Equal(logged, toolbox.ConnectionName(sent));
    }
}
