using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>The dock below the diagram in "Abfrage bauen" (WP-97): what of the saved query the schema lacks stands in the warning box.</summary>
public sealed class QueryDesignPanelTests : ComponentTest
{
    private static TableDetails Details(string name, params string[] columns) =>
        new(new TableSummary("APP", name, TableKind.Table), [.. columns.Select(c => new ColumnInfo(c, "NUMBER", null, false, 10, 0, true, false, null, 0))], ["ID"], [], false);

    private static readonly TableDetails Auftrag = Details("AUFTRAG", "ID", "KUNDE_ID");
    private static readonly TableDetails Kunde = Details("KUNDE", "ID");
    private static readonly ForeignKeyInfo AuftragKunde = new("FK_1", Auftrag.Table.Ref, ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);

    /// <summary>The fix of fix/query-linq-notes, lost once in WP-97 (review WP-97, 1).</summary>
    [Fact]
    public async Task A_relationship_the_schema_no_longer_has_is_named_in_the_warning_box()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var editor = new QueryDesignEditor(new TableTab(Guid.NewGuid(), Auftrag.Table));
        editor.Load(new RelationGraph([AuftragKunde]));
        editor.ToggleEdge(AuftragKunde);
        editor.Load(new RelationGraph([])); // the schema read again without the relationship

