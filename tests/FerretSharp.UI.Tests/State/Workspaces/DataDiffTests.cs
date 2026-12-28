using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The data diff of a workspace (WP-44): start point, the tables it compares, the comparison on the read session.</summary>
public sealed class DataDiffTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private WorkspaceLifecycle Lifecycle => _app.Lifecycle;

    private static readonly FilterCondition Open = new("ID", FilterOperator.Gt, ["10"]);

    private static DiffSideRow Row(bool now, decimal id) => new(now, new RowData(new RowKey.PrimaryKey([id]), [id]));

    /// <summary>A KUNDEN tab with a filter, active in the connection's workspace.</summary>
    private TableTab ActiveKunden(ConnectionScope scope)
    {
        var workspace = _app.WorkspaceOf(scope);
        var tab = new TableTab(workspace.WorkspaceId, TestApp.Kunden) { AppliedFilters = [Open] };
        workspace.Add(tab);
        workspace.Activate(tab);
        return tab;
    }

    [Fact]
    public async Task Starting_takes_the_active_table_tab_and_comparing_fills_the_diff_tab_from_the_read_session()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        var read = new List<(IReadOnlyList<FilterCondition> Filters, long Scn)>();
        _app.ReadDiff = (_, filters, scn, _) =>
        {
            read.Add((filters, scn));
            return Task.FromResult(new DiffRead([Row(true, 11), Row(false, 12)], false, new HashSet<int>(), RowKeyKind.PrimaryKey, false));
        };

        await Lifecycle.StartDataDiffAsync(id);

        var state = Lifecycle.DataDiffOf(id)!;
        Assert.Equal(4711, state.Scn);
        Assert.Equal([TestApp.Kunden.Ref], state.Entries.Select(e => e.Table));
        Assert.Equal([Open], state.Entries[0].Filters);

        await Lifecycle.CompareDataDiffAsync(id);

        var tab = Assert.IsType<DataDiffTab>(_app.WorkspaceOf(scope).ActiveTab);
        var diff = tab.ResultOf(TestApp.Kunden.Ref)!.Diff!;
        Assert.Equal([DiffStatus.Added, DiffStatus.Deleted], diff.Rows.Select(r => r.Status));
        var (filters, scn) = Assert.Single(read);
        Assert.Equal([Open], filters);
        Assert.Equal(4711, scn);
        Assert.False(tab.Running);
        Assert.True(scope.Active.Reads.HasSession); // the committed state, never the workspace's session
    }

    [Fact]
    public async Task A_missing_flashback_right_is_explained_and_a_new_start_point_keeps_the_tables_but_not_the_results()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        await Lifecycle.StartDataDiffAsync(id);
        _app.ReadDiff = (_, _, _, _) => Task.FromException<DiffRead>(new DatabaseException("insufficient privileges", "ORA-01031"));

        await Lifecycle.CompareDataDiffAsync(id);

        var tab = Assert.IsType<DataDiffTab>(_app.WorkspaceOf(scope).ActiveTab);
        var result = tab.ResultOf(TestApp.Kunden.Ref)!;
        Assert.Contains("GRANT FLASHBACK", result.Error, StringComparison.Ordinal);
        Assert.NotNull(result.Failure);

        _app.CurrentScn = 4800;
        await Lifecycle.StartDataDiffAsync(id);

        Assert.Equal(4800, Lifecycle.DataDiffOf(id)!.Scn);
        Assert.Single(Lifecycle.DataDiffOf(id)!.Entries);
        Assert.Null(tab.ResultOf(TestApp.Kunden.Ref));

        Lifecycle.DiscardDataDiff(id);
        Assert.Null(Lifecycle.DataDiffOf(id));
    }

    /// <summary>
    /// A tab in SQL mode whose condition was cleared (WP-79) shows every row: the start point and "Compare this tab" take that,
    /// not the filter rows waiting behind the mode (review of WP-79).
    /// </summary>
    [Fact]
    public async Task A_cleared_condition_compares_every_row_not_the_hidden_filter_rows()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        var tab = ActiveKunden(scope);
        tab.StartCondition("ID > 10");
        tab.EditCondition("");
        Assert.True(tab.ApplyCondition());

        await Lifecycle.StartDataDiffAsync(id);
        Assert.Empty(Assert.Single(Lifecycle.DataDiffOf(id)!.Entries).Filters);

        tab.EndCondition(); // the filter bar again: its rows count once more
        await Lifecycle.CompareTabAsync(tab);
        Assert.Equal([Open], Assert.Single(Lifecycle.DataDiffOf(id)!.Entries).Filters);
    }

    [Fact]
    public async Task A_view_cannot_be_compared_and_without_a_start_point_a_tab_is_not_added()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);
        var view = new TableTab(workspace.WorkspaceId, new TableSummary("APP_USER", "V_KUNDEN", TableKind.View));
        var table = ActiveKunden(scope);

        await Lifecycle.CompareTabAsync(view);
        Assert.Equal(ShellText.DataDiff_NoViews, _app.Shell.Notice?.Text);

        await Lifecycle.CompareTabAsync(table);
        Assert.Equal(ShellText.DataDiff_NoStartPoint, _app.Shell.Notice?.Text);
        Assert.Null(Lifecycle.DataDiffOf(workspace.WorkspaceId));
        Assert.DoesNotContain(workspace.Tabs, t => t is DataDiffTab);
    }

    /// <summary>Holds the next read of a diff until <see cref="TaskCompletionSource{TResult}.SetResult"/>; <c>Arrived</c> once it is read.</summary>
    private (TaskCompletionSource<DiffRead> Release, TaskCompletionSource Arrived, List<string> Read) HoldReads()
    {
        var release = new TaskCompletionSource<DiffRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new List<string>();
        _app.ReadDiff = (table, _, _, ct) =>
        {
            lock (read)
            {
                read.Add(table.Table.Name);
            }

            arrived.TrySetResult();
            return release.Task.WaitAsync(ct); // like the session: a cancel ends the query
        };
        return (release, arrived, read);
    }

    private static readonly DiffRead OneNew = new([Row(true, 11)], false, new HashSet<int>(), RowKeyKind.PrimaryKey, false);

    /// <summary>Review of WP-44: a comparison still running for the old start point filled the list of the new one.</summary>
    [Fact]
    public async Task A_new_start_point_drops_what_a_running_comparison_of_the_old_one_finds()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        await Lifecycle.StartDataDiffAsync(id);
        var (release, arrived, _) = HoldReads();
        // The held query itself, not the comparison around it: the session lets the SCN read in once the query ended, while
        // the comparison's rest may still run on a pool thread (flickered on Windows CI, 2026-12-10).
        Task? query = null;
        var held = _app.ReadDiff;
        _app.ReadDiff = (table, filters, scn, ct) => (Task<DiffRead>)(query = held(table, filters, scn, ct));

        var comparing = Lifecycle.CompareDataDiffAsync(id);
        await arrived.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        var tab = _app.WorkspaceOf(scope).Tabs.OfType<DataDiffTab>().Single();
        _app.CurrentScn = 4800;
        var runningAtScn = true;
        // Waits behind the query as the session does; the cancel gets there on another thread (red under load, review 3.86.0, C7).
        _app.ScnRead = () => runningAtScn = !SpinWait.SpinUntil(() => query is { IsCompleted: true }, TimeSpan.FromSeconds(10));
        await Lifecycle.StartDataDiffAsync(id);
        await comparing;

        Assert.False(runningAtScn); // second review: the SCN waited behind the running query on the same session
        Assert.Null(tab.ResultOf(TestApp.Kunden.Ref));
        Assert.False(tab.Running);
    }

    /// <summary>
    /// Review of WP-44: a closed diff tab went on comparing, and nothing could cancel it any more. Also when the tab bar's
    /// error boundary closes all tabs (review 3.76.0 structure, B9).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_the_diff_tab_stops_its_comparison_after_the_running_table(bool allTabs)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        _app.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table)];
        await scope.Active.Schema!.RefreshAsync(TestContext.Current.CancellationToken);
        await Lifecycle.StartDataDiffAsync(id);
        scope.Workspaces.SetDataDiff(id, Lifecycle.DataDiffOf(id)!.WithEntry(new TableRef("APP_USER", "AUFTRAG"), []));
        var (release, arrived, read) = HoldReads();

        var comparing = Lifecycle.CompareDataDiffAsync(id);
        await arrived.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        if (allTabs)
        {
            _app.Shell.CloseAllTabs(_app.Shell.ActiveWorkspace, remember: false);
        }
        else
        {
            _app.Shell.CloseTab(_app.WorkspaceOf(scope).Tabs.OfType<DataDiffTab>().Single());
        }

        release.SetResult(OneNew);
        await comparing;

        Assert.Equal(["KUNDEN"], read);
    }

    /// <summary>
    /// Review 3.83.0 copy-export-restore, A23: "Compare this tab" with a filter while a comparison ran changed the entry, the
    /// comparison went on with the old one – the rows of the whole table stood under "1 filter". And each table has its own time.
    /// </summary>
    [Fact]
    public async Task A_result_belongs_to_the_filter_and_the_time_it_was_compared_with()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        var orders = new TableSummary("APP_USER", "AUFTRAG", TableKind.Table);
        _app.Tables = [TestApp.Kunden, orders];
        await scope.Active.Schema!.RefreshAsync(TestContext.Current.CancellationToken);
        var kunden = ActiveKunden(scope);
        await Lifecycle.StartDataDiffAsync(id);
        scope.Workspaces.SetDataDiff(id, Lifecycle.DataDiffOf(id)!.WithEntry(orders.Ref, []));
        await Lifecycle.CompareDataDiffAsync(id);
        var tab = _app.WorkspaceOf(scope).Tabs.OfType<DataDiffTab>().Single();
        var before = Lifecycle.DataDiffOf(id)!.Entries[0];
        var first = tab.ResultOf(before)!.At;
        Assert.NotNull(first);

        _app.Time.Advance(TimeSpan.FromHours(1));
        await Lifecycle.AddToDataDiffAsync(id, orders.Ref, []);
        Assert.Equal(first, tab.ResultOf(before)!.At); // not compared again
        Assert.NotEqual(first, tab.ResultOf(orders.Ref)!.At);

        var (release, arrived, _) = HoldReads();
        var comparing = Lifecycle.CompareDataDiffAsync(id);
        await arrived.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        Assert.True(tab.ResultOf(orders.Ref)!.Reading); // no longer the result of an hour ago
        kunden.AppliedFilters = [];
        await Lifecycle.CompareTabAsync(kunden);
        Assert.Equal(ShellText.DataDiff_AlreadyRunning, _app.Shell.Notice?.Text);
        Assert.Equal([Open], Lifecycle.DataDiffOf(id)!.Entries[0].Filters); // the entry stays with the comparison that reads it

        tab.Cancel();
        release.TrySetCanceled(TestContext.Current.CancellationToken);
        await comparing;
        Assert.Equal([ShellText.DataDiff_Cancelled, ShellText.DataDiff_Cancelled], Lifecycle.DataDiffOf(id)!.Entries.Select(e => tab.ResultOf(e)!.Error));
        Assert.Null(tab.ResultOf(before with { Filters = [] })); // compared with another filter
    }

    /// <summary>
    /// Review 3.83.0 copy-export-restore, A31, C14: comparing and setting back exclude each other, and while one runs the connection does
    /// not move to another window – progress and end were told to the window it had left.
    /// </summary>
    [Fact]
    public async Task While_the_tab_compares_nothing_is_set_back_and_the_connection_stays_in_its_window()
    {
        var other = _app.OpenWindow();
        var scope = await _app.OpenInAsync(other.Window, TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        await other.Lifecycle.StartDataDiffAsync(id);
        var (release, arrived, _) = HoldReads();

        var comparing = other.Lifecycle.CompareDataDiffAsync(id);
        await arrived.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        var tab = _app.WorkspaceOf(scope).Tabs.OfType<DataDiffTab>().Single();
        Assert.Null(tab.BeginRestore());
        Assert.Null(tab.Begin(4711));
        Assert.True(await other.Lifecycle.CloseRefusedAsync()); // closing the window would move the connection

        release.SetResult(OneNew);
        await comparing;
        Assert.NotNull(tab.BeginRestore());
        Assert.Null(tab.Begin(4711));
        tab.EndRestore();
    }

    /// <summary>Review 3.83.0 copy-export-restore, A48: the first table came from the tab shown when the point was there, not from the one at the click.</summary>
    [Fact]
    public async Task The_first_table_is_the_tab_shown_at_the_click()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        var other = new TableTab(id, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table));
        _app.WorkspaceOf(scope).Add(other);
        _app.ScnRead = () => _app.WorkspaceOf(scope).Activate(other); // the user went on while the session opened

        await Lifecycle.StartDataDiffAsync(id);

        Assert.Equal([TestApp.Kunden.Ref], Lifecycle.DataDiffOf(id)!.Entries.Select(e => e.Table));
    }

    /// <summary>Second review of WP-44: closing the workspace went on comparing as well.</summary>
    [Fact]
    public async Task Closing_the_workspace_stops_its_comparison()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        ActiveKunden(scope);
        _app.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table)];
        await scope.Active.Schema!.RefreshAsync(TestContext.Current.CancellationToken);
        await Lifecycle.StartDataDiffAsync(id);
        scope.Workspaces.SetDataDiff(id, Lifecycle.DataDiffOf(id)!.WithEntry(new TableRef("APP_USER", "AUFTRAG"), []));
        await scope.Workspaces.CreateAsync("Other");
        var (release, arrived, read) = HoldReads();

        var comparing = Lifecycle.CompareDataDiffAsync(id);
        await arrived.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        await scope.Workspaces.CloseAsync(id);
        _app.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active?.Id, scope.Active.Schema!);
        release.SetResult(OneNew);
        await comparing.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.Equal(["KUNDEN"], read);
    }

    /// <summary>Review of WP-44: a view in the start point (a file edited by hand) threw out of the comparison.</summary>
    [Fact]
    public async Task A_view_in_the_start_point_is_reported_and_the_other_tables_are_compared()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        var view = new TableSummary("APP_USER", "V_KUNDEN", TableKind.View);
        _app.Tables = [view, TestApp.Kunden];
        await scope.Active.Schema!.RefreshAsync(TestContext.Current.CancellationToken);
        ActiveKunden(scope);
        await Lifecycle.StartDataDiffAsync(id);
        var state = Lifecycle.DataDiffOf(id)!;
        scope.Workspaces.SetDataDiff(id, state with { Entries = [new(view.Ref, []), .. state.Entries] });

        await Lifecycle.CompareDataDiffAsync(id);

        var tab = _app.WorkspaceOf(scope).Tabs.OfType<DataDiffTab>().Single();
        Assert.Equal(ShellText.DataDiff_NoViews, tab.ResultOf(view.Ref)!.Error);
        Assert.NotNull(tab.ResultOf(TestApp.Kunden.Ref)!.Diff);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
