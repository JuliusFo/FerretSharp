using FerretSharp.Testing;
using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Ddl;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Ddl;

/// <summary>
/// "Without owner" beside the table designer's "Save …" (small-designer-script-without-owner): it takes the table's schema out
/// of what is shown, copied and saved – never out of what opens in the SQL editor, which runs on this connection. That the
/// script still names it without quotes is the designer's warning (<see cref="TableDesignerTests"/>).
/// </summary>
public sealed class DdlDraftPanelTests : ComponentTest
{
    private readonly IFileSaveService _files = Substitute.For<IFileSaveService>();

    public DdlDraftPanelTests() => Services.AddSingleton(_files);

    private static readonly DdlStep AddColumn = new("KUNDEN", DdlStepKind.AddColumn, """ALTER TABLE "APP"."KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE))""");

    // As the table designer lays the panel out: the head with the actions, the script in the Body's DdlDraftMessages, which
    // get the owner only through the panel's cascade.
    private Task<IRenderedComponent<DdlDraftPanel>> RenderAsync(params DdlStep[] steps) => RenderAsync(ConnectionKind.Test, steps);

    private async Task<IRenderedComponent<DdlDraftPanel>> RenderAsync(ConnectionKind kind, params DdlStep[] steps)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test", kind));
        await scope.Workspaces.UnlockAsync(scope.Workspaces.Active!.Id, Ct); // does nothing where nothing is locked
        return Render<DdlDraftPanel>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id)
            .Add(c => c.Steps, steps)
            .Add(c => c.Owner, "APP")
            .Add(c => c.FileName, "KUNDEN.sql")
            .Add(c => c.Head, "<strong>Tabelle bearbeiten</strong>")
            .Add(c => c.Body, b =>
            {
                b.OpenComponent<DdlDraftMessages>(0);
                b.AddAttribute(1, nameof(DdlDraftMessages.Steps), (IReadOnlyList<DdlStep>)steps);
                b.CloseComponent();
            }));
    }

    /// <summary>WP-43: steps worked out from numbers are looked at once more after the confirmation; "no" runs nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_confirmed_runs_only_if_the_caller_still_agrees(bool agrees)
    {
        var asked = 0;
        var panel = await RenderAsync(AddColumn);
        panel.Render(p => p.Add(c => c.BeforeRun, () =>
        {
            asked++;
            return Task.FromResult(agrees);
        }));

        await ClickAsync(panel, "Ausführen");
        Assert.Equal(0, asked);
        await FireAsync(panel, ".modal .btn.danger-solid, .modal .btn.primary", b => b.ClickAsync(new()));

        await panel.WaitForAssertionAsync(() => Assert.Equal(1, asked));
        await panel.WaitForAssertionAsync(() => Assert.False(panel.FindAll("button").First(b => b.TextContent.Trim() == "Ausführen").HasAttribute("disabled")));
        Assert.Equal(agrees ? [AddColumn.Sql] : [], App.RanDdl);
    }

    /// <summary>
    /// Third pass of the review of WP-43: while the caller looks once more, the dialog may be closed or the workspace locked – no DDL runs out of a
    /// dialog nobody sees, or in a locked workspace.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_runs_if_the_panel_went_away_or_the_workspace_was_locked_while_the_caller_was_asked(bool closed)
    {
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource<bool>());
        var panel = await RenderAsync(ConnectionKind.Prod, AddColumn); // only a read-only profile's workspace can be locked
        var scope = App.Window.Shown;
        panel.Render(p => p.Add(c => c.BeforeRun, () =>
        {
            asked.TrySetResult();
            return answer.Task;
        }));
        await ClickAsync(panel, "Ausführen");
        var running = FireAsync(panel, ".modal .btn.danger-solid, .modal .btn.primary", b => b.ClickAsync(new()));
        await asked.Task.WaitAsync(Wait.Limit, Ct);

        if (closed)
        {
            await DisposeComponentsAsync();
        }
        else
        {
            Assert.True(panel.FindAll("button").First(b => b.TextContent.Trim() == "Ausführen").HasAttribute("disabled")); // no second run beside it
            await scope.Workspaces.LockAsync(scope.Workspaces.Active!.Id, Ct);
        }

        answer.SetResult(true);
        await running.WaitAsync(Wait.Limit, Ct);
        Assert.Empty(App.RanDdl);
        if (!closed)
        {
            Assert.Equal(FerretSharp.UI.Resources.SchemaViewText.Ddl_PlanChanged, App.Shell.Notice?.Text); // said here, not only refused by the schema path behind it
        }
    }

    private static Task ClickAsync(IRenderedComponent<DdlDraftPanel> panel, string text) =>
        panel.FindAll("button").Single(b => b.TextContent.Trim() == text).ClickAsync();

    /// <summary>
    /// The switch stands in the head beside "Save …", in view on every tab of the designer as saving is (review, 1), and the
    /// script tab follows it without being told the owner itself (review, 4).
    /// </summary>
    [Fact]
    public async Task The_switch_beside_save_leaves_the_owner_out_of_the_script_and_the_file_but_not_out_of_the_sql_editor()
    {
        var panel = await RenderAsync(AddColumn);
        Assert.Contains("\"APP\".\"KUNDEN\"", panel.Find("pre.ddl-script").TextContent);

        await panel.Find(".designer-head .owner-switch").ClickAsync();

        Assert.True(App.Settings.Current.DdlWithoutOwner);
        await panel.WaitForAssertionAsync(() => Assert.Equal("""ALTER TABLE "KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE));""", panel.Find("pre.ddl-script").TextContent));
        Assert.Equal("true", panel.Find(".designer-head .owner-switch").GetAttribute("aria-pressed"));

        await ClickAsync(panel, "Speichern …");
        await _files.Received(1).SaveTextAsync("KUNDEN.sql", Arg.Any<string>(), "ALTER TABLE \"KUNDEN\" ADD (\"NOTIZ\" VARCHAR2(200 BYTE));\n", false, Arg.Any<string?>());

        await ClickAsync(panel, "Im SQL-Editor öffnen");
        Assert.Equal("""ALTER TABLE "APP"."KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE));""", Assert.IsType<SqlTab>(App.Shell.ActiveTab).Text);
    }

    // ---- what is confirmed runs, once, or nothing does (review 3.83.0 table-design, A2, A15–A17) ----

    private static readonly DdlStep DropOld = new("KUNDEN", DdlStepKind.DropColumn, """ALTER TABLE "APP"."KUNDEN" DROP COLUMN "ALT" """, DdlRisk.DataLoss);

    private static readonly DdlStep[] Five = [.. Enumerable.Range(1, 5).Select(i => new DdlStep("KUNDEN", DdlStepKind.AddColumn, $"ALTER TABLE KUNDEN ADD (C{i} NUMBER)"))];

    private async Task<(IRenderedComponent<DdlDraftPanel> Panel, List<DdlRunResult> Ended)> OpenConfirmationAsync(params DdlStep[] steps)
    {
        var panel = await RenderAsync(steps);
        var ended = new List<DdlRunResult>();
        panel.Render(p => p.Add(c => c.Ended, ended.Add).Add(c => c.StopsWhenClosed, true));
        await ClickAsync(panel, "Ausführen");
        return (panel, ended);
    }

    private static Task ConfirmAsync(IRenderedComponent<DdlDraftPanel> panel) => FireAsync(panel, ".modal .danger-solid, .modal .btn.danger", b => b.ClickAsync());

    [Fact]
    public async Task A_plan_that_changed_while_it_was_read_does_not_run()
    {
        var (panel, ended) = await OpenConfirmationAsync(AddColumn, DropOld);
        panel.Render(p => p.Add(c => c.Steps, [DropOld])); // a count came back: the other statement became a problem

        Assert.Contains("NOTIZ", panel.Find(".modal").TextContent); // still what the user reads
        await ConfirmAsync(panel);

        Assert.Empty(App.RanDdl);
        Assert.Empty(ended);
        Assert.StartsWith("Das Skript hat sich geändert", App.Shell.Notice?.Text);
    }

    [Fact]
    public async Task The_confirmation_names_what_deletes_data_behind_the_statements_it_does_not_list()
    {
        var (panel, _) = await OpenConfirmationAsync([.. Five, DropOld]);

        Assert.Contains("DROP COLUMN \"ALT\"", panel.Find(".modal .ddl-losses").TextContent);
    }

    [Fact]
    public async Task A_second_click_leaves_the_first_run_its_progress_and_after_the_last_statement_there_is_nothing_to_cancel()
    {
        var (panel, ended) = await OpenConfirmationAsync(AddColumn);
        var ddl = new TaskCompletionSource();
        var schema = new TaskCompletionSource();
        App.OnDdl = () => ddl.Task;
        var button = panel.Find(".modal .danger-solid, .modal .btn.danger");
        var first = panel.InvokeAsync(() => button.ClickAsync());
        await panel.WaitForElementAsync(".run-progress");
        await panel.InvokeAsync(() => panel.FindComponents<DdlConfirmDialog>().Count == 0 ? Task.CompletedTask : button.ClickAsync());
        Assert.NotEmpty(panel.FindAll(".run-progress"));

        App.HoldTables = () => schema.Task; // the schema is read again, slowly
        ddl.SetResult();
        await panel.WaitForAssertionAsync(() => Assert.Contains("das Schema wird neu gelesen", panel.Markup));
        Assert.Empty(panel.FindAll(".run-progress"));
        Assert.True(panel.FindAll("button").Single(b => b.TextContent.Trim() == "Ausführen").HasAttribute("disabled"));
        schema.SetResult();
        await first;

        Assert.True(Assert.Single(ended).Succeeded);
        Assert.Single(App.RanDdl);
    }

    [Fact]
    public async Task Closing_the_tab_ends_the_run_after_the_statement_at_hand_and_says_what_stayed()
    {
        var (panel, _) = await OpenConfirmationAsync(Five);
        var held = new TaskCompletionSource();
        App.OnDdl = () => App.RanDdl.Count == 1 ? held.Task : Task.CompletedTask;
        var run = ConfirmAsync(panel);
        await Wait.UntilAsync(() => App.RanDdl.Count == 1, "the first statement");

        await panel.InvokeAsync(() => panel.Instance.DisposeAsync().AsTask());
        held.SetResult();
        await run;

        Assert.True(App.RanDdl.Count <= 2); // the one at hand may still get through
        await Wait.UntilAsync(() => App.Shell.Work.Notices.Entries.Any(n => n.Text.StartsWith("KUNDEN: Der Tab wurde geschlossen", StringComparison.Ordinal)), "the notice");
    }

    /// <summary>The transaction the confirmation listed is rolled back, then the DDL runs; DDL with it open is refused.</summary>
    [Fact]
    public async Task The_confirmed_rollback_comes_before_the_ddl()
    {
        var panel = await RenderAsync(AddColumn);
        var scope = App.Hub.Open.Single();
        await App.WriteAsync(scope);
        var ran = new List<DdlRunResult>();
        panel.Render(p => p.Add(c => c.OnRan, ran.Add));

        await ClickAsync(panel, "Ausführen");
        await ConfirmAsync(panel);

        Assert.True(Assert.Single(ran).Succeeded, ran[0].Error?.Message);
        Assert.Null(App.Lifecycle.OpenTransactionOf(scope.Workspaces.Active!.Id));
    }

    /// <summary>Deep review 3.84.0 write path, A15: written while the question was open, so it named neither – nothing is rolled back, nothing runs.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_written_since_the_confirmation_opened_is_not_rolled_back(bool openBefore)
    {
        var panel = await RenderAsync(AddColumn);
        var scope = App.Hub.Open.Single();
        if (openBefore)
        {
            await App.WriteAsync(scope);
        }

        await ClickAsync(panel, "Ausführen");
        await App.WriteAsync(scope);
        await ConfirmAsync(panel);

        Assert.Empty(App.RanDdl);
        Assert.Equal(openBefore ? 2 : 1, scope.Workspaces.ActionsOf(scope.Workspaces.Active!.Id).Count);
    }

    [Fact]
    public async Task A_failure_halfway_says_what_ran_and_reaches_the_caller()
    {
        App.FailDdl = sql => sql == DropOld.Sql ? new DatabaseException("ORA-00054: resource busy", "ORA-00054") : null;
        var (panel, _) = await OpenConfirmationAsync(AddColumn, DropOld);
        var failed = new List<DdlRunResult>();
        panel.Render(p => p.Add(c => c.OnFailed, failed.Add));

        await ConfirmAsync(panel);

        Assert.Equal([AddColumn.Sql], Assert.Single(failed).Ran);
        Assert.Contains("1 von 2 Statements", panel.Find(".tab-error").TextContent);
    }

    [Fact]
    public async Task A_locked_workspace_offers_no_run()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));

        var panel = Render<DdlDraftPanel>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id).Add(c => c.Steps, [AddColumn]).Add(c => c.FileName, "x.sql"));

        Assert.True(panel.Find(".ddl-actions .btn.primary").HasAttribute("disabled"));
    }
}
