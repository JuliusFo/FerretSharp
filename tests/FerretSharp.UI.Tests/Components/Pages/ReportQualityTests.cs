using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>What the section "Data quality" offers for what was found (WP-43).</summary>
public sealed class ReportQualityTests : ComponentTest
{
    private const string Owner = "APP_USER";
    private static readonly TableRef Kunden = new(Owner, "KUNDEN");

    private readonly List<(TableRef Table, IReadOnlyList<FilterCondition> Filters)> _shown = [];
    private readonly List<ForeignKeyInfo> _created = [];
    private readonly List<QualityFix> _fixes = [];
    private readonly List<string> _restarts = [];
    private decimal _lastNumber = 21;
    private decimal? _highest = 500; // null: it cannot be read
    private readonly Dictionary<string, decimal> _orphans = [];

    private readonly TestFolder _folder = new();

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }

    public ReportQualityTests()
    {
        Services.AddSingleton(new FerretSharp.Core.ClrModel.ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")));
        App.Tables = [new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "BELEG", TableKind.Table), new(Owner, "KUNDEN", TableKind.Table)];
        App.PrimaryKeys = [new PrimaryKeyInfo(Kunden, ["ID"])];
        App.ForeignKeys = [new("FK_AUFTRAG", new(Owner, "AUFTRAG"), ["KUNDE_ID"], Kunden, ["ID"], FkSource.Declared)];
        IReadOnlyList<SequenceInfo> Sequences() => [new("SEQ_KUNDEN", _lastNumber, 1, 20, false), new("SEQ_FREI", 5, 1, 20, false)];
        App.Dictionary = reader =>
        {
            reader.GetSequenceNumbersAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Sequences());
            reader.GetSequencesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => new SequenceFacts(
                Sequences(), [new("KUNDEN", "ID", true, null, false, false, null)], [new("KUNDEN", "TRG_KUNDEN", "ID", Owner, "SEQ_KUNDEN")]));
        };
        SqlColumn[] columns = [.. "ABCD".Select(c => new SqlColumn(c.ToString(), new ColumnInfo(c.ToString(), "NUMBER", null, false, null, null, true, false, null, 1)))];
        App.ReadSql = (query, _) =>
        {
            var rows = _orphans.FirstOrDefault(o => query.Sql.Contains($"\"{o.Key}\" t", StringComparison.Ordinal)).Value;
            IReadOnlyList<IReadOnlyList<object?>> found = query.Sql.Contains("MAX(", StringComparison.Ordinal) ? _highest is { } highest ? [[0m, highest]] : throw new DatabaseException("no rights", "ORA-00942") : rows == 0 ? [] : [[99m, rows, rows, 1m]];
            return Task.FromResult(new SqlPage(columns, found, IsLastPage: true, TimeSpan.Zero));
        };
    }

    private async Task<(IRenderedComponent<ReportQuality> Section, ConnectionScope Scope)> ShowAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope);
        scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [new("Beleg.Kunde", new(Owner, "BELEG"), ["KD"], Kunden, ["ID"], FkSource.ClrModel)]);
        return (Render<ReportQuality>(p => p
            .AddCascadingValue(App.Shell).AddCascadingValue(scope.Active).AddCascadingValue(scope.Models).AddCascadingValue(scope.Quality)
            .Add(q => q.View, new ReportView()).Add(q => q.OnShowRows, _shown.Add).Add(q => q.OnCreateConstraint, _created.Add).Add(q => q.OnFix, _fixes.Add).Add(q => q.OnRestart, _restarts.Add)), scope);
    }

    private static async Task CheckAsync(IRenderedComponent<ReportQuality> section)
    {
        await FireAsync(section, ".btn.primary", b => b.ClickAsync(new()));
        await section.WaitForAssertionAsync(() => Assert.NotEmpty(section.FindAll(".quality-sequences")));
    }

    private static string[] Actions(IRenderedComponent<ReportQuality> section) => [.. section.FindAll(".report-act").Select(b => b.TextContent.Trim())];

    [Fact]
    public async Task Without_orphans_the_model_offers_a_constraint_and_a_disabled_foreign_key_to_enable_it()
    {
        var (section, _) = await ShowAsync();
        Assert.Empty(Actions(section)); // nothing is offered before it was counted

        await CheckAsync(section);

        Assert.Equal(["Constraint anlegen", "Aktivieren …", "Korrigieren …"], Actions(section));
        await FireAsync(section, ".report-act", b => b.ClickAsync(new()));
        Assert.Equal("Beleg.Kunde", Assert.Single(_created).Name);
        await section.InvokeAsync(() => section.FindAll(".report-act")[1].ClickAsync(new()));
        Assert.Equal("ALTER TABLE \"APP_USER\".\"AUFTRAG\" ENABLE VALIDATE CONSTRAINT \"FK_AUFTRAG\"", Assert.Single(_fixes).Step.Sql);
    }

    /// <summary>Code review R37, 9: without the line a run that got no session ended without a word.</summary>
    [Fact]
    public async Task A_run_that_got_no_session_says_so_at_the_head()
    {
        var (section, _) = await ShowAsync();
        App.FailOpen = () => new DatabaseException("too many sessions", "ORA-02391");

        await FireAsync(section, ".btn.primary", b => b.ClickAsync(new()));

        await section.WaitForAssertionAsync(() => Assert.Contains("ORA-02391", section.Find("[role=alert]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Orphans_open_the_table_with_the_filter_that_finds_them()
    {
        (_orphans["AUFTRAG"], _orphans["BELEG"]) = (47, 3);
        var (section, _) = await ShowAsync();
        await CheckAsync(section);

        Assert.Equal(["Zeilen zeigen", "Zeilen zeigen", "Korrigieren …"], Actions(section));
        Assert.Equal(["3", "47"], section.FindAll(".quality-table .quality-number").Select(n => n.TextContent));
        await FireAsync(section, ".report-act", b => b.ClickAsync(new()));

        var (table, filters) = Assert.Single(_shown);
        Assert.Equal("BELEG", table.Name);
        Assert.Equal(("KD", FilterOperator.IsNotNull), (filters[0].Column, filters[0].Op));
        Assert.Equal(RelationMatch.HasNone, filters[1].Relation!.Match);
    }

    /// <summary>Review 3.86.0, C1: the values found, and the tab with exactly their rows.</summary>
    [Fact]
    public async Task Unknown_enum_values_open_the_table_with_the_filter_that_finds_them()
    {
        ColumnInfo Column(string name) => new(name, "NUMBER", null, false, 10, 0, false, false, null, 1);
        App.OtherDetails["AUFTRAG"] = new(App.Tables[0], [Column("ID"), Column("ART")], ["ID"], [], false);
        var read = App.ReadSql;
        App.ReadSql = (query, ct) => query.Sql.Contains("DISTINCT", StringComparison.Ordinal)
            ? Task.FromResult(new SqlPage([new("ART", Column("ART"))], [[1m], [7m], [9m]], IsLastPage: true, TimeSpan.Zero))
            : read(query, ct);
        var scope = await App.OpenWithProjectAsync(new Core.ClrModel.ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
            [new("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
                [new("Id", "int", false, false, "ID", null, null, null, false, null), new("Art", "Shop.Auftragsart", false, false, "ART", null, null, null, false, [new("Kauf", "1", "1")])], ["Id"], [])]));
        var section = Render<ReportQuality>(p => p
            .AddCascadingValue(App.Shell).AddCascadingValue(scope.Active).AddCascadingValue(scope.Models).AddCascadingValue(scope.Quality)
            .Add(q => q.View, new ReportView()).Add(q => q.OnShowRows, _shown.Add));
        await CheckAsync(section);
        Assert.Equal("7, 9", section.Find(".quality-unknown").TextContent);

        await FireAsync(section, ".quality-enums .report-act", b => b.ClickAsync(new()));

        var (table, filters) = Assert.Single(_shown);
        Assert.Equal("AUFTRAG", table.Name);
        Assert.Equal(("ART", FilterOperator.In, "7, 9"), (Assert.Single(filters).Column, filters[0].Op, string.Join(", ", filters[0].Values)));
    }

    /// <summary>A trigger only suggests which column the sequence fills: the dialog says so before anything runs.</summary>
    [Fact]
    public async Task A_guessed_sequence_is_corrected_with_a_warning_and_a_free_one_not_at_all()
    {
        var (section, scope) = await ShowAsync();
        await CheckAsync(section);

        await section.InvokeAsync(() => section.FindAll(".quality-sequences .report-act").Single().ClickAsync(new()));

        Assert.Equal("SEQ_KUNDEN", Assert.Single(_restarts));
        var fix = QualityRows.Restart(Owner, scope.Quality.Sequences!.Findings![0], DateTimeOffset.Now)!;
        Assert.Equal("ALTER SEQUENCE \"APP_USER\".\"SEQ_KUNDEN\" RESTART START WITH 501", fix.Step.Sql);
        Assert.Contains("TRG_KUNDEN", Assert.Single(fix.Notes));
        Assert.Equal("SEQ_KUNDEN", fix.Sequence);
        Assert.Contains("nicht zugeordnet", section.FindAll(".quality-sequences tbody tr")[1].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_only_hides_what_is_in_order_and_without_a_model_the_enums_say_why()
    {
        _orphans["AUFTRAG"] = 47;
        var (section, _) = await ShowAsync();
        await CheckAsync(section);
        Assert.Contains("braucht ein verknüpftes C#-Modell", section.Markup, StringComparison.Ordinal);

        await FireAsync(section, ".quality-tools .report-chip", b => b.ClickAsync(new()));

        Assert.Equal(["AUFTRAG.KUNDE_ID → KUNDEN(ID)"], section.FindAll(".quality-row .mono:not(.quality-examples)").Select(m => m.TextContent));
        Assert.Single(section.FindAll(".quality-sequences tbody tr"));
    }

    /// <summary>Review 3.86.0, A5: with more than 25 relationships in a group, a closed group or a filter, what ran was not to be seen nor to be skipped.</summary>
    [Fact]
    public async Task What_is_checked_right_now_stands_in_the_head_with_skip_also_when_its_row_is_hidden()
    {
        var read = App.ReadSql;
        App.ReadSql = async (query, ct) =>
        {
            if (query.Sql.Contains("\"BELEG\" t", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return await read(query, ct);
        };
        _orphans["AUFTRAG"] = 47;
        var (section, scope) = await ShowAsync();
        await FireAsync(section, ".quality-tools .report-chip", b => b.ClickAsync(new())); // findings only: no row at all yet

        var run = FireAsync(section, ".btn.primary", b => b.ClickAsync(new())); // done with the run
        await section.WaitForAssertionAsync(() => Assert.Equal("BELEG.KD → KUNDEN(ID)", section.Find(".quality-current .mono").TextContent));
        Assert.Empty(section.FindAll(".quality-table .quality-row:not(.quality-cols)"));

        await FireAsync(section, ".quality-tools .report-act", b => b.ClickAsync(new()));

        await run.WaitAsync(Wait.Limit, Ct);
        await section.WaitForAssertionAsync(() => Assert.Empty(section.FindAll(".quality-current")));
        Assert.Equal((1, 0, 1), scope.Quality.Findings); // went on with the next
    }

    /// <summary>The whole page after a check that found SEQ_KUNDEN behind; its dialog without the DDL panel, whose parts have tests of their own.</summary>
    private async Task<IRenderedComponent<ReportPage>> CheckedPageAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope);
        ComponentFactories.AddStub<FerretSharp.UI.Components.Ddl.DdlDraftPanel>();
        var page = Render<ReportPage>(p => p
            .AddCascadingValue(App.Shell).AddCascadingValue(App.Window).AddCascadingValue(App.Lifecycle).AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Models).AddCascadingValue(scope.Usage).AddCascadingValue(scope.Quality));
        await FireAsync(page, ".quality-tools .btn.primary", b => b.ClickAsync(new()));
        await page.WaitForAssertionAsync(() => Assert.NotEmpty(page.FindAll(".quality-sequences .report-act")));
        return page;
    }

    private static Task CorrectAsync(IRenderedComponent<ReportPage> page) => FireAsync(page, ".quality-sequences .report-act", b => b.ClickAsync(new()));

    /// <summary>Review WP-43, 1: what the page does with "Correct…" – a dialog with the numbers of now, or a word that there is nothing to do.</summary>
    [Fact]
    public async Task The_page_reads_a_sequence_again_before_it_offers_a_statement()
    {
        var page = await CheckedPageAsync();
        _highest = 700;

        await CorrectAsync(page);

        await page.WaitForAssertionAsync(() => Assert.EndsWith("RESTART START WITH 701", page.FindComponent<QualityFixDialog>().Instance.Fix.Step.Sql));
    }

    [Fact]
    public async Task A_sequence_moved_on_meanwhile_is_not_offered()
    {
        var page = await CheckedPageAsync();
        _lastNumber = 1000;

        await CorrectAsync(page);

        await page.WaitForAssertionAsync(() => Assert.Contains("liegt nicht mehr zurück", App.Shell.Notice?.Text, StringComparison.Ordinal));
        Assert.Empty(page.FindComponents<QualityFixDialog>());
    }

    /// <summary>Second pass of the review: an error was told as "no longer behind".</summary>
    [Fact]
    public async Task A_highest_key_that_cannot_be_read_is_shown_as_the_error_it_is()
    {
        var page = await CheckedPageAsync();
        _highest = null;

        await CorrectAsync(page);

        await page.WaitForAssertionAsync(() => Assert.Equal("ORA-00942", App.Shell.ErrorDetails?.ErrorCode));
        Assert.Null(App.Shell.Notice);
        Assert.Empty(page.FindComponents<QualityFixDialog>());
        Assert.NotEmpty(page.FindAll(".quality-sequences .report-act")); // still behind, as the check found it
        Assert.Null(page.FindComponent<ReportQuality>().Instance.Quality.Rechecking);
    }

    /// <summary>Second pass of the review: numbers handed out while the dialog stood open; the statement of then is shown anew, not run.</summary>
    [Fact]
    public async Task The_statement_confirmed_runs_only_if_it_still_fits()
    {
        var page = await CheckedPageAsync();
        await CorrectAsync(page);
        await page.WaitForAssertionAsync(() => Assert.Single(page.FindComponents<QualityFixDialog>()));
        var stillRight = page.FindComponent<QualityFixDialog>().Instance.StillRight!;
        Assert.True(await page.InvokeAsync(stillRight));

        _highest = 510;
        Assert.False(await page.InvokeAsync(stillRight));
        Assert.EndsWith("RESTART START WITH 511", page.FindComponent<QualityFixDialog>().Instance.Fix.Step.Sql);

        _lastNumber = 700; // it passed the keys by itself
        Assert.False(await page.InvokeAsync(page.FindComponent<QualityFixDialog>().Instance.StillRight!));
        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindComponents<QualityFixDialog>()));
    }

    /// <summary>Second pass of the review: a late answer took the place of a dialog opened meanwhile and cancelled the DDL running in it.</summary>
    [Fact]
    public async Task While_a_sequence_is_read_no_other_statement_is_offered()
    {
        var page = await CheckedPageAsync();
        var held = new TaskCompletionSource();
        var plain = App.ReadSql;
        App.ReadSql = async (query, ct) =>
        {
            await held.Task.WaitAsync(ct);
            return await plain(query, ct);
        };

        var correcting = CorrectAsync(page);

        await page.WaitForAssertionAsync(() =>
        {
            Assert.Contains("Abbrechen", page.Find(".quality-sequences").TextContent, StringComparison.Ordinal);
            Assert.True(page.FindAll(".report-act").Single(b => b.TextContent.Trim() == "Aktivieren …").HasAttribute("disabled"));
        });
        await FireAsync(page, ".quality-sequences .report-act", b => b.ClickAsync(new())); // "Cancel"
        await correcting.WaitAsync(Wait.Limit, Ct);
        Assert.Empty(page.FindComponents<QualityFixDialog>());
        held.SetResult();
    }

    /// <summary>Third pass of the review: closing the dialog or leaving the page ends a look nobody waits for.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_the_dialog_or_leaving_the_page_ends_the_look(bool dialog)
    {
        var page = await CheckedPageAsync();
        await CorrectAsync(page);
        await page.WaitForAssertionAsync(() => Assert.Single(page.FindComponents<QualityFixDialog>()));
        var entered = new TaskCompletionSource();
        App.ReadSql = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("not cancelled");
        };
        var fix = page.FindComponent<QualityFixDialog>().Instance;
        var asking = page.InvokeAsync(fix.StillRight!);
        await entered.Task.WaitAsync(Wait.Limit, Ct);

        if (dialog)
        {
            await page.InvokeAsync(() => fix.OnClose.InvokeAsync());
        }
        else
        {
            await DisposeComponentsAsync();
        }

        Assert.False(await asking.WaitAsync(Wait.Limit, Ct));
        Assert.Null(App.Window.Shown.Quality.Rechecking);
    }

    [Fact]
    public async Task Unchecking_the_group_leaves_its_relationships_out()
    {
        var (section, scope) = await ShowAsync();

        await FireAsync(section, ".report-group-row input", i => i.ChangeAsync(new() { Value = false }));

        Assert.Equal(1, scope.Quality.Relations.All.Count(scope.Quality.IsChosen));
        Assert.Contains("1 von 2 Beziehungen ausgewählt", section.Markup, StringComparison.Ordinal);
    }
}
