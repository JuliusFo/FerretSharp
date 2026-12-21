using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Several windows (WP-112, decisions of the user 2026-12-07/10): a connection belongs to exactly one window; it moves with
/// its workspaces, tabs and transaction; a closed window gives its connections back to the main window.
/// </summary>
public sealed class ShellWindowTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    [Fact]
    public async Task A_connection_opened_in_another_window_belongs_to_it()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));

        Assert.Equal([dev], _app.Window.Open);
        Assert.Equal([test], other.Window.Open);
        Assert.Same(dev, _app.Window.Current);
        Assert.Same(test, other.Window.Current);
        Assert.Same(other.Window, _app.Hub.WindowOf(test));
        Assert.All(_app.Shell.Workspaces, w => Assert.Equal(dev.Id, w.ConnectionId));
        Assert.All(other.State.Workspaces, w => Assert.Equal(test.Id, w.ConnectionId));
        Assert.Same(_app.WorkspaceOf(test), other.State.ActiveWorkspace); // one model of the tabs for the whole app
    }

    [Fact]
    public async Task Showing_a_connection_of_another_window_shows_it_there_and_brings_that_window_forward()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        await _app.OpenInAsync(other.Window, TestApp.Profile("Abnahme"));
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += window => focused = window;

        _app.Window.Show(test);

        Assert.Same(test, other.Window.Current);
        Assert.Same(dev, _app.Window.Current);
        Assert.Same(other.Window, focused);
    }

    [Fact]
    public async Task Connecting_a_connection_open_in_another_window_shows_it_there()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        await _app.OpenInAsync(other.Window, TestApp.Profile("Abnahme"));
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += window => focused = window;
        _app.Shell.ShowSettings();

        _app.Shell.Connect(test.Profile!);
        _app.Pump();

        Assert.Same(test, other.Window.Current);
        Assert.Same(dev, _app.Window.Current);
        Assert.Equal(ShellPage.Settings, _app.Shell.Page); // this window stays where it is
        Assert.Same(other.Window, focused);
        Assert.Equal(2, _app.Hub.Open.Count(s => s.Id != dev.Id)); // nothing opened twice
    }

    [Fact]
    public async Task A_moved_connection_keeps_its_tabs_and_changes_and_its_old_window_shows_the_one_before()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(test);
        var session = test.Active;

        _app.Hub.Move(test, other.Window);
        _app.Pump();

        Assert.Same(dev, _app.Window.Current);
        Assert.Equal([dev], _app.Window.Open);
        Assert.Same(test, other.Window.Current);
        Assert.Contains(tab, other.State.Tabs);
        Assert.Equal(1, tab.Changes!.PendingCount);
        Assert.Same(session, test.Active);
        Assert.True(test.Active.IsConnected); // nothing connected anew
        Assert.All(_app.Shell.Workspaces, w => Assert.Equal(dev.Id, w.ConnectionId));
    }

    [Fact]
    public async Task A_closed_window_gives_its_connections_back_to_the_main_window()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(test);

        _app.Hub.CloseWindow(other.Window);
        _app.Pump();

        Assert.Equal([dev, test], _app.Window.Open);
        Assert.Same(dev, _app.Window.Current); // the main window keeps showing what it showed
        Assert.DoesNotContain(other.Window, _app.Hub.Windows);
        Assert.True(test.Active.IsConnected);
        Assert.Equal(1, tab.Changes!.PendingCount);
    }

    [Fact]
    public async Task A_main_window_without_a_connection_shows_one_of_a_closed_window()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));

        _app.Hub.CloseWindow(other.Window);
        _app.Pump();

        Assert.Same(test, _app.Window.Current);
        Assert.Equal(test.Id, _app.Shell.CurrentConnection);
    }

    [Fact]
    public async Task A_script_for_a_connection_of_another_window_opens_there()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));

        _app.Shell.OpenSqlIn(test.Id, "SELECT 1 FROM dual");

        Assert.Equal("SELECT 1 FROM dual", Assert.Single(other.State.Tabs.OfType<SqlTab>()).Text);
        Assert.Empty(_app.Shell.Tabs.OfType<SqlTab>());
    }

    [Fact]
    public async Task Closing_a_connection_of_another_window_leaves_the_main_window_as_it_is()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));

        await _app.Hub.CloseAsync(test);
        _app.Pump();

        Assert.Same(dev, _app.Window.Current);
        Assert.Null(other.Window.Current);
        Assert.Empty(other.Window.Open);
    }

    [Fact]
    public async Task Open_in_new_window_moves_the_open_connection_to_a_new_window()
    {
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));

        _app.Lifecycle.OpenInNewWindow(test.Profile!);
        _app.Pump();

        var created = Assert.Single(_app.Hub.Windows, w => !w.IsMain);
        Assert.Same(created, _app.Hub.WindowOf(test));
        Assert.Same(test, created.Current);
        Assert.DoesNotContain(test, _app.Window.Open);
    }

    /// <summary>E2E of WP-112: the window moved to was on the connections page and stayed there.</summary>
    [Fact]
    public async Task A_moved_connection_is_shown_in_its_new_window_which_comes_to_the_front()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        other.State.ShowConnections();
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += window => focused = window;

        _app.Lifecycle.MoveToWindow(test, other.Window);
        _app.Pump();

        Assert.Same(test, other.Window.Current);
        Assert.Equal(ShellPage.Explorer, other.State.Page);
        Assert.Same(other.Window, focused);
    }

    /// <summary>Work running on the connection's session belongs to the window that started it: it finishes first.</summary>
    [Fact]
    public async Task A_connection_with_work_running_on_its_session_does_not_move()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        using var running = _app.Editing.TryBegin(test.Workspaces.Active!.Id, WorkKind.Statement).Run!;

        _app.Lifecycle.MoveToWindow(test, other.Window);

        Assert.Same(_app.Window, _app.Hub.WindowOf(test));
        Assert.Contains("Test", _app.Shell.Notice?.Text);
    }

    /// <summary>Review WP-112: connecting from a page of this window a failed connection of another asks there for its password.</summary>
    [Fact]
    public async Task Connecting_a_failed_connection_of_another_window_asks_there_for_its_password()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = TestApp.Profile("Test");
        _app.Secrets.SetPassword(test.Id, "pw");
        _app.FailOpen = () => new FerretSharp.Core.Connections.DatabaseException("TNS:no listener", "ORA-12541");
        var scope = other.Window.Show(test);
        await scope.Active.ConnectAsync(test, TestContext.Current.CancellationToken);
        _app.FailOpen = null;
        _app.Secrets.DeletePassword(test.Id);
        _app.Pump();

        await _app.Lifecycle.ConnectAsync(test);

        Assert.Equal(test.Id, other.State.PendingPassword?.Profile.Id);
        Assert.Null(_app.Shell.PendingPassword);
    }

    /// <summary>
    /// Decision of the user 2026-12-10 (second pass of the review of WP-112): connecting again by itself ends on a move or a
    /// close, as with "Stop" – a lost VPN held the window for up to 10 minutes.
    /// </summary>
    [Fact]
    public async Task A_connection_being_connected_again_moves_and_connecting_again_ends()
    {
        var other = _app.OpenWindow();
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, TestContext.Current.CancellationToken);
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = () => new FerretSharp.Core.Connections.DatabaseException("TNS:no listener", "ORA-12541");
        Assert.True(test.Active.ReportLost(TestApp.LostError()));
        _app.Controller.Reconnect.Check(test);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Controller.Reconnect.RunOf(test) is { Phase: ReconnectPhase.Waiting }; }, "waiting to try again");

        _app.Lifecycle.MoveToWindow(test, other.Window);

        Assert.Same(other.Window, _app.Hub.WindowOf(test));
        Assert.Null(_app.Controller.Reconnect.RunOf(test));
        Assert.Null(other.Reconnect.RunOf(test));
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status); // its banner offers "Connect again" there
    }

    /// <summary>Third pass of the review of WP-112: a move that does not happen leaves connecting again running.</summary>
    [Fact]
    public async Task A_move_into_a_closed_window_leaves_connecting_again_running()
    {
        var other = _app.OpenWindow();
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, TestContext.Current.CancellationToken);
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Hub.CloseWindow(other.Window);
        _app.FailOpen = () => new FerretSharp.Core.Connections.DatabaseException("TNS:no listener", "ORA-12541");
        Assert.True(test.Active.ReportLost(TestApp.LostError()));
        _app.Controller.Reconnect.Check(test);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Controller.Reconnect.RunOf(test) is { Phase: ReconnectPhase.Waiting }; }, "waiting to try again");

        _app.Lifecycle.MoveToWindow(test, other.Window);

        Assert.Same(_app.Window, _app.Hub.WindowOf(test));
        Assert.NotNull(_app.Controller.Reconnect.RunOf(test));
    }

    /// <summary>Second pass of the review of WP-112: a window whose connections are being connected again closes all the same.</summary>
    [Fact]
    public async Task A_window_closes_while_its_connection_is_being_connected_again()
    {
        var other = _app.OpenWindow();
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, TestContext.Current.CancellationToken);
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        _app.FailOpen = () => new FerretSharp.Core.Connections.DatabaseException("TNS:no listener", "ORA-12541");
        Assert.True(test.Active.ReportLost(TestApp.LostError()));
        other.Reconnect.Check(test);
        await Wait.UntilAsync(() => { _app.Pump(); return other.Reconnect.RunOf(test) is { Phase: ReconnectPhase.Waiting }; }, "waiting to try again");

        Assert.False(await other.Lifecycle.CloseRefusedAsync());
        Assert.Null(other.Reconnect.RunOf(test));
    }

    /// <summary>Second pass of the review of WP-112: a write problem shows in the window of its connection, and holds it.</summary>
    [Fact]
    public async Task A_write_problem_shows_in_the_window_of_its_connection_and_holds_it_open()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(test);
        var operation = Assert.Single(tab.Changes!.PendingOperations());
        var problem = new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, new FerretSharp.Core.Data.ConcurrencyConflictException(operation, []), null);
        lock (_app.Shell.Work.Halts)
        {
            _app.Shell.Work.Halts.Add(problem);
        }

        Assert.Null(_app.Editing.Halt);
        Assert.Same(problem, other.Editing.Halt);
        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.True(_app.Editing.HasHalt(tab.WorkspaceId)); // asked from any window
    }

    /// <summary>Review WP-112, decision of the user 2026-12-10: closing a window moves its connections – refused like a move.</summary>
    [Fact]
    public async Task A_window_with_work_running_on_a_connection_does_not_close()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        using var running = _app.Editing.TryBegin(test.Workspaces.Active!.Id, WorkKind.Statement).Run!;

        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.Equal(TextFormat.Format(ShellText.Window_CloseRefusedBusy, "Test"), other.State.Notice?.Text);
    }

    /// <summary>
    /// Review 2026-12-21 (K2): a schema being read again finished in the window it started in, although the connection had moved
    /// meanwhile – its new window did not render the changed tabs.
    /// </summary>
    [Fact]
    public async Task A_schema_read_that_ends_after_a_move_renders_the_new_window()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        tab.UseStructure(_app.KundenDetails with { Columns = [] });
        var reading = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _app.OnDetails = () => { reading.TrySetResult(); return release.Task; };
        var refresh = _app.Lifecycle.RefreshSchemaAsync(test);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var other = _app.OpenWindow();
        _app.Lifecycle.MoveToWindow(test, other.Window);
        _app.Pump();
        var rendered = 0;
        other.State.Changed += () => rendered += tab.StructureVersion > 0 ? 1 : 0;

        release.SetResult();
        await refresh;

        Assert.True(rendered > 0);
    }

    /// <summary>Review WP-112: values typed into a form of the closing window become pending changes, or it stays open.</summary>
    [Fact]
    public async Task Closing_a_window_takes_the_values_typed_into_its_forms_first()
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var asked = 0;
        other.State.BeforeWrite += _ => { asked++; return null; };

        Assert.False(await other.Lifecycle.CloseRefusedAsync());
        Assert.Equal(1, asked);

        other.State.BeforeWrite += _ => "Kein gültiges Datum.";
        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.Equal("Kein gültiges Datum.", other.State.Notice?.Text);
    }

    /// <summary>
    /// Review 2026-12-21 (M3): Alt+F4 while a value was being typed in a cell closed the window, and the value was gone. A page
    /// that does not answer holds the window for two seconds only.
    /// </summary>
    [Fact]
    public async Task A_window_in_which_a_value_is_being_typed_does_not_close()
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        other.Window.Typing = () => Task.FromResult(true);

        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.Equal(ShellText.Satellite_RefusedTyping, other.State.Notice?.Text);

        other.Window.Typing = () => new TaskCompletionSource<bool>().Task; // never answers
        var closing = other.Lifecycle.CloseRefusedAsync();
        Assert.False(closing.IsCompleted);
        _app.Time.Advance(WorkspaceLifecycle.TypingAnswer);
        Assert.False(await closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Code review 2026-12-21: closing a window builds the views of its connections' tab windows anew – a value typed there was
    /// gone. A tab window of another window's connection does not hold it.
    /// </summary>
    [Fact]
    public async Task A_window_does_not_close_while_a_value_is_typed_in_a_tab_window_of_its_connection()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var elsewhere = _app.Shell.ShowInOwnWindow(_app.Shell.OpenTable(TestApp.Kunden)!)!;
        elsewhere.Typing = () => Task.FromResult(true);
        await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var tab = other.State.OpenTable(TestApp.Kunden)!;
        var satellite = other.State.ShowInOwnWindow(tab)!;
        satellite.Typing = () => Task.FromResult(true);

        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.Equal(TextFormat.Format(ShellText.Window_CloseRefusedTyping, tab.Caption), other.State.Notice?.Text);

        satellite.Typing = () => Task.FromResult(false);
        Assert.False(await other.Lifecycle.CloseRefusedAsync());
    }

    /// <summary>
    /// Code review 2026-12-21: "Schema neu laden" and DDL said what came of it in the window they started in, although the
    /// connection had moved while the schema was read – its tabs there were not reloaded either.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_schema_reload_that_ends_after_a_move_reports_in_the_new_window(bool ddl)
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        var other = _app.OpenWindow();
        var reloaded = 0;
        other.State.TabCommandRequested += (t, command) => reloaded += t == tab && command == TabCommand.Reload ? 1 : 0;
        // Reading the schema is where the connection moves.
        _app.FailSchemaRead = () =>
        {
            _app.Lifecycle.MoveToWindow(test, other.Window);
            return !ddl ? new DatabaseException("no rights", "ORA-01031") : null;
        };

        if (ddl)
        {
            await _app.Lifecycle.Statements.FinishAsync(tab.WorkspaceId, wrote: false, changedSchema: true);
            Assert.Equal(SqlEditorText.SqlView_SchemaReloaded, other.State.Notice?.Text);
            Assert.Equal(1, reloaded);
        }
        else
        {
            var error = await _app.Lifecycle.ReloadSchemaAsync(test);
            Assert.NotNull(error);
            Assert.Equal(TextFormat.Format(SchemaViewText.Explorer_SchemaNotReloaded, error.Display), other.State.Notice?.Text);
        }

        Assert.Same(other.Window, _app.Hub.WindowOf(test));
        Assert.Null(_app.Shell.Notice);
    }

    /// <summary>Review WP-112: the menu "Move to window B" was left open while B closed.</summary>
    [Fact]
    public async Task A_connection_does_not_move_into_a_window_that_has_closed()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Hub.CloseWindow(other.Window);
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += window => focused = window;

        _app.Lifecycle.MoveToWindow(test, other.Window);

        Assert.Same(_app.Window, _app.Hub.WindowOf(test));
        Assert.Same(test, _app.Window.Current);
        Assert.Null(focused);
    }

    /// <summary>Review WP-112: a connection given back in the background ends its LINQ host after a while, like any hidden one.</summary>
    [Fact]
    public async Task A_connection_given_back_by_a_closed_window_counts_as_hidden_in_the_main_window()
    {
        var other = _app.OpenWindow();
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        Assert.Null(test.HiddenSince);

        _app.Hub.CloseWindow(other.Window);

        Assert.NotNull(test.HiddenSince);
        Assert.Null(dev.HiddenSince);
    }

    /// <summary>Review WP-112: a workspace closed just before its jump would make Idle the window's current connection.</summary>
    [Fact]
    public async Task Showing_a_connection_that_has_closed_changes_nothing()
    {
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.Hub.CloseAsync(test);
        _app.Pump();

        _app.Window.Show(test);
        _app.Window.Show(_app.Hub.Idle);

        Assert.Same(dev, _app.Window.Current);
    }

    /// <summary>Review WP-112: the jump from another window shows the connection in its window's explorer, not on its connections page.</summary>
    [Fact]
    public async Task Jumping_to_a_connection_of_another_window_shows_its_explorer_there()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        other.State.ShowConnections();

        _app.Window.Show(test);

        Assert.Equal(ShellPage.Explorer, other.State.Page);
    }

    /// <summary>Review WP-112: pending changes in another window count for the exit question of the main window.</summary>
    [Fact]
    public async Task Pending_changes_in_another_window_hold_the_exit()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        Assert.True(_app.Lifecycle.CanExit);

        _app.AddPendingWork(test);

        Assert.False(_app.Lifecycle.CanExit);
    }

    /// <summary>Review WP-112: moving from a third window takes the typed values of the connection's own window.</summary>
    [Fact]
    public async Task Moving_from_a_third_window_asks_the_forms_of_the_connections_window()
    {
        var other = _app.OpenWindow();
        var third = _app.OpenWindow();
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        other.State.BeforeWrite += _ => "Kein gültiges Datum.";

        third.Lifecycle.MoveToWindow(test, third.Window);

        Assert.Same(other.Window, _app.Hub.WindowOf(test));
        Assert.Equal("Kein gültiges Datum.", third.State.Notice?.Text);
    }

    [Fact]
    public async Task The_palette_offers_to_switch_to_every_other_window_and_to_move_only_a_connected_connection()
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var windows = _app.Hub.Windows;

        var empty = QuickPaletteSearch.WindowCommands(null, _app.Window, windows);
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var connected = QuickPaletteSearch.WindowCommands(null, _app.Window, windows);

        Assert.Equal([(other.Window, false)], empty.Select(c => (c.Target, c.Move)));
        Assert.Equal([(other.Window, false), (other.Window, true)], connected.Select(c => (c.Target, c.Move)));
        Assert.All(connected, c => Assert.Contains("Test", c.Label));
        Assert.Single(QuickPaletteSearch.WindowCommands("versch", _app.Window, windows), c => c.Move);
    }

    /// <summary>Decision of the user 2026-12-10: only the main window starts; the window comes back with its connection.</summary>
    [Fact]
    public async Task Connecting_in_the_main_window_a_connection_last_in_a_closed_window_opens_that_window_again()
    {
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var prod = TestApp.Profile("Prod");
        _app.Secrets.SetPassword(prod.Id, "pw");
        var remembered = Guid.NewGuid();
        _app.Hub.RememberedWindowOf = id => id == prod.Id ? remembered : null;

        _app.Shell.Connect(prod);
        _app.Pump();

        var reopened = Assert.Single(_app.Hub.Windows, w => !w.IsMain);
        Assert.Equal(remembered, reopened.Id);
        Assert.Null(_app.Hub.Find(prod.Id)); // its own shell connects it, with its dialogs, once it has started

        _app.OpenWindow(reopened); // the host's native window: its shell starts
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Hub.Find(prod.Id) is { Active.IsConnected: true }; }, "Prod connected");
        Assert.Same(reopened, _app.Hub.WindowOf(_app.Hub.Find(prod.Id)!));
    }

    /// <summary>Decision of the user 2026-12-10: a link from outside for a connection not open goes to the window used last.</summary>
    [Fact]
    public async Task A_link_for_a_connection_not_open_opens_in_the_window_used_last()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = TestApp.Profile("Test");
        _app.Secrets.SetPassword(test.Id, "pw");
        _app.Hub.LastFocused = other.Window;
        var link = new TableLink("Test", null, "APP_USER", "KUNDEN", [], [], TabMode.Data);

        Assert.True(_app.Shell.HandOverLink(test, link));
        await Wait.UntilAsync(() => { _app.Pump(); return other.State.Tabs.OfType<TableTab>().Any(); }, "the link's tab");

        Assert.Same(other.Window, _app.Hub.WindowOf(_app.Hub.Find(test.Id)!));
        Assert.Equal("KUNDEN", Assert.Single(other.State.Tabs.OfType<TableTab>()).Table.Name);
        Assert.Empty(_app.Shell.Tabs.OfType<TableTab>());
    }

    [Fact]
    public async Task A_second_connection_of_a_remembered_window_joins_it_while_a_connection_from_another_window_stays_there()
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Prod"));
        var test = TestApp.Profile("Test");
        var abnahme = TestApp.Profile("Abnahme");
        _app.Secrets.SetPassword(test.Id, "pw");
        _app.Secrets.SetPassword(abnahme.Id, "pw");
        _app.Hub.RememberedWindowOf = _ => other.Window.Id;

        _app.Shell.Connect(test);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Hub.Find(test.Id) is { Active.IsConnected: true }; }, "Test connected");
        other.State.Connect(abnahme);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Hub.Find(abnahme.Id) is { Active.IsConnected: true }; }, "Abnahme connected");

        Assert.Same(other.Window, _app.Hub.WindowOf(_app.Hub.Find(test.Id)!));
        Assert.Same(other.Window, _app.Hub.WindowOf(_app.Hub.Find(abnahme.Id)!));
        Assert.Empty(_app.Window.Open);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
