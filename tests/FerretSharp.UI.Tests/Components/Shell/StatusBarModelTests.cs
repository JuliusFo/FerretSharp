using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.Tests.Components.Shell;

public sealed class StatusBarModelTests : ComponentTest
{
    /// <summary>
    /// Code review of R21, 11: a table the login may read, but that is not in the list, is no difference – the report shows it
    /// without red, the status bar counted it.
    /// </summary>
    [Fact]
    public async Task Tables_that_are_only_not_listed_are_no_differences()
    {
        EntityExport On(string name, string table, string? schema = null) => new(name, name, false, null, table, schema, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], []);
        App.ExistingNames = [new(new("STAMM", "LAND"), null)];
        var scope = await App.OpenWithProjectAsync(new(1, "8.0.0", "Shop.Ctx", "options", null, [On("Shop.Land", "LAND", "STAMM"), On("Shop.Weg", "WEG")]));
        Assert.Equal([MappingIssueKind.EntityNotListed, MappingIssueKind.EntityWithoutTable], scope.Models.Mapping!.Issues.Select(i => i.Kind));

        ComponentFactories.AddStub(type => type.Assembly == typeof(StatusBar).Assembly && type != typeof(StatusBar));

        var bar = Render<StatusBar>(p => p.AddCascadingValue(App.Window).AddCascadingValue(scope).AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage).AddCascadingValue(App.Shell).Add(b => b.Lifecycle, App.Lifecycle));

        Assert.Contains(TextFormat.Format(ShellText.Status_ModelMismatches, 1), bar.Markup, StringComparison.Ordinal);
    }
}
