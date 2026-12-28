using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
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
    private readonly Dictionary<string, decimal> _orphans = [];

    public ReportQualityTests()
    {
        App.Tables = [new(Owner, "AUFTRAG", TableKind.Table), new(Owner, "BELEG", TableKind.Table), new(Owner, "KUNDEN", TableKind.Table)];
        App.PrimaryKeys = [new PrimaryKeyInfo(Kunden, ["ID"])];
        App.ForeignKeys = [new("FK_AUFTRAG", new(Owner, "AUFTRAG"), ["KUNDE_ID"], Kunden, ["ID"], FkSource.Declared)];
        App.Dictionary = reader => reader.GetSequencesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new SequenceFacts(
            [new("SEQ_KUNDEN", 21, 1, 20, false), new("SEQ_FREI", 5, 1, 20, false)], [new("KUNDEN", "ID", true, null, false, false, null)],
            [new("KUNDEN", "TRG_KUNDEN", "ID", Owner, "SEQ_KUNDEN")]));
        SqlColumn[] columns = [.. "ABCD".Select(c => new SqlColumn(c.ToString(), new ColumnInfo(c.ToString(), "NUMBER", null, false, null, null, true, false, null, 1)))];
        App.ReadSql = (query, _) =>
        {
            var rows = _orphans.FirstOrDefault(o => query.Sql.Contains($"\"{o.Key}\" t", StringComparison.Ordinal)).Value;
            IReadOnlyList<IReadOnlyList<object?>> found = query.Sql.Contains("MAX(", StringComparison.Ordinal) ? [[0m, 500m]] : rows == 0 ? [] : [[99m, rows, rows, 1m]];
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
            .Add(q => q.View, new ReportView()).Add(q => q.OnShowRows, _shown.Add).Add(q => q.OnCreateConstraint, _created.Add).Add(q => q.OnFix, _fixes.Add)), scope);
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

    /// <summary>A trigger only suggests which column the sequence fills: the dialog says so before anything runs.</summary>
    [Fact]
    public async Task A_guessed_sequence_is_corrected_with_a_warning_and_a_free_one_not_at_all()
    {
        var (section, _) = await ShowAsync();
        await CheckAsync(section);

        await section.InvokeAsync(() => section.FindAll(".quality-sequences .report-act").Single().ClickAsync(new()));

        var fix = Assert.Single(_fixes);
        Assert.Equal("ALTER SEQUENCE \"APP_USER\".\"SEQ_KUNDEN\" RESTART START WITH 501", fix.Step.Sql);
        Assert.Contains("TRG_KUNDEN", Assert.Single(fix.Notes));
        Assert.True(fix.Sequences);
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

    [Fact]
    public async Task Unchecking_the_group_leaves_its_relationships_out()
    {
        var (section, scope) = await ShowAsync();

        await FireAsync(section, ".report-group-row input", i => i.ChangeAsync(new() { Value = false }));

        Assert.Equal(1, scope.Quality.Relations.All.Count(scope.Quality.IsChosen));
        Assert.Contains("1 von 2 Beziehungen ausgewählt", section.Markup, StringComparison.Ordinal);
    }
}
