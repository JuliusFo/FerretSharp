using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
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

    private async Task<(FerretGrid Grid, TableTab Tab, IDataAccess Data, IRenderedComponent<FerretGrid> View)> OpenAsync(Core.Connections.ConnectionKind? kind = null)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test", kind));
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

    /// <summary>Whole columns with too many cells, the rows counted: nothing is read, and the notice's link saves all rows as the menu does.</summary>
    [Fact]
    public async Task Too_many_cells_of_whole_columns_are_offered_as_a_file()
    {
        var files = App.Services.GetRequiredService<IFileSaveService>();
        files.AskPathAsync(default!, default!).ReturnsForAnyArgs(call => _folder.Combine("export", call.ArgAt<string>(0)));
        Directory.CreateDirectory(_folder.Combine("export"));
        var (grid, tab, data, view) = await OpenAsync();
        tab.Loaded.Counted(ColumnValues.MaxValues + 1);
        data.ReadAllAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(call =>
            call.Arg<RowBlockHandler>()(Page(1, 2, true).Rows, data, Ct));

        await view.InvokeAsync(() => grid.OnCopyCells(new GridMarks(-1, -1, ["c0"], true), false));

        await data.DidNotReceiveWithAnyArgs().ReadColumnAllAsync(default!, default!, default!, default!, default, default!, Ct);
        var notice = App.Shell.Notice!;
        Assert.Equal([GridText.GridMenu_SaveCsv, GridText.GridMenu_SaveXlsx], notice.Links.Select(l => l.Label));
        Assert.StartsWith("KUNDEN: ", notice.Text, StringComparison.Ordinal);
        Assert.All(notice.Links, l => Assert.True(l.IsAvailable!()));

        var toast = Render<UI.Components.Shell.NoticeToast>(p => p.AddCascadingValue(App.Shell).Add(t => t.Notice, notice));
        await toast.InvokeAsync(() => toast.FindAll(".toast-links button")[0].ClickAsync());

        Assert.Equal("ID\r\n1\r\n2\r\n", await File.ReadAllTextAsync(_folder.Combine("export", "KUNDEN.csv"), Ct));
    }

    /// <summary>
    /// Code review of small-index-hints-and-copy-limit, 2: after disconnecting and connecting again the workspace has the same id,
    /// but the link read on the sessions of the connection that was gone – "cancelled", after the user had chosen a file.
    /// </summary>
    [Fact]
    public async Task The_export_of_a_notice_ends_with_its_connection_also_when_it_is_opened_again()
    {
        var (grid, tab, _, view) = await OpenAsync();
        tab.Loaded.Counted(ColumnValues.MaxValues + 1);
        await view.InvokeAsync(() => grid.OnCopyCells(new GridMarks(-1, -1, ["c0"], true), false));
        var link = App.Shell.Notice!.Links[0];
        Assert.True(link.IsAvailable!());
        var scope = App.Hub.Open.Single();
        var profile = scope.Profile!;

        await App.Hub.CloseAsync(scope);
        Assert.False(link.IsAvailable());
        await App.OpenAsync(profile);

        Assert.NotNull(App.Shell.FindWorkspace(tab.WorkspaceId));
        Assert.False(link.IsAvailable());
    }

    /// <summary>Second pass of that review, 8: with only the workspace closed the link asked for a file and then said "cancelled".</summary>
    [Fact]
    public async Task The_export_of_a_notice_ends_with_its_workspace()
    {
        var (grid, tab, _, view) = await OpenAsync();
        tab.Loaded.Counted(ColumnValues.MaxValues + 1);
        await view.InvokeAsync(() => grid.OnCopyCells(new GridMarks(-1, -1, ["c0"], true), false));
        var link = App.Shell.Notice!.Links[0];
        var scope = App.Hub.Open.Single();
        await scope.Workspaces.CreateAsync("Zweiter");
        Assert.True(link.IsAvailable!());

        await scope.Workspaces.CloseAsync(tab.WorkspaceId);

        Assert.NotNull(scope.Workspaces.Find(tab.WorkspaceId));
        Assert.False(link.IsAvailable());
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
    /// Deep review 3.84.0 write path, A2: an editor opened while the rows were read again gave its value to the row that stood at the index
    /// by then. grid.js says which rows it has; with others .NET refuses and says so.
    /// </summary>
    [Fact]
    public async Task A_row_named_by_its_index_of_before_the_rows_moved_is_refused()
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        var details = App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(params int[] ids) => new([.. ids.Select(i => new RowData(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i, $"n{i}"]))], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Rows(1, 2, 3), Rows(1, 3));
        var tracker = tab.TrackerFor(details, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        var before = await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        await view.InvokeAsync(grid.ReloadAsync);
        var after = await view.InvokeAsync(() => grid.GetRows(0, 500, [])); // 2 deleted: 3 stands at its index

        Assert.True((await view.InvokeAsync(() => grid.OnCellEdit(1, null, before.Moves, "c1", "falsch", null))).Dropped);
        Assert.NotNull(await view.InvokeAsync(() => grid.ValidateEdit(1, null, before.Moves, "c1", "falsch")));
        Assert.Null(await view.InvokeAsync(() => grid.GetEditText(1, null, before.Moves, "c1")));
        await view.InvokeAsync(() => grid.OnDeleteKey([1], null, before.Moves));
        await view.InvokeAsync(() => grid.OnPaste(1, null, before.Moves, "c1", "falsch", null, []));
        await view.InvokeAsync(() => grid.OnFillValue(0, before.Moves, "c1", "falsch", null, [0, 1]));
        await view.InvokeAsync(() => grid.OnClearMarks(new GridMarks(0, 1, ["c1"], false), before.Moves));
        await view.InvokeAsync(() => grid.OnFillDown(new GridMarks(0, 1, ["c1"], false), before.Moves));
        GridContextMenuRequest? menu = null;
        view.Render(p => p.Add(g => g.OnContextMenu, request => menu = request));
        await view.InvokeAsync(() => grid.OnCellContextMenu(1, before.Moves, "c1", [1], null, 0, 0, 100, 100));
        Assert.Null(menu);

        Assert.Equal(0, tracker.PendingCount);
        Assert.Equal(GridText.Grid_EditRowMoved, App.Shell.Notice?.Text);

        Assert.Null((await view.InvokeAsync(() => grid.OnCellEdit(1, null, after.Moves, "c1", "richtig", null))).Error);
        Assert.Equal(new RowKey.PrimaryKey([3m]), Assert.Single(tracker.PendingOperations()).Key);
    }

    /// <summary>
    /// A24: the row of the form was gone after a reload, and with it what was typed in it – the next write went on without it, unsaid.
    /// </summary>
    [Fact]
    public async Task A_value_typed_in_the_form_of_a_row_that_is_gone_is_said_to_be_lost()
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(params int[] ids) => new([.. ids.Select(i => new RowData(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i, $"n{i}"]))], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Rows(1, 2), Rows(2));
        tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId));
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var form = Form(grid, tab);
        await form.InvokeAsync(() => NameField(form).InputAsync("getippt"));

        await view.InvokeAsync(grid.ReloadAsync);
        await view.InvokeAsync(() => grid.GetRows(0, 500, [])); // 1 is gone
        await form.WaitForAssertionAsync(() => Assert.Equal(TextFormat.Format(GridText.Form_DraftLost, "NAME"), App.Shell.Notice?.Text));
    }

    /// <summary>
    /// Deep review 3.84.0 write path, C: Ctrl+S takes what is typed in the form along, and an invalid value stops it – every other test hung in
    /// a question of its own.
    /// </summary>
    [Theory]
    [InlineData("getippt", true)]
    [InlineData("viel zu lang", false)]
    public async Task A_write_takes_the_values_typed_in_the_form_or_says_why_not(string text, bool valid)
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 8, true, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(new RowPage([new RowData(new RowKey.PrimaryKey([1m]), [1m, "n1"])], true, TimeSpan.Zero));
        var tracker = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var form = Form(grid, tab);
        await form.InvokeAsync(() => NameField(form).InputAsync(text));

        var refused = await form.InvokeAsync(() => App.Shell.PrepareWrite(tab.WorkspaceId));

        Assert.Equal(valid, refused is null);
        Assert.Equal(valid ? ["getippt"] : [], tracker.PendingOperations().Select(o => o.Values[1]));
    }

    private IRenderedComponent<RowFormPanel> Form(FerretGrid grid, TableTab tab)
    {
        var scope = App.Window.Shown;
        return Render<RowFormPanel>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(f => f.Tab, tab).Add(f => f.Details, App.KundenDetails).Add(f => f.Grid, grid));
    }

    private static AngleSharp.Dom.IElement NameField(IRenderedComponent<RowFormPanel> form) =>
        form.Find("#" + form.FindComponents<FormFieldView>().Single(f => f.Instance.Field.Info.Name == "NAME").Instance.Id + " input");

    /// <summary>
    /// Second code review R24: a cell read again with a colleague's value while the user typed over the old one – taken, the text replaced that
    /// value without a conflict.
    /// </summary>
    [Fact]
    public async Task What_was_typed_in_a_cell_over_a_value_that_changed_meanwhile_is_not_taken()
    {
        var (grid, view, tracker, _, page) = await ReadAgainWhileTypingAsync(form: false);

        Assert.True((await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "getippt", "Meier"))).Dropped);
        Assert.Equal(GridText.Grid_EditValueChanged, App.Shell.Notice?.Text);
        Assert.Equal(0, tracker.PendingCount);

        Assert.Null((await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "noch einmal", "Lang"))).Error);
        Assert.Equal("Lang", Assert.Single(tracker.PendingOperations()).Expected[1]);
    }

    /// <summary>
    /// The form likewise, but the text stays (decision of the user, 2026-12-25): the field shows the new value below it, nothing is written
    /// until one of the two is chosen – not by leaving the field or trying again.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_text_in_the_form_over_a_value_that_changed_meanwhile_stays_until_the_user_chooses(bool keep)
    {
        var (_, _, tracker, form, _) = await ReadAgainWhileTypingAsync(form: true);
        await form.WaitForAssertionAsync(() => Assert.Contains("Lang", form.Find(".ff-changed").TextContent));

        for (var i = 0; i < 2; i++)
        {
            await form.InvokeAsync(() => NameField(form).BlurAsync(new()));
            Assert.Contains(GridText.Form_ChangedMeanwhile, await form.InvokeAsync(() => App.Shell.PrepareWrite(App.Shell.ActiveWorkspace!.WorkspaceId)));
        }

        Assert.Equal(("getippt", 0), (NameField(form).GetAttribute("value"), tracker.PendingCount));

        await form.FindAll(".ff-changed-choice button")[keep ? 0 : 1].ClickAsync(new());

        Assert.Empty(form.FindAll(".ff-changed"));
        Assert.Null(await form.InvokeAsync(() => App.Shell.PrepareWrite(App.Shell.ActiveWorkspace!.WorkspaceId)));
        Assert.Equal(keep ? "getippt" : "Lang", NameField(form).GetAttribute("value"));
        Assert.Equal(keep ? [("getippt", "Lang")] : [], tracker.PendingOperations().Select(o => ((string)o.Values[1]!, (string)o.Expected[1]!)));
    }

    /// <summary>Another row chosen before the user chose: the text goes with the row, and is said.</summary>
    [Fact]
    public async Task A_text_not_taken_is_named_when_the_form_shows_another_row()
    {
        var (_, _, tracker, form, _) = await ReadAgainWhileTypingAsync(form: true);

        await form.InvokeAsync(form.Instance.TakeTypedValues);

        Assert.Equal(TextFormat.Format(GridText.Form_TypedValueDropped, "NAME", GridText.Form_ChangedMeanwhile), App.Shell.Notice?.Text);
        Assert.Equal(0, tracker.PendingCount);
    }

    /// <summary>NAME holds "Meier", the user types "getippt" (in the form), and a reload brings "Lang".</summary>
    private async Task<(FerretGrid Grid, IRenderedComponent<FerretGrid> View, ChangeTracker Tracker, IRenderedComponent<RowFormPanel> Form, GridPage Page)>
        ReadAgainWhileTypingAsync(bool form)
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(string n) => new([new RowData(new RowKey.PrimaryKey([1m]), [1m, n])], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Rows("Meier"), Rows("Lang"));
        var tracker = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var panel = Form(grid, tab);
        if (form)
        {
            await panel.InvokeAsync(() => NameField(panel).InputAsync("getippt"));
        }

        await view.InvokeAsync(grid.ReloadAsync);
        return (grid, view, tracker, panel, await view.InvokeAsync(() => grid.GetRows(0, 500, [])));
    }

    /// <summary>Third code review R24, P1: one's own value, just written or committed, is not somebody else's – typing on before the rows are read again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Typing_on_over_a_value_just_written_is_taken(bool number)
    {
        var name = number ? new Core.Schema.ColumnInfo("NAME", "NUMBER", null, false, 6, 2, true, false, null, 2)
            : new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(object n) => new([new RowData(new RowKey.PrimaryKey([1m]), [1m, n])], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Rows(number ? 9m : "Meier"), Rows(number ? 1.5m : "Lang"));
        var tracker = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var form = Form(grid, tab);
        await form.InvokeAsync(() => NameField(form).InputAsync(number ? "1,50" : "Lang"));
        var workspace = App.Shell.FindWorkspace(tab.WorkspaceId)!;
        Assert.True(await form.InvokeAsync(() => number ? App.Editing.FlushAsync(workspace) : App.Editing.CommitAsync(workspace)));

        await form.InvokeAsync(() => NameField(form).InputAsync(number ? "2" : "Langer"));
        await view.InvokeAsync(grid.ReloadAsync);
        await view.InvokeAsync(() => grid.GetRows(0, 500, []));

        Assert.Null(await form.InvokeAsync(() => App.Shell.PrepareWrite(tab.WorkspaceId)));
        Assert.Equal(1, tracker.PendingCount);
    }

    /// <summary>
    /// Code review fix-write-path-leftovers, 1: the C# model is matched again right after the schema was read. A column that lost its
    /// property relabelled the columns, which ended the cell being edited although its tab waited for it.
    /// </summary>
    [Fact]
    public async Task The_columns_are_not_relabelled_while_the_tab_waits_for_a_value_being_typed()
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var scope = await App.OpenWithProjectAsync(new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
        [
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
                [new("Id", "int", false, false, "ID", null, null, null, false, null), new("Name", "string", true, false, "NAME", null, null, null, false, null)], ["Id"], [], "Kunden"),
        ]));
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        tab.Details = App.KundenDetails;
        var other = new TableTab(tab.WorkspaceId, TestApp.Kunden); // does not wait: what it does says that the change arrived
        IRenderedComponent<FerretGrid> Grid(TableTab of) => Render<FerretGrid>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(g => g.Tab, of).Add(g => g.Details, App.KundenDetails));
        var view = Grid(tab);
        Grid(other);
        await Wait.UntilAsync(() => js.Invocations["create"].Count == 2 && tab.Changes is not null, "the grids created");
        var elements = js.Invocations["create"].Select(c => c.Arguments[0]).ToList();
        List<JSRuntimeInvocation> Relabelled(int grid) => [.. js.Invocations["updateColumns"].Where(c => Equals(c.Arguments[0], elements[grid]))];
        var typing = true;
        App.Shell.TypedValuesOf += typed => typing && typed == tab;

        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0]] };
        await view.InvokeAsync(() => App.Lifecycle.RefreshSchemaAsync(scope));
        Assert.True(tab.StructureHeld);
        await Wait.UntilAsync(() => Relabelled(1).Count > 0, "the other grid relabelled");
        Assert.DoesNotContain(Relabelled(0), EndsTheEditor);
        var reloads = js.Invocations["reload"].Count(c => Equals(c.Arguments[0], elements[0]));

        tab.Changes!.AddRow(); // the value became a pending change: the tab stays, and its columns read as they do now
        typing = false;
        await Wait.UntilAsync(
            () =>
            {
                App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                return Relabelled(0).Count == 1;
            },
            "the columns relabelled");
        await view.InvokeAsync(() => { });
        Assert.Equal(true, Relabelled(0)[0].Arguments[3]); // an editor opened since stays
        Assert.Equal(reloads, js.Invocations["reload"].Count(c => Equals(c.Arguments[0], elements[0]))); // the old columns are not read again
        Assert.Equal((0, true), (tab.StructureVersion, tab.StructureStale));
    }

    /// <summary>
    /// Code review fix-write-path-leftovers: a C# model that arrives while a cell is edited relabelled the columns, which ended the editor
    /// without a word. The grid waits for it and then takes the columns as they are.
    /// </summary>
    [Fact]
    public async Task The_columns_are_not_relabelled_under_an_open_cell_editor()
    {
        App.KundenDetails = App.KundenDetails with
        {
            Columns = [App.KundenDetails.Columns[0], new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2)],
        };
        var scope = await App.OpenWithProjectAsync(new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
        [
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
                [new("Id", "int", false, false, "ID", null, null, null, false, null), new("Name", "string", true, false, "NAME", null, null, null, false, null)], ["Id"], [], "Kunden"),
        ]));
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var editing = js.Setup<bool>("isEditing", _ => true);
        editing.SetResult(true);
        var workspace = App.Shell.OpenTable(TestApp.Kunden)!.WorkspaceId;
        var tab = new TableTab(workspace, TestApp.Kunden) { Details = App.KundenDetails }; // in no bar: the schema does not rebuild it
        var view = Render<FerretGrid>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(g => g.Tab, tab).Add(g => g.Details, App.KundenDetails));
        await Wait.UntilAsync(() => js.Invocations["create"].Count == 1 && tab.Changes is not null, "the grid created");

        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0]] }; // NAME loses its property
        await view.InvokeAsync(() => App.Lifecycle.RefreshSchemaAsync(scope));
        await Wait.UntilAsync(() => js.Invocations["isEditing"].Count > 0, "the grid asked");
        Assert.DoesNotContain(js.Invocations["updateColumns"], EndsTheEditor);

        editing.SetResult(false);
        await Wait.UntilAsync(
            () =>
            {
                App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                return js.Invocations["updateColumns"].Count > 0;
            },
            "the columns relabelled");
    }

    /// <summary>A relabel with "keep editing" may come at any moment, with the names beside foreign keys: grid.js leaves the open editor alone.</summary>
    private static bool EndsTheEditor(JSRuntimeInvocation updateColumns) => updateColumns.Arguments.Count < 4 || updateColumns.Arguments[3] is not true;

    /// <summary>
    /// R26: right after a changed key was written, and until the rows are read again, the grid holds the row under the key of before. A value
    /// typed then became a change of a row nobody has – gone from the grid, "row deleted" at the next write.
    /// </summary>
    [Fact]
    public async Task A_row_whose_key_was_just_written_takes_no_value_until_it_is_read_again()
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        RowPage Rows(params decimal[] ids) => new([.. ids.Select(i => new RowData(new RowKey.PrimaryKey([i]), [i, "n"]))], true, TimeSpan.Zero);
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(Rows(5, 6), Rows(7, 6));
        var changes = tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        var page = await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        changes.SetValue(new RowData(new RowKey.PrimaryKey([5m]), [5m, "n"]), 0, "7");
        changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey> { [changes.Find(new RowKey.PrimaryKey([5m]))!.Id] = new RowKey.PrimaryKey([7m]) });

        Assert.NotNull((await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "neu", null))).Error);
        Assert.Null((await view.InvokeAsync(() => grid.OnCellEdit(1, null, page.Moves, "c1", "neu", null))).Error); // the other row stands
        Assert.Equal([new RowKey.PrimaryKey([6m])], changes.PendingOperations().Select(o => o.Key));

        await view.InvokeAsync(grid.ReloadAsync);
        page = await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        Assert.Null((await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "neu", null))).Error);
        Assert.Contains(new RowKey.PrimaryKey([7m]), changes.PendingOperations().Select(o => o.Key));
    }

    /// <summary>
    /// R26: a long statement ends while a cell of the workspace is edited – reading the rows again ended the editor without a word. They are
    /// read once it is closed, once however many statements ended.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a column was dropped while it waited: reading the old ones only failed (code review R26, 3)
    public async Task The_rows_are_read_again_after_a_statement_once_no_cell_is_edited(bool columnDropped)
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        var editing = js.Setup<bool>("isEditing", _ => true);
        editing.SetResult(true);
        var (grid, tab, _, view) = await OpenAsync();

        await view.InvokeAsync(grid.ReloadAfterTypingAsync);
        await view.InvokeAsync(grid.ReloadAfterTypingAsync);
        Assert.Empty(js.Invocations["reload"]);

        if (columnDropped)
        {
            (tab.StructureStale, tab.LacksColumns) = (true, true);
        }

        var drawn = js.Invocations["setNewRows"].Count;
        editing.SetResult(false);
        if (columnDropped)
        {
            await Wait.UntilAsync(
                () =>
                {
                    App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                    return js.Invocations["setNewRows"].Count > drawn; // drawn, not read: a new row discarded meanwhile goes
                },
                "the rows drawn again");
            Assert.Empty(js.Invocations["reload"]);
            return;
        }

        await Wait.UntilAsync(
            () =>
            {
                App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                return js.Invocations["reload"].Count > 0;
            },
            "the rows read again");
        await view.InvokeAsync(() => { });
        Assert.Single(js.Invocations["reload"]);
    }

    /// <summary>C: a locked workspace edits nothing in the grid either, not only in the database.</summary>
    [Fact]
    public async Task The_grid_of_a_locked_workspace_is_not_editable()
    {
        var (grid, tab, _, _) = await OpenAsync(Core.Connections.ConnectionKind.Prod);
        Assert.False(grid.CanEdit);

        await App.Lifecycle.UnlockAsync(tab.WorkspaceId);
        Assert.True(grid.CanEdit);

        await App.Window.Shown.Workspaces.LockAsync(tab.WorkspaceId, Ct);
        Assert.False(grid.CanEdit);
    }

    /// <summary>A3: a text box of the page gives line breaks back as LF; the value keeps its own, and an unchanged one is no change.</summary>
    [Fact]
    public async Task A_text_typed_over_keeps_the_line_breaks_of_the_value()
    {
        var name = new Core.Schema.ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        var details = App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name] };
        var (grid, tab, data, view) = await OpenAsync();
        data.ReadPageAsync(default!, default!, default!, default!, Ct).ReturnsForAnyArgs(
            new RowPage([new RowData(new RowKey.PrimaryKey([1m]), [1m, "Straße 1\r\nHinterhaus"])], true, TimeSpan.Zero));
        var page = await view.InvokeAsync(() => grid.GetRows(0, 500, []));
        var tracker = tab.TrackerFor(details, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!;
        Assert.Equal(["c1"], Assert.IsType<List<string>>(page.Rows[0]["__ml"])); // a box of several lines, or the breaks are gone

        await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "Straße 1\nHinterhaus", null));
        Assert.Null(grid.EditFromForm(new GridCell(0, null, 1), 1, "Straße 1\nHinterhaus"));
        Assert.Equal(0, tracker.PendingCount);

        await view.InvokeAsync(() => grid.OnCellEdit(0, null, page.Moves, "c1", "Straße 2\nHinterhaus", null));
        Assert.Equal("Straße 2\r\nHinterhaus", Assert.Single(tracker.PendingOperations()).Values[1]);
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
