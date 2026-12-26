using System.Diagnostics;
using System.Runtime.InteropServices;
using FerretSharp.AppTrace;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// WP-33: attaching to a running app from outside over EventPipe. The app is tests/FerretSharp.FakeEfApp (EF Core 8 with
/// lazy-loading proxies, no diagnostics code), on SQLite (no Docker needed) or on the Oracle container – there the
/// statements it ran are looked up in V$SQL afterwards.
/// </summary>
public sealed partial class AppTraceSourceTests(OracleContainerFixture oracle)
{
    private static readonly string Configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
        StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";

    private static string FakeAppPath => Net8.Require(Path.Combine(ModelHostTests.RepositoryRoot, "tests", "FerretSharp.FakeEfApp", "bin", Configuration, "net8.0", "FerretSharp.FakeEfApp.dll"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly EventPipeTraceSource _source = new(NullLogger<EventPipeTraceSource>.Instance);

    [Fact]
    public async Task The_statements_of_an_app_are_read_from_outside_by_origin()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null, "-environment=fake-test");

        var listed = Assert.Single(_source.ListProcesses(), p => p.Id == app.Id);
        Assert.Equal(("FerretSharp.FakeEfApp", "fake-test"), (listed.Name, listed.Environment));

        var snapshot = await RecordAsync(app);
        int Count(StatementOrigin origin) => snapshot.Origins.SingleOrDefault(o => o.Origin == origin)?.Count ?? 0;
        // 3 rounds: 2 LINQ (orders, FromSql with Count on top), 12 lazy loads, 1 FromSql, 1 raw UPDATE, 1 SaveChanges, 1 ExecuteUpdate and 1 ExecuteDelete
        Assert.Equal(6, Count(StatementOrigin.Linq));
        Assert.Equal(36, Count(StatementOrigin.LazyLoading));
        Assert.Equal(3, Count(StatementOrigin.FromSql));
        Assert.Equal(3, Count(StatementOrigin.ExecuteSql));
        Assert.Equal(3, Count(StatementOrigin.SaveChanges));
        Assert.Equal(6, Count(StatementOrigin.ExecuteUpdate));
        var lazy = Assert.Single(snapshot.Statements, s => s.Origin == StatementOrigin.LazyLoading);
        Assert.Equal(("Positionen", 111L), (lazy.Navigation, lazy.Rows)); // 36 + 37 + 38 lines
        Assert.True(lazy.Repeated); // 12 runs in one context within a moment
        Assert.Contains(".db", snapshot.DataSource, StringComparison.Ordinal); // SQLite: the file
    }

