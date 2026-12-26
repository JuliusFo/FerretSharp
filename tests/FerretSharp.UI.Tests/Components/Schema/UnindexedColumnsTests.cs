using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// Columns the code filters by without an index (small-index-hints-and-copy-limit), in the whole tab: marked in the "Columns"
/// view, named by the designer, and "Create index" in the "Usage" view opens a draft in the "Indexes" view. Which columns
/// they are is <c>CodeUsageRowsTests</c>' matter.
/// </summary>
public sealed class UnindexedColumnsTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public UnindexedColumnsTests()
    {
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConditionHistoryStore(_folder.Combine("condition-history")));
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new CodeUsageOpener(Substitute.For<ICodeEditorLauncher>(), new WorkClones(_folder.Combine("work-clones.json")), App.Settings));
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
        App.KundenDetails = App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, Column("NAME", "VARCHAR2", 2), Column("EMAIL", "VARCHAR2", 3), Column("NOTIZ", "CLOB", 4)],
        };
        App.Indexes = [Index("ID"), Index("EMAIL")];
        App.CodeUses = [Filter("Id"), Filter("Name"), Filter("Email"), Filter("Notiz")];
    }

    private static ColumnInfo Column(string name, string type, int position) => new(name, type, 50, true, null, null, true, false, null, position);

    private static IndexInfo Index(string column) =>
        new("APP_USER", "IX_" + column, "NORMAL", false, "VALID", [new IndexColumn(column, false, false)], null, false, true);

    private static CodeUse Filter(string property) => new("Shop.Kunde", property, CodeUseKind.Filter, "Shop.KundenService", "Find", null, null);

    private static PropertyExport Property(string name) => new(name, "string", true, false, name.ToUpperInvariant(), null, null, null, false, null);

    private static readonly ModelExport Model = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Property("Id"), Property("Name"), Property("Email"), Property("Notiz")], ["Id"], [], "Kunden"),
    ]);

    private async Task<(IRenderedComponent<TabHost> View, TableTab Tab)> OpenAsync(TabMode mode, bool project = true)
    {
        var scope = project ? await App.OpenWithProjectAsync(Model) : await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden, mode)!;
        return (Render<TabHost>(p => p.Add(h => h.Scope, scope).Add(h => h.Shell, App.Shell).Add(h => h.Lifecycle, App.Lifecycle).Add(h => h.Tab, tab)), tab);
    }

    private static List<string> Marked(IRenderedComponent<TabHost> view) =>
        [.. view.FindAll("table.columns tr").Where(r => r.QuerySelector(".fs-badge.no-index") is not null).Select(r => r.QuerySelector("td.name")!.TextContent.Trim())];

    private static Task ShowAsync(IRenderedComponent<TabHost> view, TabMode mode) => view.InvokeAsync(() =>
        view.FindAll(".tab-toolbar [role=tab]").Single(b => b.TextContent.Trim() == TabModeLabels.All.Single(m => m.Mode == mode).Label).ClickAsync());

    private static Task ClickCreateAsync(IRenderedComponent<TabHost> view, string column) => view.InvokeAsync(() =>
        view.FindAll(".usage-section .advice .mono").Single(c => c.TextContent.Trim().StartsWith(column, StringComparison.Ordinal)).QuerySelector("button")!.ClickAsync());

    [Fact]
    public async Task The_columns_view_marks_them_and_shares_the_read_of_the_indexes_with_the_usage_view()
    {
        var (view, _) = await OpenAsync(TabMode.Structure);

        await view.WaitForAssertionAsync(() => Assert.Equal(["NAME", "NOTIZ"], Marked(view)));
        await ShowAsync(view, TabMode.Usage);
        await view.WaitForAssertionAsync(() => Assert.NotEmpty(view.FindAll(".usage-section .advice")));
        await ShowAsync(view, TabMode.Structure);

        Assert.Equal(1, App.IndexReads); // three queries over the VPN: neither per view nor per render
    }

    /// <summary>A reload reads the indexes again; one that fails says so and marks nothing – the marks could be from before the DDL.</summary>
    [Fact]
    public async Task After_a_reload_that_cannot_read_the_indexes_nothing_is_marked_and_a_note_says_why()
    {
        var (view, tab) = await OpenAsync(TabMode.Structure);
        await view.WaitForAssertionAsync(() => Assert.NotEmpty(Marked(view)));

        App.FailIndexRead = new DatabaseException("ORA-01031: insufficient privileges", "ORA-01031");
        await view.InvokeAsync(() => App.Shell.RequestTabCommand(tab, TabCommand.Refresh));

        await view.WaitForAssertionAsync(() => Assert.Contains(ModelViewText.Usage_IndexesFailed, view.Find(".detail-error").TextContent, StringComparison.Ordinal));
        Assert.Empty(Marked(view));
    }

    /// <summary>Nothing to mark: no linked project, no code filtering by a column of the table, a view (it has no indexes).</summary>
    [Theory]
    [InlineData("no project")]
    [InlineData("no filter")]
    [InlineData("view")]
    public async Task Without_anything_to_mark_the_indexes_are_not_read(string why)
    {
        App.CodeUses = why == "no filter" ? [Filter("Name") with { Kind = CodeUseKind.Read }] : App.CodeUses;
        if (why == "view")
        {
            App.KundenDetails = App.KundenDetails with { Table = App.KundenDetails.Table with { Kind = TableKind.View } };
        }

        var (view, _) = await OpenAsync(TabMode.Structure, project: why != "no project");

        await view.WaitForElementAsync("table.columns");
        if (why != "no project")
        {
            var usage = App.Hub.Open.Single().Usage;
            await Wait.UntilAsync(() => usage.State.Phase == CodeUsagePhase.Ready, "the code usage is read");
        }

        await view.InvokeAsync(App.Shell.NotifyChanged);
        Assert.Empty(Marked(view));
        Assert.Equal(0, App.IndexReads);
    }

    [Fact]
    public async Task Create_index_in_the_usage_view_opens_a_draft_for_the_column_in_the_indexes_view()
    {
        var (view, tab) = await OpenAsync(TabMode.Usage);
        await view.WaitForElementAsync(".usage-section .advice button");
        Assert.Equal(["NAME " + SchemaViewText.Indexes_Create, "NOTIZ"], // no index on a CLOB
            view.FindAll(".usage-section .advice .mono").Select(c => string.Join(' ', c.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));

        await ClickCreateAsync(view, "NAME");

        await view.WaitForAssertionAsync(() => Assert.Equal(["NAME"], tab.IndexDraft?.Columns));
        Assert.Equal((TabMode.Indexes, null), (tab.Mode, tab.IndexWanted));
        await view.WaitForAssertionAsync(() => Assert.Equal("IX_KUNDEN_NAME", view.Find(".index-draft input").GetAttribute("value")));
        Assert.Null(App.Shell.Notice);
    }

    /// <summary>
    /// Code review, 1: while the indexes are read again (F5, after a CREATE INDEX, over the VPN) nothing was seen, and a draft
    /// begun meanwhile was gone once they came.
    /// </summary>
    [Fact]
    public async Task While_the_indexes_are_read_again_the_draft_opens_at_once()
    {
        var (view, tab) = await OpenAsync(TabMode.Indexes);
        await view.WaitForElementAsync("table.columns");
        await ShowAsync(view, TabMode.Usage);
        await view.WaitForElementAsync(".usage-section .advice button");
        var read = new TaskCompletionSource();
        App.HoldIndexRead = read.Task;
        await view.InvokeAsync(() => App.Shell.RequestTabCommand(tab, TabCommand.Refresh));
        await Wait.UntilAsync(() => App.IndexReads >= 4, "both views read the indexes again");

        await ClickCreateAsync(view, "NAME");

        await view.WaitForElementAsync(".index-draft");
        await view.InvokeAsync(() => tab.IndexDraft!.Add("EMAIL")); // the user goes on
        read.SetResult();
        await view.InvokeAsync(App.Shell.NotifyChanged);
        await view.WaitForAssertionAsync(() => Assert.Equal(["NAME", "EMAIL"], tab.IndexDraft?.Columns));
    }

    /// <summary>The draft in the "Indexes" view is not in sight from "Usage": another one stays, and the user is told.</summary>
    [Theory]
    [InlineData("EMAIL", true)]
    [InlineData("NAME", false)]
    public async Task An_open_draft_is_not_replaced(string open, bool told)
    {
        var (view, tab) = await OpenAsync(TabMode.Usage);
        await view.WaitForElementAsync(".usage-section .advice button");
        var draft = tab.IndexDraft = new IndexDraftEditor(TestApp.Kunden.Ref, App.Indexes);
        draft.Add(open);
        draft.Add("ID");

        await ClickCreateAsync(view, "NAME");

        await view.WaitForElementAsync(".index-draft");
        Assert.Same(draft, tab.IndexDraft);
        Assert.Equal([open, "ID"], draft.Columns);
        Assert.Equal(told, App.Shell.Notice is not null);
    }

    /// <summary>From the indexes the designer reads anyway; a column the draft drops needs none, and the note is no warning on the draft.</summary>
    [Fact]
    public async Task The_designer_names_them_without_counting_a_warning()
    {
        var scope = await App.OpenWithProjectAsync(Model);
        var designer = Render<TableDesigner>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage)
            .AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.Details, App.KundenDetails).Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id));
        List<string> Named() => [.. designer.FindAll(".advice .mono").Select(c => c.TextContent.Trim())];

        await designer.WaitForAssertionAsync(() => Assert.Equal(["NAME", "NOTIZ"], Named()));
        Assert.Empty(designer.FindAll(".advice button"));
        Assert.Empty(designer.FindAll(".summary-chip.warn"));

        await designer.InvokeAsync(() => designer.FindAll("button.icon-btn").Where(b => b.GetAttribute("title") == SchemaViewText.Designer_Drop).ElementAt(1).ClickAsync());

        await designer.WaitForAssertionAsync(() => Assert.Equal(["NOTIZ"], Named()));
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
}
