using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Display;
using FerretSharp.Core.Resources;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>
/// The LINQ console with the commands of a run (deep review 3.83.0 SQL run): which one is shown, asked about and written, and what the
/// tab still knows of it. The helper process is not needed: a run's result is put into the tab.
/// </summary>
public sealed class LinqViewTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private ConnectionScope _scope = null!;
    private LinqTab _tab = null!;
    private IRenderedComponent<LinqView> _view = null!;

    public LinqViewTests()
    {
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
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

    private static CapturedCommand Write(string sql) => new(LinqProtocol.NonQuery, sql, []);

    private static CapturedCommand Query(string sql) => new(LinqProtocol.Reader, sql, []);

    private static LinqRunResult Result(params CapturedCommand[] commands) => new([], [], commands, null, null, TimeSpan.Zero);

    private async Task OpenAsync(ConnectionKind? kind, params CapturedCommand[] commands)
    {
        _scope = await App.OpenAsync(TestApp.Profile("ERP", kind));
        var workspace = App.WorkspaceOf(_scope);
        if (kind is not null)
        {
            await _scope.Workspaces.UnlockAsync(workspace.WorkspaceId, Ct);
        }

        _tab = new LinqTab(workspace.WorkspaceId, "LINQ 1") { LastRun = Result(commands) };
        workspace.Add(_tab);
        Show();
    }

    private void Show() => _view = Render<LinqView>(p => p.Add(v => v.Tab, _tab).AddCascadingValue(_scope.Workspaces).AddCascadingValue(_scope.Active)
        .AddCascadingValue(_scope.Presentations).AddCascadingValue(_scope.Linq).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

    private Task PressWriteAsync() => _view.Find("button.danger-solid").ClickAsync(new MouseEventArgs());

    private Task ChooseAsync(int command) => _view.FindAll(".linq-commands .chip-btn")[command].ClickAsync(new MouseEventArgs());

    private IReadOnlyList<string> Wrote => [.. App.Editors.SelectMany(e => e.Actions).SelectMany(a => a.Statements).Select(s => s.Sql)];

    /// <summary>
    /// A14: after a look at another command, or in a view built anew, the written one was offered again – x = x + 1 twice. The chosen
    /// command is written, and its table tabs reload.
    /// </summary>
    [Fact]
    public async Task A_written_command_stays_written_until_another_run()
    {
        await OpenAsync(null, Write("UPDATE t SET x = 1 WHERE a = 1"), Write("UPDATE t SET x = x + 1 WHERE a = 2"));
        var table = App.AddPendingWork(_scope);
        var reloads = 0;
        App.Shell.TabCommandRequested += (tab, command) => reloads += tab == table && command == TabCommand.ReloadAfterTyping ? 1 : 0;
        await ChooseAsync(1);

        await PressWriteAsync();
        Assert.Equal(["UPDATE t SET x = x + 1 WHERE a = 2"], Wrote);
        Assert.Equal(1, reloads);
        await ChooseAsync(0);
        Assert.False(_view.HasComponent<WriteOutcome>());
        await ChooseAsync(1);
        Assert.True(_view.HasComponent<WriteOutcome>());
        await DisposeComponentsAsync();
        Show();
        Assert.True(_view.HasComponent<WriteOutcome>());

        _tab.LastRun = Result(Write("UPDATE t SET x = x + 1 WHERE a = 2"), Write("UPDATE t SET x = x + 1 WHERE a = 2"));
        _view.Render();
        Assert.False(_view.HasComponent<WriteOutcome>());
    }

    /// <summary>Writing reads the grids of the workspace anew: not while a value is being typed in a tab's own window.</summary>
    [Fact]
    public async Task A_command_waits_for_a_value_typed_in_another_window()
    {
        await OpenAsync(null, Write("UPDATE t SET x = 1 WHERE a = 1"));
        var typing = true;
        App.Shell.ShowInOwnWindow(App.AddPendingWork(_scope))!.Typing = () => Task.FromResult(typing);

        await PressWriteAsync();
        Assert.Empty(Wrote);

        typing = false;
        await PressWriteAsync();
        Assert.Single(Wrote);
    }

    /// <summary>The other window may take a moment to answer: a second click wrote twice, a closed tab wrote after all.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_another_window_is_asked_the_tab_is_busy_and_closed_it_writes_nothing(bool close)
    {
        await OpenAsync(null, Write("UPDATE t SET x = x + 1"));
        var answer = new TaskCompletionSource<bool>();
        App.Shell.ShowInOwnWindow(App.AddPendingWork(_scope))!.Typing = () => answer.Task;

        var writing = PressWriteAsync();
        Assert.Empty(_view.FindAll("button.danger-solid:not([disabled])"));
        if (close)
        {
            await DisposeComponentsAsync();
        }

        answer.SetResult(false);
        await writing;

        Assert.Equal(close ? 0 : 1, Wrote.Count);
    }

    /// <summary>A20: the question named neither the statement nor that it hits every row, and wrote what the tab held when it was answered.</summary>
    [Fact]
    public async Task Prod_asks_with_the_statement_and_writes_that_one()
    {
        await OpenAsync(ConnectionKind.Prod, Write("DELETE FROM alt"));

        await PressWriteAsync();
        var dialog = _view.FindComponent<ConfirmDialog>();
        Assert.Equal("DELETE FROM alt", dialog.FindComponent<SqlCode>().Instance.Sql);
        Assert.Contains(SqlEditorText.SqlView_AllRows, dialog.Markup, StringComparison.Ordinal);
        Assert.Empty(Wrote);
        _tab.LastRun = Result(Write("DELETE FROM neu"));
        await _view.InvokeAsync(() => dialog.Instance.OnConfirm.InvokeAsync());

        Assert.Equal(["DELETE FROM alt"], Wrote);
    }

    /// <summary>A18: a ";" inside made the session's guard throw, and "Reload" ran the same again: the code was out of reach.</summary>
    [Fact]
    public async Task A_command_with_a_semicolon_inside_is_shown_with_the_reason()
    {
        await OpenAsync(null, Query("SELECT k.ID FROM (\nSELECT * FROM KUNDEN;\n) k"));

        Assert.Equal(QueryText.LinqRejectSemicolon, _view.Find(".linq-notice").TextContent);
        Assert.Empty(_view.FindAll("button.danger-solid"));
    }

    /// <summary>"Cancel" reaches the statement, and so does a session that was disconnected: something is said both times (A28).</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Cancelling_ends_the_command_and_says_so(bool write, bool disconnected)
    {
        var hold = new TaskCompletionSource<Core.Data.SqlPage>();
        App.ReadSql = (_, ct) => hold.Task.WaitAsync(ct);
        App.OnExecute = () => hold.Task;
        await OpenAsync(null, write ? Write("DELETE FROM t WHERE a = 1") : Query("SELECT 1 FROM t"));
        var writing = write ? PressWriteAsync() : Task.CompletedTask;
        await _view.WaitForAssertionAsync(() => Assert.True(_view.HasComponent<RunProgress>()));
        Assert.True(App.Shell.Work.HasRun(_tab.WorkspaceId));

        if (disconnected)
        {
            hold.SetCanceled(Ct); // the session was given up, not the run
        }
        else
        {
            await _view.InvokeAsync(() => _view.FindComponent<RunProgress>().Instance.OnCancel.InvokeAsync());
        }

        await writing.WaitAsync(Wait.Limit, Ct);
        await _view.WaitForAssertionAsync(() => Assert.Contains(
            write ? SqlEditorText.Run_CanceledWriteUndone : SqlEditorText.Linq_QueryCanceled, _view.Markup, StringComparison.Ordinal));
        Assert.Empty(Wrote);
        Assert.False(_tab.Runs.IsBusy);
    }
}
