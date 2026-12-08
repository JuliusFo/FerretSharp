using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Closing a tab asks first if something would be lost: pending changes, a typed value, editor text.</summary>
public sealed class CloseTabTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    [Fact]
    public async Task A_table_tab_without_pending_changes_closes_at_once()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;

        _app.Lifecycle.CloseTab(tab);

        Assert.Null(_app.Lifecycle.ConfirmCloseTab);
        Assert.DoesNotContain(tab, _app.WorkspaceOf(scope).Tabs);
    }

    [Fact]
    public async Task Pending_changes_ask_first()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);

        _app.Lifecycle.CloseTab(tab, cellEditing: true);

        Assert.Equal(new CloseTabQuestion(tab, CloseTabLoss.PendingChanges), _app.Lifecycle.ConfirmCloseTab);
        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>
    /// R11 A3: a write of the workspace has taken the pending changes already – closing the tab "discarding" them left them
    /// written on the closed tab's tracker, and the commit took them. Checked before the question and after the answer.
    /// </summary>
    [Fact]
    public async Task Pending_changes_do_not_close_while_a_write_of_the_workspace_runs()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        _app.Lifecycle.CloseTab(tab);
        Assert.NotNull(_app.Lifecycle.ConfirmCloseTab);

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(scope.Workspaces.Active!.Id, CancellationToken.None);
        editor.HoldFlush = () => { reached.TrySetResult(); return held.Task; };
        var flush = _app.Editing.FlushAsync(_app.WorkspaceOf(scope));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        _app.Lifecycle.CloseTabConfirmed(tab); // the answer came while the write hung on its round trip
        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
        _app.Lifecycle.CloseTab(tab);
        _app.Lifecycle.CloseTabs(tab, TabCloseScope.All);
        Assert.Null(_app.Lifecycle.ConfirmCloseTab);
        Assert.Null(_app.Lifecycle.ConfirmCloseTabs);
        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
        Assert.StartsWith("Änderungen dieses Workspaces werden gerade geschrieben", _app.Shell.Notice?.Text);

        held.SetResult();
        Assert.True(await flush);
    }

    [Fact]
    public async Task A_value_being_typed_in_the_grid_asks_first()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;

        _app.Lifecycle.CloseTab(tab, cellEditing: true);

        Assert.Equal(new CloseTabQuestion(tab, CloseTabLoss.TypedValue), _app.Lifecycle.ConfirmCloseTab);
        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
    }

    [Fact]
    public async Task A_value_typed_in_the_form_asks_first_only_for_its_own_tab()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var withForm = _app.Shell.OpenTable(TestApp.Kunden)!;
        var other = _app.Shell.OpenFiltered(TestApp.Kunden, [])!; // a second KUNDEN tab
        _app.Shell.TypedValuesOf += tab => tab == withForm; // what RowFormPanel answers with a draft

        _app.Lifecycle.CloseTab(other);
        _app.Lifecycle.CloseTab(withForm);

        Assert.Equal(new CloseTabQuestion(withForm, CloseTabLoss.TypedValue), _app.Lifecycle.ConfirmCloseTab);
        Assert.Equal([withForm], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
    }

    /// <summary>
    /// WP-90 (decision of the user): the text of a SQL or LINQ tab comes back with "Reopen closed tab", so it closes without
    /// asking; only keys its editor has not reported yet (the shortcut and the ✕ ask shortcuts.js) are asked about.
    /// </summary>
    [Fact]
    public async Task Sql_and_linq_tabs_ask_only_for_keys_not_reported_yet()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var sql = _app.Shell.OpenSql()!;
        var linq = _app.Shell.OpenLinq()!;
        sql.Text = "SELECT * FROM KUNDEN";
        linq.Code = "Kunden.Take(10)";

        _app.Lifecycle.CloseTab(linq, cellEditing: true);
        Assert.Equal(new CloseTabQuestion(linq, CloseTabLoss.EditorText), _app.Lifecycle.ConfirmCloseTab);
        _app.Lifecycle.CancelConfirmation();

        _app.Lifecycle.CloseTab(sql);
        Assert.Null(_app.Lifecycle.ConfirmCloseTab);
        Assert.Equal([linq], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
