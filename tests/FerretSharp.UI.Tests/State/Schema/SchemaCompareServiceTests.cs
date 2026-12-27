using FerretSharp.Core.Ddl;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The schema comparison page's state (WP-20) over the real loader and store: which sides load, a password asked for
/// only for the side that needs it, options that recompute and sides that start over, cancelling, the saved comparisons.
/// </summary>
public sealed class SchemaCompareServiceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestFolder _folder = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly IDatabaseConnector _connector = Substitute.For<IDatabaseConnector>();
    private readonly ConnectionProfile _dev = TestApp.Profile("ERP Dev", ConnectionKind.Dev) with { Address = new HostPortAddress("db02.example.com", 1521, "ORCLPDB", null) };
    private readonly ConnectionProfile _test = TestApp.Profile("ERP Test") with { Group = "Kunde A" };
    private ConnectionManager _connections = null!;

    private string StoreFile => _folder.Combine("comparisons.json");

    private Task<SchemaCompareService> ServiceAsync(AppSettings? settings = null) => ServiceAsync([], settings);

    private async Task<SchemaCompareService> ServiceAsync(IReadOnlyList<ConnectionProfile> more, AppSettings? settings = null)
    {
        var store = Substitute.For<IConnectionStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([_dev, _test, .. more]));
        _connections = new ConnectionManager(store, _secrets);
        await _connections.LoadAsync(Ct);
        var service = new SchemaCompareService(
            new ComparisonStore(StoreFile), new SchemaCompareLoader(_connections, _connector), _connections,
            new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), settings ?? AppSettings.Default),
            NullLogger<SchemaCompareService>.Instance);
        await service.EnsureLoadedAsync();
        return service;
    }

    /// <summary>
    /// The profile's session reads a snapshot with these tables – <c>A</c>, or <c>A:X,Y</c> with NUMBER columns in this
    /// order; each read returns the next list, the last one stays.
    /// </summary>
    private void Opens(ConnectionProfile profile, params string[][] tables)
    {
        var reads = new Queue<string[]>(tables.Length == 0 ? [[]] : tables);
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(Arg.Any<string>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var names = reads.Count > 1 ? reads.Dequeue() : reads.Peek();
                return new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now, names.Select(Table).ToList());
            });

        static ObjectSnapshot Table(string spec)
        {
            var parts = spec.Split(':');
            var columns = parts.Length > 1
                ? parts[1].Split(',').Select((c, i) => new ColumnInfo(c, "NUMBER", null, false, null, null, true, false, null, i + 1)).ToList()
                : [];
            return new ObjectSnapshot(parts[0], TableKind.Table, columns, [], []);
        }
        var connection = FakeDatabase.Connection(reader); // before: NSubstitute cannot configure a substitute inside Returns()
        _connector.OpenAsync(profile, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>())
            .Returns(connection);
    }

    private static void SetSides(SchemaCompareService service, params Guid[] connections) =>
        service.SetSides(connections.Select(id => new CompareSide(id)).ToList(), reference: null);

    [Fact]
    public async Task Comparing_builds_the_matrix_over_the_sides_that_loaded()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev);
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: keine Verbindung", "ORA-12541"));
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);

        await service.CompareAsync();

        Assert.False(service.Loading);
        Assert.All(service.Sides, side => Assert.Equal((false, null), (side.Loading, side.Step)));
        Assert.NotNull(service.Sides[0].Snapshot);
        Assert.Equal(("ORA-12541", false), (service.Sides[1].Error?.ErrorCode, service.Sides[1].NeedsPassword));
        Assert.Equal([0], service.ResultSides); // the failed side is left out of the matrix
        Assert.NotNull(service.Result);
    }

    [Fact]
    public async Task A_side_without_a_password_asks_for_one_and_only_that_side_loads_again()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        Opens(_dev);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);

        await service.CompareAsync();
        Assert.True(service.Sides[1].NeedsPassword);
        Assert.Equal([0], service.ResultSides);

        service.SetPassword(_test.Id, "typed");
        await service.CompareAsync(onlyMissing: true);

        Assert.Equal([0, 1], service.ResultSides);
        await _connector.Received(1).OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _connector.Received(1).OpenAsync(_test, "typed", Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.Null(_connections.GetStoredPassword(_test.Id)); // typed for this run, not stored (A12)
    }

    [Fact]
    public async Task Options_recompute_the_matrix_while_other_sides_start_over()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        var snapshot = service.Sides[1].Snapshot;

        await service.SetOptionsAsync(reference: 1, columnOrder: true, onlyDifferences: false, kinds: [CompareKind.Column]);

        Assert.Same(snapshot, service.Sides[1].Snapshot); // nothing read again
        Assert.NotNull(service.Result);
        Assert.Equal((1, true, false), (service.Current.Reference, service.Current.ColumnOrder, service.Current.OnlyDifferences));

        service.SetSides([new CompareSide(_dev.Id), new CompareSide(_test.Id, "erp")], reference: 2);

        Assert.All(service.Sides, side => Assert.Null(side.Snapshot));
        Assert.Equal((null, []), (service.Result, service.ResultSides));
        Assert.Null(service.Current.Reference); // the reference pointed past the sides
        await _connector.Received(1).OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Filters_keep_the_matrix_and_only_reference_and_column_order_recompute_it()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        var first = service.Result;

        await service.SetOptionsAsync(service.Current.Reference, service.Current.ColumnOrder, onlyDifferences: true, kinds: [CompareKind.Index]);
        Assert.Same(first, service.Result);

        await service.SetOptionsAsync(reference: 0, service.Current.ColumnOrder, service.Current.OnlyDifferences, service.Current.Kinds);
        Assert.NotSame(first, service.Result);
        Assert.Equal(0, service.Result!.Options.Reference);
    }

    [Fact]
    public async Task Chosen_objects_stay_over_a_new_comparison_until_they_are_alike_or_the_sides_change()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A", "B", "C"]);
        Opens(_test, ["C"], ["A", "C"]); // the second read: A was created from the proposal
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        var rows = service.Result!.Objects.ToDictionary(o => o.Name);

        Assert.Empty(service.Chosen); // nothing chosen at first
        service.Choose([rows["A"], rows["B"], rows["C"]], on: true);
        Assert.Equal(["A", "B"], service.ChosenRows.Select(r => r.Name)); // C is alike everywhere

        await service.CompareAsync();
        Assert.Equal(["B"], service.ChosenRows.Select(r => r.Name));

        service.Choose([service.Result!.Objects.Single(o => o.Name == "B")], on: false);
        Assert.Empty(service.Chosen);

        service.Choose(service.Result!.Objects, on: true);
        SetSides(service, _dev.Id, _test.Id);
        Assert.Empty(service.Chosen);
    }

    /// <summary>Review: a side that failed left a smaller matrix, and every object differing only against it lost its choice for good.</summary>
    [Fact]
    public async Task A_side_failing_on_comparing_again_keeps_the_choice_until_all_sides_load()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A", "B", "C"]);
        Opens(_test, ["C"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.Choose(service.Result!.Objects, on: true);

        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: Zeitüberschreitung", "ORA-12170"));
        await service.CompareAsync();

        Assert.Equal([0], service.ResultSides);
        Assert.Empty(service.ChosenRows); // one side: nothing differs, nothing to propose
        Assert.Equal(["A", "B"], service.Chosen.Order(StringComparer.Ordinal)); // but the choice waits

        Opens(_test, ["A", "C"]); // reachable again, A was created meanwhile
        await service.CompareAsync();

        Assert.Equal(["B"], service.ChosenRows.Select(r => r.Name));
        Assert.Equal(["B"], service.Chosen);
    }

    /// <summary>
    /// WP-83: the page is built anew on every switch of the shown connection – the search, the opened rows and "Show
    /// more" stay with the comparison, a new comparison of the same sides keeps the search and the rows, New clears them.
    /// </summary>
    [Fact]
    public async Task The_view_of_the_matrix_stays_with_the_comparison_and_New_clears_it()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["AUFTRAG", "KUNDE"]);
        Opens(_test, ["KUNDE"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();

        service.Search = "auf";
        service.Toggle("AUFTRAG");
        Assert.Equal(["AUFTRAG"], service.Visible().Select(r => r.Name));
        service.ShowMore();
        Assert.Equal(2 * SchemaCompareService.RowsPerStep, service.ShownRows);
        Assert.Equal(2 * SchemaCompareService.RowsPerStep, service.ShownRows); // same selection: the page asks again, nothing resets

        await service.CompareAsync();
        Assert.Equal(["AUFTRAG"], service.Visible().Select(r => r.Name));
        Assert.True(service.IsOpen("AUFTRAG"));
        Assert.Equal(SchemaCompareService.RowsPerStep, service.ShownRows); // a new matrix starts with the first rows

        service.New();
        Assert.Equal(("", false), (service.Search, service.IsOpen("AUFTRAG")));
    }

    /// <summary>
    /// WP-83: after a run only the target is read again; the matrix and the dialog stay meanwhile, what is aligned drops
    /// out of the choice, and success closes the run panel while the dialog stays with what is left.
    /// </summary>
    [Fact]
    public async Task A_run_on_the_target_reads_only_the_target_again_and_keeps_the_dialog()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A", "B"]);
        Opens(_test, [], ["A"]); // the second read: the run created A, B failed
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.Choose(service.Result!.Objects, on: true);
        service.OpenDdl();
        Assert.Equal(new DdlChoice(0, 1), service.Ddl);

        service.RequestRun(true);
        var failed = new DdlRunResult(["CREATE TABLE A"], "CREATE TABLE B", new DatabaseException("ORA-01031"), null) { Steps = [.. Enumerable.Repeat(new DdlStep("KUNDEN", DdlStepKind.AddColumn, "x"), 2)] };
        var reading = service.RanAsync(failed);
        Assert.NotNull(service.Result); // the old matrix stays while the target is read
        await reading;

        Assert.Equal(new DdlChoice(0, 1, Run: true, Failed: failed), service.Ddl); // the run panel stays with the failure
        Assert.Equal(["B"], service.ChosenRows.Select(r => r.Name));
        await _connector.Received(1).OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _connector.Received(2).OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        await service.RanAsync(new DdlRunResult([], null, null, null, NotDiscarded: true)); // nothing ran: nothing to read
        await _connector.Received(2).OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        await service.RanAsync(new DdlRunResult(["CREATE TABLE B"], null, null, null) { Steps = [.. Enumerable.Repeat(new DdlStep("KUNDEN", DdlStepKind.AddColumn, "x"), 1)] });
        Assert.Equal(new DdlChoice(0, 1), service.Ddl); // success: back to the proposal
    }

    /// <summary>
    /// Review WP-83: Esc and ✕ closed the dialog while its DDL ran – the run went on unseen, its target was never read
    /// again, and the next proposal offered what had run. The dialog stays while it runs; the target is read either way.
    /// </summary>
    [Fact]
    public async Task The_dialog_stays_while_its_ddl_runs_and_the_target_is_read_again_also_without_it()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, [], ["A"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.RequestRun(true);

        service.SetRunning(true);
        service.CloseDdl();
        service.RequestRun(false); // the panel's Close: a second run could start from the header
        Assert.True(service.DdlRunning);
        Assert.Equal(new DdlChoice(0, 1, Run: true), service.Ddl);

        service.SetRunning(false); // the panel's statements are over; its result comes next
        service.CloseDdl();
        Assert.Null(service.Ddl);
        await service.RanAsync(new DdlRunResult(["CREATE TABLE A"], null, null, null) { Steps = [.. Enumerable.Repeat(new DdlStep("KUNDEN", DdlStepKind.AddColumn, "x"), 1)] });

        await _connector.Received(2).OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.False(service.Result!.Objects.Single().HasDifferences);
    }

    /// <summary>Review WP-83: reading the target again after a run and cancelling it left the snapshot of before the DDL, looking current.</summary>
    [Fact]
    public async Task Cancelling_a_side_read_again_drops_its_old_snapshot()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, []);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();

        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                opening.TrySetResult();
                await Task.Delay(Timeout.Infinite, call.ArgAt<CancellationToken>(3));
                return FakeDatabase.Connection();
            });
        var reading = service.CompareSideAsync(1);
        await opening.Task.WaitAsync(Wait.Limit, Ct);
        Assert.NotNull(service.Sides[1].Snapshot); // kept while reading
        service.Cancel();
        await reading.WaitAsync(Wait.Limit, Ct);

        Assert.Null(service.Sides[1].Snapshot);
        Assert.Equal([0], service.ResultSides);
    }

    /// <summary>WP-83: a run asked for on one target never carries over to another – a side of the dialog failing starts it over.</summary>
    [Fact]
    public async Task The_dialog_keeps_its_sides_by_side_and_starts_over_when_one_of_them_fails()
    {
        var prod = TestApp.Profile("ERP Prod", ConnectionKind.Prod);
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        _secrets.SetPassword(prod.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, ["A"]);
        Opens(prod, []);
        var service = await ServiceAsync([prod]);
        SetSides(service, _dev.Id, _test.Id, prod.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.SetDdlColumns(1, 2);
        service.RequestRun(true);
        Assert.Equal((1, 2), service.DdlColumns());

        _connector.OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: Zeitüberschreitung", "ORA-12170"));
        await service.CompareSideAsync(0);
        Assert.Equal(new DdlChoice(1, 2, Run: true), service.Ddl); // dev is no side of the dialog
        Assert.Equal((0, 1), service.DdlColumns()); // columns of the matrix without dev

        Opens(_dev, ["A"]); // dev back; then the dialog's target fails with two columns left
        await service.CompareSideAsync(0);
        _connector.OpenAsync(prod, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: Zeitüberschreitung", "ORA-12170"));
        await service.CompareSideAsync(2);
        Assert.Equal(new DdlChoice(0, 1), service.Ddl); // the default pair, and the run asked for on prod is gone

        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: Zeitüberschreitung", "ORA-12170"));
        await service.CompareSideAsync(1); // one column left: no dialog
        Assert.Null(service.Ddl);
    }

    /// <summary>Review: waiting objects had no box of their own; taking all out left them to come back unasked.</summary>
    [Fact]
    public async Task Taking_all_out_also_drops_the_objects_waiting_for_a_missing_side()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A", "B", "C"]);
        Opens(_test, ["C"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.Choose(service.Result!.Objects, on: true);
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DatabaseException("TNS: Zeitüberschreitung", "ORA-12170"));
        await service.CompareAsync();

        // Two sides, the target failed: nothing differs, yet the header's box stays usable and takes A and B out.
        var head = service.Header(service.Result!.Objects);
        Assert.Equal((true, true, false, false), (head.Enabled, head.Partly, head.Checked, head.Next));
        Assert.Equal(2, service.Waiting);
        Assert.StartsWith("Die 2 wartenden Objekte aus der Auswahl nehmen", head.Title, StringComparison.Ordinal);
        service.ChooseAll(head.Matches, head.Next);
        Assert.False(service.Header(service.Result!.Objects).Enabled);

        Opens(_test, ["C"]);
        await service.CompareAsync();

        Assert.Empty(service.Chosen);
        Assert.Empty(service.ChosenRows);
    }

    /// <summary>Review: column order off and on again cost the choice of objects differing only in their order.</summary>
    [Fact]
    public async Task Column_order_off_hides_the_choice_and_on_brings_it_back()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A:X,Y", "B"]);
        Opens(_test, ["A:Y,X"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.SetOptionsAsync(reference: null, columnOrder: true, onlyDifferences: false, kinds: null);
        await service.CompareAsync();
        service.Choose(service.Result!.Objects, on: true);
        Assert.Equal(["A", "B"], service.ChosenRows.Select(r => r.Name));

        await service.SetOptionsAsync(reference: null, columnOrder: false, onlyDifferences: false, kinds: null);
        Assert.Equal(["B"], service.ChosenRows.Select(r => r.Name)); // A is alike without the order and waits
        var head = service.Header(service.Result!.Objects);
        Assert.Equal((true, false, false), (head.Checked, head.Partly, head.Next));
        Assert.StartsWith("Den Treffer und das wartende Objekt aus der Auswahl nehmen", head.Title, StringComparison.Ordinal); // the waiting one is named before it goes

        await service.SetOptionsAsync(reference: null, columnOrder: true, onlyDifferences: false, kinds: null);
        Assert.Equal(["A", "B"], service.ChosenRows.Select(r => r.Name));
    }

    /// <summary>Compared from the UI thread, the sides load and the matrix builds without holding it (the window froze).</summary>
    [Fact]
    public async Task Comparing_from_the_ui_thread_leaves_it_free()
    {
        using var ui = new UiThread();
        _secrets.SetPassword(_dev.Id, "pw");
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(Arg.Any<string>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            reading.TrySetResult();
            release.Task.Wait(Ct); // a synchronous read, as a driver may do it
            return new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now, []);
        });
        var connection = FakeDatabase.Connection(reader);
        _connector.OpenAsync(_dev, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>()).Returns(connection);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id);

        var comparing = ui.RunAsync(() => service.CompareAsync());
        await reading.Task.WaitAsync(Wait.Limit, Ct);
        await ui.RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5), Ct); // the UI thread still answers
        release.SetResult();
        await comparing.WaitAsync(Wait.Limit, Ct);

        Assert.NotNull(service.Result);
    }

    [Fact]
    public async Task Cancelling_leaves_the_sides_empty()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                opening.TrySetResult();
                await Task.Delay(Timeout.Infinite, call.ArgAt<CancellationToken>(3));
                return FakeDatabase.Connection();
            });
        var service = await ServiceAsync();
        SetSides(service, _dev.Id);

        var comparing = service.CompareAsync();
        await opening.Task.WaitAsync(Wait.Limit, Ct);
        Assert.True(service.Loading);
        service.Cancel();
        await comparing.WaitAsync(Wait.Limit, Ct);

        Assert.False(service.Loading);
        Assert.Equal((false, null, null), (service.Sides[0].Loading, service.Sides[0].Snapshot, service.Result));
    }

    [Fact]
    public async Task Sides_without_a_connection_are_not_compared()
    {
        var service = await ServiceAsync(); // a new comparison: two sides without a connection

        await service.CompareAsync();

        Assert.Equal(2, service.Sides.Count);
        Assert.Null(service.Result);
        await _connector.DidNotReceiveWithAnyArgs().OpenAsync(default!, default!, default!, Ct);
    }

    [Fact]
    public async Task Saved_comparisons_are_kept_sorted_and_deleting_the_open_one_keeps_it_on_the_page()
    {
        var service = await ServiceAsync();
        Assert.Empty(service.Saved); // no file yet
        SetSides(service, _test.Id, _dev.Id);

        await service.SaveAsync("  Test/Dev ", asNew: false);
        var first = service.Current;
        service.New();
        SetSides(service, _dev.Id);
        await service.SaveAsync("Dev", asNew: false);
        await service.SaveAsync("Dev (Kopie)", asNew: true);

        Assert.Equal(["Dev", "Dev (Kopie)", "Test/Dev"], service.Saved.Select(s => s.Name));
        Assert.True(service.IsSaved);

        service.Open(first);
        Assert.Equal([_test.Id, _dev.Id], service.Sides.Select(s => s.Side.ConnectionId));
        await service.DeleteAsync(first.Id);

        Assert.False(service.IsSaved);
        Assert.Equal(first.Sides, service.Current.Sides); // stays on the page, now unsaved
        var again = await ServiceAsync();
        Assert.Equal(["Dev", "Dev (Kopie)"], again.Saved.Select(s => s.Name));
        Assert.Null(again.StoreError);
    }

    /// <summary>
    /// Review 3.40.0, ST-8 (decision of the user: like the filter presets): after a read that failed, the next save replaced
    /// every saved comparison with the new one.
    /// </summary>
    [Fact]
    public async Task A_broken_file_is_not_overwritten_by_the_next_save()
    {
        const string broken = """{ "version": 1, "comparisons": [ { "id": """;
        await File.WriteAllTextAsync(StoreFile, broken, Ct);
        var service = await ServiceAsync();
        Assert.NotNull(service.StoreError);

        await service.SaveAsync("Dev", asNew: false);

        Assert.StartsWith("Nicht gespeichert: Die gespeicherten Vergleiche ließen sich nicht lesen", service.StoreError);
        Assert.Equal(broken, await File.ReadAllTextAsync(StoreFile, Ct));
    }

    [Fact]
    public async Task A_file_that_was_locked_is_read_again_before_saving_and_keeps_its_comparisons()
    {
        var earlier = await ServiceAsync();
        SetSides(earlier, _test.Id);
        await earlier.SaveAsync("Vorhanden", asNew: false);
        SchemaCompareService service;
        await using (File.Open(StoreFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // another program holds it
        {
            service = await ServiceAsync();
            Assert.NotNull(service.StoreError);
            Assert.Empty(service.Saved);
        }

        SetSides(service, _dev.Id);
        await service.SaveAsync("Neu", asNew: false);

        Assert.Null(service.StoreError);
        Assert.Equal(["Neu", "Vorhanden"], service.Saved.Select(s => s.Name));
    }

    [Fact]
    public async Task A_file_of_a_newer_version_is_reported_and_not_overwritten()
    {
        const string newer = """{ "version": 2, "comparisons": [] }""";
        await File.WriteAllTextAsync(StoreFile, newer, Ct);
        var service = await ServiceAsync();

        Assert.NotNull(service.StoreError);
        Assert.Equal(2, service.Sides.Count); // the page works without the saved ones

        await service.SaveAsync("Dev", asNew: false);

        Assert.NotNull(service.StoreError);
        Assert.Empty(service.Saved);
        Assert.Equal(newer, await File.ReadAllTextAsync(StoreFile, Ct));
    }

    [Fact]
    public async Task A_side_is_labelled_with_its_connection_and_schema()
    {
        var service = await ServiceAsync();

        Assert.Equal("Kunde A › ERP Test · APP_USER", service.Label(new CompareSide(_test.Id)));
        Assert.Equal("Kunde A › ERP Test · ERP", service.Label(new CompareSide(_test.Id, "erp")));
        Assert.Equal("ERP Dev · APP_USER", service.Label(new CompareSide(_dev.Id)));
        Assert.Equal(CompareViewText.Compare_MissingConnection, service.Label(new CompareSide(Guid.NewGuid())));
    }

    [Fact]
    public async Task The_connections_to_choose_from_come_by_group_with_the_group_in_front()
    {
        var service = await ServiceAsync();

        Assert.Equal([_test.Id, _dev.Id], service.ChoicesIn(null).Select(p => p.Id));
        Assert.Equal("Kunde A › ERP Test", service.ChoiceLabel(_test));
        Assert.Equal("ERP Dev", service.ChoiceLabel(_dev));
    }

    [Fact]
    public async Task Without_the_group_setting_a_side_shows_the_bare_name()
    {
        var service = await ServiceAsync(AppSettings.Default with { ShowConnectionGroup = false });

        Assert.Equal("ERP Test", service.ChoiceLabel(_test));
        Assert.Equal("ERP Test · APP_USER", service.Label(new CompareSide(_test.Id)));
    }

    [Fact]
    public async Task An_uncertain_first_statement_reads_the_target_again()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, [], ["A"]);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.RequestRun(true);
        await service.RanAsync(new DdlRunResult([], "CREATE TABLE A", null, null, Cancelled: true) { Uncertain = true });
        await _connector.Received(2).OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_run_that_lost_its_target_still_says_what_ran()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A", "B"]);
        Opens(_test, []);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.RequestRun(true);
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("lost", "ORA-12170"));
        await service.RanAsync(new DdlRunResult(["CREATE TABLE A"], "CREATE TABLE B", new DatabaseException("lost", "ORA-03113"), null) { Uncertain = true });

        // The matrix and the dialog are gone; what ran stays with the side (A20).
        Assert.Null(service.Ddl);
        Assert.Equal(["CREATE TABLE A"], service.Sides[1].LastRun!.Ran);
        await service.CompareAsync();
        Assert.Null(service.Sides[1].LastRun);
    }

    [Fact]
    public async Task A_run_on_a_second_target_leaves_the_first_in_the_matrix()
    {
        var prod = TestApp.Profile("ERP Prod", ConnectionKind.Prod);
        foreach (var id in new[] { _dev.Id, _test.Id, prod.Id })
        {
            _secrets.SetPassword(id, "pw");
        }

        Opens(_dev, ["A"]);
        Opens(_test, []);
        Opens(prod, []);
        var service = await ServiceAsync([prod]);
        SetSides(service, _dev.Id, _test.Id, prod.Id);
        await service.CompareAsync();
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            opening.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.ArgAt<CancellationToken>(3));
            return FakeDatabase.Connection();
        });
        var first = service.CompareSideAsync(1);
        await opening.Task.WaitAsync(Wait.Limit, Ct);
        await service.CompareSideAsync(2).WaitAsync(Wait.Limit, Ct);

        Assert.Equal([0, 1, 2], service.ResultSides); // read on, with the old snapshot until then (A22)
        Assert.True(service.Sides[1].Loading);
        Assert.False(service.Sides[2].Loading);
        service.Cancel();
        await first.WaitAsync(Wait.Limit, Ct);
        Assert.Equal([0, 2], service.ResultSides);
    }

    /// <summary>
    /// Code review of R19, 4: from another window, comparing anew closed the dialog of a run, and other sides ended "running" while it
    /// went on – no "Cancel", no question before quitting, the target not read again.
    /// </summary>
    [Fact]
    public async Task While_ddl_runs_no_window_compares_or_changes_the_sides()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, []);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.SetRunning(true);
        var (sides, ddl, current) = (service.Sides, service.Ddl, service.Current);

        await service.CompareAsync();
        service.RemoveSide(0);
        service.SetSides([new CompareSide(_test.Id)], null);
        service.New();
        service.Open(new SavedComparison(Guid.NewGuid(), "Anderer", [new CompareSide(_test.Id)]));
        await service.SetOptionsAsync(1, columnOrder: true, onlyDifferences: current.OnlyDifferences, kinds: current.Kinds);

        Assert.True(service.DdlRunning);
        Assert.Same(sides, service.Sides);
        Assert.Same(ddl, service.Ddl);
        Assert.Equal((current.Id, current.Reference, false), (service.Current.Id, service.Current.Reference, service.Current.ColumnOrder));
        service.SetRunning(false);
        service.RemoveSide(0);
        Assert.Single(service.Sides);
    }

    /// <summary>Third code review of R19, 5: a run that ended without a result left the matrix with the side that had dropped out.</summary>
    [Fact]
    public async Task The_matrix_that_waited_for_a_run_comes_however_it_ends()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, []);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        service.OpenDdl();
        service.SetRunning(true);
        _connector.OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<IDatabaseConnection>>(_ => throw new DatabaseException("ORA-12541: TNS:no listener", "ORA-12541"));
        await service.CompareSideAsync(0);
        Assert.Equal([0, 1], service.ResultSides);

        service.SetRunning(false); // as the panel does after an unexpected exception

        await Wait.UntilAsync(() => service is { ResultSides: [1], Ddl: null }, "the new matrix, without the script of the old one"); // set one after the other
    }

    [Fact]
    public async Task The_label_names_the_schema_that_was_read()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test, []);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        await _connections.SaveAsync(_test with { DefaultSchema = "OTHER" }, null, Ct);
        Assert.Equal("Kunde A › ERP Test · APP_USER", service.LabelOf(1));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    public async Task Null_sides_in_the_file_do_not_break_the_page(string sides)
    {
        await File.WriteAllTextAsync(StoreFile, $$"""{ "version": 1, "comparisons": [ { "id": "{{Guid.NewGuid()}}", "name": "X", "sides": {{sides}} } ] }""", Ct);
        var service = await ServiceAsync();
        Assert.Null(service.StoreError);
        service.Open(service.Saved[0]);
        Assert.All(service.Sides, s => service.Label(s.Side));
    }

    [Fact]
    public async Task A_failed_delete_leaves_the_comparison_saved()
    {
        var service = await ServiceAsync();
        await service.SaveAsync("X", asNew: false);
        await using (new FileStream(StoreFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await service.DeleteAsync(service.Current.Id);
        }
        Assert.NotNull(service.StoreError);
        Assert.True(service.IsSaved);
    }

    /// <summary>A3: read with the edited profile, run on the connection still open as it was – or the other way round.</summary>
    [Fact]
    public async Task A_proposal_only_meets_the_database_it_was_made_for()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        var elsewhere = _test with { User = "OTHER" };

        Assert.Equal(CompareMismatch.None, service.MismatchOf(1, null));
        Assert.Equal(CompareMismatch.None, service.MismatchOf(1, _test with { Name = "Umbenannt", Group = null }));
        Assert.Equal(CompareMismatch.OpenElsewhere, service.MismatchOf(1, elsewhere));

        await _connections.SaveAsync(elsewhere, null, Ct);
        Assert.Equal(CompareMismatch.ProfileChanged, service.MismatchOf(1, null));
        Assert.Equal(CompareMismatch.None, service.MismatchOf(0, null));
    }

    /// <summary>C2: a side that fails moves the columns; the reference stays the side the user marked.</summary>
    [Fact]
    public async Task The_reference_stays_its_side_when_one_before_it_fails()
    {
        var prod = TestApp.Profile("ERP Prod", ConnectionKind.Prod);
        _secrets.SetPassword(_test.Id, "pw");
        _secrets.SetPassword(prod.Id, "pw");
        Opens(_test, ["A"]);
        Opens(prod, []);
        var service = await ServiceAsync([prod]);
        SetSides(service, _dev.Id, _test.Id, prod.Id);
        await service.SetOptionsAsync(1, columnOrder: false, onlyDifferences: true, kinds: null);
        await service.CompareAsync(); // dev has no password

        Assert.Equal([1, 2], service.ResultSides);
        Assert.Equal(0, service.Result!.Options.Reference);

        service.RemoveSide(0);
        Assert.Equal((0, 2), (service.Current.Reference, service.Sides.Count));
        service.RemoveSide(0);
        Assert.Null(service.Current.Reference);
    }

    /// <summary>C2: what the first comparison still brings is not wanted, neither on its sides nor as a matrix.</summary>
    [Fact]
    public async Task A_second_comparison_while_the_first_reads_is_the_one_that_counts()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        var first = new TaskCompletionSource<SchemaSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<SchemaSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(default!, default, Ct).ReturnsForAnyArgs(_ => Interlocked.Increment(ref reads) == 1 ? first.Task : second.Task);
        var connection = FakeDatabase.Connection(reader);
        _connector.OpenAsync(_dev, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(connection);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);

        var one = service.CompareAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 1, "the first read");
        var two = service.CompareAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 2, "the second read");
        first.SetResult(new SchemaSnapshot("APP_USER", DateTimeOffset.Now, [new ObjectSnapshot("OLD", TableKind.Table, [], [], [])]));
        await one.WaitAsync(Wait.Limit, Ct);

        Assert.True(service.Loading);
        Assert.True(service.Sides[0].Loading); // the first run does not end the second one's sides
        Assert.Null(service.Result);

        second.SetResult(new SchemaSnapshot("APP_USER", DateTimeOffset.Now, [new ObjectSnapshot("NEW", TableKind.Table, [], [], [])]));
        await two.WaitAsync(Wait.Limit, Ct);
        Assert.Equal(["NEW"], service.Result!.Objects.Select(o => o.Name));
        Assert.False(service.Loading);
    }

    /// <summary>A52: an error nobody expected leaves neither the old matrix nor a side that loads for ever.</summary>
    [Fact]
    public async Task An_unexpected_error_on_reading_again_drops_the_snapshot_of_before()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        _connector.OpenAsync(_test, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("driver"));

        await service.CompareSideAsync(1);

        Assert.Equal([0], service.ResultSides);
        Assert.Equal((false, "driver"), (service.Sides[1].Loading, service.Sides[1].Error?.Message));
    }

    /// <summary>A56: the owner and a reader of one schema: both sides show what a run changed.</summary>
    [Fact]
    public async Task A_run_reads_every_side_of_the_same_schema_again()
    {
        var reader = _test with { Id = Guid.NewGuid(), Name = "ERP Test (lesen)", User = "LESER", DefaultSchema = "APP_USER" };
        foreach (var id in new[] { _dev.Id, _test.Id, reader.Id })
        {
            _secrets.SetPassword(id, "pw");
        }

        Opens(_dev, ["A"]);
        Opens(_test, [], ["A"]);
        Opens(reader, [], ["A"]);
        var service = await ServiceAsync([reader]);
        using var ui = new UiThread(); // two sides are read side by side, and the service belongs to one thread
        await ui.RunAsync(async () =>
        {
            service.SetSides([new CompareSide(_dev.Id, "DEV"), new CompareSide(_test.Id), new CompareSide(reader.Id)], 0);
            await service.CompareAsync();
            service.OpenDdl();
            service.RequestRun(true);
            service.SetRunning(true);

            await service.RanAsync(new DdlRunResult(["CREATE TABLE A"], null, null, null));
        });

        Assert.False(service.Result!.Objects.Single().HasDifferences);
    }

    /// <summary>A9: warnings of steps called safe were left out, among them the triggers a replaced view loses.</summary>
    [Fact]
    public void The_confirmation_repeats_every_warning_of_what_runs_once()
    {
        DdlStep Step(string? warning, DdlRisk risk = DdlRisk.Safe) => new("V", DdlStepKind.CreateView, "x", risk, warning);

        Assert.Equal(["Trigger weg (2-mal)", "Schema", "Zeilen"],
            SchemaCompareService.RunNotes(new DdlProposal(0, 1, []) { TargetOwner = "ERP", Partial = [0] }, // the reference's gaps change nothing that runs
                [Step("Trigger weg"), Step("Trigger weg\nSchema"), Step(null), Step("Zeilen", DdlRisk.MayFailOnValues), Step("läuft nie", DdlRisk.NotExecutable)]));
    }

    /// <summary>Code review of R19, 11: CREATE TABLE for one the reader cannot see.</summary>
    [Fact]
    public void The_confirmation_says_that_the_target_may_have_more()
    {
        var note = Assert.Single(SchemaCompareService.RunNotes(new DdlProposal(0, 1, []) { TargetOwner = "ERP", Partial = [1] }, [new("T", DdlStepKind.CreateTable, "x")]));
        Assert.StartsWith("ERP", note, StringComparison.Ordinal);
        Assert.Contains("nicht jedes Objekt", note, StringComparison.Ordinal);
    }

    /// <summary>A56: one window's dialog; another one cannot take it over while it runs.</summary>
    [Fact]
    public async Task The_dialog_belongs_to_the_window_that_opened_it()
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        Opens(_dev, ["A"]);
        Opens(_test);
        var service = await ServiceAsync();
        SetSides(service, _dev.Id, _test.Id);
        await service.CompareAsync();
        var (one, two) = (new object(), new object());
        service.OpenDdl(one);
        service.SetDdlColumns(1, 0);
        Assert.Same(one, service.Ddl!.Window);
        service.SetRunning(true);
        service.OpenDdl(two);
        Assert.Same(one, service.Ddl!.Window);
    }

    /// <summary>C9: Oracle's message may quote a value; the log of a Prod side names the code.</summary>
    [Fact]
    public async Task The_log_of_a_prod_side_holds_no_message()
    {
        var prod = TestApp.Profile("ERP Prod", ConnectionKind.Prod);
        _secrets.SetPassword(prod.Id, "pw");
        _connector.OpenAsync(prod, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("Wert 'Müller' passt nicht", "ORA-12899"));
        var log = new ListLogger();
        await ServiceAsync([prod]);
        var service = new SchemaCompareService(new ComparisonStore(StoreFile), new SchemaCompareLoader(_connections, _connector), _connections,
            new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), AppSettings.Default), new TypedLogger(log));
        await service.EnsureLoadedAsync();
        SetSides(service, prod.Id);

        await service.CompareAsync();

        var line = Assert.Single(log.Lines);
        Assert.Contains("ORA-12899", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Müller", line, StringComparison.Ordinal);
    }

    private sealed class TypedLogger(ILogger log) : ILogger<SchemaCompareService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Log(logLevel, eventId, state, exception, formatter);
    }

    public void Dispose() => _folder.Dispose();

    /// <summary>
    /// Review 3.83.0, A4: cancelled over a silent VPN, the comparison went on waiting. Minutes later it ended with ORA-12570 and
    /// wrote that over the sides of the comparison made since.
    /// </summary>
    [Fact]
    public async Task A_cancelled_comparison_that_ends_late_leaves_the_new_one_alone()
    {
        using var folder = new TestFolder();
        var (dev, test) = (TestApp.Profile("Dev", ConnectionKind.Dev), TestApp.Profile("Test"));
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(dev.Id, "pw");
        secrets.SetPassword(test.Id, "pw");
        var store = Substitute.For<IConnectionStore>();
        store.LoadAsync(Ct).ReturnsForAnyArgs(new ConnectionsFile([dev, test]));
        var connections = new ConnectionManager(store, secrets);
        await connections.LoadAsync(Ct);
        var hanging = new TaskCompletionSource<SchemaSnapshot>();
        var reads = 0;
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(default!, default, Ct).ReturnsForAnyArgs(call => Interlocked.Increment(ref reads) <= 2
            ? hanging.Task
            : Task.FromResult(new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now, [])));
        var session = FakeDatabase.Connection(reader);
        var service = new SchemaCompareService(new ComparisonStore(folder.Combine("c.json")), new SchemaCompareLoader(connections, FakeDatabase.Connector(session)),
            connections, new AppSettingsService(new SettingsStore(folder.Combine("s.json")), AppSettings.Default), NullLogger<SchemaCompareService>.Instance);
        await service.EnsureLoadedAsync();
        using var ui = new UiThread(); // the service belongs to it: on the pool the first one ended in the middle of the second
        var first = ui.RunAsync(() =>
        {
            service.SetSides([new CompareSide(dev.Id), new CompareSide(test.Id)], 0);
            return service.CompareAsync();
        });
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 2, "both snapshots");
        await ui.RunAsync(() =>
        {
            service.Cancel();
            return service.CompareAsync();
        }).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.NotNull(service.Result);

        hanging.SetException(new DatabaseException("error reading packet", "ORA-12570"));
        await Record.ExceptionAsync(() => first.WaitAsync(TimeSpan.FromSeconds(10), Ct));

        Assert.All(service.Sides, s => Assert.Null(s.Error));
        Assert.NotNull(service.Result);
    }

    /// <summary>R34: the comparison overtaken ends while the new one builds its matrix – building its own, it made the new one end without.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // other sides chosen instead of cancelled: the old ones still hold their run
    public async Task A_comparison_overtaken_builds_no_matrix(bool otherSides)
    {
        _secrets.SetPassword(_dev.Id, "pw");
        _secrets.SetPassword(_test.Id, "pw");
        using ManualResetEventSlim late = new(), compare = new(), overtaken = new();
        var (computing, thread) = (0, 0);
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(default!, default, Ct).ReturnsForAnyArgs(call => Task.FromResult(new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now, new HeldList(() =>
        {
            var first = Interlocked.CompareExchange(ref thread, Environment.CurrentManagedThreadId, 0);
            Interlocked.Increment(ref computing);
            (first == 0 || first == Environment.CurrentManagedThreadId ? compare : overtaken).Wait(Wait.Limit);
        }))));
        await ServiceAsync();
        var service = new SchemaCompareService(new ComparisonStore(StoreFile), new SchemaCompareLoader(_connections, FakeDatabase.Connector(FakeDatabase.Connection(reader))),
            _connections, new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), AppSettings.Default), NullLogger<SchemaCompareService>.Instance);
        await service.EnsureLoadedAsync();
        using var ui = new UiThread();
        var (holding, held) = (true, 0);
        service.Changed += () =>
        {
            if (Volatile.Read(ref holding) && !ui.IsCurrent)
            {
                Interlocked.Increment(ref held);
                late.Wait(Wait.Limit);
            }
        };
        var first = ui.RunAsync(() =>
        {
            SetSides(service, _dev.Id, _test.Id);
            return service.CompareAsync();
        });
        await Wait.UntilAsync(() => Volatile.Read(ref held) == 2, "both sides of the first");
        Volatile.Write(ref holding, false);
        var second = ui.RunAsync(() =>
        {
            if (otherSides)
            {
                SetSides(service, _test.Id, _dev.Id);
            }
            else
            {
                service.Cancel();
            }

            return service.CompareAsync();
        });
        await Wait.UntilAsync(() => Volatile.Read(ref computing) > 0, "the matrix of the second");

        late.Set();
        await Task.WhenAny(first, Task.Delay(1000, Ct)); // overtaken, it ends at once; else it holds in a matrix of its own
        compare.Set();
        await second.WaitAsync(Wait.Limit, Ct);
        var result = service.Result;
        overtaken.Set();
        await first.WaitAsync(Wait.Limit, Ct);

        Assert.NotNull(result);
    }

    /// <summary>The objects of a snapshot; whoever compares them waits.</summary>
    private sealed class HeldList(Action hold) : IReadOnlyList<ObjectSnapshot>
    {
        public int Count => 0;

        public ObjectSnapshot this[int index] => throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<ObjectSnapshot> GetEnumerator()
        {
            hold();
            return Enumerable.Empty<ObjectSnapshot>().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
