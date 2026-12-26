using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Links;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Which window an action, a question and a connection go to (WP-112; review 3.83.0 windows): the one the connection is in, or was
/// in last – never a closed one.
/// </summary>
public sealed class WindowRoutingTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>A14: edited in the main window, it came back there instead of where it was.</summary>
    [Fact]
    public async Task Reconnecting_after_an_edit_from_another_window_leaves_the_connection_in_its_window()
    {
        var other = _app.OpenWindow();
        var profile = TestApp.Profile("Test");
        await _app.Connections.SaveAsync(profile, "pw", Ct);
        await _app.OpenInAsync(other.Window, profile);
        var changed = profile with { ReadOnly = true };
        await _app.Connections.SaveAsync(changed, null, Ct); // the dialog of the main window

        await _app.Lifecycle.ReconnectChangedAsync(changed);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Hub.Find(profile.Id) is { Active.IsConnected: true }; }, "connected again");

        Assert.Same(other.Window, _app.Hub.WindowOf(profile.Id));
    }

    /// <summary>A14: its window closed while its sessions did – it was open, and nowhere to be seen.</summary>
    [Fact]
    public async Task A_connection_never_lands_in_a_closed_window()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var profile = TestApp.Profile("Test");
        await _app.OpenInAsync(other.Window, profile);
        var (atIt, closing) = (new TaskCompletionSource(), new TaskCompletionSource());
        _app.OnClose = () =>
        {
            atIt.TrySetResult();
            return closing.Task;
        };
        var reconnecting = other.Lifecycle.ReconnectChangedAsync(profile);
        await atIt.Task.WaitAsync(Wait.Limit, Ct); // until then it waits for the files, and the window stays
        var refused = await other.Lifecycle.CloseRefusedAsync();
        _app.Hub.CloseWindow(other.Window);
        other.Dispose();

        _app.OnClose = null;
        closing.SetResult(); // before the asserts: the app waits for it when it is disposed
        Assert.False(refused);
        await reconnecting.WaitAsync(Wait.Limit, Ct);

        Assert.True(_app.Hub.IsOpen(_app.Hub.WindowOf(profile.Id)!));
    }

    /// <summary>A15: that window came forward, and the question appeared nowhere.</summary>
    [Fact]
    public async Task Unlocking_a_workspace_of_another_window_asks_there()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var prod = await _app.OpenInAsync(other.Window, TestApp.Profile("Prod", ConnectionKind.Prod));
        var id = prod.Workspaces.Active!.Id;

        _app.Lifecycle.RequestUnlock(id);

        Assert.Equal((null, id), (_app.Shell.PendingUnlock, other.State.PendingUnlock));
    }

    /// <summary>A15: the answer acted on the former window (ADR 0065).</summary>
    [Fact]
    public async Task An_open_question_keeps_the_connection_where_it_is()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(test);
        _app.Lifecycle.RequestRollback(_app.WorkspaceOf(test));

        other.Lifecycle.MoveToWindow(test, other.Window);

        Assert.True(_app.Hub.WindowOf(test).IsMain);
        _app.Lifecycle.CancelConfirmation();
        other.Lifecycle.MoveToWindow(test, other.Window);
        Assert.False(_app.Hub.WindowOf(test).IsMain);
    }

    /// <summary>A15: its dialog went with the connection shown.</summary>
    [Fact]
    public async Task The_unlock_question_does_not_come_back_by_itself()
    {
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        _app.Lifecycle.RequestUnlock(prod.Workspaces.Active!.Id);
        _app.Window.Show(dev);
        _app.Pump();
        _app.Window.Show(prod);
        _app.Pump();

        Assert.Null(_app.Shell.PendingUnlock);
    }

    /// <summary>A7: moving builds the grid anew.</summary>
    [Fact]
    public async Task The_key_for_a_new_window_does_not_drop_a_cell_being_edited()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));

        _app.Controller.RunAction(ShortcutAction.OpenInNewWindow, cellEditing: true);
        _app.Pump();

        Assert.True(_app.Hub.WindowOf(scope).IsMain);
    }

    /// <summary>A7: quitting asks every page, also those of the other windows and of tabs in windows of their own.</summary>
    [Theory]
    [InlineData("main")]
    [InlineData("other")]
    [InlineData("tab")]
    public async Task Quitting_waits_while_a_value_is_being_typed(string where)
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var satellite = other.State.ShowInOwnWindow(other.State.OpenSql()!)!;
        var typing = true;
        Func<Task<bool>> answer = () => Task.FromResult(typing);
        (_app.Window.Typing, other.Window.Typing, satellite.Typing) = (where == "main" ? answer : null, where == "other" ? answer : null, where == "tab" ? answer : null);
        var approved = 0;
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += w => focused = w;

        await _app.Lifecycle.RequestExitAsync(() => approved++);

        Assert.Equal(0, approved);
        Assert.NotNull(_app.Shell.Notice);
        Assert.Same(where switch { "main" => _app.Window, "other" => other.Window, _ => null }, focused);
        typing = false;
        await _app.Lifecycle.RequestExitAsync(() => approved++);
        Assert.Equal(1, approved);
    }

    /// <summary>The user cancels while the session opens. It is held until then: opened at once, the fake's session won against the cancel under load.</summary>
    private async Task ConnectCancelledAsync(ConnectionScope scope, ConnectionProfile profile)
    {
        var cancelled = new ManualResetEventSlim(); // not disposed: the opening may still be waiting on it
        _app.FailOpen = () =>
        {
            cancelled.Wait(Wait.Limit);
            return new OperationCanceledException();
        };
        await scope.Active.ConnectAsync(profile, new CancellationToken(true));
        _app.FailOpen = null;
        cancelled.Set();
    }

    /// <summary>A21: only a failure dropped it.</summary>
    [Fact]
    public async Task A_script_waiting_for_a_cancelled_connect_does_not_open_later()
    {
        var profile = TestApp.Profile("Test");
        _app.Secrets.SetPassword(profile.Id, "pw");
        var scope = _app.Window.Show(profile);
        _app.Pump();
        _app.Shell.OpenSqlIn(profile.Id, "SELECT 1 FROM dual");
        await ConnectCancelledAsync(scope, profile);
        Assert.Equal(ConnectionStatus.Disconnected, scope.Active.Status);
        _app.Pump();

        await _app.OpenAsync(profile);

        Assert.Empty(_app.Shell.AllWorkspaces.SelectMany(w => w.Tabs).OfType<SqlTab>());
    }

    /// <summary>A24: the click did nothing, each time.</summary>
    [Fact]
    public void A_window_that_does_not_open_does_not_swallow_the_connect()
    {
        var profile = TestApp.Profile("Test");
        _app.Secrets.SetPassword(profile.Id, "pw");
        var remembered = Guid.NewGuid();
        _app.Hub.RememberedWindowOf = _ => remembered;
        _app.Hub.Changed += () =>
        {
            foreach (var window in _app.Hub.Windows.Where(w => !w.IsMain && w.Controller is null).ToList())
            {
                _app.Hub.CloseWindow(window); // what the host does when the native window fails
            }
        };

        _app.Shell.Connect(profile);
        _app.Pump();

        Assert.NotNull(_app.Hub.Find(profile.Id));
    }

    /// <summary>A24: "Open in new window" and a move say so.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_window_that_does_not_open_is_said(bool open)
    {
        var profile = TestApp.Profile("Test");
        if (open)
        {
            await _app.OpenAsync(profile);
        }

        _app.Hub.Changed += () =>
        {
            foreach (var window in _app.Hub.Windows.Where(w => !w.IsMain).ToList())
            {
                _app.Hub.CloseWindow(window);
            }
        };

        _app.Lifecycle.OpenInNewWindow(profile);

        Assert.Equal(ShellText.Window_NotOpened, _app.Shell.Notice?.Text);
        Assert.Equal(open, _app.Hub.Find(profile.Id) is not null);
    }

    /// <summary>A26: work that outlives the page reported to the one gone.</summary>
    [Fact]
    public async Task The_old_controller_finds_the_state_of_the_page_loaded_anew()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var old = _app.Lifecycle;
        _app.Controller.Dispose();
        var reloaded = _app.OpenWindow(_app.Hub.MainWindow);
        _app.Pump();

        Assert.Same(reloaded.State, old.ShellOf(scope));
    }

    /// <summary>A30: menus and pages opened it here and forgot its place. What waits for the connection goes along, a link like a script.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connecting_from_a_page_goes_to_the_remembered_window(bool link)
    {
        var profile = TestApp.Profile("Test");
        _app.Secrets.SetPassword(profile.Id, "pw");
        var remembered = Guid.NewGuid();
        _app.Hub.RememberedWindowOf = _ => remembered;

        if (link)
        {
            _app.Shell.OpenLinkIn(profile.Id, new TableLink(null, null, TestApp.Kunden.Owner, TestApp.Kunden.Name, [], []));
        }
        else
        {
            _app.Shell.OpenSqlIn(profile.Id, "SELECT 1 FROM dual"); // as "Compare" and "App statements" do
        }

        await _app.Lifecycle.ConnectAsync(profile);

        var window = Assert.Single(_app.Hub.Windows, w => w.Id == remembered);
        var there = _app.OpenWindow(window);
        await Wait.UntilAsync(() => { _app.Pump(); return there.State.Tabs.Any(); }, "what waited opened there");
        Assert.Equal(link, there.State.Tabs.Single() is TableTab);
        _app.Shell.ShowExplorer();
        Assert.Empty(_app.Shell.Tabs); // and not here as well
    }

    /// <summary>A32: it counted as the environment it was opened with.</summary>
    [Fact]
    public async Task After_a_cancelled_reconnect_the_saved_environment_counts()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var prod = profile with { Kind = ConnectionKind.Prod, ReadOnly = true };
        _app.Hub.UseSaved([prod]);
        scope.Active.ReportLost(TestApp.LostError());
        scope.Active.BeginReconnect();
        await ConnectCancelledAsync(scope, prod);

        Assert.True(scope.Profile!.IsProduction);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task A_closed_window_is_reported_once_its_connections_are_back()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var reported = new List<bool>();
        _app.Hub.Changed += () => reported.Add(_app.Window.Owns(test) && !_app.Hub.Windows.Contains(other.Window));

        _app.Hub.CloseWindow(other.Window);

        Assert.Contains(true, reported); // the main window's shell and its title follow only this event
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task Two_connections_of_a_remembered_window_open_it_once()
    {
        var (prod, test) = (TestApp.Profile("Prod"), TestApp.Profile("Test"));
        _app.Secrets.SetPassword(prod.Id, "pw");
        _app.Secrets.SetPassword(test.Id, "pw");
        var remembered = Guid.NewGuid();
        _app.Hub.RememberedWindowOf = _ => remembered;

        _app.Shell.Connect(prod);
        _app.Shell.Connect(test); // its shell has not started yet

        var reopened = Assert.Single(_app.Hub.Windows, w => !w.IsMain);
        _app.OpenWindow(reopened);
        await Wait.UntilAsync(() => { _app.Pump(); return reopened.Open.Count(s => s.Active.IsConnected) == 2; }, "both connected there");
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public async Task What_waited_for_the_shell_runs_once_not_again_when_the_page_loads_anew()
    {
        var test = TestApp.Profile("Test");
        _app.Secrets.SetPassword(test.Id, "pw");
        _app.Lifecycle.OpenInNewWindow(test);
        var window = Assert.Single(_app.Hub.Windows, w => !w.IsMain);
        var first = _app.OpenWindow(window);
        await Wait.UntilAsync(() => { _app.Pump(); return _app.Hub.Find(test.Id) is { Active.IsConnected: true }; }, "connected");
        Assert.Same(window, _app.Hub.WindowOf(test.Id));
        await first.Lifecycle.DisconnectAsync(_app.Hub.Find(test.Id)!);
        first.Dispose();

        _app.OpenWindow(window); // the page loaded anew
        _app.Pump();

        Assert.Null(_app.Hub.Find(test.Id));
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public async Task The_old_shell_ending_after_the_new_one_started_leaves_the_window_to_the_new_one()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var window = _app.Hub.OpenWindow();
        var old = _app.OpenWindow(window);
        var anew = _app.OpenWindow(window);

        old.Dispose();

        Assert.Same(anew, window.Controller);
    }

    /// <summary>Review 3.83.0 windows, C8.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_export_or_a_waiting_question_of_any_connection_holds_its_window_and_its_tabs(bool export)
    {
        var other = _app.OpenWindow();
        await _app.OpenInAsync(other.Window, TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test")); // the second one
        var tab = _app.AddPendingWork(test);
        var satellite = other.State.ShowInOwnWindow(other.State.OpenSql()!)!;
        if (export)
        {
            _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null, workspaceId: tab.WorkspaceId);
        }
        else
        {
            var operation = Assert.Single(tab.Changes!.PendingOperations());
            lock (_app.Shell.Work.Halts)
            {
                _app.Shell.Work.Halts.Add(new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, new ConcurrencyConflictException(operation, []), null));
            }
        }

        other.Lifecycle.MoveToWindow(test, _app.Window);
        Assert.Same(other.Window, _app.Hub.WindowOf(test));
        Assert.True(await other.Lifecycle.CloseRefusedAsync());
        Assert.Null(other.Lifecycle.ShowInOwnWindow(tab));
        Assert.True(other.Lifecycle.SatelliteCloseRefused(satellite));
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task A_link_for_a_connection_of_another_window_opens_there()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));

        _app.Shell.OpenLinkIn(test.Id, new TableLink("Test", null, "APP_USER", "KUNDEN", [], [], TabMode.Data));

        Assert.Single(other.State.Tabs.OfType<TableTab>());
        Assert.Empty(_app.Shell.Tabs);
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task A_link_goes_to_the_remembered_window_before_the_one_used_last_and_never_into_a_closed_one()
    {
        var (last, remembered) = (_app.OpenWindow(), _app.OpenWindow());
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = TestApp.Profile("Test");
        _app.Secrets.SetPassword(test.Id, "pw");
        _app.Hub.LastFocused = last.Window;
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;
        var link = new TableLink("Test", null, "APP_USER", "KUNDEN", [], [], TabMode.Data);
        _app.Hub.CloseWindow(last.Window);
        Assert.False(_app.Shell.HandOverLink(test, link)); // the window used last has closed: here
        _app.Hub.RememberedWindowOf = _ => remembered.Window.Id;

        Assert.True(_app.Shell.HandOverLink(test, link));

        Assert.Same(remembered.Window, forward);
        await Wait.UntilAsync(() => { _app.Pump(); return remembered.State.Tabs.OfType<TableTab>().Any(); }, "the link's tab");
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task A_moved_connection_reports_only_to_its_new_window()
    {
        var other = _app.OpenWindow();
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, Ct);
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Lifecycle.MoveToWindow(test, other.Window);
        _app.Pump();
        _app.FailOpen = () => new DatabaseException("TNS:no listener", "ORA-12541");

        test.Active.ReportLost(TestApp.LostError());
        _app.Pump();

        Assert.NotNull(other.Reconnect.RunOf(test));
        Assert.Null(_app.Controller.Reconnect.RunOf(test));
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task A_connection_closed_while_the_menu_was_open_does_not_move()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.Hub.CloseAsync(test);

        _app.Lifecycle.MoveToWindow(test, other.Window);

        Assert.Null(other.Window.Current);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task Connecting_from_a_page_a_connection_of_another_window_brings_that_window_forward()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;

        await _app.Lifecycle.ConnectAsync(test.Profile!);

        Assert.Same(other.Window, forward);
    }

    /// <summary>Review 3.83.0 windows, C11.</summary>
    [Fact]
    public async Task An_agents_request_is_told_and_asked_in_the_window_of_its_connection()
    {
        var other = _app.OpenWindow();
        var profile = TestApp.Profile("Test") with { AgentAccess = AgentAccess.Schema, AgentUi = true };
        await _app.Connections.SaveAsync(profile, null, Ct);
        await _app.OpenInAsync(other.Window, profile);
        var proposal = new AgentProposal(profile.Id, TestApp.Kunden.Ref, ["ID"], [new AgentProposedRow(AgentChangeKind.Delete, ["1"], [])], "because");

        _app.Controller.HandleAgentRequest(new AgentUiRequest(new AgentSqlRequest(profile.Id, "SELECT 1 FROM dual", 1, 0)));
        _app.Controller.HandleAgentRequest(new AgentUiRequest(proposal));

        Assert.NotNull(other.State.Notice);
        Assert.Null(_app.Shell.Notice);
        Assert.NotNull(other.Lifecycle.AgentProposal);
        Assert.Null(_app.Lifecycle.AgentProposal);
    }

    /// <summary>Invariant of ADR 0008 and 0065: moving and a closed window change neither what is unlocked nor what is locked.</summary>
    [Fact]
    public async Task A_move_keeps_what_the_user_unlocked_and_what_is_locked()
    {
        var other = _app.OpenWindow();
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var unlocked = prod.Workspaces.Active!.Id;
        await _app.Lifecycle.UnlockAsync(unlocked);
        var locked = (await prod.Workspaces.CreateAsync()).Id;
        _app.Pump();

        _app.Lifecycle.MoveToWindow(prod, other.Window);
        _app.Pump();
        Assert.Equal((true, false), (prod.Workspaces.IsWritable(unlocked), prod.Workspaces.IsWritable(locked)));

        _app.Hub.CloseWindow(other.Window);
        _app.Pump();
        Assert.Equal((true, false), (prod.Workspaces.IsWritable(unlocked), prod.Workspaces.IsWritable(locked)));
    }

    /// <summary>A14: the hub's own rule, whoever asks – a password dialog answered as its window closed, for example.</summary>
    [Fact]
    public void A_closed_window_opens_nothing()
    {
        var window = _app.Hub.OpenWindow();
        _app.Hub.CloseWindow(window);

        var scope = window.Show(TestApp.Profile("Test"));

        Assert.Same(_app.Hub.MainWindow, _app.Hub.WindowOf(scope));
        Assert.Same(scope, _app.Hub.MainWindow.Current);
    }
}
