using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Ddl;

/// <summary>
/// The rollout dialog opened from the designer before its first run (WP-118): the source is its first row, ticked for good,
/// without "Check again" – its plan is the designer's. The run itself is <c>RolloutServiceTests</c>.
/// </summary>
public sealed class RolloutDialogTests : ComponentTest
{
    private static readonly DdlStep SourceStep = new("KUNDEN", DdlStepKind.AddColumn, """ALTER TABLE "APP_USER"."KUNDEN" ADD ("FAX" VARCHAR2(30))""");

    /// <summary>Dev (the source) and Test of one group, connected, the dialog opened from the designer and checked.</summary>
    private async Task<ConnectionScope> OpenFromTheDesignerAsync()
    {
        var source = TestApp.Profile("Dev") with { Group = "Kunde" };
        var test = TestApp.Profile("Test") with { Group = "Kunde", Address = new HostPortAddress("test.example.com", 1521, "ORCLPDB", null) };
        await App.Connections.SaveAsync(source, null, Ct);
        await App.Connections.SaveAsync(test, null, Ct);
        var sourceScope = await App.OpenAsync(source);
        await App.OpenAsync(test);
        var before = App.KundenDetails;
        var fax = new ColumnInfo("FAX", "VARCHAR2", 30, true, null, null, true, false, null, 0);
        var change = new TableChange(before, [], new TableDraft([.. before.Columns.Select(c => new ColumnDraft(c.Name, c)), new ColumnDraft(null, fax)]));
        App.Rollout.Open(change, source, "APP_USER",
            upfront: new RolloutSource(sourceScope.Workspaces.Active!.Id, [SourceStep], [], [], null, null));
        await App.Rollout.CheckAllAsync(App.Shell);
        return sourceScope;
    }

    [Fact]
    public async Task The_source_stands_first_ticked_for_good_and_without_check_again()
    {
        await OpenFromTheDesignerAsync();

        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        var rows = dialog.FindAll(".rollout-row");
        Assert.Equal(2, rows.Count);
        var first = rows[0];
        Assert.Contains("source", first.ClassName, StringComparison.Ordinal);
        Assert.Contains("Quelle", first.TextContent, StringComparison.Ordinal);
        var tick = first.QuerySelector("input[type=checkbox]")!;
        Assert.True(tick.HasAttribute("checked"));
        Assert.True(tick.HasAttribute("disabled")); // not to be unticked
        Assert.Null(first.QuerySelector($"button[aria-label='{FerretSharp.UI.Resources.SchemaViewText.Rollout_CheckAgain}']"));
        Assert.NotNull(rows[1].QuerySelector($"button[aria-label='{FerretSharp.UI.Resources.SchemaViewText.Rollout_CheckAgain}']"));
        Assert.Equal("Auf 2 Verbindungen ausführen …", dialog.Find("footer .btn.primary").TextContent.Trim()); // the source counts
    }

