using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>
/// The result of a query (SQL editor, LINQ console): the footer reads the grid's own status (review 3.76.0 structure, A16,
/// B15), and a later block the grid reads stops when the result closes (B2).
/// </summary>
public sealed class ResultPaneTests : ComponentTest
{
    private static readonly SqlColumn Id = new("ID", new ColumnInfo("ID", "NUMBER", null, false, null, null, false, false, null, 1));
    private static readonly QuerySpec Query = new("select ID from KUNDEN", []);

    private readonly TestFolder _folder = new();

    public ResultPaneTests()
    {
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    /// <summary>Rows <paramref name="skip"/> … of a query with 1,010 numbers, up or (sorted by the header) down.</summary>
    private static SqlPage Numbers(QuerySpec query, int skip, int take, int all = 1010)
    {
        var down = query.Sql.Contains("DESC", StringComparison.OrdinalIgnoreCase);
        var rows = Enumerable.Range(skip, Math.Max(0, Math.Min(take, all - skip))).Select(i => (IReadOnlyList<object?>)[(decimal)(down ? all - i : i + 1)]).ToList();
        return new SqlPage([Id], rows, skip + take >= all, TimeSpan.FromMilliseconds(5));
    }

    private static readonly GridSort[] Down = [new("c0", "desc")];

    private static IEnumerable<decimal> Values(HeldRows? held) => held!.Rows.Select(r => (decimal)r.Values[0]!);

    /// <summary>
    /// Deep review 3.83.0 SQL run, A1: the rest of the sorted query was put behind the first page of the unsorted one – rows twice,
    /// others missing, and said to be all.
    /// </summary>
    [Theory]
    [InlineData("still loading")]
    [InlineData("failed")]
    [InlineData("loaded")]
    [InlineData("not sorted")]
    public async Task Loading_all_rows_keeps_one_order(string sortedBlock)
    {
        var release = new TaskCompletionSource();
        var reads = 0;
        App.ReadSqlPage = async (query, skip, take, ct) =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                await (sortedBlock switch
                {
                    "still loading" => release.Task,
                    "failed" => Task.FromException(new DatabaseException("cancelled", "ORA-01013")),
                    _ => Task.CompletedTask,
                });
            }

            return Numbers(query, skip, take);
        };
        var pane = await RenderAsync(FirstPage(last: false));
        var grid = pane.Instance.Grid!;
        await pane.InvokeAsync(() => grid.GetRows(0, SqlResultGrid.PageSize, []));
        var block = sortedBlock == "not sorted" ? Task.CompletedTask : pane.InvokeAsync(() => grid.GetRows(0, SqlResultGrid.PageSize, Down));
        await Wait.UntilAsync(() => block.IsCompleted || reads == 1, "the sorted block is asked for");

        var held = await pane.InvokeAsync(() => grid.LoadAllAsync(10_000, Ct));
        release.TrySetResult();
        await block.WaitAsync(Wait.Limit, Ct);

