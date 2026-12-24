using AngleSharp.Dom;
using Bunit;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>
/// The comparison page with its DDL dialog (review 3.83.0 schema-compare-audit, C1): the proposal runs on the side it was made
/// for, also when a side left of it failed and the columns moved, only what may run does, and the dialog follows the run.
/// </summary>
public sealed class SchemaComparePageTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private readonly ConnectionProfile _gone = TestApp.Profile("Weg") with { DefaultSchema = "WEG" };
    private readonly ConnectionProfile _dev = TestApp.Profile("Dev") with { DefaultSchema = "DEV" };
    private readonly ConnectionProfile _test = TestApp.Profile("Test");
    private readonly Dictionary<Guid, Func<Task<SchemaSnapshot>>> _snapshots = [];
    private readonly SchemaCompareService _compare;

    public SchemaComparePageTests()
    {
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(null!, null!, null!, Ct).ReturnsForAnyArgs(call =>
        {
            var profile = call.Arg<ConnectionProfile>();
            if (!_snapshots.TryGetValue(profile.Id, out var read))
            {
                throw new DatabaseException("TNS: keine Verbindung", "ORA-12541");
            }

            var reader = Substitute.For<ISchemaReader>();
            reader.ReadSnapshotAsync(null!, null, Ct).ReturnsForAnyArgs(_ => read());
            return FakeDatabase.Connection(reader);
        });
        _compare = new SchemaCompareService(new ComparisonStore(_folder.Combine("comparisons.json")), new SchemaCompareLoader(App.Connections, connector), App.Connections,
            App.Settings, NullLogger<SchemaCompareService>.Instance);
        Services.AddSingleton(_compare);
        Services.AddSingleton(Substitute.For<IFileSaveService>());
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }

    private static ObjectSnapshot Table(string name, params string[] columns) =>
        new(name, TableKind.Table, columns.Select((c, i) => new ColumnInfo(c, "NUMBER", null, false, null, null, true, false, null, i + 1)).ToList(), [], []);

    private void Reads(ConnectionProfile profile, params ObjectSnapshot[] tables) =>
        _snapshots[profile.Id] = () => Task.FromResult(new SchemaSnapshot(profile.EffectiveSchema, DateTimeOffset.Now, tables));

    /// <summary>Three sides whose first one fails; Test is connected, and everything that differs is chosen.</summary>
    private async Task<(IRenderedComponent<SchemaComparePage> Page, ConnectionScope Test)> ComparedAsync()
    {
        foreach (var profile in new[] { _gone, _dev, _test })
        {
            App.Secrets.SetPassword(profile.Id, "pw");
            await App.Connections.SaveAsync(profile, null, Ct);
        }

        var scope = await App.OpenAsync(_test);
        var page = Render<SchemaComparePage>(p => p
            .AddCascadingValue(App.Window)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces));
        await page.InvokeAsync(async () =>
        {
            _compare.SetSides([new CompareSide(_gone.Id), new CompareSide(_dev.Id), new CompareSide(_test.Id)], reference: 1);
            await _compare.CompareAsync();
            _compare.ChooseAll(_compare.Result!.Objects, on: true);
        });
        return (page, scope);
    }

    private static Task ClickAsync(IRenderedComponent<SchemaComparePage> page, string text) =>
        page.InvokeAsync(() => page.FindAll("button").Last(b => b.TextContent.Trim() == text).ClickAsync());

    private static IElement Button(IRenderedComponent<SchemaComparePage> page, string text) => page.FindAll("button").Last(b => b.TextContent.Trim() == text);

    private static Task ConfirmAsync(IRenderedComponent<SchemaComparePage> page) =>
        page.InvokeAsync(() => page.FindAll(".btn.danger-solid, .btn.danger").Last().ClickAsync());

    [Fact]
    public async Task The_proposal_runs_on_its_target_without_the_notes_and_shows_what_is_left()
    {
        Reads(_dev, Table("A", "ID"), Table("B", "ID"));
        Reads(_test, Table("B", "ID", "ALT"));
        var (page, _) = await ComparedAsync();
        await page.InvokeAsync(() => _compare.OpenDdl(App.Window));
        Assert.Contains("Test", page.FindAll(".compare-ddl-sides option[selected], .compare-ddl-sides option").Select(o => o.TextContent).First(t => t.Contains("Test", StringComparison.Ordinal)));

        await ClickAsync(page, "Ausführen …");
        Assert.Contains("1 Hinweis läuft nicht mit", page.Markup);
        Reads(_test, Table("A", "ID"), Table("B", "ID", "ALT"));
        await ConfirmAsync(page);

        await page.WaitForAssertionAsync(() => Assert.Equal(["B"], _compare.ChosenRows.Select(r => r.Name)));
        Assert.StartsWith("CREATE TABLE \"APP_USER\".\"A\"", Assert.Single(App.RanDdl), StringComparison.Ordinal);
        await page.WaitForAssertionAsync(() => Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() == "Ausführen …")); // only the commented drop is left
    }

    [Fact]
    public async Task A_run_that_stops_stays_in_the_dialog_with_what_ran()
    {
        Reads(_dev, Table("A", "ID"), Table("C", "ID"));
        Reads(_test);
        App.FailDdl = sql => sql.Contains("\"C\"", StringComparison.Ordinal) ? new DatabaseException("ORA-01031: insufficient privileges", "ORA-01031") : null;
        var (page, _) = await ComparedAsync();
        await page.InvokeAsync(() => _compare.OpenDdl(App.Window));
        await ClickAsync(page, "Ausführen …");
        Reads(_test, Table("A", "ID"));
        await ConfirmAsync(page);

        await page.WaitForAssertionAsync(() => Assert.Contains("ORA-01031", page.Find(".tab-error").TextContent));
        Assert.Single(_compare.Ddl!.Failed!.Ran);
        Assert.Contains("Test", App.Shell.Notice?.Text, StringComparison.Ordinal);
        Assert.Equal(["C"], _compare.ChosenRows.Select(r => r.Name));
    }

    /// <summary>A3: the open connection still has the user of before the edit.</summary>
    [Fact]
    public async Task Nothing_runs_on_a_connection_open_as_it_was_before_an_edit()
    {
        Reads(_dev, Table("A", "ID"));
        Reads(_test);
        var (page, scope) = await ComparedAsync();
        await page.InvokeAsync(async () =>
        {
            await App.Connections.SaveAsync(_test with { User = "NEU", DefaultSchema = "APP_USER" }, null, Ct);
            App.Hub.UseSaved(App.Connections.Profiles);
            await _compare.CompareAsync();
            _compare.ChooseAll(_compare.Result!.Objects, on: true);
            _compare.OpenDdl(App.Window);
        });
        Assert.Equal(_test.User, scope.Active.Profile!.User); // connected before

        await page.WaitForAssertionAsync(() => Assert.Contains("ist noch mit Adresse oder User von vor der Änderung offen", page.Markup));
        Assert.True(Button(page, "Ausführen …").HasAttribute("disabled"));
        Assert.True(Button(page, "Im SQL-Editor öffnen").HasAttribute("disabled"));
    }

    /// <summary>A23: with the page built anew the run could not be cancelled any more, and the dialog not closed.</summary>
    [Fact]
    public async Task A_page_built_anew_during_a_run_still_cancels_it()
    {
        Reads(_dev, Table("A", "ID"), Table("C", "ID"));
        Reads(_test);
        var (page, scope) = await ComparedAsync();
        await page.InvokeAsync(() => _compare.OpenDdl(App.Window));
        await ClickAsync(page, "Ausführen …");
        var held = new TaskCompletionSource();
        App.OnDdl = () => held.Task;
        var run = ConfirmAsync(page);
        await Wait.UntilAsync(() => _compare.Run.Running is not null, "the first statement");

        var anew = Render<SchemaComparePage>(p => p
            .AddCascadingValue(App.Window)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces));
        await anew.WaitForElementAsync(".run-progress");
        await anew.InvokeAsync(() => anew.FindAll(".run-progress button").First(b => b.TextContent.Trim() == "Abbrechen").ClickAsync());
        held.SetResult();
        await run;

        Assert.True(_compare.Ddl!.Failed!.Cancelled);
        Assert.DoesNotContain(App.RanDdl, sql => sql.Contains("\"C\"", StringComparison.Ordinal)); // the second statement never started
        Assert.False(_compare.Run.Busy);
    }

    /// <summary>
    /// Code review of R19, 5: until the first target was read again, a run asked for on another one gave no confirmation and said its
    /// statements were through.
    /// </summary>
    [Fact]
    public async Task A_second_target_need_not_wait_for_the_first_to_be_read_again()
    {
        Reads(_gone);
        Reads(_dev, Table("A", "ID"));
        Reads(_test);
        var (page, _) = await ComparedAsync();
        await App.OpenAsync(_gone);
        await page.InvokeAsync(() =>
        {
            _compare.OpenDdl(App.Window);
            _compare.SetDdlColumns(1, 2); // Test like Dev
        });
        await ClickAsync(page, "Ausführen …");
        var reread = new TaskCompletionSource<SchemaSnapshot>();
        _snapshots[_test.Id] = () => reread.Task;
        var first = ConfirmAsync(page);
        await Wait.UntilAsync(() => _compare.Sides[2].Loading, "the first target read again");

        await page.InvokeAsync(() => _compare.SetDdlColumns(1, 0)); // the third like Dev
        await ClickAsync(page, "Ausführen …");

        Assert.False(_compare.Run.Busy);
        await page.WaitForElementAsync(".btn.danger-solid, .btn.danger");
        var held = new TaskCompletionSource();
        App.OnDdl = () => held.Task;
        var second = ConfirmAsync(page);
        await Wait.UntilAsync(() => _compare.DdlRunning, "the second run");
        reread.SetResult(new SchemaSnapshot("APP_USER", DateTimeOffset.Now, [Table("A", "ID")]));
        await first;

        Assert.True(_compare is { DdlRunning: true, Run.Busy: true }); // the end of the first is not the end of the second
        held.SetResult();
        await second;
        Assert.False(_compare.DdlRunning);
        Assert.Equal(2, App.RanDdl.Count);
    }

    /// <summary>
    /// Second code review of R19, 3: Test aligned, then the next one to Test. What Test had before is no reference; and if a side of the
    /// dialog drops out while the DDL runs, its progress and "Cancel" stay.
    /// </summary>
    [Fact]
    public async Task The_reference_is_read_before_it_counts_and_a_run_keeps_its_dialog()
    {
        Reads(_gone);
        Reads(_dev, Table("A", "ID"));
        Reads(_test, Table("B", "ID"));
        var (page, _) = await ComparedAsync();
        await App.OpenAsync(_gone);
        await page.InvokeAsync(() =>
        {
            _compare.OpenDdl(App.Window);
            _compare.SetDdlColumns(2, 0); // the first like Test
        });
        var reading = new TaskCompletionSource<SchemaSnapshot>();
        _snapshots[_test.Id] = () => reading.Task;
        Task again = null!;
        await page.InvokeAsync(() => { again = _compare.CompareSideAsync(2); });
        await page.WaitForAssertionAsync(() => Assert.True(Button(page, "Ausführen …").HasAttribute("disabled")));
        Assert.Contains("Lese Test · APP_USER neu", page.Markup, StringComparison.Ordinal);
        reading.SetResult(new SchemaSnapshot("APP_USER", DateTimeOffset.Now, [Table("B", "ID")]));
        await again;

        await ClickAsync(page, "Ausführen …");
        var held = new TaskCompletionSource();
        App.OnDdl = () => held.Task;
        var run = ConfirmAsync(page);
        await Wait.UntilAsync(() => _compare.Run.Running is not null, "the statement");
        _snapshots.Remove(_test.Id); // the VPN is gone
        await page.InvokeAsync(() => _compare.CompareSideAsync(2));

        Assert.NotNull(_compare.Sides[2].Error);
        Assert.NotEmpty(page.FindAll(".run-progress"));
        held.SetResult();
        await run;
        Assert.Equal([0, 1], _compare.ResultSides); // now it is gone from the matrix too
        Assert.False(_compare.DdlRunning);
    }

    /// <summary>Code review of R19, 4: the page in another window says so and is locked.</summary>
    [Fact]
    public async Task The_page_is_locked_in_another_window_while_ddl_runs()
    {
        Reads(_dev, Table("A", "ID"));
        Reads(_test);
        var (_, scope) = await ComparedAsync();
        _compare.OpenDdl(App.Window);
        _compare.SetRunning(true);

        var other = Render<SchemaComparePage>(p => p.AddCascadingValue(App.OpenWindow()).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces));

        Assert.Contains("Läuft auf Test · APP_USER", other.Markup, StringComparison.Ordinal);
        Assert.Empty(other.FindAll(".compare-ddl-dialog"));
        Assert.True(Button(other, "Vergleichen").HasAttribute("disabled"));
        Assert.All(other.FindAll(".compare-side select, .compare-side input, .compare-side button, select.compare-saved"), e => Assert.True(e.HasAttribute("disabled"), e.OuterHtml));
    }

    /// <summary>C1: the script goes to the connection of the target, not to the column's number among all sides.</summary>
    [Fact]
    public async Task The_sql_editor_opens_on_the_target()
    {
        Reads(_dev, Table("A", "ID"));
        Reads(_test);
        var (page, _) = await ComparedAsync();
        await page.InvokeAsync(() => _compare.OpenDdl(App.Window));

        await ClickAsync(page, "Im SQL-Editor öffnen");

        await page.WaitForAssertionAsync(() => Assert.Contains("CREATE TABLE \"APP_USER\".\"A\"", Assert.IsType<SqlTab>(App.Shell.ActiveTab).Text));
        Assert.Null(_compare.Ddl);
    }

    /// <summary>A24: the texts stay under the names they were opened with.</summary>
    [Fact]
    public async Task The_definition_dialog_outlives_a_side_that_drops_out()
    {
        ObjectSnapshot View(string text) => new("V", TableKind.View, [], [], [], Definition: text);
        Reads(_dev, View("SELECT 1 A FROM DUAL"));
        Reads(_test, View("SELECT 2 A FROM DUAL"));
        var (page, _) = await ComparedAsync();
        await page.InvokeAsync(() => page.Find("tr.object").ClickAsync());
        await page.InvokeAsync(() => page.Find("tr.definition").ClickAsync());

        _snapshots.Remove(_dev.Id);
        await page.InvokeAsync(() => _compare.CompareSideAsync(1));

        Assert.Equal([2], _compare.ResultSides);
        var dialog = page.FindComponent<ViewDefinitionDialog>();
        Assert.Contains("Dev · DEV", dialog.Markup, StringComparison.Ordinal);
        Assert.Contains("Test · APP_USER", dialog.Markup, StringComparison.Ordinal);
    }
}
