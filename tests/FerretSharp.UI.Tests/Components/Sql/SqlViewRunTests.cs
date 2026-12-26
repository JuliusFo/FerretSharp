using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>
/// A run of the SQL editor from the click to what the tab says afterwards (deep review 3.83.0 SQL run): which text and values run,
/// what is asked, what "Cancel" and closing stop, what follows. The rules themselves are in the core and in <c>State/</c>; here is
/// that the view keeps to them – 38 of 41 breaks in the views went unnoticed.
/// </summary>
public sealed class SqlViewRunTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private ConnectionScope _scope = null!;
    private SqlTab _tab = null!;
    private IRenderedComponent<SqlView> _view = null!;
    private BunitJSModuleInterop _monaco = null!;

    /// <summary>What Monaco holds when a run asks: text, start and end of the selection.</summary>
    private MonacoEditor.EditorRunContext _editor = null!;

    public SqlViewRunTests()
    {
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
        Services.AddSingleton(Substitute.For<IFileReveal>());
        Services.AddSingleton(App.History);
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new Core.Display.DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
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

    /// <param name="marked">The text with <c>|</c> at the cursor, or two around the selection.</param>
    private async Task OpenAsync(string marked, SqlVariable[]? variables = null, ConnectionKind? kind = null)
    {
        var parts = marked.Split('|');
        var text = string.Concat(parts);
        var start = parts.Length > 1 ? parts[0].Length : 0;
        _editor = new MonacoEditor.EditorRunContext(text, start, start + (parts.Length > 2 ? parts[1].Length : 0));
        _scope = await App.OpenAsync(TestApp.Profile("ERP", kind));
        var workspace = App.WorkspaceOf(_scope);
        if (kind is not null)
        {
            await _scope.Workspaces.UnlockAsync(workspace.WorkspaceId, Ct);
        }

        _tab = new SqlTab(workspace.WorkspaceId, "SQL 1") { Text = text, Variables = variables ?? [] };
        workspace.Add(_tab);
        _monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        _monaco.Setup<MonacoEditor.EditorRunContext?>("getRunContext", _ => true).SetResult(_editor);
        _view = Render<SqlView>(p => p.Add(v => v.Tab, _tab).AddCascadingValue(_scope.Workspaces).AddCascadingValue(_scope.Active)
            .AddCascadingValue(_scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));
    }

    private Task RunAsync() => _view.Find("button.btn.primary").ClickAsync(new MouseEventArgs());

    /// <summary>What a run throws on to the error boundary (bUnit has none): from the click itself, or later from its continuation.</summary>
    private async Task<Exception> EscapedAsync() => await Record.ExceptionAsync(RunAsync) ?? await Renderer.UnhandledException.WaitAsync(Wait.Limit, Ct);

    private Task RunScriptAsync() => _view.Find($"button.btn[title='{SqlEditorText.SqlView_RunScriptTitle}']").ClickAsync(new MouseEventArgs());

    private Task SetAsync(params SqlVariable[] variables) =>
        _view.InvokeAsync(() => _view.FindComponent<SqlVariablesEditor>().Instance.OnChange.InvokeAsync(variables));

    private Task ConfirmAsync() => _view.InvokeAsync(() => _view.FindComponent<ConfirmDialog>().Instance.OnConfirm.InvokeAsync());

    private static SqlVariable Id(string value) => new("id", SqlVariableType.Number, value);

    private IReadOnlyList<string> Wrote => [.. App.Editors.SelectMany(e => e.Actions).SelectMany(a => a.Statements).Select(s => s.Sql)];

    private IReadOnlyList<string> Ran => [.. _tab.Results.All.Select(r => r.Statement.Text)];

    // ---------- which text ----------

    [Theory]
    [InlineData("SELECT 1 FROM dual;\nSELECT| 2 FROM dual;\nSELECT 3 FROM dual", false, "SELECT 2 FROM dual")]
    [InlineData("SELECT 1 FROM dual;\nSELECT| 2 FROM dual;\nSELECT 3 FROM dual", true, "SELECT 1 FROM dual;SELECT 2 FROM dual;SELECT 3 FROM dual")]
    [InlineData("SELECT 1 FROM dual;\n|SELECT 2 FROM dual;\nSELECT 3 FROM dual|", true, "SELECT 2 FROM dual;SELECT 3 FROM dual")]
    [InlineData("SELECT 1 FROM dual;\n|SELECT 2 FROM| dual", false, "SELECT 2 FROM")]
    public async Task The_statement_at_the_cursor_the_selection_or_the_whole_script_runs(string marked, bool script, string expected)
    {
        await OpenAsync(marked);
        _tab.Text = "SELECT 'older' FROM dual"; // the editor reports its text a moment later: what it holds now counts

        await (script ? RunScriptAsync() : RunAsync());

        Assert.Equal(expected.Split(';'), Ran);
        Assert.Equal(_editor.Text, _tab.Text);
    }

    /// <summary>"Run without COMMIT" runs the statements it was offered for, only the block changed – and not once the text was edited.</summary>
    [Fact]
    public async Task Run_without_commit_changes_only_the_block_and_goes_with_an_edit()
    {
        await OpenAsync("UPDATE kunden SET name = 'a' WHERE id = 1;\nBEGIN p; COMMIT; END;\n/\n");
        await RunScriptAsync();
        Assert.Empty(Wrote);

        await _view.Find($"button[title='{SqlEditorText.PlSql_RunWithoutCommitTitle}']").ClickAsync(new MouseEventArgs());

        Assert.Equal(["UPDATE kunden SET name = 'a' WHERE id = 1", "BEGIN p;  END;"], Wrote);
        await RunScriptAsync();
        Assert.NotEmpty(_view.FindAll($"button[title='{SqlEditorText.PlSql_RunWithoutCommitTitle}']"));
        await _view.InvokeAsync(() => _view.FindComponent<MonacoEditor>().Instance.OnChange.InvokeAsync("SELECT 1 FROM dual"));
        Assert.Empty(_view.FindAll($"button[title='{SqlEditorText.PlSql_RunWithoutCommitTitle}']"));
    }

    /// <summary>
    /// A statement that writes reads the grids of the workspace anew: not while a value is being typed in a tab's own window – and, run
    /// from such a window, not while one is in the window of the connection. A query runs.
    /// </summary>
    [Theory]
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", false, false)]
    [InlineData("UPDATE kunden SET name = 'a'", false, false)] // asked first: every row
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", true, false)]
    [InlineData("SELECT 1 FROM dual", false, true)]
    public async Task A_writing_statement_waits_for_a_value_typed_in_another_window(string sql, bool fromOwnWindow, bool runs)
    {
        await OpenAsync(sql);
        var typing = true;
        if (fromOwnWindow)
        {
            App.Shell.ShowInOwnWindow(_tab)!.Typing = () => Task.FromResult(false);
            App.Window.Typing = () => Task.FromResult(typing);
        }
        else
        {
            App.Shell.ShowInOwnWindow(App.AddPendingWork(_scope))!.Typing = () => Task.FromResult(typing);
        }

        async Task StartAsync()
        {
            await RunAsync();
            if (_view.HasComponent<ConfirmDialog>())
            {
                await ConfirmAsync();
            }
        }

        await StartAsync();
        Assert.Equal(runs ? [sql] : [], Ran);
        Assert.Equal(!runs, App.Shell.Notice is not null);

        typing = false;
        await StartAsync();
        Assert.Equal([sql], Ran);
    }

    // ---------- which values ----------

    /// <summary>A2: Ctrl+Enter, F5 and Alt+X do not leave the field – a value taken only then ran with the one before.</summary>
    [Fact]
    public async Task A_value_counts_with_each_key()
    {
        await OpenAsync("DELETE FROM kunden WHERE id = :id", [Id("1")]);

        await _view.Find(".sql-variable input").InputAsync("2");
        await RunAsync();

        Assert.Equal(2m, Assert.Single(Assert.Single(App.Editors.SelectMany(e => e.Actions)).Statements).Parameters.Single().Value);
    }

    /// <summary>A3: what is changed while the run waits for a type, or while an earlier statement runs, is for the next run.</summary>
    [Fact]
    public async Task A_run_takes_the_values_of_its_start()
    {
        var types = new TaskCompletionSource();
        var first = new TaskCompletionSource();
        App.OnDetails = () => types.Task;
        App.OnExecute = () => first.Task;
        await OpenAsync("UPDATE kunden SET name = 'a' WHERE id = :id;\nUPDATE kunden SET name = 'b' WHERE id = :id");
        await SetAsync(new SqlVariable("id", SqlVariableType.Text, "5"));
        var running = RunScriptAsync();
        await _view.WaitForElementAsync(".linq-notice .link-btn");
        await SetAsync(new SqlVariable("id", SqlVariableType.Text, "6"));
        types.SetResult();
        await _view.WaitForAssertionAsync(() => Assert.True(_view.HasComponent<RunProgress>()));
        await SetAsync(Id("7"));
        first.SetResult();
        await running.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(2, _tab.Results.All.Count);
        Assert.All(_tab.Results.All, r => Assert.Equal((5m, Id("5")), (r.Query.Parameters.Single().Value, Assert.Single(r.Variables))));
        Assert.All(await App.History.LoadAsync(_scope.Profile!.Id, Ct), h => Assert.Equal([Id("5")], h.Variables));
        Assert.Equal("7", _tab.Variables.Single().Value);
    }

    /// <summary>A10: on Prod no history entry has values, and each one taken emptied the field of the same name.</summary>
    [Theory]
    [InlineData("", "5")]
    [InlineData("8", "8")]
    public async Task An_entry_of_the_history_replaces_a_value_only_with_one_of_its_own(string value, string expected)
    {
        await OpenAsync("SELECT * FROM kunden WHERE id = :id", [Id("5")]);
        await _view.Find($"button[title='{SqlEditorText.SqlView_HistoryTitle}']").ClickAsync(new MouseEventArgs());

        await _view.InvokeAsync(() => _view.FindComponent<SqlHistoryPanel>().Instance.OnAdopt.InvokeAsync(
            new SqlHistoryEntry("SELECT 2 FROM kunden WHERE id = :id", DateTimeOffset.Now, TimeSpan.Zero, 1, false, false, null, [Id(value)])));

        Assert.Equal([Id(expected)], _tab.Variables);
    }

    // ---------- what is asked ----------

    [Theory]
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", true, true)]
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", false, false)]
    [InlineData("SELECT 1 FROM dual", true, false)]
    public async Task Prod_asks_before_every_write(string sql, bool prod, bool asks)
    {
        await OpenAsync(sql, kind: prod ? ConnectionKind.Prod : null);

        await RunAsync();

        Assert.Equal(asks, _view.HasComponent<ConfirmDialog>());
        Assert.Equal(!asks, Ran.Count == 1);
        if (asks)
        {
            await _view.InvokeAsync(() => _view.FindComponent<ConfirmDialog>().Instance.OnCancel.InvokeAsync());
            Assert.Empty(Wrote);
            Assert.False(_view.Find("button.btn.primary").HasAttribute("disabled")); // free for the next start
        }
    }

    /// <summary>A22: with one statement without WHERE the others were neither shown nor counted.</summary>
    [Fact]
    public async Task The_question_counts_every_write_those_without_where_first()
    {
        await OpenAsync("UPDATE kunden SET name = 'n1' WHERE id = 1;\nUPDATE kunden SET name = 'n2' WHERE id = 2;\nUPDATE kunden SET name = 'n3' WHERE id = 3;\nUPDATE kunden SET name = 'n4' WHERE id = 4;\nDELETE FROM kunden",
            kind: ConnectionKind.Prod);

        await RunScriptAsync();

        var dialog = _view.FindComponent<ConfirmDialog>();
        Assert.StartsWith("DELETE FROM kunden", dialog.FindComponents<SqlCode>()[0].Instance.Sql, StringComparison.Ordinal);
        Assert.Equal(TextFormat.Format(SqlEditorText.SqlView_ConfirmMoreStatements, 2), dialog.Find(".hint.small").TextContent);
    }

    /// <summary>A script started from a cell only runs what reads – looked at again in the editor's text.</summary>
    [Theory]
    [InlineData("SELECT 1 FROM dual", 1)]
    [InlineData("SELECT 1 FROM dual;\nUPDATE kunden SET name = 'a' WHERE id = 1", 0)]
    public async Task A_start_from_a_cell_runs_only_a_script_that_reads(string sql, int ran)
    {
        await OpenAsync(sql);
        _tab.RunOnOpen = true;

        await _view.InvokeAsync(() => App.Shell.RequestTabCommand(_tab, TabCommand.RunFromCell)); // the view is there already
        await _view.InvokeAsync(() => _view.FindComponent<MonacoEditor>().Instance.OnCreated.InvokeAsync());

        await Wait.UntilAsync(() => !_tab.Runs.IsBusy && _tab.Results.All.Count == ran, "started or not");
        Assert.False(_tab.RunOnOpen);
        Assert.Empty(Wrote);
    }

    // ---------- one run, cancel, closing ----------

    /// <summary>A second start by a key while the first one runs is ignored; "Cancel" and closing the tab end what is at the database.</summary>
    [Theory]
    [InlineData("SELECT 1 FROM dual", false)]
    [InlineData("SELECT 1 FROM dual", true)]
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", false)]
    [InlineData("UPDATE kunden SET name = 'a' WHERE id = 1", true)]
    public async Task Cancel_and_closing_the_tab_end_the_statement(string sql, bool closes)
    {
        var started = 0;
        async Task<SqlPage> NeverAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref started);
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("not reached");
        }

        App.ReadSql = (_, ct) => NeverAsync(ct);
        App.OnExecute = () => NeverAsync(CancellationToken.None);
        await OpenAsync(sql + ";\nSELECT 2 FROM dual");
        var running = RunScriptAsync();
        await _view.WaitForAssertionAsync(() => Assert.True(_view.HasComponent<RunProgress>()));
        await Wait.UntilAsync(() => started == 1, "at the database");
        await _view.InvokeAsync(() => App.Shell.RequestTabCommand(_tab, TabCommand.RunScript));

        if (closes)
        {
            _tab.Leave();
        }
        else
        {
            await _view.InvokeAsync(() => _view.FindComponent<RunProgress>().Instance.OnCancel.InvokeAsync());
        }

        await running.WaitAsync(Wait.Limit, Ct);
        Assert.True(Assert.Single(_tab.Results.All).Cancelled); // the second statement did not run, nor did the second start
        Assert.Equal(1, started);
        Assert.Empty(Wrote);
        Assert.False(_tab.Runs.IsBusy);
        Assert.False(App.Shell.Work.HasRun(_tab.WorkspaceId));
    }

    /// <summary>A13: closed during the rollback before DDL, the tab let the DDL run – "Cancel" at the same moment did not.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("tab closed")]
    [InlineData("view gone")]
    public async Task Nothing_runs_after_the_rollback_before_ddl_once_it_was_cancelled_or_closed(string how)
    {
        await OpenAsync("ALTER TABLE kunden ADD (plz VARCHAR2(10))");
        await App.WriteAsync(_scope);
        var release = new TaskCompletionSource();
        App.Editors.Single(e => e.Actions.Count > 0).HoldRollback = () => release.Task;
        await RunAsync();
        var confirmed = ConfirmAsync();
        await _view.WaitForAssertionAsync(() => Assert.True(_view.HasComponent<RunProgress>()));

        switch (how)
        {
            case "cancel":
                await _view.InvokeAsync(() => _view.FindComponent<RunProgress>().Instance.OnCancel.InvokeAsync());
                break;
            case "tab closed":
                _tab.Leave();
                break;
            default:
                await DisposeComponentsAsync();
                break;
        }

        release.SetResult();
        await Task.WhenAny(confirmed, Task.Delay(Wait.Limit, Ct));

        Assert.Empty(App.RanDdl);
        Assert.False(_tab.Runs.IsBusy);
    }

    /// <summary>
    /// A25: another result's "Load all rows" holds the session – shown and stoppable whatever result is shown; a write has no footer
    /// for it (code review R17, 6).
    /// </summary>
    [Fact]
    public async Task Loading_all_rows_can_be_cancelled_while_a_write_is_shown()
    {
        var loading = new TaskCompletionSource<CancellationToken>();
        App.ReadSqlPage = async (_, skip, take, ct) =>
        {
            if (skip > 0)
            {
                loading.TrySetResult(ct);
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new SqlPage([new SqlColumn("ID", new Core.Schema.ColumnInfo("ID", "NUMBER", null, false, null, null, false, false, null, 1))], [.. Enumerable.Range(0, take).Select(i => (IReadOnlyList<object?>)[(decimal)i])], false, TimeSpan.Zero);
        };
        await OpenAsync("SELECT id FROM kunden;\nUPDATE kunden SET name = 'a' WHERE id = 1");
        await RunScriptAsync();
        var (query, write) = (_tab.Results.All[0], _tab.Results.All[1]);
        await _view.InvokeAsync(() => _tab.Results.Show(query));
        _view.Render();
        var pane = _view.FindComponent<ResultPane>();
        await _view.WaitForAssertionAsync(() => Assert.NotNull(pane.Instance.Grid?.Status));
        await _view.InvokeAsync(() => pane.Instance.Grid!.GetRows(0, SqlResultGrid.PageSize, []));
        var all = _view.InvokeAsync(() => pane.Instance.OnLoadAll.InvokeAsync());
        var token = await loading.Task.WaitAsync(Wait.Limit, Ct);
        Assert.DoesNotContain(SqlEditorText.Result_LoadingAllOther, _view.Markup, StringComparison.Ordinal);

        _monaco.Setup<MonacoEditor.EditorRunContext?>("getRunContext", _ => true).SetResult(new MonacoEditor.EditorRunContext("TRUNCATE TABLE kunden", 0, 0));
        await RunAsync(); // refused: the result is hidden with its footer, and goes on loading (N3)
        Assert.NotEmpty(_view.FindAll(".tab-error"));
        Assert.Contains(SqlEditorText.Result_LoadingAllOther, _view.Find(".linq-notice").TextContent, StringComparison.Ordinal);
        Assert.False(token.IsCancellationRequested);

        await _view.InvokeAsync(() => _tab.Results.Show(write));
        _view.Render();
        Assert.Contains(SqlEditorText.Result_LoadingAllOther, _view.Find(".linq-notice").TextContent, StringComparison.Ordinal);
        await _view.Find(".linq-notice .link-btn").ClickAsync(new MouseEventArgs());

        await all.WaitAsync(Wait.Limit, Ct);
        Assert.True(token.IsCancellationRequested);
        Assert.DoesNotContain(SqlEditorText.Result_LoadingAllOther, _view.Markup, StringComparison.Ordinal);
    }

    // ---------- what follows ----------

    /// <summary>A15 (decision of the user): after DDL the tab waited up to 20 seconds for the schema, disabled, with nothing to see.</summary>
    [Fact]
    public async Task The_tab_is_free_while_the_schema_is_read_again_and_its_table_tabs_follow()
    {
        await OpenAsync("ALTER TABLE kunden ADD (plz VARCHAR2(10))");
        var table = App.AddPendingWork(_scope);
        var reloads = 0;
        App.Shell.TabCommandRequested += (tab, command) => reloads += tab == table && command == TabCommand.ReloadAfterTyping ? 1 : 0;
        await RunAsync();
        var release = new TaskCompletionSource();
        App.HoldTables = () => release.Task;

        var confirmed = ConfirmAsync();

        await _view.WaitForAssertionAsync(() =>
        {
            Assert.Single(_tab.Results.All);
            Assert.False(_view.Find("button.btn.primary").HasAttribute("disabled"));
        });
        Assert.False(confirmed.IsCompleted);
        Assert.Equal(0, reloads);
        release.SetResult();
        await confirmed.WaitAsync(Wait.Limit, Ct);
        Assert.Equal(1, reloads);
    }

    /// <summary>A12: "stays in the transaction" stood there also when the transaction was gone.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("committed afterwards")]
    [InlineData("session lost")]
    [InlineData("ended by a block")]
    public async Task A_script_that_stopped_says_what_became_of_its_writes(string fate)
    {
        App.ReadSql = (_, _) =>
        {
            if (fate == "session lost")
            {
                App.EndTransactions();
                throw TestApp.LostError();
            }

            throw new DatabaseException("no such table", "ORA-00942");
        };
        App.OnExecute = () =>
        {
            foreach (var editor in App.Editors)
            {
                editor.FailPlSql = _ => new PlSqlException(new DatabaseException("x", "ORA-20000"), [], false, transactionEnded: true);
            }

            return Task.CompletedTask;
        };
        await OpenAsync($"UPDATE kunden SET name = 'a' WHERE id = 1;\n{(fate == "ended by a block" ? "BEGIN p; END;\n/" : "SELECT 1 FROM weg;")}\nSELECT 2 FROM dual");

        await RunScriptAsync();
        if (fate == "committed afterwards")
        {
            Assert.True(await App.Editing.CommitAsync(App.WorkspaceOf(_scope)));
            _view.Render();
        }

        var stopped = TextFormat.Plural(1, SqlEditorText.SqlView_ScriptStoppedOne, SqlEditorText.SqlView_ScriptStoppedOther, 2);
        var expected = fate switch
        {
            "open" => $"{stopped} {SqlEditorText.SqlView_WrittenStaysInTransaction}",
            "ended by a block" => stopped,
            _ => $"{stopped} {SqlEditorText.SqlView_WrittenTransactionEnded}",
        };
        await _view.WaitForAssertionAsync(() => Assert.Equal(expected, _view.Find(".linq-notice").TextContent));
    }

    /// <summary>A new run replaces the results of the last; a query beside open writes notes that its rows may show them.</summary>
    [Fact]
    public async Task A_run_replaces_the_last_results_and_notes_the_open_transaction()
    {
        await OpenAsync("SELECT 1 FROM dual");
        await RunAsync();
        Assert.Null(_tab.ShownRun!.ReadInTransaction);
        await App.WriteAsync(_scope);

        await RunAsync();

        Assert.NotNull(Assert.Single(_tab.Results.All).ReadInTransaction);
    }

    /// <summary>A26: the marker failed in the editor, and Oracle's error went with it; the statement was in no list.</summary>
    [Fact]
    public async Task An_error_stays_in_the_results_when_its_marker_fails()
    {
        App.ReadSql = (_, _) => throw new DatabaseException("\"WEG\": table or view does not exist", "ORA-00942");
        await OpenAsync("SELECT 1 FROM weg");
        _monaco.SetupVoid("setOffsetMarkers", i => ((System.Collections.IEnumerable)i.Arguments[1]!).Cast<object>().Any()).SetException(new JSException("editor gone"));

        Assert.IsType<JSException>(await EscapedAsync());

        Assert.Equal("ORA-00942", Assert.Single(_tab.Results.All).Error?.ErrorCode);
        Assert.False(_tab.Runs.IsBusy);
    }

    [Fact]
    public async Task A_statement_an_unexpected_exception_left_stays_in_the_results_as_unknown()
    {
        App.ReadSql = (_, _) => throw new InvalidCastException("a bug");
        await OpenAsync("SELECT 1 FROM dual");

        Assert.IsType<InvalidCastException>(await EscapedAsync());

        Assert.Equal(SqlEditorText.Run_OutcomeUnknown, Assert.Single(_tab.Results.All).Error?.Message);
    }

    /// <summary>Deep review 3.84.0 write path, A15: DDL ends the transaction – one the question did not name is not rolled back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_written_since_the_question_about_ddl_is_not_rolled_back(bool openBefore)
    {
        await OpenAsync("ALTER TABLE kunden ADD (plz VARCHAR2(10))");
        if (openBefore)
        {
            await App.WriteAsync(_scope);
        }

        await RunAsync();
        await App.WriteAsync(_scope);
        await ConfirmAsync();

        Assert.Empty(App.RanDdl);
        Assert.Equal(openBefore ? 2 : 1, _scope.Workspaces.ActionsOf(_tab.WorkspaceId).Count);
        Assert.Contains(SchemaViewText.Ddl_WrittenMeanwhile, _view.Markup);
    }
}
