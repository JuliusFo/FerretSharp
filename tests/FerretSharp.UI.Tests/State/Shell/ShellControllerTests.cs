using FerretSharp.Core.Settings;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The shell's wiring outside the component (review 3.76.0 structure, A14, A18): a global action runs through the same table
/// that decides whether it can, and the side pages go back where they were opened from.
/// </summary>
public sealed class ShellControllerTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>An action that cannot run now does nothing; one that can runs – also with the quick open box in front.</summary>
    [Fact]
    public async Task An_action_runs_only_where_its_rule_lets_it()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));

        _app.Controller.RunAction(ShortcutAction.NewSql); // the connections page is shown, not the explorer
        Assert.Null(_app.Shell.ActiveTab);

        _app.Shell.ShowExplorer();
        _app.Shell.TogglePalette(commands: false);
        _app.Controller.RunAction(ShortcutAction.NewSql);

        Assert.IsType<SqlTab>(_app.Shell.ActiveTab);
        Assert.Null(_app.Shell.Palette);
    }

    /// <summary>
    /// small-ddl-search: Ctrl+F in a view without a search says so; every other key that cannot run stays silent, and so
    /// does Ctrl+F where there is no tab at all.
    /// </summary>
    [Fact]
    public async Task Find_where_nothing_is_found_says_so_other_keys_stay_silent()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Controller.RunAction(ShortcutAction.FindColumn); // the connections page, no tab
        Assert.Null(_app.Shell.Notice);

        _app.Shell.ShowExplorer();
        _app.Shell.OpenNewTable(scope.Active.Schema!.Owner);
        _app.Controller.RunAction(ShortcutAction.ApplyFilters);
        Assert.Null(_app.Shell.Notice);

        _app.Controller.RunAction(ShortcutAction.FindColumn);
        Assert.Equal("Nicht in diesem Tab.", _app.Shell.Notice?.Text);
    }

    /// <summary>Review 3.83.0, C2: "write" wired to the commit would have passed every test – the rules say when a key acts, not what it does.</summary>
    [Theory]
    [InlineData(ShortcutAction.Flush)]
    [InlineData(ShortcutAction.Commit)]
    public async Task The_write_key_writes_and_the_commit_key_commits(ShortcutAction action)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        _app.Shell.ShowExplorer();

        _app.Controller.RunAction(action);
        await Wait.UntilAsync(() =>
        {
            _app.Pump();
            return tab.Changes!.PendingCount == 0 && !_app.Editing.IsBusy(tab.WorkspaceId);
        }, "written");

        Assert.Equal(action == ShortcutAction.Commit ? 1 : 0, _app.Editors.Sum(e => e.Commits));
        Assert.Equal(action == ShortcutAction.Flush, _app.Editors.Any(e => e.Actions.Count > 0)); // still open, to be taken back
    }

    [Fact]
    public async Task A_side_page_goes_back_where_it_was_opened_from_and_its_button_toggles_it()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.ShowExplorer();

        _app.Shell.ToggleSidePage(ShellPage.Settings, scope.Active);
        _app.Shell.ToggleSidePage(ShellPage.Report, scope.Active); // from one side page to another
        _app.Shell.ToggleSidePage(ShellPage.Report, scope.Active);
        Assert.Equal(ShellPage.Explorer, _app.Shell.Page);

        _app.Shell.ShowModel();
        _app.Shell.ToggleSidePage(ShellPage.AppStatements, scope.Active);
        _app.Shell.ToggleSidePage(ShellPage.ServerLoad, scope.Active);
        _app.Shell.LeaveSidePage(scope.Active);
        Assert.Equal(ShellPage.Model, _app.Shell.Page);

        _app.Shell.ToggleSidePage(ShellPage.Compare, scope.Active);
        await scope.Active.DisconnectAsync();
        _app.Shell.LeaveSidePage(scope.Active);
        Assert.Equal(ShellPage.Connections, _app.Shell.Page); // the model page only while connected
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>
    /// Review 3.83.0 windows, A10: a page loaded anew after a crash finds the changes not written yet – so nothing is asked before
    /// (the question said they would be lost, and "discard" discarded nothing).
    /// </summary>
    [Fact]
    public async Task A_page_loaded_anew_keeps_the_pending_changes()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        _app.Controller.Dispose();

        var anew = _app.OpenWindow(_app.Hub.MainWindow);
        _app.Pump();

        Assert.Same(tab, Assert.Single(anew.State.Tabs));
        Assert.Equal(1, tab.Changes!.PendingCount);
    }

    [Fact]
    public async Task Reload_schema_by_key_asks_the_explorer_of_the_shown_connection()
    {
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.ShowExplorer();

        _app.Controller.RunAction(ShortcutAction.ReloadSchema, cellEditing: false);
        _app.Controller.RunAction(ShortcutAction.ReloadSchema, cellEditing: false);

        Assert.Equal((2, scope.Id), _app.Shell.SchemaReload);
    }

    /// <summary>Review 3.83.0 windows, C6.</summary>
    [Theory]
    [InlineData(ShortcutAction.CloseTab)]
    [InlineData(ShortcutAction.CloseAllTabs)]
    [InlineData(ShortcutAction.CloseOtherTabs)]
    [InlineData(ShortcutAction.TabInOwnWindow)]
    public async Task A_key_that_closes_or_moves_the_tab_knows_of_a_value_being_typed(ShortcutAction action)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.ShowExplorer();
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;

        _app.Controller.RunAction(action, cellEditing: true);

        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
        Assert.True(tab.InBar);
    }
}
