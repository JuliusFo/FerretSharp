using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>The run of the data quality check (WP-43): what it goes through, what stays when it ends early, what is kept.</summary>
public sealed class QualityServiceTests : IAsyncLifetime
{
    private const string Owner = "APP_USER";
    private static readonly TableRef Kunden = new(Owner, "KUNDEN");

    private readonly TestApp _app = new();

    /// <summary>Orphaned rows by table; a table not in it has none.</summary>
    private readonly Dictionary<string, long> _orphans = [];

    /// <summary>What a statement does before it is answered.</summary>
    private Func<QuerySpec, CancellationToken, Task> _on = (_, _) => Task.CompletedTask;
    private SequenceFacts _facts = new([], [], []);

    /// <summary>The numbers read once more after the highest keys; null: as in <see cref="_facts"/>.</summary>
    private IReadOnlyList<SequenceInfo>? _numbers;
    private readonly List<string> _asked = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _app.Tables = [new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "BELEG", TableKind.Table), new(Owner, "KUNDEN", TableKind.Table), new(Owner, "V_AUFTRAG", TableKind.View)];
        _app.PrimaryKeys = [new PrimaryKeyInfo(Kunden, ["ID"])];
        _app.ForeignKeys = [Off("FK_AUFTRAG", "AUFTRAG"), Off("FK_BELEG", "BELEG"), Off("FK_VIEW", "V_AUFTRAG")];
        _app.Dictionary = reader =>
        {
            reader.GetSequencesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => _facts);
            reader.GetSequenceNumbersAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => _numbers ?? _facts.Sequences);
        };
        _app.ReadSql = async (query, ct) =>
        {
            lock (_asked)
            {
                _asked.Add(query.Sql);
            }

            await _on(query, ct);
            var rows = _orphans.FirstOrDefault(o => query.Sql.Contains($"\"{o.Key}\" t", StringComparison.Ordinal)).Value;
            return Page(rows == 0 ? [] : [[99m, (decimal)rows, (decimal)rows, 1m]]);
        };
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private static ForeignKeyInfo Off(string name, string table) => new(name, new(Owner, table), ["KUNDE_ID"], Kunden, ["ID"], FkSource.Declared);

    private static SqlPage Page(IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        SqlColumn Column(string name) => new(name, new ColumnInfo(name, "NUMBER", null, false, null, null, true, false, null, 1));
        return new([Column("A"), Column("B"), Column("C"), Column("D")], rows, IsLastPage: true, TimeSpan.Zero);
    }

    private async Task<(ConnectionScope Scope, QualityService Quality)> OpenAsync(ConnectionProfile? profile = null)
    {
        var scope = await _app.OpenAsync(profile ?? TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope);
        return (scope, scope.Quality);
    }

    private static CheckedRelation Of(QualityService quality, string name) => quality.Relations.All.Single(r => r.Relation.Name == name);

    [Fact]
    public async Task Tables_are_chosen_views_are_not_and_only_what_is_chosen_is_read()
    {
        var (_, quality) = await OpenAsync();
        _orphans["AUFTRAG"] = 3;
        Assert.Equal([true, true, false], new[] { "FK_AUFTRAG", "FK_BELEG", "FK_VIEW" }.Select(n => quality.IsChosen(Of(quality, n))));
        quality.Choose([Of(quality, "FK_BELEG")], false);

        await quality.StartAsync(_app.Shell);

        Assert.Equal((3L, (long?)null), (quality.ResultOf(Of(quality, "FK_AUFTRAG"))!.Rows, quality.ResultOf(Of(quality, "FK_AUFTRAG"))!.Before));
        Assert.Null(quality.ResultOf(Of(quality, "FK_BELEG")));
        Assert.Null(quality.ResultOf(Of(quality, "FK_VIEW")));
        Assert.Single(_asked);
        Assert.Equal((1, 0, 0), quality.Findings);
        Assert.False(quality.Running);
        Assert.NotNull(quality.Took);
    }

    [Fact]
    public async Task The_check_reads_on_a_session_of_its_own_that_closes_with_the_run()
    {
        var (scope, quality) = await OpenAsync();
        var during = false;
        _on = (_, _) =>
        {
            during = scope.Active.CheckReads.HasSession && !scope.Active.Reads.HasSession;
            return Task.CompletedTask;
        };

        await quality.StartAsync(_app.Shell);

        Assert.True(during);
        Assert.False(scope.Active.CheckReads.HasSession);
    }

    /// <summary>Decision of the user (2026-11-12): only the last run is kept, a new one shows the change to it.</summary>
    [Fact]
    public async Task The_numbers_are_there_after_a_restart_and_the_next_run_compares_with_them()
    {
        var profile = TestApp.Profile("Test");
        var (scope, quality) = await OpenAsync(profile);
        (_orphans["AUFTRAG"], _facts) = (12, new([new("SEQ_A", 1, 1, 20, false)], [new("A", "ID", true, null, false, false, "SEQ_A.NEXTVAL")], []));
        await quality.StartAsync(_app.Shell);
        await _app.Hub.CloseAsync(scope);

        (scope, quality) = await OpenAsync(profile);
        Assert.Null(quality.LastAt);
        await quality.LoadAsync();

        var kept = quality.ResultOf(Of(quality, "FK_AUFTRAG"))!;
        Assert.Equal((12L, 0), (kept.Rows, kept.Examples.Count)); // numbers, no values
        Assert.Null(quality.Sequences!.Findings);

        _orphans["AUFTRAG"] = 3;
        await quality.StartAsync(_app.Shell);
        var now = quality.ResultOf(Of(quality, "FK_AUFTRAG"))!;
        Assert.Equal((3L, (long?)12L), (now.Rows, now.Before));
    }

    [Fact]
    public async Task Skipping_goes_on_with_the_next_and_keeps_what_was_found_before()
    {
        var (_, quality) = await OpenAsync();
        _orphans["AUFTRAG"] = 5;
        await quality.StartAsync(_app.Shell);
        _orphans["BELEG"] = 7;
        _on = async (query, ct) =>
        {
            if (query.Sql.Contains("\"AUFTRAG\" t", StringComparison.Ordinal))
            {
                quality.Skip(quality.Step);
                await Task.Delay(Timeout.Infinite, ct);
            }
        };

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.Equal(5, quality.ResultOf(Of(quality, "FK_AUFTRAG"))!.Rows);
        Assert.Null(quality.ErrorOf(Of(quality, "FK_AUFTRAG")));
        Assert.Equal(7, quality.ResultOf(Of(quality, "FK_BELEG"))!.Rows);
        Assert.Null(quality.Took); // not the time of a whole run
    }

    [Fact]
    public async Task Cancelling_keeps_what_was_counted_until_then_also_in_the_file()
    {
        var profile = TestApp.Profile("Test");
        var (scope, quality) = await OpenAsync(profile);
        (_orphans["AUFTRAG"], _orphans["BELEG"]) = (5, 7);
        _on = async (query, ct) =>
        {
            if (query.Sql.Contains("\"BELEG\" t", StringComparison.Ordinal))
            {
                quality.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
            }
        };

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.False(quality.Running);
        Assert.Equal(QualityProgress.None, quality.ProgressOf(Of(quality, "FK_BELEG")));
        Assert.Equal(QualityProgress.None, quality.SequencesProgress); // it waited for its turn
        var kept = await _app.Services.GetRequiredService<QualityStore>()
            .ReadAsync(profile.Id, SchemaStateStore.SourceOf(scope.Active.Profile!), Owner, Ct);
        Assert.Equal(("AUFTRAG", 5L), (Assert.Single(kept.Relations).From.Name, kept.Relations[0].Rows));
    }

    [Fact]
    public async Task A_table_that_cannot_be_read_says_so_and_the_rest_is_checked()
    {
        var (_, quality) = await OpenAsync();
        _orphans["BELEG"] = 7;
        _on = (query, _) => query.Sql.Contains("\"AUFTRAG\" t", StringComparison.Ordinal) ? throw new DatabaseException("no rights", "ORA-00942") : Task.CompletedTask;

        await quality.StartAsync(_app.Shell);

        Assert.Contains("no rights", quality.ErrorOf(Of(quality, "FK_AUFTRAG")));
        Assert.Equal(7, quality.ResultOf(Of(quality, "FK_BELEG"))!.Rows);

        _on = (_, _) => Task.CompletedTask;
        await quality.StartAsync(_app.Shell);
        Assert.Null(quality.ErrorOf(Of(quality, "FK_AUFTRAG")));
    }

    [Fact]
    public async Task A_lost_connection_ends_the_run_instead_of_failing_at_every_table()
    {
        var (scope, quality) = await OpenAsync();
        _on = (_, _) => throw new DatabaseException("gone", "ORA-03113") { IsConnectionLost = true };
        // The explorer session is gone too: the whole connection counts as lost.
        scope.Active.ReportLost(TestApp.LostError());

        Assert.False(quality.CanStart);
        await quality.StartAsync(_app.Shell);

        Assert.Empty(_asked);
    }

    /// <summary>
    /// Review 3.86.0, A1: "Connect again" while a check ran marked every entry left as failed – the schema is still there while the sessions
    /// close, the reads are refused at once – and the numbers before were gone until the next check.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the statement running ends with an error of the closing session
    public async Task Connecting_again_ends_the_run_without_an_error_at_any_entry(bool fails)
    {
        var (scope, quality) = await OpenAsync();
        (_orphans["AUFTRAG"], _orphans["BELEG"]) = (5, 7);
        await quality.StartAsync(_app.Shell);
        _on = (_, _) =>
        {
            scope.Active.BeginReconnect();
            return fails ? throw new DatabaseException("closed", "ORA-01012") : Task.CompletedTask;
        };

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.False(quality.Running);
        Assert.Null(quality.Took);
        Assert.All(quality.Relations.All, r => Assert.Null(quality.ErrorOf(r)));
        Assert.Equal((5L, 7L), (quality.ResultOf(Of(quality, "FK_AUFTRAG"))!.Rows, quality.ResultOf(Of(quality, "FK_BELEG"))!.Rows));
    }

    /// <summary>Review 3.86.0, A12: nobody learned of it, and after a restart the numbers before were back.</summary>
    [Fact]
    public async Task Results_that_cannot_be_saved_are_in_the_log()
    {
        var (scope, _) = await OpenAsync();
        var log = new ListLogger();
        var folder = _app.Services.GetRequiredService<QualityStore>().Directory;
        await File.WriteAllTextAsync(folder, "in the way", Ct); // a file where the folder would be
        using var service = new QualityService(scope.Active, scope.Models, _app.Services.GetRequiredService<QualityStore>(), new ListLoggerFactory(log).CreateLogger<QualityService>());

        await service.StartAsync(_app.Shell);

        Assert.Contains(log.Lines, m => m.Contains("could not be saved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_start_does_nothing_and_a_disconnect_ends_the_run()
    {
        var (scope, quality) = await OpenAsync();
        var entered = new TaskCompletionSource();
        _on = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var run = quality.StartAsync(_app.Shell);
        await entered.Task.WaitAsync(Wait.Limit, Ct);

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);
        Assert.True(quality.Running);

        await _app.Hub.CloseAsync(scope);
        await run.WaitAsync(Wait.Limit, Ct);
        Assert.False(quality.Running);
        Assert.Single(_asked);
    }

    /// <summary>The C# model may not be loaded when a run ends: its relationships are not known then, their numbers are kept all the same.</summary>
    [Fact]
    public async Task Numbers_of_relationships_not_known_right_now_stay_in_the_file()
    {
        var profile = TestApp.Profile("Test");
        var (scope, quality) = await OpenAsync(profile);
        scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [new("Beleg.Zweitkunde", new(Owner, "BELEG"), ["ZWEIT_ID"], Kunden, ["ID"], FkSource.ClrModel)]);
        await quality.StartAsync(_app.Shell);
        scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, []);

        await quality.StartAsync(_app.Shell);

        var kept = await _app.Services.GetRequiredService<QualityStore>().ReadAsync(profile.Id, SchemaStateStore.SourceOf(scope.Active.Profile!), Owner, Ct);
        Assert.Contains(kept.Relations, r => r.FromColumns is ["ZWEIT_ID"]);
    }

    /// <summary>
    /// Review WP-43, 1: "Correct…" hours after the check set a sequence back that somebody had moved on. It is read again first, also while a
    /// run holds the session of the check.
    /// </summary>
    [Fact]
    public async Task A_sequence_is_read_again_before_it_is_corrected_also_beside_a_run()
    {
        var (_, quality) = await OpenAsync();
        KeyColumn[] keys = [new("KUNDEN", "ID", true, null, false, false, "SEQ_A.NEXTVAL")];
        _facts = new([new("SEQ_A", 1, 1, 20, false)], keys, []);
        _app.ReadSql = (query, _) => Task.FromResult(Page(query.Sql.Contains("MAX(", StringComparison.Ordinal) ? [[0m, 500m, null, null]] : []));
        await quality.StartAsync(_app.Shell);
        Assert.Equal(["SEQ_A"], quality.Sequences!.Behind);

        var held = new TaskCompletionSource();
        var plain = _app.ReadSql;
        _app.ReadSql = async (query, ct) =>
        {
            if (!query.Sql.Contains("MAX(", StringComparison.Ordinal))
            {
                await held.Task;
            }

            return await plain(query, ct);
        };
        var run = quality.StartAsync(_app.Shell);
        _facts = new([new("SEQ_A", 1000, 1, 20, false)], keys, []);

        var now = await quality.RecheckAsync(_app.Shell, "SEQ_A").WaitAsync(Wait.Limit, Ct);

        Assert.False(now.Value!.IsBehind);
        Assert.Null(QualityRows.Restart(Owner, now.Value, DateTimeOffset.Now));
        Assert.Empty(quality.Sequences!.Behind);
        held.SetResult();
        await run.WaitAsync(Wait.Limit, Ct);
    }

    private static readonly KeyColumn[] Keys = [new("KUNDEN", "ID", true, null, false, false, "SEQ_A.NEXTVAL")];

    /// <summary>A check that found SEQ_A behind its highest key 500.</summary>
    private async Task<(ConnectionScope Scope, QualityService Quality)> BehindAsync()
    {
        _facts = new([new("SEQ_A", 1, 1, 20, false)], Keys, []);
        _app.ReadSql = async (query, ct) =>
        {
            await _on(query, ct);
            return Page(query.Sql.Contains("MAX(", StringComparison.Ordinal) ? [[0m, 500m, null, null]] : []);
        };
        var opened = await OpenAsync();
        await opened.Quality.StartAsync(_app.Shell);
        Assert.Equal(["SEQ_A"], opened.Quality.Sequences!.Behind);
        return opened;
    }

    /// <summary>Review 3.86.0, C9: dropped between its highest key and the second look at its number.</summary>
    [Fact]
    public async Task A_sequence_dropped_during_the_check_is_left_out()
    {
        _numbers = [];
        _facts = new([new("SEQ_A", 1, 1, 20, false)], Keys, []);
        _app.ReadSql = (query, _) => Task.FromResult(Page(query.Sql.Contains("MAX(", StringComparison.Ordinal) ? [[0m, 500m, null, null]] : []));
        var (_, quality) = await OpenAsync();

        await quality.StartAsync(_app.Shell);

        Assert.Null(quality.SequencesError);
        Assert.Empty(quality.Sequences!.Findings!);
    }

    /// <summary>Review 3.86.0, C9: the app may be closed in the middle of a check of hours.</summary>
    [Fact]
    public async Task What_a_long_run_found_is_in_the_file_before_it_ends()
    {
        var profile = TestApp.Profile("Test");
        var (scope, quality) = await OpenAsync(profile);
        _orphans["AUFTRAG"] = 5;
        QualityState? during = null;
        _on = async (query, ct) =>
        {
            if (query.Sql.Contains("\"AUFTRAG\" t", StringComparison.Ordinal))
            {
                _app.Time.AdjustTime(_app.Time.GetUtcNow().AddSeconds(31));
            }
            else
            {
                during ??= await _app.Services.GetRequiredService<QualityStore>().ReadAsync(profile.Id, SchemaStateStore.SourceOf(scope.Active.Profile!), Owner, ct);
            }
        };

        await quality.StartAsync(_app.Shell);

        Assert.Equal(("AUFTRAG", 5L), (Assert.Single(during!.Relations).From.Name, during.Relations[0].Rows));
    }

    private static readonly PropertyExport Art = new("Art", "Shop.Auftragsart", false, false, "ART", null, null, null, false, [new ValueMapping("Kauf", "1", "1"), new ValueMapping("Miete", "2", "2")]);

    /// <summary>
    /// Review 3.86.0, C1: the enum half of the check above its query. The column of a view is left out, "enums" unticked reads nothing, and
    /// the number is there after a restart without the values.
    /// </summary>
    [Fact]
    public async Task Values_the_enum_does_not_know_are_counted_for_tables_when_chosen_and_kept()
    {
        ColumnInfo Column(string name) => new(name, "NUMBER", null, false, 10, 0, false, false, null, 1);
        foreach (var table in _app.Tables.Where(t => t.Name.EndsWith("AUFTRAG", StringComparison.Ordinal)))
        {
            _app.OtherDetails[table.Name] = new(table, [Column("ID"), Column("ART")], ["ID"], [], false);
        }

        EntityExport Entity(string name, string? table, string? view) => new("Shop." + name, "Shop." + name, false, null, table, null, view, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null), Art], ["Id"], []);
        _app.ReadSql = (query, _) =>
        {
            lock (_asked)
            {
                _asked.Add(query.Sql);
            }

            return Task.FromResult(new SqlPage([new("ART", Column("ART"))], query.Sql.Contains("DISTINCT", StringComparison.Ordinal) ? [[1m], [7m], [9m]] : [], IsLastPage: true, TimeSpan.Zero));
        };
        var scope = await _app.OpenWithProjectAsync(new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null, [Entity("Auftrag", "AUFTRAG", null), Entity("Sicht", null, "V_AUFTRAG")]));
        var quality = scope.Quality;
        var column = Assert.Single(quality.Columns);
        Assert.Equal(("AUFTRAG", "ART"), (column.Table.Name, column.Column.Name));
        quality.Choose(quality.Relations.All, false);
        quality.ChooseSequences(false);
        quality.ChooseEnums(false);
        Assert.False(quality.CanStart);
        await quality.StartAsync(_app.Shell);
        Assert.Empty(_asked);

        quality.ChooseEnums(true);
        await quality.StartAsync(_app.Shell);

        Assert.Single(_asked);
        Assert.Equal((2, "7, 9"), (quality.ResultOf(column)!.Unknown, string.Join(", ", quality.ResultOf(column)!.Values!.Shown)));
        Assert.Equal((0, 1, 0), quality.Findings);
        Assert.False(scope.Active.Reads.HasSession); // never behind a data diff
        var kept = await _app.Services.GetRequiredService<QualityStore>().ReadAsync(scope.Id, SchemaStateStore.SourceOf(scope.Active.Profile!), Owner, Ct);
        Assert.Equal(("AUFTRAG", "ART", 2), (Assert.Single(kept.Enums).Table.Name, kept.Enums[0].Column, kept.Enums[0].Unknown));
    }

    [Fact]
    public async Task A_sequence_dropped_meanwhile_is_gone_from_the_list()
    {
        var (_, quality) = await BehindAsync();
        _facts = new([], Keys, []);

        var now = await quality.RecheckAsync(_app.Shell, "SEQ_A");

        Assert.True(now.Succeeded);
        Assert.Null(now.Value);
        Assert.Empty(quality.Sequences!.Findings!);
    }

    /// <summary>Second pass of the review: without a run it reads on the session of the check, never behind a data diff, and can be given up.</summary>
    [Fact]
    public async Task A_look_at_a_sequence_shows_reads_apart_from_the_data_diff_and_can_be_cancelled()
    {
        var (scope, quality) = await BehindAsync();
        var entered = new TaskCompletionSource();
        _on = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };

        var look = quality.RecheckAsync(_app.Shell, "SEQ_A");
        await entered.Task.WaitAsync(Wait.Limit, Ct);

        Assert.Equal("SEQ_A", quality.Rechecking);
        Assert.False(quality.CanStart); // its first scan would hold the session the look still needs
        Assert.Equal((true, false), (scope.Active.CheckReads.HasSession, scope.Active.Reads.HasSession));
        Assert.True((await quality.RecheckAsync(_app.Shell, "SEQ_B")).Cancelled); // one at a time
        quality.CancelRecheck();
        Assert.True((await look.WaitAsync(Wait.Limit, Ct)).Cancelled);
        Assert.Null(quality.Rechecking);
        Assert.Equal(["SEQ_A"], quality.Sequences!.Behind);
    }

    /// <summary>Third pass of the review: with the look after it given up, a corrected sequence stood as behind, after a restart too.</summary>
    [Fact]
    public async Task A_corrected_sequence_is_in_order_at_once_also_in_the_file()
    {
        var (scope, quality) = await BehindAsync();

        await quality.CorrectedAsync("SEQ_A");

        Assert.Empty(quality.Sequences!.Behind);
        Assert.Equal(501, Assert.Single(quality.Sequences.Findings!).Sequence.Sequence.LastNumber);
        var kept = await _app.Services.GetRequiredService<QualityStore>().ReadAsync(scope.Id, SchemaStateStore.SourceOf(scope.Active.Profile!), Owner, Ct);
        Assert.Empty(kept.Sequences!.Behind);
    }

    /// <summary>Review WP-43, 6: Oracle keeps a foreign key of a view disabled for good.</summary>
    [Fact]
    public async Task A_foreign_key_of_a_view_is_never_offered_to_be_enabled()
    {
        var (_, quality) = await OpenAsync();
        var none = new RelationResult(0, 0, DateTimeOffset.Now, [], null);

        Assert.NotNull(QualityRows.Enable(Of(quality, "FK_AUFTRAG"), none));
        Assert.Null(QualityRows.Enable(Of(quality, "FK_VIEW"), none));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C12.</summary>
    [Fact]
    public async Task The_session_closes_with_the_look()
    {
        var (scope, quality) = await BehindAsync();
        await quality.RecheckAsync(_app.Shell, "SEQ_A");
        Assert.False(scope.Active.CheckReads.HasSession);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C3.</summary>
    [Fact]
    public async Task Cancelling_does_not_block_the_caller()
    {
        var (_, quality) = await OpenAsync();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _on = async (_, ct) =>
        {
            ct.Register(() => release.Wait(TimeSpan.FromSeconds(3)));
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var run = quality.StartAsync(_app.Shell);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        quality.Cancel();
        var took = watch.Elapsed;
        release.Set();
        await run.WaitAsync(Wait.Limit, Ct);
        Assert.True(took < TimeSpan.FromSeconds(1), $"blocked {took}");
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C4.</summary>
    [Fact]
    public async Task Another_schema_of_the_same_login_starts_anew()
    {
        var (scope, quality) = await BehindAsync();
        await scope.Active.ConnectAsync(scope.Active.Profile! with { DefaultSchema = "OTHER" }, Ct);
        await quality.LoadAsync();
        Assert.Null(quality.Sequences);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A1: when no session opened, every entry left tried again – 43 s apiece over a silent VPN – and stood
    /// as failed, its numbers of before hidden, with a duration at the end as after a complete run.
    /// </summary>
    [Fact]
    public async Task A_session_that_does_not_open_ends_the_run_and_the_numbers_before_stay()
    {
        var (_, quality) = await OpenAsync();
        (_orphans["AUFTRAG"], _orphans["BELEG"]) = (5, 7);
        await quality.StartAsync(_app.Shell);
        _app.FailOpen = () => new DatabaseException("too many sessions", "ORA-02391");
        var before = _app.OpenAttempts;

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.Equal(1, _app.OpenAttempts - before);
        Assert.Contains("ORA-02391", quality.Stopped, StringComparison.Ordinal);
        Assert.Null(quality.Took);
        Assert.All(quality.Relations.All, r => Assert.Null(quality.ErrorOf(r)));
        Assert.Equal((5L, 7L), (quality.ResultOf(Of(quality, "FK_AUFTRAG"))!.Rows, quality.ResultOf(Of(quality, "FK_BELEG"))!.Rows));

        _app.FailOpen = null;
        await quality.StartAsync(_app.Shell);
        Assert.Null(quality.Stopped);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A6: a scan on a line dropped without a word waited on, although the keep-alive had found the
    /// connection gone – the loss was only asked for between two entries.
    /// </summary>
    [Fact]
    public async Task A_loss_found_elsewhere_ends_the_step_that_runs()
    {
        var (scope, quality) = await OpenAsync();
        _on = async (_, ct) =>
        {
            scope.Active.ReportLost(TestApp.LostError());
            await Task.Delay(Timeout.Infinite, ct);
        };

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.Single(_asked);
        Assert.Null(quality.Took);
        Assert.All(quality.Relations.All, r => Assert.Null(quality.ErrorOf(r)));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, A18: the second click of a double click met the next entry.</summary>
    [Fact]
    public async Task Skipping_the_same_entry_twice_leaves_the_next_alone()
    {
        var (_, quality) = await OpenAsync();
        var shown = 0;
        _on = async (_, ct) =>
        {
            if (shown == 0)
            {
                shown = quality.Step;
                quality.Skip(shown);
                await Task.Delay(Timeout.Infinite, ct);
            }

            quality.Skip(shown);
            await Task.Delay(50, ct); // time for a wrong cancel to arrive
        };

        await quality.StartAsync(_app.Shell).WaitAsync(Wait.Limit, Ct);

        Assert.Null(quality.ResultOf(Of(quality, "FK_AUFTRAG")));
        Assert.NotNull(quality.ResultOf(Of(quality, "FK_BELEG")));
    }
}
