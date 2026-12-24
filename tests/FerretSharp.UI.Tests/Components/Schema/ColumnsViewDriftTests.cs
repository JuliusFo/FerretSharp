using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The bar of the "Columns" view that offers to bring the C# model in line with the table (WP-104): when it shows, and that
/// its button opens the preview.
/// </summary>
public sealed class ColumnsViewDriftTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public ColumnsViewDriftTests()
    {
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    /// <summary>KUNDEN maps only Id: NAME has no property – one difference.</summary>
    private static readonly ModelExport Model = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
    ]);

    private async Task<(IRenderedComponent<ColumnsView> View, TableTab Tab)> RenderAsync(bool project, CodeChangeRequest? pending = null)
    {
        App.KundenDetails = App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        };
        ConnectionScope scope;
        if (project)
        {
            scope = await App.OpenWithProjectAsync(Model);
        }
        else
        {
            var file = _folder.Combine("shop.ferretmodel.json");
            await ModelFile.WriteAsync(file, Model, new ModelFileOrigin("Shop", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);
            scope = await App.OpenAsync(TestApp.Profile("Test") with { ClrModelFile = file });
            await Wait.UntilAsync(() => scope.Models.Mapping is not null, "the model file is loaded");
        }

        var tab = App.Shell.OpenTable(TestApp.Kunden, TabMode.Structure)!;
        tab.CodeChange = pending;
        var view = Render<ColumnsView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Usage)
            .Add(v => v.Details, App.KundenDetails)
            .Add(v => v.Tab, tab)
            .Add(v => v.Shown, true));
        return (view, tab);
    }

    /// <summary>Code review of R18: a foreign key asked for during the run counted as run, and was gone with the draft.</summary>
    [Fact]
    public async Task A_foreign_key_asked_for_while_ddl_runs_waits_for_its_end()
    {
        var (view, tab) = await RenderAsync(project: false);
        tab.Designer = new DesignerSession(new TableDesignerDraft(App.KundenDetails, []));
        var run = App.Shell.Work.BeginDdl(tab.WorkspaceId);
        tab.RequestForeignKey(new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], new TableRef("APP_USER", "LAND"), ["ID"], FkSource.ClrModel));
        tab.OpenDesignerAt = DesignerSection.Constraints;

        view.Render(p => p.Add(v => v.Shown, true));
        Assert.Empty(tab.Designer.Draft.AddedConstraints);

        run.Dispose();
        view.Render(p => p.Add(v => v.Shown, true));
        Assert.Single(tab.Designer.Draft.AddedConstraints);
    }

    /// <summary>Asked for while the schema was read after the run: the request was taken by the designer about to close.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_foreign_key_asked_for_during_a_run_that_goes_through_opens_the_designer_again(bool renderWhileReading)
    {
        Services.AddSingleton(NSubstitute.Substitute.For<IFileSaveService>());
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden, TabMode.Structure)!;
        var view = Render<ColumnsView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations).AddCascadingValue(scope.Usage)
            .Add(v => v.Details, App.KundenDetails).Add(v => v.Tab, tab).Add(v => v.WorkspaceId, scope.Workspaces.Active!.Id).Add(v => v.Shown, true));
        void RenderAgain() => view.Render(p => p.Add(v => v.Shown, true)); // as the shell does with every change of its state
        await view.InvokeAsync(() => view.FindAll("button").First(b => b.TextContent.Trim() == FerretSharp.UI.Resources.SchemaViewText.Designer_Edit).ClickAsync());
        await view.WaitForElementAsync("textarea[aria-label='Kommentar']");
        await view.InvokeAsync(() => view.Find("textarea[aria-label='Kommentar']").InputAsync("neu"));
        var (ddl, schema) = (new TaskCompletionSource(), new TaskCompletionSource());
        App.OnDdl = () => ddl.Task;
        var run = view.InvokeAsync(async () =>
        {
            await view.FindAll(".designer-head button").Single(b => b.TextContent.Trim() == "Ausführen").ClickAsync();
            await view.Find(".modal .danger-solid").ClickAsync();
        });
        await view.WaitForElementAsync(".run-progress");
        await view.InvokeAsync(() =>
        {
            tab.RequestForeignKey(new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], new TableRef("APP_USER", "LAND"), ["ID"], FkSource.ClrModel));
            tab.OpenDesignerAt = DesignerSection.Constraints;
        });
        RenderAgain();
        App.HoldTables = () => schema.Task;
        ddl.SetResult();
        await view.WaitForAssertionAsync(() => Assert.Contains("das Schema wird neu gelesen", view.Markup, StringComparison.Ordinal));
        if (renderWhileReading)
        {
            RenderAgain();
        }

        schema.SetResult();
        await run;
        RenderAgain();

        await view.WaitForAssertionAsync(() => Assert.Single(tab.Designer!.Draft.AddedConstraints));
        Assert.Null(tab.OpenDesignerAt);
        Assert.DoesNotContain(tab.Designer!.Draft.Columns, c => c.IsChanged); // a new draft, not the one that ran
    }

    [Fact]
    public async Task With_a_linked_project_the_bar_names_the_differences_and_opens_the_preview()
    {
        var (view, tab) = await RenderAsync(project: true);

        await view.WaitForAssertionAsync(() => Assert.Equal("Das C#-Modell weicht von der Tabelle ab (1)", view.Find(".model-drift-bar span").TextContent));
        // Find and click on the renderer's thread: a render in between (the model loading) replaced the handler (CI, flaky).
        await view.InvokeAsync(() => view.Find(".model-drift-bar button").ClickAsync(new()));

        Assert.Equal(new CodeChangeRequest.ForDrift(TestApp.Kunden.Ref, DriftChoice.Default), tab.CodeChange);
    }

    /// <summary>
    /// Review WP-104: K9 – a model file cannot be written into, the bar led to "no work clone"; M4 – a designer run that changed
    /// only an index left a request without column changes that hid the bar until the tab was closed.
    /// </summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    public async Task The_bar_needs_a_linked_project_and_shows_beside_a_designer_run_without_column_changes(bool project, bool indexOnlyRun, bool shown)
    {
        var pending = indexOnlyRun ? new CodeChangeRequest.ForTable(App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        }, [], new Dictionary<string, string>()) : null;

        var (view, _) = await RenderAsync(project, pending);

        Assert.Equal(shown, view.FindAll(".model-drift-bar").Count == 1);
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
