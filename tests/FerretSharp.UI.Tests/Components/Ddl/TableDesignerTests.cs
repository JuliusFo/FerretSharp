using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Ddl;

/// <summary>
/// What the table designer decides about "Without owner" beside "Save …" (small-designer-script-without-owner): an owner the
/// script still names unquoted is a warning of the head, counted and named there on every tab as the switch is seen there
/// (review R1).
/// </summary>
public sealed class TableDesignerTests : ComponentTest
{
    public TableDesignerTests() => Services.AddSingleton(Substitute.For<IFileSaveService>());

    private async Task<IRenderedComponent<TableDesigner>> RenderAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var designer = Render<TableDesigner>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(scope.Usage)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.Details, App.KundenDetails)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id));
        await designer.WaitForElementAsync("textarea[aria-label='Default']");
        return designer;
    }

    private static string Summary(IRenderedComponent<TableDesigner> designer) =>
        designer.Find(".designer-summary").GetAttribute("title") ?? "";

    [Fact]
    public async Task An_owner_left_unquoted_in_the_script_is_a_warning_of_the_head_while_without_owner_is_on()
    {
        var designer = await RenderAsync();
        // A default the user writes goes into the DDL as written: the sequence keeps its owner without quotes.
        // The designer renders again from its reads in the background (tablespaces, counts): found and fired in one step.
        await FireAsync(designer, "textarea[aria-label='Default']", e => e.InputAsync("APP_USER.KUNDEN_SEQ.NEXTVAL"));
        await designer.WaitForAssertionAsync(() => Assert.Contains("1 Statement", designer.Find(".designer-summary").TextContent));
        Assert.DoesNotContain("Im Skript steht noch", Summary(designer));
        Assert.Empty(designer.FindAll(".summary-chip.warn"));

        await FireAsync(designer, ".designer-head .owner-switch", e => e.ClickAsync());

        await designer.WaitForAssertionAsync(() => Assert.Contains("Im Skript steht noch APP_USER. vor Namen ohne Anführungszeichen", Summary(designer)));
        Assert.Contains("1 Warnung", designer.Find(".summary-chip.warn").TextContent);

        await FireAsync(designer, ".designer-head .owner-switch", e => e.ClickAsync());

        await designer.WaitForAssertionAsync(() => Assert.Empty(designer.FindAll(".summary-chip.warn")));
    }

    // ---- a run and what is left of the draft (review 3.83.0 table-design) ----

    private static bool RunEnabled(IRenderedComponent<TableDesigner> designer) =>
        !designer.FindAll(".designer-head button").Single(b => b.TextContent.Trim() == "Ausführen").HasAttribute("disabled");

    private async Task<(IRenderedComponent<TableDesigner> Designer, TableTab Tab, ConnectionScope Scope)> RenderInTabAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        App.KundenDetails = App.KundenDetails with { Columns = [.. App.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)] };
        var tab = App.Shell.OpenTable(TestApp.Kunden, TabMode.Structure)!;
        var designer = Render<TableDesigner>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(scope.Usage)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.Details, App.KundenDetails)
            .Add(c => c.Tab, tab)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id));
        await designer.WaitForElementAsync("textarea[aria-label='Default']");
        // It may show before the audit objects are read (drawn by something else meanwhile): until then there is no script, and "Run" asks nothing.
        await designer.WaitForAssertionAsync(() => Assert.Empty(designer.FindAll(".designer-summary .spinner")));
        return (designer, tab, scope);
    }

    private static Task RunAsync(IRenderedComponent<TableDesigner> designer) => designer.InvokeAsync(async () =>
    {
        await designer.FindAll(".designer-head button").Single(b => b.TextContent.Trim() == "Ausführen").ClickAsync();
        await designer.Find(".modal .danger-solid").ClickAsync();
    });

    private static Task TickNotNullAsync(IRenderedComponent<TableDesigner> designer) =>
        designer.InvokeAsync(() => designer.FindAll("input[title='NOT NULL']")[1].ChangeAsync(true));

    /// <summary>A2: "Run" was free until the count came back, and the confirmation ran whatever was left of the plan by then.</summary>
    [Fact]
    public async Task Run_waits_for_the_count_a_change_needs()
    {
        var (designer, _, _) = await RenderInTabAsync();
        var count = new TaskCompletionSource<long>();
        App.OnCount = () => count.Task;

        await TickNotNullAsync(designer);
        await designer.WaitForAssertionAsync(() => Assert.Contains("zähl", designer.Find(".designer-summary").TextContent, StringComparison.OrdinalIgnoreCase));
        Assert.False(RunEnabled(designer));

        count.SetResult(0);
        await designer.WaitForAssertionAsync(() => Assert.True(RunEnabled(designer)));
    }

    /// <summary>A18: filled but not committed, the NULLs come back with the rollback before the DDL; committed, they are counted anew.</summary>
    [Fact]
    public async Task Counts_with_an_open_transaction_warn_and_are_taken_again_once_it_ends()
    {
        var (designer, _, scope) = await RenderInTabAsync();
        await App.WriteAsync(scope);
        await TickNotNullAsync(designer);
        await designer.WaitForAssertionAsync(() => Assert.Contains("nicht committeten Änderungen dieses Workspaces gezählt", Summary(designer)));

        var counts = 0;
        App.CountRows = _ => Interlocked.Increment(ref counts);
        App.EndTransactions();
        await designer.InvokeAsync(App.Shell.NotifyChanged);
        designer.Render();

        await designer.WaitForAssertionAsync(() => Assert.True(counts > 0));
        await designer.WaitForAssertionAsync(() => Assert.DoesNotContain("nicht committeten", Summary(designer)));
    }

    /// <summary>A14, A17: an entry made while the DDL ran counted as having run.</summary>
    [Fact]
    public async Task The_fields_are_locked_while_the_ddl_runs()
    {
        var (designer, tab, _) = await RenderInTabAsync();
        await FireAsync(designer, "textarea[aria-label='Kommentar']", e => e.InputAsync("neu"));
        var ddl = new TaskCompletionSource();
        App.OnDdl = () => ddl.Task;

        var run = RunAsync(designer);
        await designer.WaitForElementAsync(".run-progress");
        Assert.True(designer.Find("fieldset.designer-body").HasAttribute("disabled"));
        ddl.SetResult();
        await run;

        Assert.Null(tab.Designer);
        Assert.Single(tab.Rollouts);
    }

    /// <summary>A19: the second change put the first one's offer away, and that one never came to the other connections.</summary>
    [Fact]
    public void Each_change_that_ran_stays_offered_until_taken_or_put_away()
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        RolloutOffer Offer() => new(new TableChange(App.KundenDetails, [], TableDraft.Of(App.KundenDetails)), "APP_USER");
        var (first, second) = (Offer(), Offer());

        tab.Offer(first);
        tab.Offer(null); // an edited rest ran: nothing to offer, the first stays
        tab.Offer(second);
        Assert.Equal([first, second], tab.Rollouts);
        tab.Withdraw(first);
        Assert.Same(second, Assert.Single(tab.Rollouts));
    }

    /// <summary>A12: the run stopped and the table could not be read again – the whole old draft was ready to run once more.</summary>
    [Fact]
    public async Task A_rest_that_could_not_be_worked_out_does_not_run_until_the_table_is_read()
    {
        var (designer, _, _) = await RenderInTabAsync();
        foreach (var at in new[] { 0, 1 })
        {
            await designer.InvokeAsync(() => designer.FindAll("textarea[aria-label='Kommentar']")[at].InputAsync("neu"));
        }

        var ran = 0;
        App.FailDdl = _ => ++ran == 2 ? new DatabaseException("ORA-00054: resource busy", "ORA-00054") : null;
        App.FailDetails = _ => ran > 0 ? new DatabaseException("ORA-00604: error", "ORA-00604") : null;
        await RunAsync(designer);

        await designer.WaitForAssertionAsync(() => Assert.Contains("ließ sich nach dem Lauf nicht neu lesen", designer.Markup));
        Assert.False(RunEnabled(designer));

        App.FailDetails = null;
        App.FailDdl = null;
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0] with { Comment = "neu" }, App.KundenDetails.Columns[1]] };
        await designer.InvokeAsync(() => designer.FindAll(".tab-error .link-btn").Single(b => b.TextContent.Trim() == FerretSharp.UI.Resources.CommonText.Reload).ClickAsync());
        await designer.WaitForAssertionAsync(() => Assert.True(RunEnabled(designer)));
        Assert.Contains("1 Statement", designer.Find(".designer-summary").TextContent); // only the second is left
    }

    /// <summary>A13: CREATE TABLE ran, the schema could not be read again – the tab closed with the rest and the failure.</summary>
    [Fact]
    public async Task A_created_table_the_schema_does_not_show_yet_keeps_its_draft_until_it_does()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var created = App.Shell.OpenNewTable("APP_USER")!;
        (created.Name, created.Designer.Columns[0].Name, created.Comment) = ("ort", "ID", "Orte");
        var designer = Render<TableDesigner>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage)
            .AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.Details, created.Designer.Table).Add(c => c.NewTab, created).Add(c => c.WorkspaceId, created.WorkspaceId));
        App.FailDdl = sql => sql.StartsWith("COMMENT", StringComparison.Ordinal) ? new DatabaseException("ORA-00604: error", "ORA-00604") : null;
        App.FailSchemaRead = () => new DatabaseException("ORA-00604: error", "ORA-00604");

        await RunAsync(designer);

        Assert.Contains(created, App.WorkspaceOf(scope).Tabs);
        await designer.WaitForAssertionAsync(() => Assert.Contains("ORT ist angelegt", Summary(designer)));
        Assert.False(RunEnabled(designer));

        App.FailSchemaRead = null;
        var ort = new TableSummary("APP_USER", "ORT", TableKind.Table);
        App.Tables = [TestApp.Kunden, ort];
        App.OtherDetails["ORT"] = new TableDetails(ort, [new ColumnInfo("ID", "VARCHAR2", 50, false, null, null, true, false, null, 1)], [], [], false);
        await designer.InvokeAsync(() => App.Lifecycle.ReloadSchemaAsync(scope));
        designer.Render();

        await designer.WaitForAssertionAsync(() => Assert.DoesNotContain(created, App.WorkspaceOf(scope).Tabs));
        var tab = App.WorkspaceOf(scope).Tabs.OfType<TableTab>().Single(t => t.Table.Name == "ORT");
        Assert.NotNull(tab.Designer?.ToLay); // the view that opens lays the rest over the table
    }

    /// <summary>The column ran, its comment did not: the draft goes on as an edit, and the whole first change is what others get.</summary>
    [Fact]
    public async Task After_a_run_that_stopped_only_the_rest_is_left_and_edited_it_is_no_change_for_others()
    {
        await App.Connections.SaveAsync(TestApp.Profile("Andere"), null, Ct);
        var (designer, tab, scope) = await RenderInTabAsync();
        await App.Connections.SaveAsync(scope.Profile!, null, Ct);
        await designer.InvokeAsync(() =>
        {
            var fax = tab.Designer!.Draft.AddColumn();
            (fax.Name, fax.Comment) = ("FAX", "Fax-Nummer");
        });
        designer.Render();
        App.FailDdl = sql =>
        {
            if (sql.StartsWith("COMMENT", StringComparison.Ordinal))
            {
                return new DatabaseException("ORA-00054: resource busy", "ORA-00054");
            }

            App.KundenDetails = App.KundenDetails with { Columns = [.. App.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 50, true, null, null, true, false, null, 3)] };
            return null;
        };

        await RunAsync(designer);

        await designer.WaitForAssertionAsync(() => Assert.Contains("1 Statement", designer.Find(".designer-summary").TextContent));
        Assert.All(tab.Designer!.Draft.Columns, c => Assert.False(c.IsNew));
        Assert.NotNull(tab.Designer.First);
        bool OffersOthers() => designer.FindAll(".designer-head button").Any(b => b.TextContent.Trim().StartsWith("Ausführen auf", StringComparison.Ordinal));
        Assert.True(OffersOthers()); // the whole change of the first run

        await designer.InvokeAsync(() => designer.FindAll("textarea[aria-label='Kommentar']")[0].InputAsync("anders"));
        await designer.WaitForAssertionAsync(() => Assert.False(OffersOthers()));
    }

    [Fact]
    public async Task A_failed_count_warns_and_a_size_that_is_no_number_stops_the_run()
    {
        var (designer, _, _) = await RenderInTabAsync();
        App.OnCount = () => Task.FromException<long>(new DatabaseException("ORA-01031: insufficient privileges", "ORA-01031"));
        await TickNotNullAsync(designer);
        await designer.WaitForAssertionAsync(() => Assert.Single(designer.FindAll(".summary-chip.warn")));
        await designer.WaitForAssertionAsync(() => Assert.True(RunEnabled(designer))); // Oracle decides, the user was told

        await FireAsync(designer, $"input[aria-label='{FerretSharp.UI.Resources.SchemaViewText.Designer_Size}']", e => e.InputAsync("abc"));
        await designer.WaitForAssertionAsync(() => Assert.False(RunEnabled(designer)));
    }

    [Fact]
    public async Task An_edit_after_run_on_makes_the_plan_taken_stale()
    {
        await App.Connections.SaveAsync(TestApp.Profile("Andere"), null, Ct);
        var (designer, tab, scope) = await RenderInTabAsync();
        await App.Connections.SaveAsync(scope.Profile!, null, Ct);
        await FireAsync(designer, "textarea[aria-label='Kommentar']", e => e.InputAsync("neu"));
        await designer.InvokeAsync(() => designer.FindAll(".designer-head button").Single(b => b.TextContent.Trim().StartsWith("Ausführen auf", StringComparison.Ordinal)).ClickAsync());
        var source = App.Rollout.Current!.Upfront!;
        Assert.Null(App.Rollout.BlockOf(App.Shell, App.Lifecycle, source));

        await FireAsync(designer, "textarea[aria-label='Kommentar']", e => e.InputAsync("anders"));

        await designer.WaitForAssertionAsync(() => Assert.Equal(RolloutBlock.Stale, App.Rollout.BlockOf(App.Shell, App.Lifecycle, source)));
        Assert.Same(tab, App.Rollout.Current.Origin);
    }

    /// <summary>Code review of R18: a referenced table created since kept the problem, and the run locked, for as long as the draft.</summary>
    [Fact]
    public async Task A_referenced_table_created_meanwhile_is_no_longer_missing()
    {
        var (designer, tab, scope) = await RenderInTabAsync();
        var land = new TableRef("APP_USER", "LAND");
        await designer.InvokeAsync(() => tab.Designer!.Draft.AddForeignKey(new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], land, ["ID"], FkSource.ClrModel)));
        designer.Render();
        await designer.WaitForAssertionAsync(() => Assert.Contains("APP_USER.LAND gibt es hier nicht", Summary(designer), StringComparison.Ordinal));
        var summary = new TableSummary("APP_USER", "LAND", TableKind.Table);
        App.Tables = [TestApp.Kunden, summary];
        App.OtherDetails["LAND"] = new TableDetails(summary, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false);

        await designer.InvokeAsync(() => App.Lifecycle.ReloadSchemaAsync(scope));
        designer.Render();

        await designer.WaitForAssertionAsync(() => Assert.DoesNotContain("LAND gibt es hier nicht", Summary(designer), StringComparison.Ordinal));
        Assert.Empty(tab.Designer!.Draft.MissingReferences);
    }

    /// <summary>
    /// Code review of R18: the view built anew in the middle of the run cancelled it and laid the draft over the table before
    /// the run said how far it got. The tab waits, and a count does not go between the statements.
    /// </summary>
    [Fact]
    public async Task A_table_changed_elsewhere_during_the_run_neither_ends_it_nor_is_forgotten()
    {
        var (designer, tab, scope) = await RenderInTabAsync();
        tab.UseStructure(App.KundenDetails);
        await App.WriteAsync(scope);
        await TickNotNullAsync(designer);
        await designer.WaitForAssertionAsync(() => Assert.True(RunEnabled(designer)));
        var counted = 0;
        App.CountRows = _ => Interlocked.Increment(ref counted) * 0;
        var ddl = new TaskCompletionSource();
        App.OnDdl = () => ddl.Task;
        App.FailDdl = _ => new DatabaseException("ORA-00054: resource busy", "ORA-00054");
        var run = RunAsync(designer);
        await designer.WaitForElementAsync(".run-progress");
        var before = tab.StructureVersion;
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0] with { Comment = "neu" }, .. App.KundenDetails.Columns.Skip(1)] };

        await designer.InvokeAsync(() => App.Lifecycle.RefreshSchemaAsync(scope));
        designer.Render();
        Assert.Equal((before, 0), (tab.StructureVersion, counted));

        ddl.SetResult();
        await run;
        await Wait.UntilAsync(() => tab.StructureVersion > before, "the tab takes the new structure once nothing runs");
    }
}
