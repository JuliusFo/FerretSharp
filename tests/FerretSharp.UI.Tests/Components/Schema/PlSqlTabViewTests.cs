using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components.PlSql;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>What the "Errors" view of a PL/SQL tab says (deep review 3.84.0 schema-objects, A2, A3, A12).</summary>
public sealed class PlSqlTabViewTests : ComponentTest
{
    private static readonly PlSqlObjectSummary Trigger = new("APP_USER", "TRG", PlSqlKind.Trigger, "INVALID");

    private async Task<IRenderedComponent<PlSqlTabView>> ErrorsAsync(PlSqlObjectSummary unit, ConnectionProfile? profile = null, PlSqlView view = PlSqlView.Errors)
    {
        App.PlSqlObjects = [unit];
        var scope = await App.OpenAsync(profile ?? TestApp.Profile("Test"));
        var tab = App.Shell.OpenPlSql(unit, view)!;
        return Render<PlSqlTabView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));
    }

    [Fact]
    public async Task The_error_of_a_trigger_is_named_and_shown_at_its_line_in_the_source()
    {
        App.Dictionary = reader =>
        {
            reader.GetErrorsAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns([new PlSqlError(PlSqlPart.Spec, 2, 3, "PLS-00201", false)]);
            reader.GetSourceAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<PlSqlPart>(), Arg.Any<CancellationToken>())
                .Returns(new PlSqlSource(["trigger trg", "before insert", "on t", "for each row", "begin", "  xx := 1;", "end;"]));
        };
        var view = await ErrorsAsync(Trigger);

        var error = await view.WaitForElementAsync(".plsql-error");
        Assert.Contains("6", error.QuerySelector(".position")!.TextContent, StringComparison.Ordinal);
        await FireAsync(view, ".plsql-error", e => e.ClickAsync());

        Assert.Equal(PlSqlView.Source, view.Instance.Tab.View);
        await view.WaitForAssertionAsync(() =>
            Assert.Equal((6, 3), Assert.Single(view.FindComponent<PlSqlSourceView>().Instance.Errors.Select(e => (e.Line, e.Column)))));
    }

    [Fact]
    public async Task Errors_that_could_not_be_read_are_not_none()
    {
        App.Dictionary = reader => reader.GetErrorsAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<PlSqlError>>(new DatabaseException("ORA-01031: insufficient privileges", "ORA-01031")));
        var view = await ErrorsAsync(Trigger);

        await view.WaitForAssertionAsync(() => Assert.Contains("ORA-01031", view.Markup, StringComparison.Ordinal));
        Assert.Empty(view.FindAll(".details-body section"));
    }

    /// <summary>Compiled again since the tab was opened: the status is the one the header read.</summary>
    [Fact]
    public async Task No_errors_of_a_unit_valid_by_now_are_just_none()
    {
        App.PlSqlInfo = _ => new PlSqlObjectInfo("VALID", null, null, null, null, null, null);
        App.Dictionary = reader => reader.GetErrorsAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns([]);
        var view = await ErrorsAsync(Trigger);

        await view.WaitForAssertionAsync(() => Assert.Equal(FerretSharp.UI.Resources.SchemaViewText.PlSql_NoCompileErrors, view.Find(".details-body section p").TextContent.Trim()));
    }

    /// <summary>The schema browsed is not the login user's: a missing body may be one it may not see.</summary>
    [Theory]
    [InlineData("APP_USER", false)]
    [InlineData("ERP", true)]
    public async Task A_missing_body_of_another_schema_may_be_hidden(string schema, bool hidden)
    {
        App.Dictionary = reader => reader.GetSourceAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<PlSqlPart>(), Arg.Any<CancellationToken>()).Returns(new PlSqlSource([]));
        var view = await ErrorsAsync(new PlSqlObjectSummary(schema, "PKG", PlSqlKind.Package, "VALID"), TestApp.Profile("Test") with { DefaultSchema = schema }, PlSqlView.Body);

        await view.WaitForAssertionAsync(() => Assert.Equal(
            hidden ? FerretSharp.UI.Resources.SchemaViewText.PlSql_BodyNotVisible : FerretSharp.UI.Resources.SchemaViewText.PlSql_PackageHasNoBody,
            view.Find(".plsql-notice p").TextContent.Trim()));
    }
}
