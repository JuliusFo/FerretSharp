using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Scripts;
using FerretSharp.Testing;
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
        var monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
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
        App.ReadSql = (query, ct) => query.Sql.Contains("nirgends", StringComparison.Ordinal)
            ? throw new DatabaseException("table or view does not exist", "ORA-00942")
            : read(query, ct);
        var (tab, view) = await RenderAsync("SELECT * FROM kunden WHERE name = :name;\nSELECT * FROM nirgends;\nSELECT 1 FROM dual");

        await view.Find($"button.btn[title='{SqlEditorText.SqlView_RunScriptTitle}']").ClickAsync(new MouseEventArgs());

        await Wait.UntilAsync(() => tab.Results.All.Count == 2, "the script ran up to the failing query");
        await view.WaitForAssertionAsync(() => Assert.Equal(
            $"{SqlEditorText.SqlView_BindsAsTyped} {TextFormat.Plural(1, SqlEditorText.SqlView_ScriptStoppedOne, SqlEditorText.SqlView_ScriptStoppedOther, 2)}",
            view.Find(".linq-notice").TextContent));
        Assert.Null(tab.Results.All[0].Error); // the query ran as typed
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
