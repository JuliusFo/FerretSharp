using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// A tab in a window of its own (WP-115, decisions of the user 2026-12-09/10): it leaves the bar but stays in its workspace,
/// belongs to the window of its connection, comes back into the bar when its window closes, and its window closes with it.
/// </summary>
public sealed class TabSatelliteTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TableSummary Auftraege = new("APP_USER", "AUFTRAEGE", TableKind.Table);

    private TabSatellites Satellites => _app.Shell.Work.Satellites;

    /// <summary>Three SQL tabs in a row, the middle one active.</summary>
    private async Task<(ConnectionScope Scope, SqlTab A, SqlTab B, SqlTab C)> ThreeTabsAsync()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var a = _app.Shell.OpenSql()!;
        var b = _app.Shell.OpenSql()!;
        var c = _app.Shell.OpenSql()!;
        _app.Shell.ActivateTab(b);
        return (scope, a, b, c);
    }

    [Fact]
    public async Task A_tab_in_its_own_window_leaves_the_bar_but_stays_in_its_workspace()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        TabSatellite? opened = null;
        Satellites.Opened += s => opened = s;

        var satellite = _app.Shell.ShowInOwnWindow(b)!;

        Assert.Same(satellite, opened);
        Assert.Same(satellite, b.Satellite);
        Assert.True(satellite.IsOpen);
        Assert.Equal([a, b, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.Equal([a, c], _app.WorkspaceOf(scope).Bar.ToList<WorkspaceTab>());
        Assert.Same(c, _app.Shell.ActiveTab); // the tab on its right
        Assert.Equal([satellite], Satellites.Open);
    }

    [Fact]
    public async Task The_last_tab_of_the_bar_hands_over_to_the_one_on_its_left()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        _app.Shell.ActivateTab(c);

        _app.Shell.ShowInOwnWindow(c);
        Assert.Same(b, _app.Shell.ActiveTab);

        _app.Shell.ShowInOwnWindow(b);
        _app.Shell.ShowInOwnWindow(a);
        Assert.Null(_app.Shell.ActiveTab);
        Assert.Empty(_app.WorkspaceOf(scope).Bar);
    }

    [Fact]
    public async Task Activating_a_tab_in_its_own_window_brings_that_window_forward_and_leaves_the_bar_as_it_is()
    {
        var (_, a, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(a)!;
        TabSatellite? forward = null;
        Satellites.FocusRequested += s => forward = s;

        _app.Shell.ActivateTab(a, showExplorer: true);

        Assert.Same(satellite, forward);
        Assert.Same(b, _app.Shell.ActiveTab);
        Assert.False(_app.WorkspaceOf(_app.Window.Current!).Activate(a));
    }

    [Fact]
    public async Task Showing_a_tab_in_its_own_window_twice_brings_the_open_one_forward()
    {
        var (_, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        TabSatellite? forward = null;
        Satellites.FocusRequested += s => forward = s;

        Assert.Same(satellite, _app.Shell.ShowInOwnWindow(b));
        Assert.Same(satellite, forward);
        Assert.Single(Satellites.Open);
    }

    [Fact]
    public async Task Closing_its_window_puts_the_tab_back_at_its_place_and_makes_it_active()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        TabSatellite? closed = null;
        Satellites.Closed += s => closed = s;

        _app.Shell.Work.Return(satellite, _app.Hub);

        Assert.Same(satellite, closed);
        Assert.False(satellite.IsOpen);
        Assert.Null(b.Satellite);
        Assert.Equal([a, b, c], _app.WorkspaceOf(scope).Bar.ToList<WorkspaceTab>());
        Assert.Same(b, _app.Shell.ActiveTab);
        Assert.Empty(Satellites.Open);
    }

    [Fact]
    public async Task Closing_the_tab_closes_its_window()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(a)!;
        TabSatellite? closed = null;
        Satellites.Closed += s => closed = s;

        _app.Lifecycle.CloseTab(a);

        Assert.Same(satellite, closed);
        Assert.False(satellite.IsOpen);
        Assert.Equal([b, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.Same(b, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// Review WP-115 (decision of the user: disconnected, the window shows the connection's state with a button to connect):
    /// the window closed when the connection was disconnected – and when it was lost and the user connected again from it.
    /// It waits, and the tab restored with its workspace is its tab again, out of the bar.
    /// </summary>
    [Fact]
    public async Task Disconnected_a_tab_s_window_waits_and_shows_its_tab_again_once_connected()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var profile = scope.Profile!;
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        var changed = 0;
        satellite.Changed += () => changed++;

        await _app.Lifecycle.DisconnectAsync(scope);
        _app.Pump();

        Assert.True(satellite.IsOpen);
        Assert.True(satellite.IsWaiting);
        Assert.Equal(profile.Id, satellite.ConnectionId);
        Assert.Equal(1, changed);

        var again = await _app.OpenAsync(profile);
        _app.Pump();

        Assert.False(satellite.IsWaiting);
        Assert.True(satellite.IsOpen);
        var tabs = _app.WorkspaceOf(again).Tabs;
        Assert.Equal(3, tabs.Count);
        Assert.Same(tabs[1], satellite.Tab);
        Assert.NotSame(b, satellite.Tab);
        Assert.Equal(b.Caption, satellite.Tab.Caption);
        Assert.Equal([tabs[0], tabs[2]], _app.WorkspaceOf(again).Bar.ToList());
        Assert.NotSame(satellite.Tab, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// Review WP-115 (M2): lost, and "Connect again" clicked in the tab's own window – its banner –, the window closed under
    /// the pointer and the tab came back in the bar. It waits while connecting and shows its tab again.
    /// </summary>
    [Fact]
    public async Task Connected_again_after_a_loss_a_tab_s_window_shows_its_tab_again()
    {
        var (scope, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        scope.Active.ReportLost(TestApp.LostError());

        await _app.Lifecycle.ReconnectAsync(scope.Profile!);

        Assert.True(satellite.IsOpen);
        Assert.True(satellite.IsWaiting);
        await Wait.UntilAsync(() =>
        {
            _app.Pump();
            return !satellite.IsWaiting;
        }, "the tab is back in its window");
        Assert.True(satellite.IsOpen);
        Assert.Contains(satellite.Tab, _app.WorkspaceOf(scope).Tabs);
        Assert.DoesNotContain(satellite.Tab, _app.WorkspaceOf(scope).Bar);
    }

    /// <summary>
    /// Second review WP-115 (#10): a waiting window counted for no window – a dialog asked for from it (edit the connection,
    /// the password when trying again) opened behind it unseen. It counts for the window of the connection it waits for;
    /// tabs are not opened from it (its tab is in no workspace now).
    /// </summary>
    [Fact]
    public async Task A_waiting_tab_window_with_the_focus_counts_for_the_window_of_its_connection()
    {
        var (scope, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        _app.FailOpen = () => new DatabaseException("TNS:no listener", "ORA-12541");
        scope.Active.ReportLost(TestApp.LostError());
        await _app.Lifecycle.ReconnectAsync(scope.Profile!);
        await Wait.UntilAsync(() => { _app.Pump(); return scope.Active.Status == ConnectionStatus.Failed; });
        Assert.True(satellite.IsWaiting);
        Assert.Null(_app.Hub.OwnerOf(b.WorkspaceId)); // its workspace is not loaded while the connection failed

        satellite.Focused = true;
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;

        Assert.Same(satellite, Satellites.FocusedIn(_app.Window, _app.Hub));
        Assert.Same(scope, satellite.ScopeIn(_app.Hub));
        Assert.Equal(scope.Profile!.Name, satellite.ConnectionName(_app.Hub, _app.Connections));

        // its tab is in no workspace now: a tab opened meanwhile goes to the shown workspace, nothing comes forward
        _app.FailOpen = null;
        var other = await _app.OpenAsync(TestApp.Profile("Other"));
        var sql = _app.Shell.OpenSql("select 1 from dual");
        Assert.NotNull(sql);
        Assert.Contains(sql, _app.WorkspaceOf(other).Tabs);
        Assert.Null(forward);
    }

    /// <summary>
    /// Second review WP-115 (#12): a page that hangs without crashing never says whether a value is typed – its window
    /// would never close. Giving the tab back waits two seconds for the answer.
    /// </summary>
    [Fact]
    public async Task A_tab_goes_back_when_its_window_does_not_answer_whether_a_value_is_typed()
    {
        var (_, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        satellite.Typing = () => new TaskCompletionSource<bool>().Task; // never answers

        var returning = _app.Lifecycle.ReturnFromSatelliteAsync(satellite);
        Assert.False(returning.IsCompleted);
        _app.Time.Advance(WorkspaceLifecycle.TypingAnswer);

        Assert.True(await returning.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)); // red, not hanging, without the limit
        Assert.False(satellite.IsOpen);
    }

    /// <summary>Review WP-115: closing a waiting window gives nothing back – the tab comes back in the bar with its workspace.</summary>
    [Fact]
    public async Task Closing_a_waiting_tab_window_leaves_its_tab_to_the_bar()
    {
        var (scope, _, b, _) = await ThreeTabsAsync();
        var profile = scope.Profile!;
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        await _app.Lifecycle.DisconnectAsync(scope);
        _app.Pump();

        Assert.False(_app.Lifecycle.SatelliteCloseRefused(satellite));
        _app.Shell.Work.Return(satellite, _app.Hub);
        Assert.False(satellite.IsOpen);

        var again = await _app.OpenAsync(profile);
        _app.Pump();
        Assert.Empty(Satellites.Open);
        Assert.Equal(3, _app.WorkspaceOf(again).Bar.Count);
    }

    [Fact]
    public async Task The_bar_commands_leave_a_tab_in_its_own_window_open()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(c)!;

        _app.Lifecycle.CloseTabs(a, TabCloseScope.Others);

        Assert.Equal([a, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.True(satellite.IsOpen);
        Assert.Same(a, _app.Shell.ActiveTab);
        Assert.DoesNotContain(b, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>
    /// Code review R14: the question before that also named a draft in a window of its own, which stays – discarding it was agreed to for
    /// nothing. Leaving the workspace names both.
    /// </summary>
    [Fact]
    public async Task Closing_the_bar_after_its_error_asks_about_the_drafts_of_its_tabs_only()
    {
        var (scope, a, b, _) = await ThreeTabsAsync();
        _app.Shell.ShowInOwnWindow(b);
        WorkspaceTab[] typed = [b];
        _app.Shell.TypedValuesOf += tab => typed.Contains(tab);
        var workspace = _app.WorkspaceOf(scope);

        typed = [a, b];
        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.Equal([a, b], Assert.Single(_app.Lifecycle.ConfirmDrop!.Items).DraftTabs);
        _app.Lifecycle.CancelConfirmation();

        var recovered = 0;
        await _app.Lifecycle.CloseBarAfterErrorAsync(workspace, () => recovered++);
        Assert.Equal([a], Assert.Single(_app.Lifecycle.ConfirmDrop!.Items).DraftTabs);
        _app.Lifecycle.CancelConfirmation();
        Assert.Equal(0, recovered);

        typed = [b];
        await _app.Lifecycle.CloseBarAfterErrorAsync(workspace, () => recovered++);
        Assert.Null(_app.Lifecycle.ConfirmDrop); // nothing of the bar is lost
        Assert.Equal((1, 1), (recovered, workspace.Tabs.Count));
    }

    [Fact]
    public async Task A_preview_tab_in_its_own_window_stays_open()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenTable(TestApp.Kunden);
        var preview = _app.Shell.Jump(Auftraege, [FilterCondition.Of("ID", FilterOperator.Equals, "113")])!;
        Assert.True(preview.IsPreview);

        _app.Shell.ShowInOwnWindow(preview);

        Assert.False(preview.IsPreview);
    }

    [Fact]
    public async Task A_satellite_goes_along_when_its_connection_moves_and_comes_back_in_the_new_window()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var sql = _app.Shell.OpenSql()!;
        var satellite = _app.Shell.ShowInOwnWindow(sql)!;

        _app.Hub.Move(test, other.Window);
        _app.Pump();

        Assert.True(satellite.IsOpen);
        Assert.DoesNotContain(sql, other.State.ActiveWorkspace!.Bar);
        Assert.Null(Satellites.FocusedIn(_app.Window, _app.Hub));

        satellite.Focused = true;
        Assert.Same(satellite, Satellites.FocusedIn(other.Window, _app.Hub));
        Assert.Null(Satellites.FocusedIn(_app.Window, _app.Hub));

        _app.Shell.Work.Return(satellite, _app.Hub);

        Assert.Same(sql, other.State.ActiveTab);
        Assert.False(satellite.Focused);
    }

    /// <summary>
    /// Review WP-115 (S1): a jump in a tab's window of its own went into the workspace the window of its connection showed –
    /// maybe another connection's, reading the same table from another database –, with the origin of the tab active there.
    /// It goes into the tab's workspace, from the tab, and that window shows it (decision of the user).
    /// </summary>
    [Fact]
    public async Task A_jump_in_a_tab_s_own_window_opens_in_its_workspace_from_its_tab_and_the_window_shows_it()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        _app.Shell.OpenSql();
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        var prod = await _app.OpenAsync(TestApp.Profile("Prod"));
        _app.Shell.OpenSql();
        Assert.Same(prod, _app.Window.Current);
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;
        satellite.Focused = true;

        var jump = _app.Shell.Jump(Auftraege, [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "7")])!;
        _app.Pump(); // the shell follows the window's workspace

        Assert.Equal(_app.WorkspaceOf(test).IndexOf(kunden) + 1, _app.WorkspaceOf(test).IndexOf(jump));
        Assert.DoesNotContain(jump, _app.WorkspaceOf(prod).Tabs);
        Assert.Same(kunden, jump.Origin);
        Assert.Same(test, _app.Window.Current);
        Assert.Same(jump, _app.Shell.ActiveTab);
        Assert.Same(_app.Window, forward);
    }

    /// <summary>
    /// Review 3.83.0, A12: a table clicked in a view (constraints, dependencies, grants) of a tab's own window opened in the
    /// workspace the connection shows – another session, another transaction. A11: its help opened behind that window.
    /// </summary>
    [Fact]
    public async Task A_table_clicked_in_a_tab_s_own_window_opens_in_its_workspace_and_help_brings_the_main_window_forward()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        var other = await test.Workspaces.CreateAsync("Zweiter");
        _app.Pump();
        Assert.Equal(other.Id, _app.Shell.WorkspaceFor(test.Workspaces));
        var forward = 0;
        _app.Hub.FocusRequested += _ => forward++;
        _app.Shell.ShowPlSqlHelp();
        Assert.Equal(0, forward);

        satellite.Focused = true;

        Assert.Equal(kunden.WorkspaceId, _app.Shell.WorkspaceFor(test.Workspaces));
        _app.Shell.ShowPlSqlHelp();
        Assert.Equal(1, forward);
    }

    /// <summary>Review WP-115 (S1): "Open as SQL" and the like from a tab's window of its own, likewise.</summary>
    [Fact]
    public async Task A_SQL_tab_opened_from_a_tab_s_own_window_goes_into_its_workspace()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        var prod = await _app.OpenAsync(TestApp.Profile("Prod"));
        satellite.Focused = true;

        var sql = _app.Shell.OpenSql("select 1 from dual;\n")!;
        _app.Pump(); // the shell follows the window's workspace

        Assert.Contains(sql, _app.WorkspaceOf(test).Tabs);
        Assert.Empty(_app.WorkspaceOf(prod).Tabs);
        Assert.Same(sql, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// Second review WP-115 (#9): a statement that waits for its connection ("Open DDL in the target" of the schema
    /// comparison) went into the workspace of a focused tab window – of another connection – once that connection was
    /// shown. It opens in the shown workspace.
    /// </summary>
    [Fact]
    public async Task A_statement_that_waited_for_its_connection_opens_there_not_in_a_focused_tab_window()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        var prod = await _app.OpenAsync(TestApp.Profile("Prod"));
        satellite.Focused = true;
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;

        _app.Shell.OpenSqlIn(prod.Id, "alter table kunden add x number;\n");

        var sql = Assert.Single(_app.WorkspaceOf(prod).Tabs.OfType<SqlTab>());
        Assert.DoesNotContain(_app.WorkspaceOf(test).Tabs, t => t is SqlTab);
        Assert.Same(sql, _app.Shell.ActiveTab);
        Assert.Same(_app.Window, forward); // asked for from the satellite: the window comes forward (third review)
    }

    /// <summary>
    /// Third review WP-115: whether the window comes forward is noted at the click – a satellite focused only while the
    /// connection connects does not bring it forward when the statement opens.
    /// </summary>
    [Fact]
    public async Task A_statement_asked_for_in_the_main_window_does_not_bring_it_forward_for_a_satellite_focused_later()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        var prod = TestApp.Profile("Prod");
        _app.Shell.OpenSqlIn(prod.Id, "alter table kunden add x number;\n"); // waits: Prod is not connected
        satellite.Focused = true;
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;

        await _app.OpenAsync(prod);

        Assert.Single(_app.WorkspaceOf(_app.Hub.Find(prod.Id)!).Tabs.OfType<SqlTab>());
        Assert.DoesNotContain(_app.WorkspaceOf(test).Tabs, t => t is SqlTab);
        Assert.Null(forward);
    }

    /// <summary>
    /// Review WP-115: the trail above the grid of a tab in its own window looked for its links in the workspace the window
    /// showed – another connection's: a click did nothing.
    /// </summary>
    [Fact]
    public async Task A_link_of_the_trail_in_a_tab_s_own_window_goes_to_its_tab_in_the_tab_s_workspace()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var jump = _app.Shell.Jump(Auftraege, [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "7")], keepOpen: true)!;
        var satellite = _app.Shell.ShowInOwnWindow(jump)!;
        await _app.OpenAsync(TestApp.Profile("Prod"));
        satellite.Focused = true;

        _app.Shell.GoToTrailLink(jump, kunden);
        _app.Pump(); // the shell follows the window's workspace

        Assert.Same(test, _app.Window.Current);
        Assert.Same(kunden, _app.Shell.ActiveTab);
        Assert.True(satellite.IsOpen);
    }

    /// <summary>
    /// Review WP-115 (M1): the explorer opening a table whose tab is in a window of its own found that tab, could not make it
    /// active and did nothing. That window comes forward; the bar stays as it is.
    /// </summary>
    [Fact]
    public async Task Opening_a_table_whose_tab_is_in_its_own_window_brings_that_window_forward()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var sql = _app.Shell.OpenSql()!;
        var satellite = _app.Shell.ShowInOwnWindow(kunden)!;
        TabSatellite? forward = null;
        Satellites.FocusRequested += s => forward = s;

        Assert.Same(kunden, _app.Shell.OpenTable(_app.WorkspaceOf(test).WorkspaceId, TestApp.Kunden, TabMode.Structure));
        Assert.Same(satellite, forward);
        Assert.Equal(TabMode.Structure, kunden.Mode);
        Assert.Same(sql, _app.Shell.ActiveTab);
        Assert.Equal(2, _app.WorkspaceOf(test).Tabs.Count);

        forward = null;
        Assert.Same(kunden, _app.Shell.OpenTableIn(_app.WorkspaceOf(test).WorkspaceId, TestApp.Kunden));
        Assert.Same(satellite, forward);
    }

    /// <summary>
    /// Review WP-115 (M3): "Back to the tab bar" and the window's ✕ keep the focus in a cell being edited, and AG Grid ends
    /// the input only after the click – the view was built anew in the bar and the typed value was gone. Refused with a notice.
    /// </summary>
    [Fact]
    public async Task A_tab_does_not_go_back_while_a_value_is_typed_in_its_window()
    {
        var (scope, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        var typing = true;
        satellite.Typing = () => Task.FromResult(typing);

        Assert.False(await _app.Lifecycle.ReturnFromSatelliteAsync(satellite));
        Assert.True(satellite.IsOpen);
        Assert.Equal(ShellText.Satellite_RefusedTyping, _app.Shell.Notice?.Text);

        typing = false;
        Assert.True(await _app.Lifecycle.ReturnFromSatelliteAsync(satellite));
        Assert.False(satellite.IsOpen);
        Assert.Same(b, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// Writing, committing and rolling back read every grid of the workspace again: a value just being typed in the tab's own window was
    /// gone without a word (found in the app, fix-night-review-followup). Refused with a notice that names the tab, until it is
    /// finished; a tab of another workspace holds nothing up.
    /// </summary>
    [Theory]
    [InlineData("write")]
    [InlineData("commit")]
    [InlineData("confirmed commit")]
    [InlineData("rollback")]
    [InlineData("from the tab's window")]
    public async Task Nothing_is_written_or_discarded_while_a_value_is_typed_in_another_window_of_the_workspace(string way)
    {
        var (scope, _, _, _) = await ThreeTabsAsync();
        var workspace = _app.WorkspaceOf(scope);
        var table = _app.AddPendingWork(scope);
        var satellite = _app.Shell.ShowInOwnWindow(table)!;
        var typing = true;
        var fromTab = way == "from the tab's window";
        satellite.Typing = () => Task.FromResult(typing && !fromTab);
        _app.Window.Typing = () => Task.FromResult(typing && fromTab);
        Task RunAsync() => way switch
        {
            "write" => _app.Lifecycle.FlushAsync(workspace),
            "commit" => _app.Lifecycle.RequestCommitAsync(workspace),
            "confirmed commit" => _app.Lifecycle.CommitAsync(workspace, _app.Editing.SnapshotOf(workspace)),
            "rollback" => _app.Lifecycle.RollbackAsync(workspace, _app.Editing.SnapshotOf(workspace)),
            _ => _app.Lifecycle.FlushAsync(workspace, satellite),
        };

        await RunAsync();
        Assert.Equal(1, _app.Editing.SummaryOf(workspace).Pending);
        Assert.Equal(fromTab ? ShellText.Satellite_RefusedTyping : TextFormat.Format(ShellText.Window_CloseRefusedTyping, table.Caption), _app.Shell.Notice?.Text);

        typing = false;
        await RunAsync();
        Assert.Equal(0, _app.Editing.SummaryOf(workspace).Pending);
    }

    /// <summary>
    /// The rarer ways that read every grid of the workspace anew: DDL (with the rollback before it), a statement run again and taken back,
    /// the answer to a write problem. The questions stay, their answer is not lost with the refusal.
    /// </summary>
    [Theory]
    [InlineData("ddl")]
    [InlineData("redo")]
    [InlineData("redo undone")]
    [InlineData("problem")]
    [InlineData("undo")] // these three: review 3.86.0, C4
    [InlineData("undo to")]
    [InlineData("redo grid")]
    public async Task Nothing_else_reads_the_grids_anew_while_a_value_is_typed_in_another_window(string way)
    {
        var (scope, _, _, _) = await ThreeTabsAsync();
        var workspace = _app.WorkspaceOf(scope);
        var id = workspace.WorkspaceId;
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(id, Ct);
        var statement = await _app.WriteAsync(scope);
        if (way is "redo" or "redo undone")
        {
            await _app.Editing.UndoLastAsync(workspace);
            await _app.Lifecycle.RequestRedo(workspace, _app.Editing.SummaryOf(workspace).Undone[0]);
            editor.StatementRows = 3;
            if (way == "redo undone")
            {
                await _app.Lifecycle.RedoConfirmedAsync();
            }
        }

        var typing = true;
        var table = _app.AddPendingWork(scope);
        if (way == "problem")
        {
            editor.FailFlush = operations => editor.LastFlush!.Overwrite?.Count > 0 ? null : new ConcurrencyConflictException(operations[0], []);
            await _app.Editing.FlushAsync(workspace);
        }

        if (way == "redo grid")
        {
            await _app.Editing.FlushAsync(workspace);
            await _app.Editing.UndoLastAsync(workspace);
        }

        _app.Shell.ShowInOwnWindow(table)!.Typing = () => Task.FromResult(typing);
        var ran = new List<DdlRunResult>();
        Task RunAsync() => way switch
        {
            "ddl" => DdlAsync(),
            "redo" => _app.Lifecycle.RedoConfirmedAsync(),
            "redo undone" => _app.Lifecycle.ResolveRedoRowsAsync(keep: false),
            "undo" => _app.Lifecycle.UndoLastAsync(workspace, statement.Id),
            "undo to" => _app.Lifecycle.UndoToAsync(workspace, statement.Id, statement.Id),
            "redo grid" => _app.Lifecycle.RequestRedo(workspace, _app.Editing.SummaryOf(workspace).Undone[0]),
            _ => _app.Lifecycle.ResolveProblemAsync(ProblemChoice.Overwrite),
        };
        async Task DdlAsync() => ran.Add(await _app.Lifecycle.Statements.RunDdlAsync(
            id, [new DdlStep("KUNDEN", DdlStepKind.AddColumn, "ALTER TABLE KUNDEN ADD (FAX NUMBER)")], _app.Lifecycle.OpenTransactionOf(id), null, null, Ct));
        (int Actions, int Ddl, bool Asked) State() => (editor.Actions.Count, _app.RanDdl.Count, _app.Editing.Problem is not null || _app.Lifecycle.RedoRowsDiffer is not null);
        var before = State();

        await RunAsync();
        Assert.Equal(before, State());
        Assert.Equal(TextFormat.Format(ShellText.Window_CloseRefusedTyping, table.Caption), _app.Shell.Notice?.Text);
        if (way == "ddl")
        {
            Assert.Equal((false, SchemaViewText.Ddl_ValueTyped), (ran[0].Succeeded, ran[0].Error?.Message));
        }

        typing = false;
        if (way == "redo")
        {
            await _app.Lifecycle.RequestRedo(workspace, _app.Editing.SummaryOf(workspace).Undone[0]);
        }

        await RunAsync();
        Assert.NotEqual(before, State());
        Assert.NotNull(statement);
    }

    /// <summary>A rollout or a copy runs into a connection another window shows: there a value may be typed in the bar's own tab.</summary>
    [Fact]
    public async Task What_runs_from_another_window_asks_the_window_of_the_connection_too()
    {
        var other = _app.OpenWindow();
        var scope = await _app.OpenInAsync(other.Window, TestApp.Profile("Dev"));
        var workspace = scope.Workspaces.Active!.Id;
        other.Window.Typing = () => Task.FromResult(true);

        Assert.True(await _app.Lifecycle.TypedElsewhereAsync(workspace));
        Assert.False(await other.Lifecycle.TypedElsewhereAsync(workspace)); // its own editor ends with the click

        await _app.OpenInAsync(other.Window, TestApp.Profile("Test")); // shown there now
        Assert.False(await _app.Lifecycle.TypedElsewhereAsync(workspace));
    }

    /// <summary>
    /// "Close tabs" after an error of the tab bar: "Discard" rolled back the whole workspace, with the pending changes of tabs in windows of
    /// their own, which stay open. What the closing tabs lose is named and goes; the rest and what is written stay.
    /// </summary>
    [Fact]
    public async Task Closing_the_bar_after_an_error_drops_only_what_its_own_tabs_hold()
    {
        var (scope, _, _, _) = await ThreeTabsAsync();
        var workspace = _app.WorkspaceOf(scope);
        await _app.WriteAsync(scope);
        var own = _app.AddPendingWork(scope);
        var satellite = _app.Shell.ShowInOwnWindow(own)!;
        var inBar = _app.AddPendingWork(scope);
        var recovered = 0;

        await _app.Lifecycle.CloseBarAfterErrorAsync(workspace, () => recovered++);
        Assert.Null(_app.Lifecycle.PendingLeave);
        Assert.Equal(1, Assert.Single(_app.Lifecycle.ConfirmDrop!.Items).Summary.Pending);
        Assert.Contains(inBar, workspace.Tabs);

        await _app.Lifecycle.DropAndContinueAsync();
        Assert.Equal([own], workspace.Tabs.ToList());
        Assert.True(satellite.IsOpen); // review WP-115 (K3): a tab in a window of its own is not in the bar
        Assert.Null(_app.Shell.ActiveTab);
        Assert.Equal((1, 1, 1), (recovered, own.Changes!.PendingCount, _app.Editing.SummaryOf(workspace).Actions.Count));

        _app.Shell.OpenSql();
        await _app.Lifecycle.CloseBarAfterErrorAsync(workspace, () => recovered++); // nothing in the bar is lost: not asked
        Assert.Equal((2, 1), (recovered, own.Changes.PendingCount));

        var (run, _) = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Statement);
        using (run)
        {
            await _app.Lifecycle.CloseBarAfterErrorAsync(workspace, () => recovered++);
        }

        Assert.Equal((2, GridText.Editing_StatementRunning), (recovered, _app.Shell.Notice?.Text));
    }

    /// <summary>
    /// The question covers only its own window: typing began in the tab's while it was open. Neither answer runs, and the question goes,
    /// so that the notice can be followed. Locking asks before the question already.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Typing_begun_while_the_leave_question_is_open_stops_the_answer(bool commit)
    {
        var (scope, _, _, _) = await ThreeTabsAsync();
        var workspace = _app.WorkspaceOf(scope);
        var typing = false;
        _app.Shell.ShowInOwnWindow(_app.AddPendingWork(scope))!.Typing = () => Task.FromResult(typing);
        await _app.Lifecycle.LockAsync(workspace.WorkspaceId);
        Assert.NotNull(_app.Lifecycle.PendingLeave);

        typing = true;
        await _app.Lifecycle.LeaveAsync(commit);
        Assert.Equal((1, null), (_app.Editing.SummaryOf(workspace).Pending, _app.Lifecycle.PendingLeave));

        await _app.Lifecycle.LockAsync(workspace.WorkspaceId);
        Assert.Null(_app.Lifecycle.PendingLeave);

        typing = false;
        await _app.Lifecycle.LockAsync(workspace.WorkspaceId);
        await _app.Lifecycle.LeaveAsync(commit);
        Assert.Equal(0, _app.Editing.SummaryOf(workspace).Pending);
    }

    [Fact]
    public async Task A_value_typed_in_another_workspaces_tab_window_holds_no_write_up()
    {
        var (scope, _, _, _) = await ThreeTabsAsync();
        _app.Shell.ShowInOwnWindow(_app.AddPendingWork(scope))!.Typing = () => Task.FromResult(true);
        var other = await _app.OpenAsync(TestApp.Profile("Andere"));
        _app.AddPendingWork(other);

        await _app.Lifecycle.FlushAsync(_app.WorkspaceOf(other));

        Assert.Equal(0, _app.Editing.SummaryOf(_app.WorkspaceOf(other)).Pending);
        Assert.NotEqual(scope.Id, other.Id);
    }

    /// <summary>Review WP-115 (M3): the shortcut "Open the tab in its own window" while a cell is being edited, likewise.</summary>
    [Fact]
    public async Task A_tab_does_not_leave_the_bar_while_a_value_is_typed_in_it()
    {
        var (_, _, b, _) = await ThreeTabsAsync();

        Assert.Null(_app.Lifecycle.ShowInOwnWindow(b, cellEditing: true));
        Assert.Null(b.Satellite);
        Assert.Equal(ShellText.Satellite_RefusedTyping, _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// E2E WP-115: a connection moved into a new window, whose shell starts after the move was reported – the tab's window of
    /// its own waited for it with "the window is starting" until something else changed. The hub reports the shell's start.
    /// </summary>
    [Fact]
    public void The_hub_reports_when_a_window_s_shell_starts_and_ends()
    {
        var window = _app.Hub.OpenWindow();
        var reported = new List<(ShellWindow Window, bool Started)>();
        _app.Hub.ShellChanged += w => reported.Add((w, w.Controller is not null));

        var other = _app.OpenWindow(window);
        other.Dispose();

        Assert.Equal([(window, true), (window, false)], reported);
    }

    /// <summary>
    /// The view is built anew in the other window: work running on the tab's workspace (its progress and result are drawn by
    /// the view) finishes first, both ways (proposal, not confirmed by the user).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a query or a LINQ run: cancelled by the view that went (review 3.83.0, A7)
    public async Task A_tab_neither_leaves_nor_comes_back_while_work_runs_on_its_workspace(bool query)
    {
        var (_, a, b, _) = await ThreeTabsAsync();
        var satellite = _app.Lifecycle.ShowInOwnWindow(a)!;

        using (query ? _app.Shell.Work.BeginRun(b.WorkspaceId) : _app.Editing.TryBegin(b.WorkspaceId, WorkKind.Statement).Run!)
        {
            Assert.Null(_app.Lifecycle.ShowInOwnWindow(b));
            Assert.Equal(TextFormat.Format(ShellText.Satellite_OpenRefusedBusy, b.Caption), _app.Shell.Notice?.Text);
            Assert.True(b.InBar);

            Assert.True(_app.Lifecycle.SatelliteCloseRefused(satellite));
            Assert.Equal(TextFormat.Format(ShellText.Satellite_CloseRefusedBusy, a.Caption), _app.Shell.Notice?.Text);
            Assert.True(satellite.IsOpen);
        }

        Assert.False(_app.Lifecycle.SatelliteCloseRefused(satellite));
    }

    /// <summary>
    /// In a tab's window of its own only the tab's own shortcuts act, on that tab (decision of the user 2026-12-10); closing the
    /// tab gives it back to the bar, but not while a cell is edited (the typed value would go).
    /// </summary>
    [Theory]
    [InlineData(ShortcutAction.RunScript, false, true, false)]
    [InlineData(ShortcutAction.ApplyFilters, false, true, false)]
    [InlineData(ShortcutAction.ToggleCondition, false, false, false)] // a table tab's command
    [InlineData(ShortcutAction.Commit, false, false, false)] // in the window of the connection
    [InlineData(ShortcutAction.CommandPalette, false, false, false)]
    [InlineData(ShortcutAction.CloseTab, false, true, true)]
    [InlineData(ShortcutAction.CloseTab, true, false, false)]
    public async Task Only_the_tab_s_own_shortcuts_act_in_its_window(ShortcutAction action, bool cellEditing, bool acts, bool returned)
    {
        var (_, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        var commands = new List<(WorkspaceTab Tab, TabCommand Command)>();
        _app.Shell.TabCommandRequested += (t, c) => commands.Add((t, c));

        Assert.Equal(acts, SatelliteActions.Run(action, satellite, _app.Controller, cellEditing));

        Assert.Equal(returned, !satellite.IsOpen);
        Assert.All(commands, c => Assert.Same(b, c.Tab));
        Assert.Equal(acts && !returned, commands.Count == 1);
    }

    /// <summary>WP-124: the history of the focused row opens in the tab's own window; without a row nothing happens.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_row_history_opens_in_the_tab_s_window_for_a_focused_row(bool focused)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        var satellite = _app.Shell.ShowInOwnWindow(tab)!;
        if (focused)
        {
            var details = _app.KundenDetails with { PrimaryKey = ["ID"] };
            tab.Focus.Move(new FocusedTableRow(details, new(new(new RowKey.PrimaryKey([1m]), [1m]), null)), this, moved: true);
        }

        var commands = new List<(WorkspaceTab Tab, TabCommand Command)>();
        _app.Shell.TabCommandRequested += (t, c) => commands.Add((t, c));

        Assert.Equal(focused, SatelliteActions.Run(ShortcutAction.RowHistory, satellite, _app.Controller, cellEditing: false));

        Assert.Equal(focused ? [(tab, TabCommand.RowHistory)] : [], commands);
    }

    /// <summary>Review 3.83.0, C2: Ctrl+S in a tab's own window writes its workspace – not a locked one, and it commits nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_write_key_writes_the_tab_s_workspace_unless_it_is_locked(bool locked)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test") with { ReadOnly = locked });
        var tab = _app.AddPendingWork(scope);
        var satellite = _app.Shell.ShowInOwnWindow(tab)!;

        Assert.Equal(!locked, SatelliteActions.Run(ShortcutAction.Flush, satellite, _app.Controller, cellEditing: false));
        await Wait.UntilAsync(() =>
        {
            _app.Pump();
            return !_app.Editing.IsBusy(tab.WorkspaceId) && (locked || tab.Changes!.PendingCount == 0);
        }, "written, or refused");

        Assert.Equal(locked ? 1 : 0, tab.Changes!.PendingCount);
        Assert.All(_app.Editors, e => Assert.Equal(0, e.Commits));
    }

    /// <summary>
    /// Ctrl+F in a tab's window of its own searches where the tab's view has a search, and says so where it has none – as in
    /// the window of the connection (review of small-ddl-search, decision of the user 2026-12-11: before, it stayed silent).
    /// </summary>
    [Theory]
    [InlineData(TabMode.Ddl, true)]
    [InlineData(TabMode.Constraints, false)]
    public async Task Find_in_a_tab_s_window_searches_or_says_there_is_nothing_to_find(TabMode mode, bool acts)
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        tab.Mode = mode;
        var satellite = _app.Shell.ShowInOwnWindow(tab)!;

        Assert.Equal(acts, SatelliteActions.Run(ShortcutAction.FindColumn, satellite, _app.Controller, cellEditing: false));

        Assert.Equal(acts ? null : "Nicht in diesem Tab.", _app.Shell.Notice?.Text);
    }

    /// <summary>A tab dragged out of its window (dom.js dragTab) opens its window where it was dropped; a drop in the bar is no such point.</summary>
    [Theory]
    [InlineData("out:1940:-12.5", 1940d, -12.5)]
    [InlineData("out:-300:200", -300d, 200d)]
    [InlineData("4f1c:after", null, null)]
    [InlineData("out:1940", null, null)]
    [InlineData("out:x:2", null, null)]
    [InlineData(null, null, null)]
    public void A_drop_outside_the_window_gives_its_screen_point(string? drop, double? x, double? y) =>
        Assert.Equal(x is null ? null : new ScreenPoint(x.Value, y!.Value), TabDrop.OutOfWindow(drop));

    [Fact]
    public async Task A_tab_dragged_out_of_its_window_opens_its_window_where_it_was_dropped()
    {
        var (_, _, b, _) = await ThreeTabsAsync();

        var satellite = _app.Lifecycle.ShowInOwnWindow(b, new ScreenPoint(1940, 40))!;

        Assert.Equal(new ScreenPoint(1940, 40), satellite.At);
        Assert.False(b.InBar);
    }

    /// <summary>
    /// Review 2026-12-21 (K1): while the sessions closed – seconds over a silent VPN – the tab's window said "no longer open";
    /// it waits from the moment its connection is gone.
    /// </summary>
    [Fact]
    public async Task A_tab_s_window_waits_as_soon_as_its_connection_closes()
    {
        var (scope, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        var waiting = new List<bool>();
        _app.Hub.Changed += () =>
        {
            if (_app.Hub.Find(scope.Id) is null)
            {
                waiting.Add(satellite.IsWaiting);
            }
        };

        await _app.Lifecycle.DisconnectAsync(scope);

        Assert.NotEmpty(waiting);
        Assert.DoesNotContain(false, waiting);
    }

    /// <summary>Review 2026-12-21 (K3): a LINQ tab in a window of its own is on screen, also while the connection's window shows another one.</summary>
    [Fact]
    public async Task A_linq_tab_in_its_own_window_keeps_the_linq_host_of_a_hidden_connection()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var other = await _app.OpenAsync(TestApp.Profile("Other"));
        _app.Window.Show(scope);
        _app.Pump();
        var linq = _app.Shell.OpenLinq()!;
        var sql = _app.Shell.OpenSql()!;
        _app.Shell.ShowInOwnWindow(sql);
        var satellite = _app.Shell.ShowInOwnWindow(linq)!;
        _app.Window.Show(other);
        scope.HiddenSince = _app.Time.GetUtcNow() - ConnectionHub.LinqIdleTime;

        Assert.Empty(_app.Hub.LinqIdle);

        satellite.End();
        Assert.Equal([scope], _app.Hub.LinqIdle); // the SQL tab's window does not count
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Review 3.83.0 windows, C6.</summary>
    [Fact]
    public async Task A_tab_with_an_invalid_form_value_neither_leaves_nor_comes_back()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Lifecycle.ShowInOwnWindow(_app.Shell.OpenSql()!)!;
        _app.Shell.BeforeWrite += _ => "Kein gültiges Datum.";

        Assert.Null(_app.Lifecycle.ShowInOwnWindow(tab));
        Assert.Equal("Kein gültiges Datum.", _app.Shell.Notice?.Text);
        Assert.False(await _app.Lifecycle.ReturnFromSatelliteAsync(satellite));
        Assert.True(satellite.IsOpen);
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task A_tab_window_whose_tab_does_not_come_back_closes()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var draft = _app.Shell.ShowInOwnWindow(_app.Shell.OpenNewTable("APP_USER")!)!;
        var table = _app.Shell.ShowInOwnWindow(_app.Shell.OpenTable(TestApp.Kunden)!)!;

        await _app.Lifecycle.DisconnectAsync(scope);
        await _app.Lifecycle.DropAndContinueAsync(); // the draft is asked about
        Assert.False(draft.IsOpen); // never saved: nothing to wait for
        Assert.True(table.IsWaiting);

        _app.Tables = [new TableSummary("APP_USER", "AUFTRAEGE", TableKind.Table)]; // KUNDEN was dropped meanwhile
        await _app.OpenAsync(profile);
        Assert.False(table.IsOpen);
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task A_tab_window_whose_workspace_does_not_come_back_closes()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var satellite = _app.Shell.ShowInOwnWindow(_app.Shell.OpenSql()!)!;
        await _app.Lifecycle.DisconnectAsync(scope);
        _app.WorkspaceStore.Saved.Clear(); // its file was deleted or could not be read

        await _app.OpenAsync(profile);

        Assert.False(satellite.IsOpen);
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task Deleting_a_disconnected_connection_closes_the_tab_windows_waiting_for_it()
    {
        var profile = TestApp.Profile("Test");
        await _app.Connections.SaveAsync(profile, "pw", Ct);
        var scope = await _app.OpenAsync(profile);
        var satellite = _app.Shell.ShowInOwnWindow(_app.Shell.OpenSql()!)!;
        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.True(satellite.IsWaiting);

        await _app.Lifecycle.DeleteAsync(profile);

        Assert.False(satellite.IsOpen);
        Assert.Empty(_app.WorkspaceStore.Saved);
    }

    /// <summary>
    /// Review 3.83.0 windows, C10. A table and a PL/SQL unit are recognized by the object, not by what the tab is called: another one at the
    /// saved place is not the one the window showed.
    /// </summary>
    [Theory]
    [InlineData(false, "same")]
    [InlineData(false, "other object")]
    [InlineData(false, "other kind")]
    [InlineData(true, "same")]
    [InlineData(true, "other object")]
    public async Task A_waiting_tab_window_takes_its_own_tab_and_no_other_at_its_place(bool plSql, string at)
    {
        var profile = TestApp.Profile("Test");
        var otherTable = new TableSummary("ANDERE", "KUNDEN", TableKind.Table);
        var otherUnit = TestApp.Rechnung with { Owner = "ANDERE" };
        _app.Tables = [TestApp.Kunden, otherTable];
        _app.PlSqlObjects = [TestApp.Rechnung, otherUnit];
        var scope = await _app.OpenAsync(profile);
        var id = scope.Workspaces.Active!.Id;
        var satellite = _app.Shell.ShowInOwnWindow(plSql ? _app.Shell.OpenPlSql(TestApp.Rechnung)! : _app.Shell.OpenTable(TestApp.Kunden)!)!;
        await _app.Lifecycle.DisconnectAsync(scope);
        WorkspaceTab? changed = at switch // the file changed meanwhile
        {
            "same" => null,
            "other kind" => new SqlTab(id, "SQL 1"),
            _ => plSql ? new PlSqlTab(id, otherUnit) : new TableTab(id, otherTable),
        };
        if (changed is not null)
        {
            _app.WorkspaceStore.Saved[id] = _app.WorkspaceStore.Saved[id] with { Tabs = [changed.ToState([])] };
        }

        await _app.OpenAsync(profile);

        Assert.Equal(at == "same", satellite.IsOpen);
        var workspace = _app.WorkspaceOf(_app.Hub.Find(profile.Id)!);
        Assert.Equal(at == "same" ? 0 : 1, workspace.Bar.Count());
        Assert.Equal(at == "same", workspace.Tabs.Contains(satellite.Tab));
    }

    /// <summary>A view asked for by name (right-click menu, WP-70) shows in the tab's own window; the bar keeps its tab.</summary>
    [Fact]
    public async Task A_view_of_a_tab_in_its_own_window_shows_there()
    {
        var (_, a, _, _) = await ThreeTabsAsync();
        var table = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(table)!;
        _app.Shell.ShowTab(a);
        var focused = 0;
        Satellites.FocusRequested += s => focused += s == satellite ? 1 : 0;

        _app.Shell.ShowTab(table, TabMode.Ddl);
        Assert.Equal(TabMode.Ddl, table.Mode);
        _app.Shell.ShowTab(table, TabMode.Ddl, DesignerSection.Columns); // the designer is part of the columns view

        Assert.Equal((TabMode.Structure, DesignerSection.Columns), (table.Mode, table.OpenDesignerAt));
        Assert.Equal(2, focused);
        Assert.Same(a, _app.Shell.ActiveTab);
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task The_only_tab_shown_again_in_its_own_window_is_not_the_active_one_of_the_bar()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var satellite = _app.Shell.ShowInOwnWindow(_app.Shell.OpenSql()!)!;
        await _app.Lifecycle.DisconnectAsync(scope);

        await _app.OpenAsync(profile);

        Assert.True(satellite.IsOpen);
        Assert.Null(_app.Shell.ActiveTab);
    }
}
