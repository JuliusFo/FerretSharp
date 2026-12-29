using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// "Since your last visit" (WP-47) over the real loader and store: the first visit only remembers, later changes count
/// until the user looks at them, and what was seen survives a restart.
/// </summary>
public sealed class SinceLastVisitServiceTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestApp _app = new();

    /// <summary>One clock for the service and the connection: how long it was gone is told from both.</summary>
    private CountingTimeProvider _time => _app.Time;

    private readonly TestFolder _folder = new();
    private readonly IDatabaseConnector _connector = Substitute.For<IDatabaseConnector>();
    private ConnectionProfile _profile = TestApp.Profile("ERP Test");
    private ConnectionManager _connections = null!;

    /// <summary>The settings of the service created last.</summary>
    private AppSettingsService _settings = null!;

    /// <summary>The tables the comparison session reads, by name.</summary>
    private IReadOnlyList<string> _tables = ["KUNDEN"];

    /// <summary>Reading the structure hangs until it is cancelled; <see cref="_reading"/> says it began.</summary>
    private bool _hang;

    private readonly TaskCompletionSource _reading = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Runs as the structure is read.</summary>
    private Action? _onRead;

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _folder.Dispose();
    }

    /// <summary>
    /// When the structure was read: a minute before the clock, so a test sees whether "seen" is the state read or the clock
    /// (review WP-47).
    /// </summary>
    private DateTimeOffset ReadAt => _time.GetLocalNow().AddMinutes(-1);

    private async Task<SchemaSnapshot> ReadAsync(string owner, CancellationToken cancellationToken)
    {
        _onRead?.Invoke();
        if (_hang)
        {
            _reading.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return new SchemaSnapshot(owner, ReadAt,
            _tables.Select(t => new ObjectSnapshot(t, TableKind.Table, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], [], [])).ToList());
    }

    private async Task<SinceLastVisitService> ServiceAsync(AppSettings? settings = null)
    {
        if (_connections is null)
        {
            var store = Substitute.For<IConnectionStore>();
            store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([_profile]));
            var secrets = new InMemorySecretStore();
            secrets.SetPassword(_profile.Id, "pw");
            _connections = new ConnectionManager(store, secrets);
            await _connections.LoadAsync(Ct);
            var reader = Substitute.For<ISchemaReader>();
            reader.ReadSnapshotAsync(Arg.Any<string>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
                .Returns(call => ReadAsync(call.Arg<string>(), call.Arg<CancellationToken>()));
            var connection = FakeDatabase.Connection(reader); // before: NSubstitute cannot configure a substitute inside Returns()
            _connector.OpenAsync(_profile, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>()).Returns(connection);
        }

        var appSettings = _settings = new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), settings ?? AppSettings.Default);
        return new SinceLastVisitService(Store(appSettings), History(), new SchemaCompareLoader(_connections, _connector),
            new ReportExceptionSource(appSettings, _folder.Combine("report-exceptions.json")), NullLogger<SinceLastVisitService>.Instance, _time);
    }

    private SchemaHistoryStore History() => new(_folder.Combine("history"));

    /// <summary>The changes the history holds, newest entry first: names, with a star for those made here.</summary>
    private async Task<IReadOnlyList<string>> EntriesAsync() =>
        [.. (await History().LoadAsync(_profile.Id, Ct)).Select(e => string.Join(' ', e.Objects.Select(o => o.Name + (o.Own ? "*" : "")).Concat(e.Units.Select(u => u.Unit.Name + (u.Own ? "*" : "")))))];

    /// <summary>The stamps of <see cref="_tables"/> as of a DDL number: one changed since has a higher one.</summary>
    private void Stamp(params (string Name, int Ddl)[] objects) =>
        _app.Stamps = [.. objects.Select(o => new ObjectStamp(o.Name, "TABLE", "VALID", new DateTime(2026, 1, 1).AddMinutes(o.Ddl)))];

    private SchemaStateStore Store(AppSettingsService? settings = null) => new(_folder.Combine("schema"), settings);

    [Fact]
    public async Task The_first_visit_remembers_and_later_changes_count_until_seen_also_after_a_restart()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var changed = 0;
        service.Changed += () => Interlocked.Increment(ref changed);

        await service.CheckAsync(scope, schema, Ct);

        var first = service.ReportOf(_profile.Id, schema)!;
        Assert.True(first.Seen);
        Assert.Equal(0, first.Changes.Count);
        Assert.Equal(ReadAt, first.Changes.Since);
        Assert.Null(service.ReportOf(_profile.Id, new SchemaCache(Substitute.For<ISchemaReader>(), schema.Owner))); // another connect

        _tables = ["KUNDEN", "NEU"];
        _time.Advance(TimeSpan.FromDays(1));
        await service.CheckAsync(scope, schema, Ct);

        var report = service.ReportOf(_profile.Id, schema)!;
        Assert.False(report.Seen);
        Assert.Equal(first.Changes.Since, report.Changes.Since);
        Assert.Equal("NEU", Assert.Single(report.Changes.Objects).Name);

        _time.Advance(TimeSpan.FromHours(1)); // the dialog opened an hour later: seen is what was read, not the clock
        await service.MarkSeenAsync(_profile.Id);

        Assert.True(service.ReportOf(_profile.Id, schema)!.Seen);
        Assert.Equal("NEU", Assert.Single(service.ReportOf(_profile.Id, schema)!.Changes.Objects).Name); // still there for the dialog
        Assert.Equal(3, changed);

        var restarted = await ServiceAsync();
        await restarted.CheckAsync(scope, schema, Ct);
        var after = restarted.ReportOf(_profile.Id, schema)!;
        Assert.Equal(0, after.Changes.Count);
        Assert.Equal(ReadAt.AddHours(-1), after.Changes.Since);
    }

    /// <summary>
    /// Deep review 3.84.0 schema-objects, A10: a file held by another program was taken for the first visit – the state of now replaced it,
    /// and the changes collected since the last look were gone.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_seen_is_not_replaced_while_its_file_cannot_be_read(bool freeAgain)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await service.CheckAsync(scope, schema, Ct);
        _tables = ["KUNDEN", "NEU"];
        var path = Store().SeenPath(_profile.Id);
        var before = await File.ReadAllTextAsync(path, Ct);

        var restarted = await ServiceAsync();
        var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var check = restarted.CheckAsync(scope, schema, Ct);
        await Wait.UntilAsync(() =>
        {
            if (freeAgain)
            {
                held.Dispose();
            }

            _time.Advance(SinceLastVisitService.SeenRetry);
            return check.IsCompleted;
        }, "the check ended");
        await check;
        await held.DisposeAsync();

        Assert.Equal(before, await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(freeAgain ? "NEU" : null, restarted.ReportOf(_profile.Id, schema)?.Changes.Objects.Single().Name);
    }

    /// <summary>
    /// OT4: entries of the model report seen before do not count again, new ones do – also when the changes were put away while the model was
    /// not there yet (that must not forget the entries seen before).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_entries_of_the_model_report_count_once(bool seenWithoutModelBetween)
    {
        var file = _folder.Combine("shop.ferretmodel.json");
        async Task VisitAsync(string[] missingTables, Func<SinceLastVisitService, SchemaCache, Task> look)
        {
            var model = new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null, [.. missingTables.Select(t => new EntityExport("Shop." + t, "Shop." + t, false, null, t, null, null, null,
                [new PropertyExport("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], null))]);
            await ModelFile.WriteAsync(file, model, new ModelFileOrigin("Shop.Data", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);
            await using var app = new TestApp();
            var scope = await app.OpenAsync(_profile with { ClrModelFile = missingTables.Length == 0 ? null : file });
            await TestApp.SettleModelAsync(scope);
            var service = await ServiceAsync();
            var schema = scope.Active.Schema!;
            await service.CheckAsync(scope, schema, Ct);
            await look(service, schema);
        }

        await VisitAsync(["WEG"], async (service, _) => await service.ModelTaken);
        if (seenWithoutModelBetween)
        {
            _tables = ["KUNDEN", "NEU"];
            await VisitAsync([], async (service, _) => await service.MarkSeenAsync(_profile.Id));
        }

        await VisitAsync(["WEG", "AUCH_WEG"], async (service, schema) =>
        {
            await Wait.UntilAsync(() => service.ReportOf(_profile.Id, schema)!.Changes.ModelIssues.Count > 0, "the new entry is reported");
            Assert.Contains("AUCH_WEG", Assert.Single(service.ReportOf(_profile.Id, schema)!.Changes.ModelIssues).Key, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>A17: looked at, the report stays for the status bar until it is put away.</summary>
    [Fact]
    public async Task A_report_looked_at_stays_until_it_is_dismissed()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await service.CheckAsync(scope, schema, Ct);
        _tables = ["KUNDEN", "NEU"];
        await service.CheckAsync(scope, schema, Ct);

        await service.MarkSeenAsync(_profile.Id);
        Assert.Equal((true, false), (service.ReportOf(_profile.Id, schema)!.Seen, service.ReportOf(_profile.Id, schema)!.Dismissed));

        await service.DismissAsync(_profile.Id);
        Assert.True(service.ReportOf(_profile.Id, schema)!.Dismissed);
    }

    /// <summary>A15: the check after connecting failed; once "Reload schema" made up for it, the changes are looked for all the same.</summary>
    [Fact]
    public async Task After_a_failed_check_the_changes_follow_the_next_read_of_the_schema()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [], [], [], []));
        _app.FailSchemaRead = () => new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
        var work = new SchemaAfterConnect(_app.Lifecycle, service).Next(scope)!();
        await Wait.UntilAsync(() => _app.Shell.Notice is not null, "the check failed");
        Assert.False(work.IsCompleted);
        Assert.Null(service.ReportOf(_profile.Id, schema));

        _app.FailSchemaRead = null;
        await _app.Lifecycle.RefreshSchemaAsync(scope);
        await work.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.NotNull(service.ReportOf(_profile.Id, schema));
    }

    /// <summary>Not seen yet: the changes keep counting from the visit before, also across a restart.</summary>
    [Fact]
    public async Task Changes_not_looked_at_count_again_on_the_next_connect()
    {
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        _tables = ["KUNDEN", "NEU"];
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);

        _tables = ["NEU"];
        var restarted = await ServiceAsync();
        await restarted.CheckAsync(scope, schema, Ct);

        Assert.Equal(["KUNDEN", "NEU"], restarted.ReportOf(_profile.Id, schema)!.Changes.Objects.Select(r => r.Name));
    }

    [Fact]
    public async Task Switched_off_it_reads_nothing()
    {
        var service = await ServiceAsync(AppSettings.Default with { SinceLastVisit = false });
        var scope = await _app.OpenAsync(_profile);

        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.False(service.IsOn);
        Assert.Null(service.ReportOf(_profile.Id, scope.Active.Schema));
        await _connector.DidNotReceive().OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Review WP-47: a snapshot that hangs over a silent VPN, or whose connect ended, gives up instead of holding its session
    /// open – and remembers nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reading_the_structure_gives_up_when_disconnected_or_after_the_limit(bool disconnect)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        _hang = true;

        var check = service.CheckAsync(scope, schema, Ct);
        await _reading.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        if (disconnect)
        {
            await scope.Active.DisconnectAsync();
        }
        else
        {
            await Task.Run(() => _time.Advance(SinceLastVisitService.SnapshotLimit), Ct);
        }

        await check.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Null(service.ReportOf(_profile.Id, schema));
        Assert.Null(await Store().ReadSeenAsync(_profile.Id, schema.Owner, SchemaStateStore.SourceOf(_profile), Ct));
    }

    /// <summary>
    /// LB3, decision of the user: connected again within an hour (a dropped VPN), the structure read last counts – no session,
    /// no reading. The changes not looked at are still there; seen, they do not come back. The hour runs from the last answer of
    /// the database: how long ago the structure was read does not matter, nor when the loss was noticed (after a night asleep).
    /// </summary>
    /// <param name="open">Minutes the connection answers the keep-alive after the reading.</param>
    /// <param name="gone">Minutes from its last answer to the next connect.</param>
    [Theory]
    [InlineData(0, 59, false, 1)]
    [InlineData(0, 59, true, 1)]
    [InlineData(0, 60, false, 2)]
    [InlineData(300, 59, false, 1)]
    [InlineData(300, 60, false, 2)]
    [InlineData(0, -5, false, 2)] // the clock was set back
    public async Task Connected_again_within_an_hour_the_structure_is_not_read_again(int open, int gone, bool seen, int expectedReads)
    {
        var scope = await _app.OpenAsync(_profile);
        await (await ServiceAsync()).CheckAsync(scope, scope.Active.Schema!, Ct); // the visit before
        _tables = ["KUNDEN", "NEU"];
        var service = await ServiceAsync();
        var reads = 0;
        _onRead = () => reads++;
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        if (seen)
        {
            await service.MarkSeenAsync(_profile.Id);
        }

        await AnswersAfterAsync(scope, open);
        var before = scope.Active.Schema;
        _time.AdjustTime(_time.GetUtcNow().AddMinutes(gone));
        await scope.Active.DisconnectAsync(); // noticed only now
        await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
        Assert.NotSame(before, scope.Active.Schema);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Equal(expectedReads, reads);
        Assert.Equal(seen ? 0 : 1, service.ReportOf(_profile.Id, scope.Active.Schema)!.Changes.Count);
    }

    /// <summary>
    /// Dropped again and again, the hour starts anew each time – but only from a connect that took the structure over: one in
    /// the morning that was gone before its check does not make yesterday's structure fresh.
    /// </summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task A_second_drop_counts_from_the_connect_that_took_the_structure_over(bool firstChecks, int expectedReads)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var reads = 0;
        _onRead = () => reads++;
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        foreach (var checks in new[] { firstChecks, true })
        {
            _time.AdjustTime(_time.GetUtcNow().AddMinutes(40));
            await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
            if (checks)
            {
                await service.CheckAsync(scope, scope.Active.Schema!, Ct);
            }
        }

        Assert.Equal(expectedReads, reads);
    }

    /// <summary>Another connection's check forgets what is too old, not what a connection still open read hours ago.</summary>
    [Fact]
    public async Task A_check_of_another_connection_keeps_what_an_open_one_read()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var other = await _app.OpenAsync(TestApp.Profile("Other"));
        var reads = 0;
        _onRead = () => reads++;
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await AnswersAfterAsync(scope, 300);

        await service.CheckAsync(other, other.Active.Schema!, Ct); // unknown to the loader: it reads nothing
        await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Equal(1, reads);
    }

    /// <summary>
    /// The machine slept over night, and a session opened in the morning answers before the loss of the others is noticed (code
    /// review of R35): the connection was gone all the same.
    /// </summary>
    [Fact]
    public async Task An_answer_after_a_night_does_not_make_yesterdays_structure_fresh()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var reads = 0;
        _onRead = () => reads++;
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        await AnswersAfterAsync(scope, 14 * 60, every: 14 * 60);
        await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Equal(2, reads);
    }

    /// <summary>The connection answers its keep-alive for this long.</summary>
    private async Task AnswersAfterAsync(ConnectionScope scope, int minutes, int every = 30)
    {
        scope.Active.Explorer!.Current!.PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);
        for (var passed = 0; passed < minutes; passed += every)
        {
            _time.AdjustTime(_time.GetUtcNow().AddMinutes(every));
            Assert.Null(await scope.Active.PingIdleSessionsAsync(TimeSpan.Zero, Ct));
        }
    }

    /// <summary>The connection was edited to another database meanwhile: what was read of the first one says nothing about it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_database_or_schema_is_read_even_if_the_last_reading_is_fresh(bool schemaOnly)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var reads = 0;
        _onRead = () => reads++;
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        await scope.Active.DisconnectAsync();
        var edited = schemaOnly ? _profile with { DefaultSchema = "OTHER" } : _profile with { Address = Elsewhere };
        await _connections.SaveAsync(edited, null, Ct);
        _connector.OpenAsync(edited, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>())
            .Returns(_ => _connector.OpenAsync(_profile, "pw", SchemaCompareLoader.SessionAction, Ct));
        await scope.Active.ConnectAsync(edited, Ct, byUser: false);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Equal(2, reads);
    }

    private static readonly HostPortAddress Elsewhere = new("elsewhere", 1521, "OTHER", null);

    /// <summary>
    /// The loader reads with the connection as saved now. Edited to another database while the old one is still open, that is
    /// not the open one's structure: nothing is compared or kept for the next connect (code review of R35), nor read at all – for
    /// minutes, every half an hour (deep review 3.86.0 connection-sessions, A19).
    /// </summary>
    [Fact]
    public async Task What_was_read_of_another_database_is_neither_compared_nor_kept()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile with { Address = Elsewhere }); // open with the address before the edit
        var reads = 0;
        _onRead = () => reads++;

        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Null(service.ReportOf(_profile.Id, scope.Active.Schema));
        Assert.Equal(0, reads);
        await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        Assert.Equal(1, reads);
        Assert.True(service.ReportOf(_profile.Id, scope.Active.Schema)!.Seen, "the first visit: nothing was remembered before");
    }

    /// <summary>Review WP-47: the report of a connect goes with it (it held the schema and watched the C# model).</summary>
    [Fact]
    public async Task A_disconnect_drops_the_report()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await service.CheckAsync(scope, schema, Ct);
        Assert.NotNull(service.ReportOf(_profile.Id, schema));

        await scope.Active.DisconnectAsync();

        Assert.Null(service.ReportOf(_profile.Id, schema));
    }

    /// <summary>
    /// Review WP-47: after connecting, a schema from the cache is read again before the structure is compared (PL/SQL
    /// status and model are current then), once per connect – also with a second shell; work handed out but never run (a
    /// shell reloaded meanwhile) does not count as started.
    /// </summary>
    [Fact]
    public async Task After_connect_a_cached_schema_is_checked_first_once_per_connect()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [new TableSummary(schema.Owner, "ALT", TableKind.Table)], [], [], []));
        bool? fromCacheAtSnapshot = null;
        var reads = 0;
        _onRead = () =>
        {
            fromCacheAtSnapshot = schema.IsFromCache;
            reads++;
        };
        var afterConnect = new SchemaAfterConnect(_app.Lifecycle, service);

        var work = afterConnect.Next(scope)!;
        var queuedByAnotherShell = new SchemaAfterConnect(_app.Lifecycle, service).Next(scope)!; // not started yet: handed out too
        await work();
        await queuedByAnotherShell();

        Assert.Null(afterConnect.Next(scope));
        Assert.Equal(1, reads);
        Assert.False(fromCacheAtSnapshot);
        Assert.Equal([TestApp.Kunden], schema.Tables);
        Assert.NotNull(service.ReportOf(_profile.Id, schema));
    }

    /// <summary>
    /// Review WP-47: a check that fails keeps the cached state, says so and lets DDL go on; the structure is not compared
    /// against lists that were not read again. Cancelled, it says nothing – the explorer shows "not read again".
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_or_cancelled_check_keeps_the_cached_schema_and_compares_nothing(bool cancelled)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var cached = new TableSummary(schema.Owner, "ALT", TableKind.Table);
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [cached], [], [], []));
        _app.FailSchemaRead = () => cancelled ? new OperationCanceledException() : new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");

        _ = new SchemaAfterConnect(_app.Lifecycle, service).Next(scope)!(); // goes on once the schema is read (A15)
        await Wait.UntilAsync(() => !schema.IsChecking, "the check ended");

        Assert.Equal((true, false), (schema.IsFromCache, schema.IsChecking));
        Assert.Equal([cached], schema.Tables);
        if (cancelled)
        {
            Assert.Null(_app.Shell.Notice);
        }
        else
        {
            await Wait.UntilAsync(() => _app.Shell.Notice is not null, "the notice"); // said after the check ended
            Assert.Contains("ORA-00942", _app.Shell.Notice?.Text);
        }

        Assert.Null(service.ReportOf(_profile.Id, schema));
        await _connector.DidNotReceive().OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---- WP-120: the history, and looking again while the connection is open ----

    /// <summary>
    /// Compared with what was read last, not with what was seen: a change nobody looked at stands in the history once, however often is
    /// connected, and one that came and went in between stands there twice.
    /// </summary>
    [Fact]
    public async Task Each_change_is_in_the_history_once_with_the_time_between_the_checks()
    {
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        Assert.Empty(await EntriesAsync());
        var first = ReadAt;

        _tables = ["KUNDEN", "NEU"];
        _time.Advance(TimeSpan.FromDays(1));
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        _tables = ["KUNDEN"];
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);

        Assert.Equal(["NEU", "NEU"], await EntriesAsync());
        var entries = await History().LoadAsync(_profile.Id, Ct);
        Assert.Equal((first, ReadAt), (entries[1].From, entries[1].To));
        Assert.Equal([VisitChange.Removed, VisitChange.Added], entries.Select(e => e.Objects.Single().Change));
    }

    /// <summary>The first start with a history: what changed since the user looked last was collected before it, and is its first entry.</summary>
    [Fact]
    public async Task Without_a_state_read_last_the_history_begins_with_what_was_seen()
    {
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        File.Delete(Store().ReadPath(_profile.Id));
        _tables = ["KUNDEN", "NEU"];

        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);

        Assert.Equal(["NEU"], await EntriesAsync());
    }

    /// <summary>
    /// The history first, then the state read last: while the file of the history does not take the entry, the old state stays – the next
    /// start finds the change again.
    /// </summary>
    [Fact]
    public async Task A_change_the_history_does_not_take_is_not_lost()
    {
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);
        _tables = ["KUNDEN", "NEU"];
        Directory.CreateDirectory(_folder.Combine("history"));
        var file = Path.Combine(_folder.Combine("history"), _profile.Id.ToString("D") + ".json");
        await File.WriteAllTextAsync(file, """{ "version": 99, "entries": [] }""", Ct); // as if held: not to be written
        var service = await ServiceAsync();
        await service.CheckAsync(scope, schema, Ct);
        Assert.Equal("NEU", Assert.Single((await service.HistoryAsync(_profile.Id, Ct)).Entries).Objects.Single().Name); // shown all the same
        Assert.DoesNotContain("NEU", await File.ReadAllTextAsync(Store().ReadPath(_profile.Id), Ct), StringComparison.Ordinal);

        File.Delete(file);
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);

        Assert.Equal(["NEU"], await EntriesAsync());
    }

    /// <summary>
    /// Decision of the user, 2026-12-28: if nothing moved since the structure was read, connecting does not read it again – also after a
    /// restart and long after the hour of LB3. PL/SQL is compared all the same, its list is there.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public async Task Connecting_reads_the_structure_only_if_something_moved(int ddl, int expectedReads)
    {
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var reads = 0;
        _onRead = () => reads++;
        Stamp(("KUNDEN", 1));
        await (await ServiceAsync()).CheckAsync(scope, schema, Ct);

        _time.Advance(TimeSpan.FromDays(3));
        Stamp(("KUNDEN", ddl));
        _app.PlSqlObjects = [.. _app.PlSqlObjects, new PlSqlObjectSummary(schema.Owner, "P_NEU", PlSqlKind.Procedure, "VALID")];
        await schema.RefreshAsync(Ct);
        var service = await ServiceAsync();
        await service.CheckAsync(scope, schema, Ct);

        Assert.Equal(expectedReads, reads);
        Assert.Equal(["P_NEU"], await EntriesAsync());
        Assert.Equal("P_NEU", service.ReportOf(_profile.Id, schema)!.Changes.PlSql.Single().Unit.Name);
    }

    /// <summary>A change from outside while the connection is open: read, told in the status bar and in the history, without touching the explorer.</summary>
    [Fact]
    public async Task While_open_only_what_moved_is_read()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var reads = 0;
        _onRead = () => reads++;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);

        // Nothing moved: only the time of the check goes on.
        _time.Advance(SinceLastVisitService.BetweenReads);
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal((1, _time.GetLocalNow()), (reads, service.CheckedAt(_profile.Id)));

        // A grant: read, and nothing to tell.
        Stamp(("KUNDEN", 2));
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal((2, 0), (reads, (await EntriesAsync()).Count));

        // Moved again too soon after the last read: later.
        _tables = ["KUNDEN", "NEU"];
        Stamp(("KUNDEN", 2), ("NEU", 3));
        _time.Advance(SinceLastVisitService.BetweenReads - TimeSpan.FromSeconds(1));
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal(2, reads);
        var before = service.CheckedAt(_profile.Id);

        _time.Advance(TimeSpan.FromSeconds(1));
        var tables = schema.Tables;
        await service.CheckAgainAsync(scope, schema, Ct);

        Assert.Equal(3, reads);
        Assert.Equal(["NEU"], await EntriesAsync());
        Assert.Equal((before, ReadAt), ((await History().LoadAsync(_profile.Id, Ct))[0].From, (await History().LoadAsync(_profile.Id, Ct))[0].To));
        Assert.Equal((1, false), (service.ReportOf(_profile.Id, schema)!.Changes.Count, service.ReportOf(_profile.Id, schema)!.Seen));
        Assert.Same(tables, schema.Tables);
    }

    /// <summary>
    /// Gone for less than an hour, connecting does not read the structure (LB3) – but what moved meanwhile is not left for a quarter of an
    /// hour: the watch takes it next, one connection after the other (E2E).
    /// </summary>
    [Fact]
    public async Task What_moved_while_the_connection_was_gone_is_read_with_the_next_tick()
    {
        var service = await ServiceAsync();
        using var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        _tables = ["KUNDEN", "NEU"];
        Stamp(("KUNDEN", 1), ("NEU", 2));
        await scope.Active.DisconnectAsync();
        await scope.Active.ConnectAsync(_profile, Ct, byUser: false);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        Assert.Empty(await EntriesAsync());

        // Not at once: half an hour between two reads holds across connects – a VPN that drops every few minutes (review, K3).
        await watch.TickAsync();
        Assert.Empty(await EntriesAsync());
        for (var i = 0; i < SinceLastVisitService.BetweenReads / SchemaWatch.Tick; i++)
        {
            // The connect may still read something else: the watch would leave the session alone, and no tick comes after the last.
            await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle, "the connect is through");
            _time.AdjustTime(_time.GetUtcNow() + SchemaWatch.Tick);
            await watch.TickAsync();
        }

        Assert.Equal(["NEU"], await EntriesAsync());
        Assert.Equal(1, service.ReportOf(_profile.Id, scope.Active.Schema)!.Changes.Count);
    }

    /// <summary>Only PL/SQL moved: its list is read, not the structure, and no half an hour has to pass.</summary>
    [Fact]
    public async Task A_new_unit_is_found_without_reading_the_structure()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var reads = 0;
        _onRead = () => reads++;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);

        _app.PlSqlObjects = [.. _app.PlSqlObjects, new PlSqlObjectSummary(schema.Owner, "P_NEU", PlSqlKind.Procedure, "VALID")];
        _app.Stamps = [.. _app.Stamps, new ObjectStamp("P_NEU", "PROCEDURE", "VALID", DateTime.UnixEpoch)];
        await service.CheckAgainAsync(scope, schema, Ct);

        Assert.Equal(1, reads);
        Assert.Equal(["P_NEU"], await EntriesAsync());
        Assert.DoesNotContain(schema.PlSqlObjects, u => u.Name == "P_NEU"); // the explorer stays as it is
    }

    /// <summary>Nothing is known if the query fails or does not answer: nothing is read, and the check stays silent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_without_an_answer_reads_nothing(bool hangs)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        var reads = 0;
        _onRead = () => reads++;
        _time.Advance(SinceLastVisitService.BetweenReads);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.OnStamps = ct =>
        {
            asked.TrySetResult();
            return hangs ? Task.Delay(Timeout.Infinite, ct) : throw new DatabaseException("ORA-01555", "ORA-01555");
        };

        var check = service.CheckAgainAsync(scope, schema, Ct);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        if (hangs)
        {
            await Task.Run(() => _time.Advance(SinceLastVisitService.StampLimit), Ct);
        }

        await check.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(0, reads);
        Assert.True(service.ReportOf(_profile.Id, schema)!.Seen);
    }

    /// <summary>Review 3.86.0, A11: a connection found gone stood in the log alone; without the keep-alive the banner came with the next click.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task A_check_that_finds_the_connection_gone_says_so(bool gone, int told)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        _time.Advance(SinceLastVisitService.BetweenReads);
        var lost = new List<(ActiveConnection, string?)>();
        service.ConnectionLost += (active, error) => lost.Add((active, error.ErrorCode));
        _app.OnStamps = _ => throw new DatabaseException("no", "ORA-03113") { IsConnectionLost = gone };

        await service.CheckAgainAsync(scope, scope.Active.Schema!, Ct);

        Assert.Equal(Enumerable.Repeat((scope.Active, (string?)"ORA-03113"), told), lost);
    }

    /// <summary>
    /// Decision of the user, 2026-12-28: what DDL in FerretSharp changed is in the history as the user's own and does not count in the
    /// status bar; what others changed in the same check does. After a restart it is no news either.
    /// </summary>
    [Fact]
    public async Task Changes_made_here_are_marked_and_do_not_count()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        _time.Advance(SinceLastVisitService.BetweenReads);
        service.NoteOwnDdl(_profile.Id, "CREATE TABLE meine (id NUMBER)");
        _time.Advance(TimeSpan.FromSeconds(1));
        _tables = ["FREMD", "KUNDEN", "MEINE"];
        Stamp(("FREMD", 2), ("KUNDEN", 1), ("MEINE", 2));

        await service.CheckAgainAsync(scope, schema, Ct);

        Assert.Equal(["FREMD MEINE*"], await EntriesAsync());
        Assert.Equal(["FREMD"], service.ReportOf(_profile.Id, schema)!.Changes.Objects.Select(o => o.Name));

        var restarted = await ServiceAsync();
        await restarted.CheckAsync(scope, schema, Ct);
        Assert.Equal(["FREMD"], restarted.ReportOf(_profile.Id, schema)!.Changes.Objects.Select(o => o.Name));

        // Dropped by someone else later: that is news, the mark is used up.
        _tables = ["FREMD", "KUNDEN"];
        Stamp(("FREMD", 2), ("KUNDEN", 1));
        _time.Advance(SinceLastVisitService.BetweenReads);
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal(["MEINE", "FREMD MEINE*"], await EntriesAsync());
    }

    /// <summary>Review 3.86.0, C3: the same decision for a trigger, which the schema path runs (WP-26) – also changed, invalid by it, or dropped here.</summary>
    [Fact]
    public async Task A_trigger_changed_here_does_not_count_either()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        var before = _app.PlSqlObjects;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        async Task RunAsync(string statement, int moved, params PlSqlObjectSummary[] units)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            service.NoteOwnDdl(_profile.Id, statement);
            _time.Advance(TimeSpan.FromSeconds(1));
            _app.PlSqlObjects = [.. before, .. units];
            _app.Stamps = [_app.Stamps[0], .. units.Select(u => new ObjectStamp(u.Name, "TRIGGER", u.Status, DateTime.UnixEpoch.AddMinutes(moved)))];
            await service.CheckAgainAsync(scope, schema, Ct);
        }

        PlSqlObjectSummary Trigger(string name, string status) => new(schema.Owner, name, PlSqlKind.Trigger, status);
        await RunAsync("CREATE OR REPLACE TRIGGER meiner BEFORE INSERT ON kunden FOR EACH ROW BEGIN x; END;", 1, Trigger("FREMDER", "VALID"), Trigger("MEINER", "INVALID"));

        Assert.Equal(["FREMDER MEINER*"], await EntriesAsync());
        Assert.Equal(["FREMDER"], service.ReportOf(_profile.Id, schema)!.Changes.PlSql.Select(u => u.Unit.Name));
        var restarted = await ServiceAsync();
        await restarted.CheckAsync(scope, schema, Ct);
        Assert.Equal(["FREMDER"], restarted.ReportOf(_profile.Id, schema)!.Changes.PlSql.Select(u => u.Unit.Name));

        await RunAsync("DROP TRIGGER meiner", 1, Trigger("FREMDER", "VALID"));
        Assert.Equal(["MEINER*", "FREMDER MEINER*"], await EntriesAsync());
        Assert.Equal(["FREMDER"], service.ReportOf(_profile.Id, schema)!.Changes.PlSql.Select(u => u.Unit.Name));
    }

    /// <summary>The dialog shows what was found when it opened; a check that found more meanwhile must not count that as looked at.</summary>
    [Fact]
    public async Task Looking_at_a_report_leaves_what_was_found_since_as_new()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        async Task FindAsync(params string[] tables)
        {
            _tables = tables;
            Stamp([.. tables.Select(t => (t, 1))]);
            _time.Advance(SinceLastVisitService.BetweenReads);
            await service.CheckAgainAsync(scope, schema, Ct);
        }

        await FindAsync("EINS", "KUNDEN");
        var shown = service.ReportOf(_profile.Id, schema)!;
        await FindAsync("EINS", "KUNDEN", "ZWEI");

        await service.MarkSeenAsync(_profile.Id, shown);

        var left = service.ReportOf(_profile.Id, schema)!;
        Assert.False(left.Seen);
        Assert.Equal(["ZWEI"], left.Changes.Objects.Select(o => o.Name));
    }

    /// <summary>Every open connection in its turn: one a minute, each after a quarter of an hour; not right after sleep, not with the setting off.</summary>
    [Fact]
    public async Task The_watch_asks_one_connection_at_a_time()
    {
        var service = await ServiceAsync();
        using var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        var other = await _app.OpenAsync(TestApp.Profile("Other"));
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await service.CheckAsync(other, other.Active.Schema!, Ct); // unknown to the loader: its structure is not read, its turn comes all the same
        var asked = 0;
        _app.OnStamps = _ =>
        {
            Interlocked.Increment(ref asked);
            return Task.CompletedTask;
        };

        async Task<int> TickAsync(TimeSpan after)
        {
            await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle && other.Active.ExplorerIsIdle, "the connects are through");
            asked = 0;
            _time.AdjustTime(_time.GetUtcNow() + after); // without the timer: each tick is awaited here
            await watch.TickAsync();
            return asked;
        }

        await TickAsync(SchemaWatch.Every); // as after sleep: the keep-alive first
        Assert.Equal(0, asked);
        Assert.Equal(1, await TickAsync(SchemaWatch.Tick));
        Assert.Equal(0, await TickAsync(SchemaWatch.Tick)); // the other one: its structure was tried less than half an hour ago
        Assert.Equal(0, await TickAsync(SchemaWatch.Tick));

        await _app.Settings.UpdateAsync(s => s with { WatchSchema = false }, Ct);
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(0, await TickAsync(SchemaWatch.Tick));
        }
    }

    private static PlSqlObjectSummary Unit(string status) => new("APP_USER", "P", PlSqlKind.Procedure, status);

    /// <summary>
    /// Review, M1: Oracle compiles a broken unit silently on its next use. The line goes from a report not looked at, and broken once more it
    /// is a change again – in the history and in the status bar, also if the user had looked at the first one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_unit_that_breaks_twice_is_told_twice(bool looked)
    {
        void Is(string status)
        {
            _app.PlSqlObjects = [Unit(status)];
            _app.Stamps = [new("KUNDEN", "TABLE", "VALID", DateTime.UnixEpoch), new("P", "PROCEDURE", status, DateTime.UnixEpoch)];
        }

        Is("VALID");
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        await service.CheckAsync(scope, schema, Ct);
        int Count() => service.ReportOf(_profile.Id, schema)!.Changes.PlSql.Count;

        Is("INVALID");
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal(1, Count());
        if (looked)
        {
            await service.MarkSeenAsync(_profile.Id);
        }

        Is("VALID");
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal(looked ? 1 : 0, Count()); // looked at, it stays muted until it is put away

        Is("INVALID");
        await service.CheckAgainAsync(scope, schema, Ct);
        Assert.Equal((1, false), (Count(), service.ReportOf(_profile.Id, schema)!.Seen));
        Assert.Equal(["P", "P"], await EntriesAsync());
    }

    /// <summary>Review, K1: the check after connecting failed; the one that makes up for it later must not take the units listed back then.</summary>
    [Fact]
    public async Task A_check_that_makes_up_for_a_failed_one_reads_the_units_anew()
    {
        await (await ServiceAsync()).CheckAsync(await _app.OpenAsync(_profile), (await _app.OpenAsync(_profile)).Active.Schema!, Ct); // a visit before
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        _onRead = () => throw new DatabaseException("ORA-03113", "ORA-03113");
        await service.CheckAsync(scope, schema, Ct);
        Assert.Null(service.ReportOf(_profile.Id, schema));

        _onRead = null;
        _app.PlSqlObjects = [.. _app.PlSqlObjects, Unit("VALID")];
        _app.Stamps = [new("KUNDEN", "TABLE", "VALID", DateTime.UnixEpoch), new("P", "PROCEDURE", "VALID", DateTime.UnixEpoch)];
        _time.Advance(SinceLastVisitService.BetweenReads);
        await service.CheckAgainAsync(scope, schema, Ct);

        Assert.Equal(["P"], await EntriesAsync());
    }

    /// <summary>Review, K2: switched on while connections are open, they are looked at without connecting again.</summary>
    [Fact]
    public async Task Switched_on_later_an_open_connection_gets_its_turn()
    {
        var service = await ServiceAsync(AppSettings.Default with { SinceLastVisit = false });
        using var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await watch.TickAsync();
        Assert.Null(service.ReportOf(_profile.Id, scope.Active.Schema));

        await _settings.UpdateAsync(s => s with { SinceLastVisit = true }, Ct);
        await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle, "the connect is through");
        await watch.TickAsync();

        Assert.NotNull(service.ReportOf(_profile.Id, scope.Active.Schema));
    }

    /// <summary>Review, K5: a check that found only own DDL leaves a report without changes; a C# model that loads after it still has its entries counted.</summary>
    [Fact]
    public async Task A_report_without_changes_does_not_count_as_looked_at()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        _time.Advance(SinceLastVisitService.BetweenReads);
        service.NoteOwnDdl(_profile.Id, "CREATE TABLE meine (id NUMBER)");
        _time.Advance(TimeSpan.FromSeconds(1));
        _tables = ["KUNDEN", "MEINE"];
        Stamp(("KUNDEN", 1), ("MEINE", 2));

        await service.CheckAgainAsync(scope, schema, Ct);

        Assert.Equal((0, false), (service.ReportOf(_profile.Id, schema)!.Changes.Count, service.ReportOf(_profile.Id, schema)!.Seen));
    }

    /// <summary>A click must not wait behind the watch: while a call runs on the explorer session, it asks nothing.</summary>
    [Fact]
    public async Task The_watch_leaves_a_busy_explorer_session_alone()
    {
        var service = await ServiceAsync();
        using var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        for (var i = 0; i < SchemaWatch.Every / SchemaWatch.Tick - 1; i++)
        {
            _time.AdjustTime(_time.GetUtcNow() + SchemaWatch.Tick);
            await watch.TickAsync();
        }

        var asked = 0;
        _app.OnStamps = _ => Task.FromResult(Interlocked.Increment(ref asked));
        var click = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.OnDetails = () => click.Task;
        var details = schema.GetDetailsAsync(TestApp.Kunden, Ct);
        await Wait.UntilAsync(() => !scope.Active.ExplorerIsIdle, "the click reads");

        _time.AdjustTime(_time.GetUtcNow() + SchemaWatch.Tick);
        await watch.TickAsync();
        Assert.Equal(0, asked);

        click.SetResult();
        await details;
        await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle, "the click ended");
        await watch.TickAsync();
        Assert.Equal(1, asked);
    }

    /// <summary>Disconnected while the structure is read again: the check ends, and nothing half read is kept or told.</summary>
    [Fact]
    public async Task A_disconnect_ends_a_check_of_the_open_connection()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        var before = await File.ReadAllTextAsync(Store().ReadPath(_profile.Id), Ct);
        _time.Advance(SinceLastVisitService.BetweenReads);
        Stamp(("KUNDEN", 2));
        _hang = true;

        var check = service.CheckAgainAsync(scope, schema, Ct);
        await _reading.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await scope.Active.DisconnectAsync();
        await check.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Null(service.ReportOf(_profile.Id, schema));
        Assert.Equal(before, await File.ReadAllTextAsync(Store().ReadPath(_profile.Id), Ct));
    }

    /// <summary>A refused login locks the account after a few tries: the watch logs in once, however long the connection stays open.</summary>
    [Fact]
    public async Task After_a_refused_login_the_watch_does_not_log_in_again()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var schema = scope.Active.Schema!;
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, schema, Ct);
        _connector.ClearReceivedCalls();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IDatabaseConnection>(new DatabaseException("ORA-01017", "ORA-01017")));
        Stamp(("KUNDEN", 2));

        for (var i = 0; i < 3; i++)
        {
            _time.Advance(SinceLastVisitService.BetweenReads);
            await service.CheckAgainAsync(scope, schema, Ct);
        }

        await _connector.ReceivedWithAnyArgs(1).OpenAsync(default!, default!, default!, Ct);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C5.</summary>
    [Fact]
    public async Task On_prod_the_log_names_only_the_code()
    {
        await ServiceAsync();
        var log = new ListLogger();
        var service = new SinceLastVisitService(Store(_settings), History(), new SchemaCompareLoader(_connections, _connector),
            new ReportExceptionSource(_settings, _folder.Combine("report-exceptions.json")), Microsoft.Extensions.Logging.LoggerFactoryExtensions.CreateLogger<SinceLastVisitService>(new ListLoggerFactory(log)), _time);
        var scope = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        _app.OnStamps = _ => throw new DatabaseException("secret value 4711", "ORA-01555");
        await service.CheckAgainAsync(scope, scope.Active.Schema!, Ct);
        Assert.Contains(log.Lines, l => l.Contains("ORA-01555", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, l => l.Contains("4711", StringComparison.Ordinal));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C2.</summary>
    [Fact]
    public async Task A_loss_while_the_units_are_read_is_told()
    {
        var service = await ServiceAsync();
        ISchemaReader? reader = null;
        _app.Dictionary = r => reader ??= r;
        var scope = await _app.OpenAsync(_profile);
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        var lost = 0;
        service.ConnectionLost += (_, _) => lost++;
        _app.Stamps = [.. _app.Stamps, new ObjectStamp("P_NEU", "PROCEDURE", "VALID", DateTime.UnixEpoch)];
        scope.Active.Explorer!.Current!.Schema.GetPlSqlObjectsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<PlSqlObjectSummary>>(new DatabaseException("gone", "ORA-03113")));
        await service.CheckAgainAsync(scope, scope.Active.Schema!, Ct);
        Assert.Equal(1, lost);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C7.</summary>
    [Fact]
    public async Task The_end_of_the_app_ends_a_check()
    {
        var service = await ServiceAsync();
        var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        _time.AdjustTime(_time.GetUtcNow() + SinceLastVisitService.BetweenReads);
        await watch.TickAsync(); // as after sleep
        Stamp(("KUNDEN", 2));
        _hang = true;
        await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle, "idle");
        var tick = watch.TickAsync();
        await _reading.Task.WaitAsync(Wait.Limit, Ct);
        watch.Dispose();
        await tick.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C7.</summary>
    [Fact]
    public async Task One_check_at_a_time_and_none_waits()
    {
        var service = await ServiceAsync();
        using var watch = new SchemaWatch(_app.Hub, service, _app.Settings, NullLogger<SchemaWatch>.Instance, _time);
        watch.Start();
        var scope = await _app.OpenAsync(_profile);
        var other = await _app.OpenAsync(TestApp.Profile("Other"));
        Stamp(("KUNDEN", 1));
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await service.CheckAsync(other, other.Active.Schema!, Ct);
        _time.AdjustTime(_time.GetUtcNow() + SinceLastVisitService.BetweenReads);
        await watch.TickAsync(); // as after sleep
        await Wait.UntilAsync(() => scope.Active.ExplorerIsIdle && other.Active.ExplorerIsIdle, "idle");
        var asked = 0;
        var (entered, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        _app.OnStamps = _ => { Interlocked.Increment(ref asked); entered.TrySetResult(); return go.Task; };
        var first = watch.TickAsync();
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        var second = watch.TickAsync();
        Assert.True(second.IsCompleted, "P39: a second tick asks beside the first");
        var busy = scope.Active.ExplorerIsIdle ? other : scope;
        Assert.True(service.CheckAgainAsync(busy, busy.Active.Schema!, Ct).IsCompleted, "P46: a check waits behind the one that runs");
        Assert.Equal(1, asked);
        go.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A10: while the connection was opened again the structure was read on, and the check of the new
    /// connect waited behind it.
    /// </summary>
    [Fact]
    public async Task Connecting_again_ends_the_reading_at_once()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        _hang = true;
        var check = service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await _reading.Task.WaitAsync(Wait.Limit, Ct);

        scope.Active.BeginReconnect();

        await check.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>Code review of R35: edited to another database while the structure is read, the result is not the open connection's.</summary>
    [Fact]
    public async Task Edited_while_it_is_read_the_structure_is_not_kept()
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await _connections.SaveAsync(_profile with { Address = Elsewhere }, null, Ct);
            return FakeDatabase.Connection();
        });

        await service.CheckAsync(scope, scope.Active.Schema!, Ct);

        Assert.Null(service.ReportOf(_profile.Id, scope.Active.Schema));
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A11: only the next connect cleared up; the structures of connections closed in the morning stayed in
    /// memory all day, those of a deleted one for good.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_read_of_a_connection_long_gone_or_deleted_is_let_go(bool deleted)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        await service.CheckAsync(scope, scope.Active.Schema!, Ct);
        Assert.Equal(1, service.StructuresKept);
        await scope.Active.DisconnectAsync();
        if (deleted)
        {
            service.Forget(_profile.Id);
        }
        else
        {
            _time.Advance(SinceLastVisitService.FreshFor);
            var other = await _app.OpenAsync(TestApp.Profile("Other"));
            await service.CheckAgainAsync(other, other.Active.Schema!, Ct);
        }

        Assert.Equal(0, service.StructuresKept);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A14: a check without an answer said nothing of the line; with the keep-alive off nobody told the loss
    /// until the next click.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_without_an_answer_asks_whether_the_line_is_gone(bool gone)
    {
        var service = await ServiceAsync();
        var scope = await _app.OpenAsync(_profile);
        var lost = 0;
        service.ConnectionLost += (_, _) => lost++;
        _app.OnStamps = _ => new TaskCompletionSource().Task;
        _app.FailOpen = gone ? () => new DatabaseException("no listener", "ORA-12541") : null;

        var check = service.CheckAsync(scope, scope.Active.Schema!, Ct);
        await Wait.UntilAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            return check.IsCompleted;
        }, "the check to end");

        await check;
        Assert.Equal(gone ? 1 : 0, lost);
        Assert.Equal(gone, scope.Active.Explorer!.Current is null);
    }
}
