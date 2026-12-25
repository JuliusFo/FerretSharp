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

    /// <summary>
    /// Deep review 3.84.0 code-write, GW-4: the model laid over a new schema while the work clone was being read – the plan against
    /// the old one stayed, beside the rows of the new one, and could be written.
    /// </summary>
    [Fact]
    public async Task A_model_that_changes_while_the_clone_is_read_is_planned_against_anew()
    {
        using var clone = new TestFolder();
        var (view, scope) = await RenderWithCloneAsync(clone);

        using var reading = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var plans = 0;
        view.Instance.Reading = () =>
        {
            if (Interlocked.Increment(ref plans) == 1)
            {
                reading.Set();
                go.Wait(Ct);
            }
        };
        await view.InvokeAsync(() => App.WorkClones.SetActiveAsync(scope.Active.Profile?.Group, clone.Path, Ct)); // plans again
        await Wait.UntilAsync(() => reading.IsSet, "the clone is being read");
        await AddColumnAsync(scope, "BEMERKUNG");
        go.Set();

        await view.WaitForAssertionAsync(() => Assert.Contains("public string Bemerkung { get; set; }", view.Markup, StringComparison.Ordinal));
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
    }

    /// <summary>
    /// Code review of R22, finding 5: "Write" on a clone that switched its branch plans anew itself. A model that changed while that
    /// ran left the button locked, with nothing to say why.
    /// </summary>
    [Fact]
    public async Task A_model_that_changes_while_writing_plans_anew_is_planned_against_too()
    {
        using var clone = new TestFolder();
        var (view, scope) = await RenderWithCloneAsync(clone);
        using var reading = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var hold = false;
        view.Instance.Reading = () =>
        {
            if (Volatile.Read(ref hold) && !reading.IsSet)
            {
                reading.Set();
                go.Wait(Ct);
            }
        };
        await AddColumnAsync(scope, "BEMERKUNG");
        await view.WaitForAssertionAsync(() => Assert.False(view.Find("button.btn.primary").HasAttribute("disabled")));

        File.WriteAllText(clone.Combine(".git", "HEAD"), "ref: refs/heads/y");
        Volatile.Write(ref hold, true);
        var writing = view.Find("button.btn.primary").ClickAsync(new());
        await Wait.UntilAsync(() => reading.IsSet, "writing plans anew");
        await AddColumnAsync(scope, "KOMMENTAR");
        go.Set();
        await writing;

        await view.WaitForAssertionAsync(() => Assert.Contains("public string Kommentar { get; set; }", view.Markup, StringComparison.Ordinal));
        Assert.False(view.Find("button.btn.primary").HasAttribute("disabled"));
        Assert.DoesNotContain("Bemerkung", File.ReadAllText(clone.Combine("Kunde.cs")), StringComparison.Ordinal);
    }

    private async Task AddColumnAsync(ConnectionScope scope, string name)
    {
        App.KundenDetails = App.KundenDetails with { Columns = [.. App.KundenDetails.Columns, Clob(name, App.KundenDetails.Columns.Count + 1)] };
        await scope.Models.LoadAsync();
    }

    /// <summary>The view on KUNDEN with a linked project and a work clone holding its entity, planned once: nothing to change.</summary>
    private async Task<(IRenderedComponent<ProjectCodeChangeView> View, ConnectionScope Scope)> RenderWithCloneAsync(TestFolder clone)
    {
        Directory.CreateDirectory(clone.Combine(".git"));
        File.WriteAllText(clone.Combine(".git", "HEAD"), "ref: refs/heads/x");
        File.WriteAllText(clone.Combine("Shop.Data.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(clone.Combine("Kunde.cs"), "namespace Shop;\n\npublic class Kunde\n{\n    public int Id { get; set; }\n}\n");
        var scope = await App.OpenWithProjectAsync(new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
            [new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden")]));
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(scope.Models.State.Link!.ProjectFile)!, ".git"));
        await App.WorkClones.SetActiveAsync(scope.Active.Profile?.Group, clone.Path, Ct);
        var view = Render<ProjectCodeChangeView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(scope.Models)
            .Add(v => v.Request, new CodeChangeRequest.ForDrift(TestApp.Kunden.Ref, DriftChoice.Default)));
        await view.WaitForAssertionAsync(() => Assert.Contains("ist nichts zu ändern", view.Markup, StringComparison.Ordinal));
        return (view, scope);
    }
}
