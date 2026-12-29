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

    /// <summary>Deep review 3.86.0 schema-objects, part C: for a trigger whose status may not be seen "no compile errors" would be a guess.</summary>
    [Fact]
    public void No_errors_of_a_unit_with_a_hidden_status_are_not_none()
    {
        var view = Render<PlSqlErrorsView>(p => p.Add(v => v.Unit, Trigger with { Status = PlSqlObjectSummary.HiddenStatus }).Add(v => v.Errors, []));

        Assert.Equal(FerretSharp.UI.Resources.SchemaViewText.PlSql_ErrorsHidden, view.Find("section p").TextContent.Trim());
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A5: after <c>CREATE OR REPLACE</c> in the SQL editor or "Reload schema" an open tab went on showing the old source and its errors, though
    /// docs/features.md promises that it follows. Hidden it waits until it is shown.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_open_tab_follows_the_schema_read_again(bool shown)
    {
        var line = "old";
        App.Dictionary = reader =>
        {
            reader.GetSourceAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<PlSqlPart>(), Arg.Any<CancellationToken>()).Returns(_ => new PlSqlSource([line]));
            reader.GetErrorsAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns(_ => line == "old" ? [new PlSqlError(PlSqlPart.Spec, 1, 1, "PLS-00201", false)] : []);
        };
        var view = await ErrorsAsync(Trigger, view: PlSqlView.Source);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindComponent<PlSqlSourceView>().Instance.Errors));
        var scope = App.Window.Shown;
        if (!shown)
        {
            App.Shell.OpenSynonymList();
        }

        line = "new";
        await App.Lifecycle.RefreshSchemaAsync(scope);
        view.Render();
        if (!shown)
        {
            await Task.Delay(100, Ct); // a read would be on its way
            Assert.Single(view.FindComponent<PlSqlSourceView>().Instance.Errors);
            App.Shell.ActivateTab((WorkspaceTab)view.Instance.Tab);
            view.Render();
        }

        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindComponent<PlSqlSourceView>().Instance.Errors));
    }
}