        var all = Enumerable.Range(1, 1010).Select(i => (decimal)i);
        Assert.True(held!.Complete);
        Assert.Equal(sortedBlock == "not sorted" ? all : all.Reverse(), Values(held));
    }

    /// <summary>
    /// Later pages come from the query as it is sorted, from where they start; the end stays known when an earlier block is read again
    /// (A24), and one of other columns is refused (A8: the values stood under the headers of columns dropped meanwhile).
    /// </summary>
    [Fact]
    public async Task Later_pages_are_of_the_sorted_query_and_of_the_same_columns()
    {
        App.ReadSqlPage = (query, skip, take, _) => Task.FromResult(Numbers(query, skip, take, all: 21_010));
        var pane = await RenderAsync(FirstPage(last: false));
        var grid = pane.Instance.Grid!;
        async Task<GridPage> BlockAsync(int block) => await pane.InvokeAsync(() => grid.GetRows(block * 500, (block + 1) * 500, Down));

        await BlockAsync(0);
        Assert.Equal(21_010m, grid.RowAt(0)!.Loaded!.Values[0]);
        for (var block = 1; block <= 42; block++) // more than the 40 kept
        {
            await BlockAsync(block);
        }

        Assert.Equal((21_010, true), (grid.RowsLoaded, grid.Status!.AllLoaded));
        Assert.Equal(21_010, (await BlockAsync(0)).LastRow);
        Assert.Equal((21_010, true), (grid.RowsLoaded, grid.Status!.AllLoaded));

        App.ReadSqlPage = (_, _, _, _) => Task.FromResult(new SqlPage([new SqlColumn("OTHER", Id.Column)], [[1m]], true, TimeSpan.Zero));
        Assert.True((await BlockAsync(1)).Failed);
        Assert.Equal(Resources.SqlEditorText.Result_ColumnsChanged, grid.Status!.Error?.Message);
        Assert.Null(await pane.InvokeAsync(() => grid.LoadAllAsync(30_000, Ct)));
    }

    /// <summary>A block of the old order that arrives after a click on the header is no block of the new one.</summary>
    [Fact]
    public async Task A_block_overtaken_by_another_order_is_dropped()
    {
        var release = new TaskCompletionSource();
        App.ReadSqlPage = async (query, skip, take, _) =>
        {
            if (!query.Sql.Contains("DESC", StringComparison.OrdinalIgnoreCase))
            {
                await release.Task; // does not heed the cancel
            }

            return Numbers(query, skip, take);
        };
        var pane = await RenderAsync(FirstPage(last: false));
        var grid = pane.Instance.Grid!;
        await pane.InvokeAsync(() => grid.GetRows(0, 500, []));
        var old = pane.InvokeAsync(() => grid.GetRows(500, 1000, []));

        await pane.InvokeAsync(() => grid.GetRows(0, 500, Down));
        release.SetResult();
        await old.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(500, grid.RowsLoaded);
        Assert.Equal(1010m, grid.RowAt(0)!.Loaded!.Values[0]);
        Assert.Null(grid.RowAt(500));
    }

    /// <summary>A click on a header while rows of marked cells are read (review WP-106): the parts would come from two orders.</summary>
    [Fact]
    public async Task Marked_cells_are_not_read_on_in_another_order()
    {
        var (asked, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        App.ReadSqlPage = async (query, skip, take, _) =>
        {
            if (skip == 499)
            {
                asked.SetResult();
                await release.Task;
            }

            return Numbers(query, skip, take);
        };
        var pane = await RenderAsync(FirstPage(last: false));
        var grid = pane.Instance.Grid!;
        await pane.InvokeAsync(() => grid.GetRows(0, 500, []));
        var copy = pane.InvokeAsync(() => grid.OnCopyCells(new GridMarks(490, 510, ["c0"], false), false));
        await asked.Task.WaitAsync(Wait.Limit, Ct);

        await pane.InvokeAsync(() => grid.GetRows(0, 500, Down));
        release.SetResult();
        await copy.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(Resources.GridText.Marks_Shifted, App.Shell.Notice?.Text);
    }

    /// <summary>Rows held of a result that had more (WP-81): "≥".</summary>
    [Fact]
    public async Task Held_rows_of_a_larger_result_say_so()
    {
        var pane = await RenderAsync(FirstPage(last: true), p => p
            .Add(c => c.Held, new HeldRows([Id], [new RowData(RowKey.None.Instance, [2m]), new RowData(RowKey.None.Instance, [1m])], Complete: false)));

        await pane.InvokeAsync(() => pane.Instance.Grid!.GetRows(0, 500, []));

        await pane.WaitForAssertionAsync(() => Assert.Equal("≥ 2", pane.Find(".tab-footer strong").TextContent));
    }

    /// <summary>A result whose rows are all there offers its export instead of a copy with too many cells.</summary>
    [Fact]
    public async Task Too_many_cells_of_a_whole_column_are_offered_as_a_file()
    {
        var rows = Enumerable.Range(1, ColumnValues.MaxValues + 1).Select(i => new RowData(RowKey.None.Instance, [(decimal)i])).ToList();
        var pane = await RenderAsync(FirstPage(last: true), p => p.Add(c => c.Held, new HeldRows([Id], rows, Complete: true)).Add(c => c.ExportsAllRows, true));

        await pane.InvokeAsync(() => pane.Instance.Grid!.OnCopyCells(new GridMarks(-1, -1, ["c0"], true), false));

        Assert.StartsWith(Resources.SqlEditorText.Result_DefaultExportName + ": ", App.Shell.Notice!.Text, StringComparison.Ordinal);
        Assert.Equal([Resources.GridText.GridMenu_SaveCsv, Resources.GridText.GridMenu_SaveXlsx], App.Shell.Notice.Links.Select(l => l.Label));
    }

    private static SqlPage FirstPage(bool last) => new([Id], [.. Enumerable.Range(1, last ? 3 : 500).Select(i => (IReadOnlyList<object?>)[(decimal)i])], last, TimeSpan.FromMilliseconds(5));

    private async Task<IRenderedComponent<ResultPane>> RenderAsync(SqlPage first, Action<ComponentParameterCollectionBuilder<ResultPane>>? more = null, QuerySpec? query = null)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var workspace = scope.Workspaces.Active!.Id;
        var pane = Render<ResultPane>(p =>
        {
            p.AddCascadingValue(App.Shell)
                .AddCascadingValue(scope.Active)
                .AddCascadingValue(scope.Workspaces)
                .AddCascadingValue(scope.Presentations)
                .Add(c => c.GridKey, 1)
                .Add(c => c.WorkspaceId, workspace)
                .Add(c => c.Query, query ?? Query)
                .Add(c => c.FirstPage, first);
            more?.Invoke(p);
        });
        await pane.WaitForAssertionAsync(() => Assert.NotNull(pane.Instance.Grid?.Status)); // the grid has started: "loading"
        return pane;
    }

    /// <summary>B15: the view reset its copy of the status while the grid stayed – the footer stayed empty, with all rows for good.</summary>
    [Fact]
    public async Task The_footer_shows_the_grids_rows_and_keeps_them_when_the_view_renders_again()
    {
        var pane = await RenderAsync(FirstPage(last: true));
        var grid = pane.Instance.Grid!;

        await pane.InvokeAsync(() => grid.GetRows(0, SqlResultGrid.PageSize, []));
        await pane.WaitForAssertionAsync(() => Assert.Contains("3", pane.Find(".tab-footer strong").TextContent));

        pane.Render(p => p.Add(c => c.LoadingAll, false)); // the view renders again, the grid stays (same key)
        Assert.Same(grid, pane.Instance.Grid);
        Assert.Contains("3", pane.Find(".tab-footer strong").TextContent);
    }

    /// <summary>B2: a later block read with no token – a slow one of a closed tab kept the workspace's session busy.</summary>
    [Fact]
    public async Task A_later_block_still_loading_stops_when_the_result_closes()
    {
        var reading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        App.ReadSql = async (_, ct) =>
        {
            reading.TrySetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("not reached");
        };
        var pane = await RenderAsync(FirstPage(last: false));
        var grid = pane.Instance.Grid!;
        await pane.InvokeAsync(() => grid.GetRows(0, SqlResultGrid.PageSize, []));

        var block = pane.InvokeAsync(() => grid.GetRows(SqlResultGrid.PageSize, 2 * SqlResultGrid.PageSize, []));
        var token = await reading.Task.WaitAsync(Wait.Limit, Ct);
        await DisposeComponentsAsync();

        await Wait.UntilAsync(() => token.IsCancellationRequested, "the block's read cancelled");
        Assert.True((await block.WaitAsync(Wait.Limit, Ct)).Failed);
    }

    /// <summary>
    /// A result row of an audit table leads where its base table does (decision of the user, R30): badge, menu and form each ask
    /// for the relationships themselves, and each took only the table's own.
    /// </summary>
    [Fact]
    public async Task A_row_of_an_audit_table_leads_where_its_base_table_does_in_badge_menu_and_form()
    {
        var js = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        js.Mode = JSRuntimeMode.Loose;
        js.Setup<bool>("create", _ => true).SetResult(true);
        var orders = new TableSummary("APP_USER", "AUFTRAG", TableKind.Table);
        var audit = new TableSummary("APP_USER", "AUDIT_AUFTRAG", TableKind.Table);
        App.Tables = [TestApp.Kunden, orders, audit];
        App.ForeignKeys = [new ForeignKeyInfo("FK_AUFTRAG_KUNDE", orders.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared)];
        var customer = Id.Column with { Name = "KUNDE_ID" };
        App.OtherDetails[audit.Name] = new TableDetails(audit, [customer], [], [], false);
        var page = new SqlPage([new SqlColumn("KUNDE_ID", customer, new SqlColumnOrigin(null, audit.Name, "KUNDE_ID"))], [[7m]], true, TimeSpan.Zero);

        var pane = await RenderAsync(page, query: new QuerySpec("select KUNDE_ID from AUDIT_AUFTRAG", []));
        var grid = pane.Instance.Grid!;
        await Wait.UntilAsync(() => grid.Presentation.Sources.Sources.Count > 0, "the result traced back to its table");
        await pane.InvokeAsync(() => grid.GetRows(0, SqlResultGrid.PageSize, []));

        Assert.True(Assert.Single(grid.Presentation.Columns(ColumnHeaderLines.All)).Fk);
        await pane.InvokeAsync(() => grid.OnCellContextMenu(0, 0, "c0", [0], null, 0, 0, 800, 600));
        await pane.WaitForAssertionAsync(() => Assert.Contains("KUNDEN", pane.Find(".ctx-jump .ctx-table").TextContent));

        var tab = App.Shell.OpenSql()!;
        App.Shell.ShowDock(DockPanel.Form);
        pane.Render(p => p.Add(c => c.FormTab, tab));
        await pane.WaitForAssertionAsync(() => pane.Find(".form-field .fs-badge.fk"));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }
}
