using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Scripts;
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
/// The SQL editor waits for the column types of its text binds before a run (R12 A3, review 1): the wait shows with Cancel,
/// and a write whose columns could not be read, or whose wait was cancelled, does not run (R12 review, 9, 10).
/// </summary>
public sealed class SqlViewColumnsTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private BunitJSModuleInterop? _monaco;

    public SqlViewColumnsTests()
    {
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
        Services.AddSingleton(Substitute.For<IFileReveal>());
        Services.AddSingleton(App.History);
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

    private async Task<(SqlTab Tab, IRenderedComponent<SqlView> View)> RenderAsync(string text, bool flashFails = false)
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = App.WorkspaceOf(scope);
        var tab = new SqlTab(workspace.WorkspaceId, "SQL 1") { Text = text, Variables = [new SqlVariable("name", SqlVariableType.Text, "Łódź")] };
        workspace.Add(tab);
        var monaco = _monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        monaco.Setup<MonacoEditor.EditorRunContext?>("getRunContext", _ => true).SetResult(new MonacoEditor.EditorRunContext(text, 0, 0));
        if (flashFails)
        {
            monaco.SetupVoid("flash", _ => true).SetException(new JSException("editor gone"));
        }

        var view = Render<SqlView>(p => p
            .Add(v => v.Tab, tab)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle));
        return (tab, view);
    }

    private static Task RunAsync(IRenderedComponent<SqlView> view) => view.Find("button.btn.primary").ClickAsync(new MouseEventArgs());

    private bool Wrote => App.Editors.Any(e => e.Actions.Count > 0);

    [Fact]
    public async Task A_write_whose_columns_cannot_be_read_does_not_run()
    {
        App.FailDetails = name => name == TestApp.Kunden.Name ? new DatabaseException("insufficient privileges", "ORA-01031") : null;
        var (tab, view) = await RenderAsync("UPDATE kunden SET name = :name WHERE id = 1");

        await RunAsync(view);

        Assert.False(App.Shell.Work.HasRun(tab.WorkspaceId));
        Assert.Equal(TextFormat.Format(SqlEditorText.SqlView_ColumnsNotRead, "ORA-01031: insufficient privileges"), view.Find(".tab-error span").TextContent);
        Assert.Empty(tab.Results.All);
        Assert.False(Wrote);
    }

    /// <summary>R12 review, 11: the script that stops afterwards adds its notice to this one, it does not replace it.</summary>
    [Fact]
    public async Task A_query_whose_columns_cannot_be_read_runs_as_typed_and_says_so_also_when_the_script_stops()
    {
        App.FailDetails = name => name == TestApp.Kunden.Name ? new DatabaseException("insufficient privileges", "ORA-01031") : null;
        var read = App.ReadSql;
        var reading = false;
        App.ReadSql = (query, ct) => (reading |= App.Shell.Work.HasRun(App.WorkspaceOf(App.Hub.Open[0]).WorkspaceId)) && query.Sql.Contains("nirgends", StringComparison.Ordinal)
            ? throw new DatabaseException("table or view does not exist", "ORA-00942")
            : read(query, ct);
        var (tab, view) = await RenderAsync("SELECT * FROM kunden WHERE name = :name;\nSELECT * FROM nirgends;\nSELECT 1 FROM dual");

        await view.Find($"button.btn[title='{SqlEditorText.SqlView_RunScriptTitle}']").ClickAsync(new MouseEventArgs());

        await Wait.UntilAsync(() => tab.Results.All.Count == 2, "the script ran up to the failing query");
        await view.WaitForAssertionAsync(() => Assert.Equal(
            $"{SqlEditorText.SqlView_BindsAsTyped} {TextFormat.Plural(1, SqlEditorText.SqlView_ScriptStoppedOne, SqlEditorText.SqlView_ScriptStoppedOther, 2)}",
            view.Find(".linq-notice").TextContent));
        Assert.Null(tab.Results.All[0].Error); // the query ran as typed
        Assert.True(reading); // known as running meanwhile: its tab stays in its window (review 3.83.0, A7)
    }

    /// <summary>
    /// Review 3.83.0, A9: a run with a new variable waited for its column's type behind the explorer session, with nothing to see and
    /// nothing to cancel. The field is there at once; once the type is known a missing value is asked for, not run as NULL.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_run_that_waits_for_the_type_of_a_new_variable_shows_it_with_cancel(bool cancel)
    {
        var release = new TaskCompletionSource();
        App.OnDetails = () => release.Task;
        var (tab, view) = await RenderAsync("DELETE FROM kunden WHERE id = :id");

        var running = RunAsync(view);
        await view.WaitForElementAsync(".linq-notice .link-btn");
        Assert.Equal(new SqlVariable("id", SqlVariableType.Text, ""), tab.Variables[0]);
        if (cancel)
        {
            await view.Find(".linq-notice .link-btn").ClickAsync(new MouseEventArgs());
        }
        else
        {
            release.SetResult();
        }

        await running.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(cancel, view.Find(".tab-error span").TextContent == SqlEditorText.SqlView_ColumnsCanceled);
        Assert.False(Wrote);
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
        release.TrySetResult();
        await Wait.UntilAsync(() => tab.Variables[0].Type == SqlVariableType.Number, "the column's type arrives");
    }

    /// <summary>
    /// Review 3.83.0, A10: while the open transaction was rolled back before DDL the tab counted as free – a second run went beside
    /// the confirmed one. A second click on "run" in the question ran it twice.
    /// </summary>
    [Fact]
    public async Task The_editor_is_busy_while_the_transaction_is_rolled_back_before_ddl()
    {
        var (tab, view) = await RenderAsync("ALTER TABLE kunden ADD (plz VARCHAR2(10))");
        await App.WriteAsync(App.Hub.ScopeOfWorkspace(tab.WorkspaceId));
        var release = new TaskCompletionSource();
        App.Editors.Single(e => e.Actions.Count > 0).HoldRollback = () => release.Task;
        await RunAsync(view);
        var confirm = view.FindComponent<ConfirmDialog>().Instance.OnConfirm;

        var confirmed = view.InvokeAsync(() => confirm.InvokeAsync());
        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<RunProgress>()));
        Assert.True(view.Find("button.btn.primary").HasAttribute("disabled"));
        await view.InvokeAsync(() => confirm.InvokeAsync()); // the second click, on its way before the question went
        release.SetResult();
        await confirmed.WaitAsync(Wait.Limit, Ct);

        Assert.Single(tab.Results.All);
        Assert.Single(App.RanDdl);
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
    }

    /// <summary>Review 3.83.0, A10: a second click on "run", on its way before the question went, wrote twice.</summary>
    [Fact]
    public async Task A_confirmed_write_runs_once()
    {
        var (tab, view) = await RenderAsync("DELETE FROM kunden"); // every row: asked
        await RunAsync(view);
        var confirm = view.FindComponent<ConfirmDialog>().Instance.OnConfirm;

        await view.InvokeAsync(() => confirm.InvokeAsync());
        await view.InvokeAsync(() => confirm.InvokeAsync());

        Assert.Equal(1, App.Editors.Sum(e => e.Actions.Count));
        Assert.Single(tab.Results.All);
    }

    /// <summary>
    /// WP-100 code review: the flash before the run threw outside the run's try, and the editor stayed "running". In the app
    /// the error goes on to the tab's error boundary; the run ends first, like after any other escaped error.
    /// </summary>
    [Fact]
    public async Task A_flash_that_fails_ends_the_run_and_the_editor_runs_again()
    {
        var (tab, view) = await RenderAsync("SELECT 1 FROM dual", flashFails: true);

        await Assert.ThrowsAsync<JSException>(() => RunAsync(view));

        view.Render(); // bUnit has no error boundary; WaitFor* would throw the escaped error again
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
        Assert.Empty(tab.Results.All); // nothing ran
    }

    /// <summary>WP-108, reviews 5 and 11 (review 3.83.0, C4: no test went this way): unknown names are marked, and the marks go with the setting.</summary>
    [Fact]
    public async Task Unknown_names_are_marked_only_with_the_setting_on()
    {
        const string text = "SELECT * FROM kundenn";
        var (_, view) = await RenderAsync(text);
        _monaco!.Setup<string?>("getText", _ => true).SetResult(text);
        int? Marks() => JSInterop.Invocations.ToList().LastOrDefault(i => i.Identifier == "setOffsetMarkers" && i.Arguments.Contains(MonacoEditor.NameMarkers)) is { Arguments: { } arguments }
            ? arguments.OfType<System.Collections.IEnumerable>().Where(a => a is not string).SelectMany(a => a.Cast<object>()).Count()
            : null;

        await view.InvokeAsync(() => view.FindComponent<MonacoEditor>().Instance.OnChange.InvokeAsync(text));
        await Wait.UntilAsync(() => Marks() == 1, "the name is marked");

        await App.Settings.UpdateAsync(s => s with { SqlNameMarkers = false }, Ct);

        await Wait.UntilAsync(() => Marks() == 0, "the marks go");
    }

    [Fact]
    public async Task A_write_that_waits_for_its_columns_shows_it_and_a_cancel_runs_nothing()
    {
        App.HangDetailsOf = TestApp.Kunden.Name;
        var (tab, view) = await RenderAsync("UPDATE kunden SET name = :name WHERE id = 1");

        var running = RunAsync(view);
        await Wait.UntilAsync(() => App.DetailsHung, "the columns are asked for");
        await view.WaitForElementAsync(".linq-notice .link-btn");
        Assert.Contains(SqlEditorText.SqlView_ReadingColumns, view.Find(".linq-notice").TextContent, StringComparison.Ordinal);
        Assert.True(view.Find("button.btn.primary").HasAttribute("disabled")); // no second start meanwhile
        await view.Find(".linq-notice .link-btn").ClickAsync(new MouseEventArgs());
        await running;

        Assert.Equal(SqlEditorText.SqlView_ColumnsCanceled, view.Find(".tab-error span").TextContent);
        Assert.Empty(view.FindAll(".linq-notice .link-btn"));
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
        Assert.Empty(tab.Results.All);
        Assert.False(Wrote);
    }
}
