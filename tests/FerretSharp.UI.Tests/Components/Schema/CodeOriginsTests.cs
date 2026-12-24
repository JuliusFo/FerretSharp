using Bunit;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// "Origin in code" of the server load (WP-76) with the places measured in an attached app before the estimated candidates
/// (WP-45): measured ones need no linked project.
/// </summary>
public sealed class CodeOriginsTests : ComponentTest
{
    private const string Sql = "SELECT * FROM KUNDEN WHERE ID = :p_0";

    private static readonly ModelExport Model = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
    ]);

    private static readonly StatementCaller Place = new([new CodeFrame("Shop.Orders", "GetOpen", "Orders.cs", 7)], 3);

    public CodeOriginsTests() =>
        Services.AddSingleton(new CodeUsageOpener(Substitute.For<ICodeEditorLauncher>(), new WorkClones("unused.json"), App.Settings));

    private IRenderedComponent<CodeOrigins> Show(ConnectionScope scope, params StatementCaller[] measured) =>
        Render<CodeOrigins>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(scope.Active).AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage)
            .Add(c => c.Sql, Sql).Add(c => c.Open, true).Add(c => c.Measured, measured));

    [Fact]
    public async Task Measured_places_show_without_a_linked_project_and_nothing_shows_without_them()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));

        Assert.Empty(Show(scope).FindAll(".code-origins"));
        var view = Show(scope, Place);

        Assert.Contains("Orders.GetOpen", view.Markup, StringComparison.Ordinal);
        Assert.Equal([AppStatementsText.AppStatements_CallersMeasured], view.FindAll(".code-origin-part").Select(e => e.TextContent));
    }

    [Fact]
    public async Task Measured_places_come_before_the_estimated_candidates()
    {
        var scope = await App.OpenWithProjectAsync(Model);
        var view = Show(scope, Place);

        await view.WaitForAssertionAsync(() => Assert.Equal(
            [AppStatementsText.AppStatements_CallersMeasured, AppStatementsText.AppStatements_CallersEstimated],
            view.FindAll(".code-origin-part").Select(e => e.TextContent)));
        Assert.Contains("Orders.GetOpen", view.Markup, StringComparison.Ordinal);
    }

    /// <summary>Code review: "N more" stayed unfolded while stepping to the next statement in the dialog.</summary>
    [Fact]
    public async Task The_next_statement_starts_with_the_first_places_again()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        StatementCaller[] many = [.. Enumerable.Range(0, CallerRows.Initial + 2).Select(i => new StatementCaller([new CodeFrame("Shop.Orders", $"M{i}", "Orders.cs", i)], 1))];
        var view = Show(scope, many);
        await view.Find(".code-origin-more").ClickAsync(new());
        Assert.Equal(many.Length, view.FindAll(".caller-list li").Count);

        view.Render(p => p.Add(c => c.Sql, "SELECT * FROM AUFTRAG"));

        Assert.Equal(CallerRows.Initial, view.FindAll(".caller-list li").Count);
    }
}
