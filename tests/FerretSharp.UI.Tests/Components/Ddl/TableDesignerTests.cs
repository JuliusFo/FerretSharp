using Bunit;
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
        await designer.WaitForElementAsync("input[aria-label='Default']");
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
        await FireAsync(designer, "input[aria-label='Default']", e => e.InputAsync("APP_USER.KUNDEN_SEQ.NEXTVAL"));
        await designer.WaitForAssertionAsync(() => Assert.Contains("1 Statement", designer.Find(".designer-summary").TextContent));
        Assert.DoesNotContain("Im Skript steht noch", Summary(designer));
        Assert.Empty(designer.FindAll(".summary-chip.warn"));

        await FireAsync(designer, ".designer-head .owner-switch", e => e.ClickAsync());

        await designer.WaitForAssertionAsync(() => Assert.Contains("Im Skript steht noch APP_USER. vor Namen ohne Anführungszeichen", Summary(designer)));
        Assert.Contains("1 Warnung", designer.Find(".summary-chip.warn").TextContent);

        await FireAsync(designer, ".designer-head .owner-switch", e => e.ClickAsync());

        await designer.WaitForAssertionAsync(() => Assert.Empty(designer.FindAll(".summary-chip.warn")));
    }
}
