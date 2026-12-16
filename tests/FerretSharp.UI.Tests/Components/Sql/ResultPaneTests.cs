using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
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

    private static SqlPage FirstPage(bool last) => new([Id], [.. Enumerable.Range(1, last ? 3 : 500).Select(i => (IReadOnlyList<object?>)[(decimal)i])], last, TimeSpan.FromMilliseconds(5));

    private async Task<IRenderedComponent<ResultPane>> RenderAsync(SqlPage first, Action<ComponentParameterCollectionBuilder<ResultPane>>? more = null)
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
                .Add(c => c.Query, Query)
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