        var panel = Render<QueryDesignPanel>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.Editor, editor)
            .Add(c => c.Tab, new TableTab(Guid.NewGuid(), Auftrag.Table)));

        var box = panel.Find(".query-dock-body > .query-notes[role=status]");
        Assert.Equal(editor.Notes, box.QuerySelectorAll("p span").Select(s => s.TextContent));
        Assert.NotEmpty(editor.Notes);
    }

    /// <summary>
    /// WP-98 (review, 7): a step read through the context is an info above the code, not a warning – the warning box stays
    /// for what is missing.
    /// </summary>
    [Fact]
    public async Task A_step_through_the_context_is_an_info_above_the_linq_not_in_the_warning_box()
    {
        var auftrag = new TableSummary(TestApp.Kunden.Owner, "AUFTRAG", TableKind.Table);
        var relation = new ForeignKeyInfo("FK_AUFTRAG_KUNDE", auftrag.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);
        var auftragDetails = new TableDetails(auftrag, [Column("ID"), Column("KUNDE_ID")], ["ID"], [], false);
        App.Tables = [TestApp.Kunden, auftrag];
        App.ForeignKeys = [relation];
        App.KundenDetails = new TableDetails(TestApp.Kunden, [Column("ID"), Column("NAME")], ["ID"], [], false);
        App.OtherDetails["AUFTRAG"] = auftragDetails;

        using var folder = new TestFolder();
        var file = folder.Combine("shop.ferretmodel.json");
        static PropertyExport Property(string name, string column) => new(name, "int", false, false, column, null, null, null, false, null);
        var model = new ModelExport(1, "8.0.0", "Shop.Data.ShopContext", "options", null,
        [
            new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
                [Property("Id", "ID"), Property("KundeId", "KUNDE_ID")], ["Id"], [new(["KundeId"], "Shop.Kunde", ["Id"], null, null, false)], "Auftraege"),
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
                [Property("Id", "ID"), Property("Name", "NAME")], ["Id"], [], "Kunden"),
        ]);
        await ModelFile.WriteAsync(file, model, new ModelFileOrigin("Shop.Data", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);

        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev) with { ClrModelFile = file });
        await Wait.UntilAsync(() => scope.Presentations.Mapping is not null, "the model file is loaded");
        var tab = new TableTab(Guid.NewGuid(), auftrag);
        var editor = new QueryDesignEditor(tab);
        editor.Load(new RelationGraph([relation]));
        editor.ToggleEdge(relation);
        editor.Loaded(auftragDetails);
        editor.Loaded(App.KundenDetails);
        editor.ToggleColumn(editor.Design!.Nodes[1], "NAME");

        var panel = Render<QueryDesignPanel>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(scope.Presentations)
            .Add(c => c.Editor, editor)
            .Add(c => c.Tab, tab));
        await panel.FindAll("[role=tab]").Single(b => b.TextContent == "LINQ").ClickAsync(new MouseEventArgs());

        var info = panel.Find(".query-dock-body .query-joins");
        Assert.Contains("db.Kunden", info.TextContent, StringComparison.Ordinal);
        Assert.Empty(panel.FindAll(".query-dock-body .query-notes"));
    }

    private static ColumnInfo Column(string name) => new(name, "NUMBER", null, false, 10, 0, true, false, null, 0);

    /// <summary>
    /// Code review of R29, 1 and 2: a look at "LINQ" took the panel of a running CREATE VIEW away and cancelled it with "the tab was closed",
    /// and the error of a failed one went with the next render.
    /// </summary>
    [Fact]
    public async Task A_view_being_created_goes_on_behind_the_other_outputs_and_its_error_stays()
    {
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        App.Dictionary = reader => reader.GetNameTakenAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var editor = new QueryDesignEditor(tab);
        editor.Load(new RelationGraph([]));
        editor.Loaded(App.KundenDetails);
        editor.ToggleColumn(editor.Design!.Nodes[0], "ID");
        var panel = Render<QueryDesignPanel>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Models).AddCascadingValue(scope.Presentations)
            .Add(c => c.Editor, editor).Add(c => c.Tab, tab));
        Task ShowAsync(string output) => panel.InvokeAsync(() => panel.FindAll("[role=tab]").Single(b => b.TextContent == output).ClickAsync(new MouseEventArgs()));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var atDatabase = false;
        App.OnDdl = () =>
        {
            Volatile.Write(ref atDatabase, true);
            return held.Task;
        };
        App.FailDdl = _ => new DatabaseException("ORA-01031: insufficient privileges", "ORA-01031");

        await ShowAsync("SQL");
        await panel.InvokeAsync(() => panel.FindAll(".query-actions .btn").Single(b => b.TextContent == Resources.SchemaViewText.Query_CreateView).ClickAsync(new MouseEventArgs()));
        await panel.WaitForAssertionAsync(() => Assert.False(panel.Find(".query-view .ddl-buttons .btn.primary").HasAttribute("disabled")));
        await FireAsync(panel, ".query-view .ddl-buttons .btn.primary", b => b.ClickAsync(new MouseEventArgs()));
        var run = FireAsync(panel, ".modal .btn.primary, .modal .danger-solid, .modal .btn.danger", b => b.ClickAsync(new MouseEventArgs()));
        await Wait.UntilAsync(() => Volatile.Read(ref atDatabase), "the statement is at the database");

        await ShowAsync("LINQ");
        Assert.True(panel.Find(".query-view input").HasAttribute("disabled")); // still there, hidden, its name locked
        Assert.Empty(App.Shell.Work.Notices.Entries);
        held.SetResult();
        await run;
        await ShowAsync("SQL");
        panel.Render();

        Assert.Contains("insufficient privileges", panel.Find(".query-view").TextContent, StringComparison.Ordinal);
    }

    /// <summary>Second pass, 1: leaving "Build query" took the dock away and cancelled the CREATE VIEW running in it.</summary>
    [Fact]
    public async Task The_mode_cannot_be_left_while_a_view_is_being_created()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        tab.Design = QueryDesignState.Empty with { Active = true };
        var view = Render<RelationsView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(v => v.Details, App.KundenDetails).Add(v => v.Tab, tab).Add(v => v.Shown, true));
        var run = view.FindComponent<QueryDesignPanel>().Instance.Editor.ViewRun;
        AngleSharp.Dom.IElement Mode() => view.FindAll(".relations-head .btn").Single(b => b.TextContent.Trim() == Resources.SchemaViewText.Query_Build);
        Assert.False(Mode().HasAttribute("disabled"));

        await view.InvokeAsync(run.Begin);
        await view.WaitForAssertionAsync(() => Assert.True(Mode().HasAttribute("disabled")));

        await view.InvokeAsync(run.End);
        await view.WaitForAssertionAsync(() => Assert.False(Mode().HasAttribute("disabled")));
    }
}