    [Fact]
    public async Task Rows_are_right_for_every_query_shape_and_a_lazy_load_without_a_query_changes_no_origin()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null, "--scenario", "shapes");

        var snapshot = await RecordAsync(app);

        long Rows(string start, StatementOrigin origin = StatementOrigin.Linq) =>
            Assert.Single(snapshot.Statements, s => s.Origin == origin && s.Text.StartsWith(start, StringComparison.Ordinal)).Rows;
        // EF reads to the end also for First, Single and Count (measured, review of WP-33)
        Assert.Equal(1, Rows("SELECT \"t\".\"ID\", \"t\".\"NUMMER\"\nFROM \"TR_AUFTRAG\" AS \"t\"\nORDER BY \"t\".\"ID\"\nLIMIT 1".ReplaceLineEndings()));
        Assert.Equal(5, Rows("SELECT \"t\".\"ID\", \"t\".\"NUMMER\"\nFROM \"TR_AUFTRAG\" AS \"t\"\nORDER BY \"t\".\"ID\"\nLIMIT @__p_0".ReplaceLineEndings()));
        Assert.Equal(1, Rows("SELECT COUNT(*)"));
        var lazy = Assert.Single(snapshot.Statements, s => s.Origin == StatementOrigin.LazyLoading);
        Assert.Equal(("Auftrag", 1L), (lazy.Navigation, lazy.Rows)); // a reference
        // "Ersatz" has a NULL foreign key: the event came, no query – the SaveChanges after it stays SaveChanges.
        var save = Assert.Single(snapshot.Statements, s => s.Origin == StatementOrigin.SaveChanges);
        Assert.Equal(1, save.Rows);
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS1 and AS2: the runtime drops the event of a statement beyond 64 KB; the recording says how
    /// many are missing. A cancelled one is there – with Oracle's provider, too, which reports it as an error of the command (seen in
    /// the app): by its token as TaskCanceledException, by the command timeout as ORA-01013.
    /// </summary>
    [Theory]
    [InlineData("sqlite", 1)]
    [InlineData("oracle", 2)]
    public async Task Statements_too_long_for_an_event_count_as_lost_and_a_cancelled_one_is_there(string provider, int cancelled)
    {
        var connectionString = provider == "oracle" ? oracle.RequireConnectionString() : null;
        await using var app = await FakeApp.StartAsync(FakeAppPath, provider, connectionString, "--scenario", "missing");

        var snapshot = await RecordAsync(app);

        Assert.Equal(2, snapshot.Lost);
        Assert.DoesNotContain(snapshot.Statements, s => s.Text.Contains("xxx", StringComparison.Ordinal));
        Assert.Equal([0, cancelled], snapshot.Statements.Select(s => s.Canceled).Order()); // Count(), then the cancelled query
        Assert.All(snapshot.Statements, s => Assert.Equal((0, null), (s.Errors, s.LastError)));
    }

    /// <summary>
    /// WP-45: the place in the app's code each statement was sent from, by the lines marked in Callers.cs. Most of the methods
    /// ran before the trace attached (their code comes from the rundown), "late" only after it. Oracle awaits for real:
    /// there CommandExecuted has no caller on its stack (SQLite hides that, spike).
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    [InlineData("oracle")]
    public async Task Statements_name_the_lines_of_the_app_that_sent_them(string provider)
    {
        var connectionString = provider == "oracle" ? oracle.RequireConnectionString() : null;
        await using var app = await FakeApp.StartAsync(FakeAppPath, provider, connectionString, "--scenario", "callers");

        // So few stacks kept that the trace starts them over in the middle of the statements.
        var snapshot = await RecordAsync(app, source: new EventPipeTraceSource(NullLogger<EventPipeTraceSource>.Instance) { MaxStacks = 3 });

        Assert.Equal(CallerReading.Ready, snapshot.CallerReading);
        Assert.Equal(0, snapshot.Lost);
        var lines = File.ReadAllLines(Path.Combine(ModelHostTests.RepositoryRoot, "tests", "FerretSharp.FakeEfApp", "Callers.cs"));
        string At(string mark) => $"Callers.cs:{Array.FindIndex(lines, l => l.EndsWith("// @" + mark, StringComparison.Ordinal)) + 1}";
        string[] Places(IEnumerable<StatementTotals> statements) => [.. statements.SelectMany(s => s.Callers)
            .Select(c => $"{c.Count}x " + string.Join(" < ", c.Frames.Select(f => $"{f.Type}.{f.Method} {Path.GetFileName(f.Document?.Replace('\\', '/'))}:{f.Line}")))];
        string[] Tagged(string tag) => Places(snapshot.Statements.Where(s => s.Text.StartsWith($"-- {tag}", StringComparison.Ordinal)));

        void StartsWith(string expected, string[] places) => Assert.StartsWith(expected, Assert.Single(places));
        StartsWith($"1x Callers.Late {At("late")} < Callers.RunAsync ", Tagged("late"));
        StartsWith($"1x Callers.Sync {At("sync")} < Callers.RunAsync ", Tagged("sync"));
        StartsWith($"1x Callers.LazyInLambda {At("orders")}", Tagged("orders"));
        StartsWith($"12x Callers.LazyInLambda {At("lazy")}", Places(snapshot.Statements.Where(s => s.Origin == StatementOrigin.LazyLoading)));
        // Resumed: who woke the method up is not its caller.
        Assert.Equal([$"1x Callers.AfterAwaitAsync {At("await1")}"], Tagged("await1"));
        Assert.Equal([$"1x Callers.AfterAwaitAsync {At("await2")}"], Tagged("await2"));
        // One statement, two callers of the same repository.
        var repository = Tagged("repository");
        Assert.Equal(2, repository.Length);
        Assert.StartsWith($"2x Repository`1.LoadAsync {At("repository")} < Callers.PrintAsync {At("print")}", repository[0]);
        Assert.StartsWith($"1x Repository`1.LoadAsync {At("repository")} < Callers.ExportAsync {At("export")}", repository[1]);
        var split = snapshot.Statements.Where(s => s.Text.StartsWith("-- split", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, split.Count);
        Assert.All(split, s => StartsWith($"1x Callers.SplitInTransactionAsync {At("split")}", Places([s])));
        StartsWith($"1x Callers.SaveAsync {At("save")}", Places(snapshot.Statements.Where(s => s.Origin == StatementOrigin.SaveChanges)));
        StartsWith($"1x Callers.OnThePoolAsync {At("pool")}", Tagged("pool"));
        Assert.All(snapshot.Statements, s => Assert.Equal(0, s.UnknownCallers));
    }

    /// <summary>
    /// WP-45: an app that halts at a breakpoint right after attaching does not list its methods. The trace gives up on them and
    /// says so; once the app runs on, its statements come – without a place, as nobody can say which – and it can be attached to
    /// again, then with places.
    /// </summary>
    [Fact]
    public async Task An_app_halted_while_it_lists_its_methods_goes_on_without_places()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        var source = new EventPipeTraceSource(NullLogger<EventPipeTraceSource>.Instance) { MethodsTimeout = TimeSpan.FromSeconds(1), AskingForMethods = app.Suspend };
        var recording = new StatementRecording();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30)); // the trace ends then, and the asserts say what is missing
        await foreach (var e in source.AttachAsync(app.Listed, limit.Token))
        {
            recording.Apply(e);
            if (e.Name == EfEvents.MethodsMissing)
            {
                app.Resume();
                await app.SendAsync("warm");
            }
            else if (e.Name == EfEvents.CommandExecuted)
            {
                break;
            }
        }

        var statement = Assert.Single(recording.Snapshot().Statements);
        Assert.Equal(CallerReading.Partial, recording.Snapshot().CallerReading);
        Assert.Empty(statement.Callers);

        var again = new StatementRecording();
        await foreach (var e in _source.AttachAsync(app.Listed, limit.Token))
        {
            again.Apply(e);
            if (again.Snapshot() is { CallerReading: CallerReading.Ready, Statements: [{ Callers.Count: > 0 }] })
            {
                break;
            }
        }

        Assert.Equal("Program", Assert.Single(Assert.Single(again.Snapshot().Statements).Callers).Frames[0].Type);
    }

    [Fact]
    public async Task Canceling_ends_the_trace_quietly_and_leaves_the_app_running()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var events = _source.AttachAsync(app.Listed, cts.Token).GetAsyncEnumerator(cts.Token);
        var first = FirstEfEventAsync(events); // attaches

        await app.SendAsync("warm");
        await first;
        await cts.CancelAsync();
        while (await events.MoveNextAsync())
        {
        }

        Assert.False(app.HasExited);
    }

    [Fact]
    public async Task Detaching_from_a_halted_app_does_not_hang()
    {
        // At a breakpoint the app does not answer the stop: nothing waits for it, its stream is read on in the background (review of WP-33).
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var source = new EventPipeTraceSource(NullLogger<EventPipeTraceSource>.Instance) { StopAfter = TimeSpan.FromMilliseconds(500) };
        await using var events = source.AttachAsync(app.Listed, cts.Token).GetAsyncEnumerator(cts.Token);
        var first = FirstEfEventAsync(events);
        await app.SendAsync("warm");
        await first;

        app.Suspend();
        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();
        while (await events.MoveNextAsync())
        {
        }

        Assert.True(watch.Elapsed < source.StopAfter * 3 + TimeSpan.FromSeconds(1), $"Detaching took {watch.Elapsed}");

        // The stop is answered only now: a new trace waits for it, else that stop silences it (code review of WP-45). Under Linux it
        // stayed silent all the same now and then, as long as detaching closed the stream; with a limit the test says so, it hung.
        app.Resume();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limited.CancelAfter(TimeSpan.FromMinutes(1));
        await using var again = source.AttachAsync(app.Listed, limited.Token).GetAsyncEnumerator(limited.Token);
        await FirstEfEventAsync(again);
    }

    /// <summary>What the test below depends on; that one meets a missing lock only in about every second run.</summary>
    [Fact]
    public async Task Commands_to_one_app_run_one_after_the_other_and_to_two_apps_side_by_side()
    {
        const int app = -1, other = -2;
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var first = BlockingWork.Run(() => AppCommands.Run(app, () =>
        {
            entered.Set();
            release.Wait(Ct);
        }));
        entered.Wait(Ct);
        var second = BlockingWork.Run(() => AppCommands.Run(app, () => first.IsCompleted || release.IsSet));

        await BlockingWork.Run(() => AppCommands.Run(other, () => { })).WaitAsync(Wait.Limit, Ct); // not held up
        await Task.Delay(50, Ct);
        Assert.False(second.IsCompleted);
        release.Set();

        Assert.True(await second.WaitAsync(Wait.Limit, Ct));
        await first;
    }

    /// <summary>
    /// Halted right when it is asked for its methods, then detached: that command and the stop waited at the app together, and it
    /// answered no attach any more once it ran on (review of the last fixes, C1; without one after the other within the first rounds).
    /// </summary>
    [Fact]
    public async Task Detaching_from_an_app_halted_while_it_lists_its_methods_leaves_it_attachable()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        var halted = new SemaphoreSlim(0);
        var halting = true;
        var source = new EventPipeTraceSource(NullLogger<EventPipeTraceSource>.Instance)
        {
            StopAfter = TimeSpan.FromMilliseconds(200),
            AskingForMethods = () =>
            {
                if (halting)
                {
                    app.Suspend();
                    halted.Release();
                }
            },
        };
        for (var round = 0; round < 8; round++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            await using var events = source.AttachAsync(app.Listed, cts.Token).GetAsyncEnumerator(cts.Token);
            var next = events.MoveNextAsync().AsTask(); // attaches: refused after ten seconds by an app that no longer answers
            var asked = halted.WaitAsync(Ct);
            Assert.True(await Task.WhenAny(asked, next) == asked, $"The app did not answer the attach of round {round}");
            await Task.Delay(50, Ct); // the command is on its way: nothing shows that it waits
            await cts.CancelAsync();
            while (await next)
            {
                next = events.MoveNextAsync().AsTask();
            }

            app.Resume();
        }

        halting = false;
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limited.CancelAfter(TimeSpan.FromMinutes(1));
        await using var again = source.AttachAsync(app.Listed, limited.Token).GetAsyncEnumerator(limited.Token); // the same one: it waits for the last stop
        var first = FirstEfEventAsync(again);
        await app.SendAsync("warm");
        await first;
    }

    /// <summary>
    /// Review 3.31.0, A24: attaching to an app halted at a breakpoint waited for its diagnostics server – a detach or a switch
    /// of the page waited with it until the app ran again.
    /// </summary>
    [Fact]
    public async Task Attaching_to_a_halted_app_can_be_cancelled_at_once()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Halts the app with NtSuspendProcess.");
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        app.Suspend();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in _source.AttachAsync(app.Listed, cts.Token))
            {
            }
        });

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelling took {watch.Elapsed}");

        // Once it runs on, the app answers the attach given up on: nobody read that stream, and the app answered no later
        // attach either (code review of WP-45).
        app.Resume();
        await app.SendAsync("warm");
        await using var events = _source.AttachAsync(app.Listed, Ct).GetAsyncEnumerator(Ct);
        await FirstEfEventAsync(events);
    }

    /// <summary>Reads up to the first event of EF: the session is live. The end of the methods' listing may come before it.</summary>
    private static async Task FirstEfEventAsync(IAsyncEnumerator<EfEvent> events)
    {
        do
        {
            Assert.True(await events.MoveNextAsync(), "the trace ended before the first event of EF");
        }
        while (!events.Current.Name.StartsWith(EfEvents.Listener, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_app_that_is_killed_ends_the_trace_quietly()
    {
        // Stopping the debugger kills the app: the stream breaks off in the middle of a block.
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        await using var events = _source.AttachAsync(app.Listed, Ct).GetAsyncEnumerator(Ct);
        var first = FirstEfEventAsync(events);
        await app.SendAsync("warm");
        await first;

        await app.DisposeAsync(); // kills it

        // Whatever was buffered, then the end – without an exception.
        while (await events.MoveNextAsync())
        {
        }
    }

    [Fact]
    public async Task A_process_that_ended_is_refused()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        var listed = app.Listed;
        await app.DisposeAsync();

        var error = await Assert.ThrowsAsync<RefusedException>(async () =>
        {
            await foreach (var _ in _source.AttachAsync(listed, Ct))
            {
            }
        });

        Assert.Contains(listed.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message);
    }

    /// <summary>Review 3.84.0 app statements, AS9: the app ended and another process has its id by now.</summary>
    [Fact]
    public async Task Another_process_with_the_id_of_the_app_is_not_attached_to()
    {
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        var listed = Assert.Single(_source.ListProcesses(), p => p.Id == app.Id);

        using var limited = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limited.CancelAfter(TimeSpan.FromSeconds(30)); // attached to after all, it would read on for good
        var error = await Assert.ThrowsAsync<RefusedException>(async () =>
        {
            await foreach (var _ in _source.AttachAsync(listed with { Name = "Erp.Api", StartTime = listed.StartTime!.Value.AddHours(-1) }, limited.Token))
            {
            }
        });

        Assert.Contains("Erp.Api", error.Message, StringComparison.Ordinal);
        await using var same = _source.AttachAsync(listed, Ct).GetAsyncEnumerator(Ct);
        Assert.True(await same.MoveNextAsync()); // the app itself, by its real start
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS10: another tool holds the only connection the halted app would take, so the stop is never
    /// sent. The app ran on with the session, and nothing could attach to it any more.
    /// </summary>
    [Fact]
    public async Task An_app_whose_stop_could_not_be_sent_can_be_attached_to_again()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Holds the named pipe of the app's diagnostics server.");
        await using var app = await FakeApp.StartAsync(FakeAppPath, "sqlite", null);
        var failed = new WarningLogger();
        var source = new EventPipeTraceSource(failed) { StopAfter = TimeSpan.FromMilliseconds(200) };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var events = source.AttachAsync(app.Listed, cts.Token).GetAsyncEnumerator(cts.Token);
        var first = FirstEfEventAsync(events);
        await app.SendAsync("warm");
        await first;

        app.Suspend();
        await using (var tool = new System.IO.Pipes.NamedPipeClientStream(".", $"dotnet-diagnostic-{app.Id}", System.IO.Pipes.PipeDirection.InOut))
        {
            await tool.ConnectAsync(Ct);
            await cts.CancelAsync();
            while (await events.MoveNextAsync())
            {
            }

            await failed.Warned.Task.WaitAsync(TimeSpan.FromMinutes(1), Ct); // the client gives up connecting after a while
        }

        app.Resume();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limited.CancelAfter(TimeSpan.FromMinutes(1));
        await using var again = source.AttachAsync(app.Listed, limited.Token).GetAsyncEnumerator(limited.Token);
        await FirstEfEventAsync(again);
    }

    [Fact]
    public async Task On_oracle_the_statements_are_found_in_v_sql_and_the_app_matches_its_connection()
    {
        var (profile, password) = oracle.RequireProfile();
        var connectionString = oracle.RequireConnectionString();
        await oracle.GrantCatalogRoleAsync();
        await using var app = await FakeApp.StartAsync(FakeAppPath, "oracle", connectionString, "-environment=fake-oracle");

        // The cursor is read while the app still holds its session: once it ended, a full run's other tests pushed the cursor
        // out of the shared pool before it was read (review 3.75.0, C1).
        FerretSharp.Core.Query.CursorInfo? cursor = null;
        var snapshot = await RecordAsync(app, async seen =>
        {
            if (seen.Statements.SingleOrDefault(s => s.Origin == StatementOrigin.LazyLoading) is not { Count: 36 } seenLazy)
            {
                return false;
            }

            await using var lookup = await new OracleDatabaseConnector().OpenAsync(profile, password, "App trace lookup", Ct);
            cursor = await lookup.Schema.GetCursorAsync(seenLazy.Text, Ct);
            return true;
        });
        var lazy = Assert.Single(snapshot.Statements, s => s.Origin == StatementOrigin.LazyLoading);
        Assert.Equal(36, lazy.Count);

        // The app's data source is the container's connect descriptor: it names the profile's host, port and service.
        var match = AppConnectionMatch.Find([profile, profile with { Id = Guid.NewGuid(), Name = "Other", Address = new HostPortAddress("elsewhere", 1521, "X", null) }], null, snapshot.DataSource);
        Assert.Equal((profile.Id, MatchKind.DataSource), (match.Profile?.Id, match.Kind));

        Assert.NotNull(cursor);
        Assert.Equal(36, cursor.Executions);
        Assert.Equal(lazy.Rows, cursor.RowsProcessed);
        // Oracle frees a cursor's plan before the cursor (oracle.md, the flickering server load test): the plan of a foreign
        // statement is checked only while it is there – reading it again is CursorPlans' job (review 3.70.0, C7).
        if (cursor.HasPlan)
        {
            Assert.Contains(cursor.Plan.Steps, s => s.ObjectName == "TR_POSITION");
        }
    }

    /// <summary>
    /// Attaches, waits until the app's warm-up query shows up (the session is live) and its methods are read, runs the app to
    /// its end.
    /// </summary>
    /// <param name="beforeExit">
    /// Gets the recording so far after each event until it returns true; the app is told to exit only then (at most a minute
    /// after it is done) – for what has to be read while the app still holds its session.
    /// </param>
    private async Task<RecordingSnapshot> RecordAsync(FakeApp app, Func<RecordingSnapshot, Task<bool>>? beforeExit = null, EventPipeTraceSource? source = null)
    {
        var recording = new StatementRecording();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (beforeExit is null)
        {
            ready.SetResult();
        }

        await using var events = (source ?? _source).AttachAsync(app.Listed, Ct).GetAsyncEnumerator(Ct);
        var next = events.MoveNextAsync(); // attaching happens here, before the first event
        await app.SendAsync("warm");
        Task? done = null;
        var methods = false;
        while (await next)
        {
            var e = events.Current;
            next = events.MoveNextAsync();
            methods |= e.Name is EfEvents.MethodsRead or EfEvents.MethodsMissing;
            if (e.Field(EfEvents.Text)?.Contains("warm-up", StringComparison.Ordinal) == true)
            {
                if (methods)
                {
                    done ??= app.GoAndExitWhenDoneAsync(ready.Task);
                }

                // Left out as in a pause: dropped here, it would count as lost (its beginning is recorded).
                recording.Paused = true;
                recording.Apply(e);
                recording.Paused = false;
                continue;
            }

            recording.Apply(e);
            if (!ready.Task.IsCompleted && await beforeExit!(recording.Snapshot()))
            {
                ready.SetResult();
            }
        }

        Assert.True(ready.Task.IsCompleted, "what had to be read before the app's exit was not seen");
        Assert.NotNull(done);
        await done;
        return recording.Snapshot();
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(IntPtr process);

    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(IntPtr process);

    /// <summary>Tells when the source logs its first warning.</summary>
    private sealed class WarningLogger : ILogger<EventPipeTraceSource>
    {
        public TaskCompletionSource Warned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warned.TrySetResult();
            }
        }
    }

    /// <summary>
    /// tests/FerretSharp.FakeEfApp as a process: "ready" once its tables are there, "warm" runs a marker query until "go",
    /// "go" runs it, "done" when through, "exit" ends it.
    /// </summary>
    private sealed class FakeApp : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly string? _db;
        private bool _disposed;

        private FakeApp(Process process, string? db)
        {
            _process = process;
            _db = db;
        }

        public int Id => _process.Id;

        public TraceableProcess Listed => new(Id, "FerretSharp.FakeEfApp", null, null);

        public bool HasExited => _process.HasExited;

        public static async Task<FakeApp> StartAsync(string path, string provider, string? connectionString, params string[] args)
        {
            Assert.True(File.Exists(path), $"The fake app is not built: {path}");
            var db = provider == "sqlite" ? Path.Combine(Path.GetTempPath(), $"ferret-fake-ef-{Guid.NewGuid():N}.db") : null;
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in (string[])["exec", path, "--provider", provider, .. db is null ? [] : new[] { "--db", db }, .. args])
            {
                info.ArgumentList.Add(arg);
            }

            if (connectionString is not null)
            {
                info.Environment["FAKE_EF_CONNECTION"] = connectionString; // never on the command line
            }

            var app = new FakeApp(Process.Start(info)!, db);
            try
            {
                await app.ExpectAsync("ready");
            }
            catch
            {
                await app.DisposeAsync(); // never leave a process behind
                throw;
            }

            return app;
        }

        public async Task SendAsync(string line)
        {
            await _process.StandardInput.WriteLineAsync(line);
            await _process.StandardInput.FlushAsync(Ct);
        }

        public async Task GoAndExitWhenDoneAsync(Task beforeExit)
        {
            await SendAsync("go");
            await ExpectAsync("done");
            await Task.WhenAny(beforeExit, Task.Delay(TimeSpan.FromMinutes(1), Ct));
            await SendAsync("exit");
            await _process.WaitForExitAsync(Ct);
        }

        /// <summary>Halts every thread of the app, as a debugger does at a breakpoint (more: the diagnostics server too).</summary>
        public void Suspend() => Signal(NtSuspendProcess, "-STOP");

        public void Resume() => Signal(NtResumeProcess, "-CONT");

        private void Signal(Func<IntPtr, int> windows, string signal)
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(0, windows(_process.Handle));
            }
            else
            {
                using var kill = Process.Start("kill", [signal, Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                kill.WaitForExit();
            }
        }

        private async Task ExpectAsync(string line)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            while (await _process.StandardOutput.ReadLineAsync(timeout.Token) is { } read)
            {
                if (read == line)
                {
                    return;
                }
            }

            Assert.Fail($"The fake app ended before \"{line}\": {await _process.StandardError.ReadToEndAsync(Ct)}");
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_process.HasExited)
            {
                _process.Kill(); // also a halted one
                await _process.WaitForExitAsync(CancellationToken.None);
            }

            _process.Dispose();
            if (_db is not null)
            {
                try
                {
                    File.Delete(_db);
                }
                catch (IOException)
                {
                    // Windows may hold the file of a killed process a moment longer; it is in the temp folder
                }
            }
        }
    }
}
