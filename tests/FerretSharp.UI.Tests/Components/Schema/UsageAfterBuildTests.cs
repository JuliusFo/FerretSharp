using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// A build of the linked project while a view showing the code usage is open (deep review 3.84.0 clr-model, MS6): the
/// inspector and the designer read the index again, the report says that what it shows is of the build before.
/// </summary>
public sealed class UsageAfterBuildTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public UsageAfterBuildTests()
    {
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        Services.AddSingleton(new CodeUsageOpener(Substitute.For<ICodeEditorLauncher>(), new WorkClones(_folder.Combine("work-clones.json")), App.Settings));
        Services.AddSingleton(new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")));
    }

    private static readonly ModelExport Model = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
    ]);

    /// <summary>The next load of the model: another build (null: it fails).</summary>
    private async Task BuildAsync(ConnectionScope scope, ModelExport? next)
    {
        App.Services.GetRequiredService<IModelHostRunner>()
            .ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(next is null ? new ModelHostResult(null, new ModelHostError(ModelHostErrorKind.ModelBuildFailed, "OnModelCreating failed")) : new ModelHostResult(next, null));
        await scope.Models.LoadAsync();
    }

    private void Cascade<TComponent>(ComponentParameterCollectionBuilder<TComponent> p, ConnectionScope scope)
        where TComponent : IComponent =>
        p.AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage).AddCascadingValue(scope.Quality)
            .AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).AddCascadingValue(App.Window);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_open_designer_and_inspector_read_the_new_build(bool designer)
    {
        var scope = await App.OpenWithProjectAsync(Model);
        if (designer)
        {
            Render<TableDesigner>(p =>
            {
                Cascade(p, scope);
                p.Add(c => c.Details, App.KundenDetails).Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id);
            });
        }
        else
        {
            var tab = App.Shell.OpenTable(TestApp.Kunden, TabMode.Data)!;
            Render<ColumnInspector>(p =>
            {
                Cascade(p, scope);
                p.Add(c => c.Tab, tab).Add(c => c.Details, App.KundenDetails);
            });
        }

        await Wait.UntilAsync(() => scope.Usage.State.Phase == CodeUsagePhase.Ready, "the index is read for the view");

        await BuildAsync(scope, Model with { EfVersion = "8.0.1" });

        await Wait.UntilAsync(() => scope.Usage.State is { Phase: CodeUsagePhase.Ready, Result.Index.Model.EfVersion: "8.0.1" }, "the index is read for the new build");
    }

    [Fact]
    public async Task The_report_says_that_model_or_usage_are_of_the_build_before()
    {
        var scope = await App.OpenWithProjectAsync(Model);
        await scope.Usage.EnsureAsync(Ct);
        var page = Render<ReportPage>(p => Cascade(p, scope));
        string[] Warnings() => [.. page.FindAll(".report-sources .src.warn").Select(e => e.TextContent.Trim())];
        await page.WaitForAssertionAsync(() => Assert.Contains("unvollständig", Assert.Single(Warnings()), StringComparison.Ordinal)); // its assembly is empty

        await BuildAsync(scope, Model with { EfVersion = "8.0.1" });
        await page.WaitForAssertionAsync(() => Assert.Contains("veraltet", Assert.Single(Warnings()), StringComparison.Ordinal));
        Assert.Contains(page.FindAll("button.report-tile.idle"), t => t.TextContent.Contains("Verwendung im Code", StringComparison.Ordinal)); // no list of the build before to delete from: "read"

        await BuildAsync(scope, null);
        await page.WaitForAssertionAsync(() => Assert.Contains(Warnings(), w => w.Contains("neu laden fehlgeschlagen", StringComparison.Ordinal)));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }
}