    [Fact]
    public async Task A_failed_source_says_that_no_other_connection_starts()
    {
        await OpenFromTheDesignerAsync();
        App.Rollout.Confirm(App.Shell, App.Lifecycle);
        App.FailDdl = _ => new DatabaseException("ORA-00054: resource busy", "ORA-00054");
        await App.Rollout.RunAsync(App.Shell, App.Lifecycle);

        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        // Not the general "nothing ticked can run yet": the target is ready, it waits for the source (E2E WP-118).
        Assert.Contains("ist nicht durchgelaufen, deshalb startet keine andere Verbindung", dialog.Find("footer").TextContent, StringComparison.Ordinal);
        Assert.True(dialog.Find("footer .btn.primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task The_confirmation_names_other_workspaces_writing_on_the_source_s_connection()
    {
        var scope = await OpenFromTheDesignerAsync();
        var second = (await scope.Workspaces.CreateAsync("Zweiter")).Id;
        App.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active!.Id, scope.Active.Schema!);
        await scope.Workspaces.ExecuteAsync(second, new QuerySpec("UPDATE \"APP_USER\".\"KUNDEN\" SET name = 'x' WHERE id = 1", []), Ct);
        App.Rollout.Confirm(App.Shell, App.Lifecycle);

        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        // As the designer's own confirmation: their locks make the DDL fail (review WP-118).
        var source = dialog.FindAll(".rollout-dialog li")[0];
        Assert.Contains("Zweiter", source.TextContent, StringComparison.Ordinal);
        Assert.Contains("KUNDEN", source.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_to_the_source_s_table_cannot_be_ticked()
    {
        // Same address and user as the source: its table (review WP-118).
        await App.Connections.SaveAsync(TestApp.Profile("Dev copy") with { Group = "Kunde" }, null, Ct);
        await OpenFromTheDesignerAsync();

        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        var twin = dialog.FindAll(".rollout-row").Single(r => r.TextContent.Contains("dieselbe Tabelle wie die Quelle", StringComparison.Ordinal));
        var tick = twin.QuerySelector("input[type=checkbox]")!;
        Assert.False(tick.HasAttribute("checked"));
        Assert.True(tick.HasAttribute("disabled")); // a click ticked it on screen and, the second, dropped it from the remembered ones
    }

    /// <summary>Review 3.83.0 windows, A33: every window's shell mounts the dialog, and it opened – modal – in all of them.</summary>
    [Fact]
    public async Task Only_the_window_of_the_source_shows_the_dialog()
    {
        var other = App.OpenWindow();
        await OpenFromTheDesignerAsync();

        var here = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).AddCascadingValue(App.Window));
        var there = Render<RolloutDialog>(p => p.AddCascadingValue(other.State).AddCascadingValue(other.Lifecycle).AddCascadingValue(other.Window));

        Assert.NotEmpty(here.FindAll(".rollout-dialog"));
        Assert.Empty(there.FindAll(".rollout-dialog"));
    }

    /// <summary>Escape in the confirmation is its "Cancel" (review 3.75.0, A21), and what is rolled back stands there by name.</summary>
    [Fact]
    public async Task The_confirmation_lists_what_is_rolled_back_and_escape_goes_back_to_the_list()
    {
        await OpenFromTheDesignerAsync();
        var target = Assert.Single(App.Rollout.Current!.Targets);
        await App.WriteAsync(App.Hub.Find(target.Profile.Id)!);
        target.RollBack = true;
        target.Choose(true);
        App.Rollout.Confirm(App.Shell, App.Lifecycle);

        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        var row = dialog.FindAll(".rollout-confirm li")[1];
        Assert.Contains("rollt vorher die nicht committeten Änderungen", row.TextContent, StringComparison.Ordinal);
        Assert.Contains("KUNDEN", row.TextContent.ToUpperInvariant(), StringComparison.Ordinal);
        await dialog.InvokeAsync(() => dialog.Find(".rollout-dialog").KeyDownAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }));
        Assert.NotNull(App.Rollout.Current);
        Assert.Null(App.Rollout.Current!.Confirmed);
    }

    /// <summary>Found end to end: the rest on a target was confirmed with "Dev runs first", which had run long before.</summary>
    [Fact]
    public async Task Only_a_confirmation_with_the_source_says_that_it_runs_first()
    {
        const string first = "läuft zuerst: Scheitert";
        await OpenFromTheDesignerAsync();
        App.Rollout.Confirm(App.Shell, App.Lifecycle);
        var dialog = Render<RolloutDialog>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));
        Assert.Contains(first, dialog.Find(".rollout-confirm").TextContent, StringComparison.Ordinal);

        await dialog.InvokeAsync(() => App.Rollout.RunAsync(App.Shell, App.Lifecycle));
        var target = Assert.Single(App.Rollout.Current!.Targets);
        await Wait.UntilAsync(() => target is { Checking: false, Check: not null }, "checked again after the run"); // KUNDEN here never changes: all is still to do
        target.Choose(true);
        await dialog.InvokeAsync(() => App.Rollout.Confirm(App.Shell, App.Lifecycle));
        dialog.Render();

        Assert.Single(dialog.FindAll(".rollout-confirm li"));
        Assert.DoesNotContain(first, dialog.Find(".rollout-confirm").TextContent, StringComparison.Ordinal);
    }
}
