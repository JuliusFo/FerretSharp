using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.State;
using FerretSharp.Core.Display;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// How the table grid reads its blocks (deep review 3.83.0 read path, C1: no test called <c>GetRows</c>, it could throw always).
/// The rules are in <c>LoadedRowsTests</c>, AG Grid's side in <c>gridBlocks.test.mjs</c>.
/// </summary>
public sealed class FerretGridReadTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public FerretGridReadTests()
    {
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    private static RowPage Page(int from, int count, bool last) =>
        new([.. Enumerable.Range(from, count).Select(i => new RowData(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i]))], last, TimeSpan.FromMilliseconds(3));

    private async Task<(FerretGrid Grid, TableTab Tab, IDataAccess Data, IRenderedComponent<FerretGrid> View)> OpenAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var data = await scope.Workspaces.GetDataAsync(tab.WorkspaceId, Ct);
        var view = Render<FerretGrid>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(g => g.Tab, tab).Add(g => g.Details, App.KundenDetails));
        return (view.Instance, tab, data, view);
    }

    [Fact]
    public async Task A_block_is_read_with_the_applied_condition_and_the_order_of_the_grid_and_says_where_the_table_ends()
    {
        var (grid, tab, data, view) = await OpenAsync();
        tab.StartCondition("");
        tab.EditCondition("ID > 3");
        tab.ApplyCondition();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Page(0, 500, false), Page(500, 20, true));

        var first = await view.InvokeAsync(() => grid.GetRows(0, 500, [new GridSort("c0", "desc")]));
        var second = await view.InvokeAsync(() => grid.GetRows(500, 1000, [new GridSort("c0", "desc")]));

        await data.Received(1).ReadPageAsync(Arg.Any<Core.Schema.TableDetails>(), RowFilter.Where("ID > 3"),
            Arg.Is<IReadOnlyList<SortSpec>>(s => s.SequenceEqual(new[] { new SortSpec("ID", true) })), new PageSpec(500, 500), Arg.Any<CancellationToken>());
        Assert.Equal((-1, 520), (first.LastRow, second.LastRow));
        Assert.Equal((520, true), (tab.Loaded.Count, tab.Loaded.AllLoaded));
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, C5: Ctrl+C takes the rows in the grid's order and as shown, pending values included (A21),
    /// and names those no longer loaded; so do marked cells and the values of a column.
    /// </summary>
    [Fact]
    public async Task What_is_copied_is_what_the_grid_shows()
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        var details = App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowData Row(int i) => new(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i, $"n{i}"]);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(new RowPage([.. Enumerable.Range(0, 3).Select(Row)], true, TimeSpan.Zero));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        tab.TrackerFor(details, App.Editing.GateOf(tab.WorkspaceId))!.SetValue(Row(1), 1, "getippt");
        string Copied() => (string)Dom.Invocations["copyText"][^1].Arguments[0]!;

        await view.InvokeAsync(() => grid.OnCopy(0, "c0", [2, 1, 9]));
        Assert.Equal("ID\tNAME\r\n1\tgetippt\r\n2\tn2\r\n", Copied());
        Assert.Single(App.Shell.Notice!.Warnings); // row 9

        await view.InvokeAsync(() => grid.OnCopyCells(new GridMarks(1, 2, ["c1"], false), false));
        Assert.Equal("getippt\r\nn2", Copied());

        await view.InvokeAsync(() => grid.OnCopyColumn(0, "c1", [2, 1, 9]));
        Assert.Equal("getippt\r\nn2", Copied());
        Assert.Single(App.Shell.Notice!.Warnings);

        await view.InvokeAsync(() => grid.OnCopyMarkedNumber("1.234.567"));
        Assert.Equal("1234567", Copied());

        // CHR(0) would end the text on the clipboard: left out and said, and the cell is not the whole value for Ctrl+V.
        tab.Changes!.SetValue(Row(2), 1, "a\0b");
        await view.InvokeAsync(() => grid.OnCopy(2, "c1", [2]));
        Assert.Equal(("ab", null), (Copied(), App.Shell.CopiedCell));
        Assert.Equal(Resources.GridText.Grid_ValueCopiedInPart, App.Shell.Notice!.Text);
        Assert.Single(App.Shell.Notice.Warnings);
        await view.InvokeAsync(() => grid.CopyValueAsync(name, "a\0b")); // the form
        Assert.Equal(("ab", null), (Copied(), App.Shell.CopiedCell));
        await view.InvokeAsync(() => grid.OnCopy(0, "c0", [0, 2]));
        Assert.Equal("ID\tNAME\r\n0\tn0\r\n2\tab\r\n", Copied());
    }

    /// <summary>
    /// The versions of an audit table (review 3.83.0 schema-compare-audit, C8, A37): asked again after a commit, off for the tab once
    /// it failed – planned anew with every filter it held the session again each time –, never on a time travel.
    /// </summary>
    [Fact]
    public async Task An_audit_table_is_compared_again_after_a_reload_and_not_any_more_once_that_failed()
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 9);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var template = Core.Audit.AuditTemplates.Default;
        var audit = new Core.Schema.TableSummary("APP_USER", "AUDIT_KUNDEN", Core.Schema.TableKind.Table);
        var details = new Core.Schema.TableDetails(audit, template.TableFor(TestApp.Kunden.Ref, App.KundenDetails.Columns).Columns, [], [], false);
        App.Tables = [TestApp.Kunden, audit];
        App.PrimaryKeys = [new Core.Schema.PrimaryKeyInfo(TestApp.Kunden.Ref, [App.KundenDetails.Columns[0].Name])];
        App.OtherDetails[audit.Name] = details;
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(audit)!;
        var data = await scope.Workspaces.GetDataAsync(tab.WorkspaceId, Ct);
        IRenderedComponent<FerretGrid> Grid(TableTab of) => Render<FerretGrid>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.Tab, of).Add(c => c.Details, details));
        var view = Grid(tab);
        await Wait.UntilAsync(() => js.Invocations["create"].Count == 1, "the grid created"); // only then is anything marked
        var row = new RowData(new RowKey.RowId("A"), [.. details.Columns.Select((_, i) => (object?)(decimal)i)]);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(new RowPage([row], true, TimeSpan.Zero));
        var asked = 0;
        Exception? fails = null;
        data.ReadAuditChangesAsync(default!, default!, default!, default, Ct).ReturnsForAnyArgs(_ =>
        {
            Interlocked.Increment(ref asked);
            return fails is null ? Task.FromResult<IReadOnlyList<Core.Audit.AuditRowChange>>([]) : Task.FromException<IReadOnlyList<Core.Audit.AuditRowChange>>(fails);
        });
        async Task ReadAsync()
        {
            await view.InvokeAsync(() => view.Instance.RefreshAsync()); // as a filter, a sort, F5
            await view.InvokeAsync(() => view.Instance.GetRows(0, 500, []));
        }

        await ReadAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref asked) == 1, "the first question");
        await view.InvokeAsync(() => view.Instance.ReloadAsync()); // commit, rollback: the versions may differ now
        await view.InvokeAsync(() => view.Instance.GetRows(0, 500, []));
        await Wait.UntilAsync(() => Volatile.Read(ref asked) == 2, "asked again after the reload");
        fails = new Core.Connections.DatabaseException("ORA-00932: inconsistent datatypes", "ORA-00932");
        await ReadAsync();
        await Wait.UntilAsync(() => tab.AuditChangesOff is not null, "the switch-off");
        var before = asked;

        await ReadAsync(); // a filter, F5
        await ReadAsync();
        Assert.Equal(before, asked);

        fails = null;
        await scope.Active.Schema!.LoadAsync(Ct); // something may have changed: an index, the template
        await ReadAsync();
        await Wait.UntilAsync(() => asked > before, "asked again with another schema");
    }

    [Fact]
    public async Task A_block_of_a_query_before_changes_nothing()
    {
        var (grid, tab, data, view) = await OpenAsync();
        var late = new TaskCompletionSource<RowPage>();
        var asked = new TaskCompletionSource();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => { asked.SetResult(); return late.Task; }, _ => Task.FromResult(Page(0, 2, true)));

        var old = view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await asked.Task.WaitAsync(Ct); // else the new query may be the first to read, and wait for the old one's answer
        await view.InvokeAsync(() => grid.RefreshAsync());
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        late.SetResult(Page(100, 400, false));

        var dropped = await old;
        Assert.True(dropped is { Failed: true, Superseded: true }); // grid.js does not ask for it again on its account (review R16, 7)
        Assert.Equal((2, true), (tab.Loaded.Count, tab.Loaded.AllLoaded));
        Assert.Equal(0m, grid.RowAt(0)!.Loaded!.Values[0]);
    }

    [Fact]
    public async Task A_cancelled_block_says_so_and_a_new_query_forgets_the_count_and_the_rows()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Task.FromResult(Page(0, 500, false)), _ => Task.FromResult(Page(500, 100, true)),
            async call => { await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()); return null!; });
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        tab.Loaded.Counted(600);
        await view.InvokeAsync(() => grid.RefreshAsync());
        Assert.Null(tab.Loaded.Total);

        var block = view.InvokeAsync(() => grid.GetRows(0, 500, []));
        Assert.Null(grid.RowAt(501));
        Assert.Equal((0, false), (tab.Loaded.Count, tab.Loaded.AllLoaded));
        var cancel = await view.InvokeAsync(() => ((PageLoads)Loads(grid)).Running);
        await view.InvokeAsync(() => ((PageLoads)Loads(grid)).Cancel());

        Assert.NotNull(cancel);
        Assert.True((await block.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Failed);
        Assert.False(string.IsNullOrEmpty(tab.Error));
    }

    [Fact]
    public async Task An_empty_block_behind_the_end_is_counted_not_taken_for_the_end()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Page(0, 500, false), Page(2500, 0, true), Page(500, 200, true));
        var counts = 0;
        App.OnCount = () => Task.FromResult(++counts * 700L);
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        Assert.Equal(700, (await view.InvokeAsync(() => grid.GetRows(2500, 3000, []))).LastRow);
        Assert.Equal(700, (await view.InvokeAsync(() => grid.GetRows(500, 1000, []))).LastRow);
        Assert.Equal((700, true), (tab.Loaded.Count, tab.Loaded.AllLoaded));
        Assert.Equal(1, counts);
    }

    [Fact]
    public async Task A_reload_after_a_commit_forgets_the_count()
    {
        var (grid, tab, _, view) = await OpenAsync();
        tab.Loaded.Counted(10_000);
        await view.InvokeAsync(() => grid.ReloadAsync());
        Assert.Null(tab.Loaded.Total);
    }

    [Fact]
    public async Task A_failed_block_stays_reported_while_another_loads()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Task.FromResult(Page(0, 500, false)), _ => Task.FromException<RowPage>(new Core.Connections.DatabaseException("ORA-00600")), _ => Task.FromResult(Page(1000, 500, false)));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        Assert.NotNull(tab.Error);
        await view.InvokeAsync(() => grid.GetRows(1000, 1500, []));
        Assert.NotNull(tab.Error);
    }

    [Fact]
    public async Task The_first_block_read_again_is_no_new_query()
    {
        var (grid, tab, data, view) = await OpenAsync();
        var then = DateTimeOffset.UtcNow;
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            Page(0, 500, false) with { DataAsOf = then }, Page(500, 100, true) with { DataAsOf = then }, Page(0, 500, false) with { DataAsOf = then.AddMinutes(5) });
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        await view.InvokeAsync(() => grid.GetRows(0, 500, [])); // evicted, scrolled back: AG Grid keeps the other blocks
        Assert.Multiple(
            () => Assert.NotNull(grid.RowAt(501)),
            () => Assert.Equal((600, true), (tab.Loaded.Count, tab.Loaded.AllLoaded)),
            () => Assert.True(tab.Loaded.SnapshotMoved)); // it came from another one all the same: the footer says so
        await data.Received(1).ReadPageAsync(Arg.Any<Core.Schema.TableDetails>(), Arg.Any<RowFilter>(), Arg.Any<IReadOnlyList<SortSpec>>(),
            new PageSpec(0, 500) { NewSnapshot = false }, Arg.Any<CancellationToken>());
    }

    /// <summary>A7: over a silent VPN the old read never comes back; the new query was not even asked for until then.</summary>
    [Fact]
    public async Task A_new_query_does_not_wait_for_the_read_it_supersedes()
    {
        var (grid, tab, data, view) = await OpenAsync();
        var hang = new TaskCompletionSource<RowPage>();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromResult(Page(0, 500, false)), hang.Task);
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var old = view.InvokeAsync(() => grid.GetRows(500, 1000, []));

        await view.InvokeAsync(() => grid.RefreshAsync());

        Assert.True((await old.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Failed);
        Assert.True(tab.Loaded.Waiting); // no number of the old query
        Assert.Null(tab.Error);
        hang.SetResult(Page(500, 500, false));
    }

    /// <summary>A5: AG Grid can only refresh every block; those that are held cost no query.</summary>
    [Fact]
    public async Task A_failed_block_shown_again_is_the_only_one_read()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Task.FromResult(Page(0, 500, false)), _ => Task.FromException<RowPage>(new OperationCanceledException()), _ => Task.FromResult(Page(500, 30, true)));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));

        await view.InvokeAsync(grid.OnFailedShown);
        var first = await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var second = await view.InvokeAsync(() => grid.GetRows(500, 1000, []));

        Assert.Equal((500, 30), (first.Rows.Count, second.Rows.Count));
        Assert.Null(tab.Error);
        await data.ReceivedWithAnyArgs(3).ReadPageAsync(default!, default!, default!, default!, Ct);
    }

    /// <summary>Rolled back, a block failed, another still waits: that one was answered with the values of before (review R16, 1).</summary>
    [Fact]
    public async Task A_failed_block_shown_again_lets_the_blocks_of_before_the_reload_be_read()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Task.FromResult(Page(0, 500, false)), _ => Task.FromResult(Page(500, 500, false)), _ => Task.FromResult(Page(1000, 500, false)),
            _ => Task.FromResult(Page(0, 500, false)), _ => Task.FromException<RowPage>(new OperationCanceledException()),
            _ => Task.FromResult(Page(7000, 500, false)));
        foreach (var start in new[] { 0, 500, 1000 })
        {
            await view.InvokeAsync(() => grid.GetRows(start, start + 500, []));
        }

        await view.InvokeAsync(() => grid.ReloadAsync());
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        await view.InvokeAsync(grid.OnFailedShown);
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(1000, 1500, []));

        Assert.Equal(7000m, grid.RowAt(1000)!.Loaded!.Values[0]);
        await data.ReceivedWithAnyArgs(6).ReadPageAsync(default!, default!, default!, default!, Ct); // the first block came with the reload
    }

    /// <summary>A click on a header reads the same rows in another order: the number counted stays (review R16, 5).</summary>
    [Fact]
    public async Task A_sort_click_keeps_the_count_and_a_filter_drops_it()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromResult(Page(0, 500, false)));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        tab.Loaded.Counted(10_000);

        await view.InvokeAsync(() => grid.GetRows(0, 500, [new GridSort("c0", "desc")]));
        Assert.Equal(10_000, tab.Loaded.Total);

        await view.InvokeAsync(() => grid.RefreshAsync());
        await view.InvokeAsync(() => grid.GetRows(0, 500, [new GridSort("c0", "desc")]));
        Assert.Null(tab.Loaded.Total);
    }

    /// <summary>C1: pending changes lie over the rows read again, and the grid's markers say so.</summary>
    [Fact]
    public async Task Pending_changes_survive_a_reload()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromResult(Page(1, 2, true)));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var row = grid.RowAt(0)!.Loaded!;
        tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!.Delete([row]);

        await view.InvokeAsync(() => grid.ReloadAsync());
        var page = await view.InvokeAsync(() => grid.GetRows(0, 500, []));

        Assert.Equal("p", page.Rows[0]["__d"]);
        Assert.False(page.Rows[1].ContainsKey("__d"));
    }

    /// <summary>
    /// AG Grid selects by position: after a written delete the next row stood there selected, and a second Del took it (code review
    /// R20). grid.js is told that the rows moved – not after every Ctrl+S, the selection would be lost each time.
    /// </summary>
    [Fact]
    public async Task A_reload_says_whether_the_rows_still_stand_where_they_did()
    {
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(params int[] ids) => new([.. ids.Select(i => new RowData(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i]))], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            Rows(1, 2, 3), Rows(1, 2, 3), Rows(1, 20, 3), Rows(1, 20, 3), Rows(1, 3), Rows(1, 20, 3), Rows(7, 8));
        async Task<bool> ReadAsync(Func<Task>? before = null)
        {
            await view.InvokeAsync(before ?? grid.ReloadAsync);
            return (await view.InvokeAsync(() => grid.GetRows(0, 500, []))).MovedFrom is not null;
        }

        Assert.False(await ReadAsync(() => Task.CompletedTask)); // the first read
        Assert.False(await ReadAsync());
        var tracker = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        tracker.SetValue(grid.RowAt(1)!.Loaded!, 0, "20");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [grid.RowAt(1)!.Change!.Id] = new RowKey.PrimaryKey([20m]) });
        Assert.False(await ReadAsync()); // the same row under its new key
        tracker.Clear(); // committed
        Assert.False(await ReadAsync());
        Assert.True(await ReadAsync()); // 20 deleted
        Assert.True(await ReadAsync()); // rolled back
        Assert.False(await ReadAsync(grid.RefreshAsync)); // a new query: grid.js lifted everything already
    }

    /// <summary>
    /// A commit in the main window read the rows of a tab in a window of its own again and took away the value being typed there
    /// (found in the app, fix-night-review-followup).
    /// </summary>
    [Fact]
    public async Task A_reload_waits_until_no_cell_is_edited()
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var ended = js.SetupVoid("editEnded", _ => true);
        var (grid, tab, _, view) = await OpenAsync();

        var reload = view.InvokeAsync(grid.ReloadAsync);
        Assert.False(reload.IsCompleted);
        Assert.Empty(js.Invocations["reload"]);
        using (App.Editing.TryBegin(tab.WorkspaceId, WorkKind.Write).Run!)
        {
            await Wait.UntilAsync(() => js.Invocations["setEditable"].Count == 1, "the grid closed for the write");
            Assert.Equal([false, true], js.Invocations["setEditable"][0].Arguments.Skip(1)); // the open editor stays
        }

        ended.SetVoidResult();
        await reload.WaitAsync(Wait.Limit, Ct);
        Assert.Single(js.Invocations["reload"]);
    }

    /// <summary>
    /// A change made while the reload waits, or its rows are on their way, was kept on the row of before the commit: another column
    /// stayed as it was then, and the value of before typed again counted as no change (second pass of the review, A). It is pending at
    /// once – also if the read fails – and laid over the row read anew.
    /// </summary>
    [Theory]
    [InlineData("Ulm", "Ulm", 1)]
    [InlineData("Bonn", "Bonn", 1)] // what stood there before the commit
    [InlineData("Köln", "Köln", 0)] // as committed
    public async Task A_value_typed_on_rows_being_reloaded_is_laid_over_the_row_read_anew(string typed, string place, int pending)
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var ended = js.SetupVoid("editEnded", _ => true);
        Core.Schema.ColumnInfo Text(string column, int position) => new(column, "VARCHAR2", 50, true, null, null, true, false, null, position);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], Text("NAME", 2), Text("ORT", 3), Text("LAND", 4)] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Row(params object?[] values) => new(
            [new RowData(new RowKey.PrimaryKey([1m]), values), new RowData(new RowKey.PrimaryKey([2m]), [2m, .. values.Skip(1)])], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Row(1m, "alt", "Bonn", "DE"), _ => throw new Core.Connections.DatabaseException("slow", "ORA-01013"), _ => Row(1m, "neu", "Köln", "DE"));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));

        var reload = view.InvokeAsync(grid.ReloadAsync);
        var again = view.InvokeAsync(grid.ReloadAsync);
        await view.InvokeAsync(() => grid.OnCellEdit(0, null, "c2", typed));
        ended.SetVoidResult();
        await Task.WhenAll(reload, again).WaitAsync(Wait.Limit, Ct);
        Assert.Single(js.Invocations["reload"]);
        Assert.True((await view.InvokeAsync(() => grid.GetRows(0, 500, []))).Failed);
        Assert.Equal(1, tab.Changes!.PendingCount); // counts before leaving, whatever the read does
        await view.InvokeAsync(() => grid.OnFillValue("c3", "AT", null, [0, 1])); // still the rows of before
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));

        var change = tab.Changes.Find(new RowKey.PrimaryKey([1m]))!;
        Assert.Equal(("neu", place, "AT"), (change.ValueOf(1), change.ValueOf(2), change.ValueOf(3)));
        Assert.Equal(pending + 1, change.PendingColumns.Count);
        Assert.Equal("neu", tab.Changes.Find(new RowKey.PrimaryKey([2m]))!.ValueOf(1)); // changed only after the read had failed
    }

    /// <summary>The blocks are read one after the other: the rows of one still to come are those of before the commit.</summary>
    [Fact]
    public async Task A_row_is_outdated_until_its_own_block_was_read_again()
    {
        var (grid, _, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Page(0, 500, false), Page(500, 20, true), Page(0, 500, false), Page(500, 20, true));
        var (first, second) = ((RowKey)new RowKey.PrimaryKey([0m]), (RowKey)new RowKey.PrimaryKey([510m]));
        (bool, bool) Outdated() => (((IEditableGrid)grid).IsOutdated(first), ((IEditableGrid)grid).IsOutdated(second));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        Assert.Equal((false, false), Outdated());

        await view.InvokeAsync(grid.ReloadAsync);
        Assert.Equal((true, true), Outdated());
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        Assert.Equal((false, true), Outdated());
        await view.InvokeAsync(() => grid.GetRows(500, 1000, []));
        Assert.Equal((false, false), Outdated());
    }

    /// <summary>The tab may have another grid by then: the one that went must not touch what it shows.</summary>
    [Fact]
    public async Task A_reload_that_waited_does_nothing_once_the_grid_is_gone()
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var ended = js.SetupVoid("editEnded", _ => true);
        var (grid, tab, _, view) = await OpenAsync();
        await Wait.UntilAsync(() => js.Invocations["create"].Count == 1, "the grid created");
        var reload = view.InvokeAsync(grid.ReloadAsync);
        await view.InvokeAsync(async () => await ((IAsyncDisposable)grid).DisposeAsync());
        var version = ((IWatchedGrid)grid).QueryVersion;

        ended.SetVoidResult();
        await reload.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(version, ((IWatchedGrid)grid).QueryVersion);
    }

    /// <summary>
    /// A reload reads in a new snapshot whichever block comes first, the others stay in it; rows that are gone leave the held ones, and
    /// rows read beside them come in the same order from the same snapshot (C1).
    /// </summary>
    [Fact]
    public async Task A_reload_starts_one_snapshot_and_drops_the_rows_behind_the_new_end()
    {
        var (grid, tab, data, view) = await OpenAsync();
        tab.Sorts = [new SortSpec("ID", true)];
        GridSort[] order = [new("c0", "desc")];
        var pages = new List<(PageSpec Page, IReadOnlyList<SortSpec> Sorts)>();
        RowPage[] answers = [Page(0, 500, false), Page(500, 500, false), Page(1000, 20, true), Page(500, 100, true), Page(0, 500, false), Page(600, 10, false)];
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(call =>
        {
            pages.Add((call.Arg<PageSpec>(), call.Arg<IReadOnlyList<SortSpec>>()));
            return Task.FromResult(answers[pages.Count - 1]);
        });
        foreach (var start in new[] { 0, 500, 1000 })
        {
            await view.InvokeAsync(() => grid.GetRows(start, start + 500, order));
        }

        await view.InvokeAsync(() => grid.ReloadAsync());
        Assert.Equal(600, (await view.InvokeAsync(() => grid.GetRows(500, 1000, order))).LastRow);
        await view.InvokeAsync(() => grid.GetRows(0, 500, order));
        Assert.Null(grid.RowAt(1005)); // deleted meanwhile
        await view.InvokeAsync(() => ((IEditableGrid)grid).RangeRowsAsync(590, 610, _ => { }, all: false));

        Assert.Equal([null, null, null, true, false], pages.Take(5).Select(p => p.Page.NewSnapshot));
        Assert.All(pages, p => Assert.Equal([new SortSpec("ID", true)], p.Sorts));
        Assert.Equal(6, pages.Count);
    }

    /// <summary>
    /// Another filter while rows of a marked range are read (review WP-106): the grid asks for the new query's rows only later,
    /// the range is refused from the moment the filter is applied – also for the part still to read.
    /// </summary>
    [Fact]
    public async Task Marked_rows_are_not_read_on_under_another_filter()
    {
        var (grid, _, data, view) = await OpenAsync();
        var gap = new TaskCompletionSource<RowPage>();
        var asked = new TaskCompletionSource();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            _ => Task.FromResult(Page(0, 500, false)), _ => { asked.SetResult(); return gap.Task; });
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        string? refused = null;
        var reading = view.InvokeAsync(() => ((IEditableGrid)grid).RangeRowsAsync(490, 510, why => refused = why, all: false));
        await asked.Task.WaitAsync(Ct);

        await view.InvokeAsync(() => grid.RefreshAsync());
        gap.SetResult(Page(499, 12, false)); // joins row 499 all the same

        Assert.Null(await reading.WaitAsync(Ct));
        Assert.Equal(Resources.GridText.Marks_Shifted, refused);
    }

    /// <summary>A written row takes what the database holds (review 3.75.0 write path, A1): the grid hands its blocks to the tracker.</summary>
    [Fact]
    public async Task A_written_row_shows_what_the_reload_found()
    {
        App.KundenDetails = App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 20, true, null, null, true, false, null, 2)],
        };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Named(string name) => new([new RowData(new RowKey.PrimaryKey([1m]), [1m, name])], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Named("alt"), Named("NEU"));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var tracker = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        tracker.SetValue(grid.RowAt(0)!.Loaded!, 1, "neu");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        await view.InvokeAsync(() => grid.ReloadAsync());
        var page = await view.InvokeAsync(() => grid.GetRows(0, 500, []));

        Assert.Equal("NEU", page.Rows[0]["c1"]); // a trigger wrote it in capitals
    }

    /// <summary>A click on a header: the old order's block no longer holds the session, the new one would wait behind it (C1).</summary>
    [Fact]
    public async Task A_sort_click_lets_go_of_the_block_of_the_old_order()
    {
        var (grid, _, data, view) = await OpenAsync();
        var asked = new TaskCompletionSource<CancellationToken>();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(call =>
        {
            asked.SetResult(call.Arg<CancellationToken>());
            return new TaskCompletionSource<RowPage>().Task;
        });
        var old = view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var token = await asked.Task.WaitAsync(Ct);

        await view.InvokeAsync(() => grid.OnSortChanged([new GridSort("c0", "desc")]));

        Assert.True((await old.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Failed);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_block_before_the_first_row_is_answered_without_a_query()
    {
        var (grid, _, data, view) = await OpenAsync();
        Assert.Equal(GridPage.BeforeFirstRow, await view.InvokeAsync(() => grid.GetRows(-500, 0, [])));
        await data.DidNotReceiveWithAnyArgs().ReadPageAsync(default!, default!, default!, default!, Ct);
    }

    [Fact]
    public async Task A_cancel_the_user_did_not_ask_for_says_so()
    {
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromException<RowPage>(new OperationCanceledException()));
        Assert.True((await view.InvokeAsync(() => grid.GetRows(0, 500, []))).Failed);
        Assert.False(string.IsNullOrEmpty(tab.Error));
    }

    private static object Loads(FerretGrid grid) =>
        ((GridBridge)typeof(FerretGrid).BaseType!.GetProperty("Bridge", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(grid)!).Loads;

    protected override async ValueTask DisposeAsyncCore()
    {
        try { await base.DisposeAsyncCore(); }
        finally { _folder.Dispose(); }
    }
}
