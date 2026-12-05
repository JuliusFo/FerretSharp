using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The preview that brings the C# model in line with a table (WP-104): each difference with its checkbox, a property without
/// column with the columns it may have been renamed to – what the user picks goes back as a new request.
/// </summary>
public sealed class ProjectCodeChangeViewTests : ComponentTest
{
    private static ColumnInfo Clob(string name, int position) => new(name, "CLOB", null, false, null, null, true, false, null, position);

    /// <summary>KUNDEN with BEMERKUNG and KOMMENTAR instead of NOTIZ: no unique pair, the user assigns.</summary>
    private async Task<(IRenderedComponent<ProjectCodeChangeView> View, List<CodeChangeRequest> Changed)> RenderAsync()
    {
        App.KundenDetails = App.KundenDetails with { Columns = [.. App.KundenDetails.Columns, Clob("BEMERKUNG", 2), Clob("KOMMENTAR", 3)] };
        using var folder = new TestFolder();
        var file = folder.Combine("shop.ferretmodel.json");
        var model = new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
        [
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
                [new("Id", "int", false, false, "ID", null, null, null, false, null), new("Notiz", "string", true, false, "NOTIZ", null, null, null, false, null)],
                ["Id"], [], "Kunden"),
        ]);
        await ModelFile.WriteAsync(file, model, new ModelFileOrigin("Shop", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);
        var scope = await App.OpenAsync(TestApp.Profile("Test") with { ClrModelFile = file });
        await Wait.UntilAsync(() => scope.Models.Mapping is not null, "the model file is loaded");

        var changed = new List<CodeChangeRequest>();
        var view = Render<ProjectCodeChangeView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(scope.Models)
            .Add(v => v.Request, new CodeChangeRequest.ForDrift(TestApp.Kunden.Ref, DriftChoice.Default))
            .Add(v => v.OnRequestChanged, request => changed.Add(request)));
        return (view, changed);
    }

    [Fact]
    public async Task Each_difference_has_its_checkbox_removing_unchecked_and_a_click_asks_for_it()
    {
        var (view, changed) = await RenderAsync();

        var rows = view.FindAll("li.drift-row");
        Assert.Equal(
        [
            ("neu", "BEMERKUNG (CLOB): Property anlegen", true),
            ("neu", "KOMMENTAR (CLOB): Property anlegen", true),
            ("entfernen", "Notiz: Spalte NOTIZ fehlt – Property entfernen", false),
        ], rows.Select(r => (r.QuerySelector(".drift-kind")!.TextContent, r.QuerySelector(".check > span:last-child")!.TextContent,
            r.QuerySelector("input[type=checkbox]")!.HasAttribute("checked"))));

        await rows[2].QuerySelector("input[type=checkbox]")!.ChangeAsync(new() { Value = true });

        var request = Assert.IsType<CodeChangeRequest.ForDrift>(Assert.Single(changed));
        Assert.True(request.Choice.Checks["remove|Notiz"]);
    }

    [Fact]
    public async Task A_property_without_column_offers_the_free_columns_and_the_choice_makes_it_a_rename()
    {
        var (view, changed) = await RenderAsync();

        var select = view.Find("li.drift-row .drift-rename select");
        Assert.Equal(["", "BEMERKUNG", "KOMMENTAR"], select.QuerySelectorAll("option").Select(o => o.GetAttribute("value")));

        await select.ChangeAsync(new() { Value = "KOMMENTAR" });

        var request = Assert.IsType<CodeChangeRequest.ForDrift>(Assert.Single(changed));
        Assert.Equal("KOMMENTAR", request.Choice.Renames["Notiz"]);
    }
}
