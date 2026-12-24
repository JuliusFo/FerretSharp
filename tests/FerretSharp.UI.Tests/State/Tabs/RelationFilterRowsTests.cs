using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Relation filters in the filter bar of a tab (WP-80): their place among the rows, errors, what takes them and what does not.</summary>
public sealed class RelationFilterRowsTests : IAsyncDisposable
{
    private static readonly TableSummary Auftrag = new("APP_USER", "AUFTRAG", TableKind.Table);

    internal static readonly ForeignKeyInfo AuftragKunde = new("FK_AUFTRAG_KUNDE", Auftrag.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);

    internal static readonly TableDetails AuftragDetails = new(Auftrag,
        [new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new("KUNDE_ID", "NUMBER", null, false, 10, 0, true, false, null, 2),
         new("STATUS", "VARCHAR2", 20, false, null, null, true, false, null, 3)], ["ID"], [], false);

    internal static readonly RelationFilterStep Orders = RelationFilterStep.Of(AuftragKunde, toChild: true, TestApp.Kunden.Ref);

    private static readonly RelationLookup Known = new(_ => [], t => t == TestApp.Kunden.Ref ? [AuftragKunde] : []);

    private readonly TestApp _app = new();

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private static TableTab Tab()
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        tab.UseRelated(AuftragDetails);
        return tab;
    }

    private static FilterRow Relation(params FilterRow[] rows)
    {
        var relation = new RelationRow([Orders]);
        foreach (var row in rows)
        {
            relation.Filter.Add(row);
        }

        return new FilterRow { Relation = relation };
    }

    [Fact]
    public void They_stand_behind_the_groups_and_come_back_with_the_tab()
    {
        var tab = Tab();
        var relation = Relation(new FilterRow { Column = "STATUS", Op = FilterOperator.Equals, Value = "OFFEN" });
        relation.Relation!.Match = RelationMatch.HasNone;
        tab.AddFilterRow(relation);
        tab.AddFilterRow(new FilterRow { Column = "B", Op = FilterOperator.IsNull }, tab.AddFilterGroup(FilterGroupKind.Any));
        tab.AddFilterRow(new FilterRow { Column = "A", Op = FilterOperator.IsNull });

        Assert.Equal(["A", "B", ""], tab.FilterRows.Select(r => r.Column));
        Assert.Equal(["A"], tab.RowsOf(null).Select(r => r.Column));

        tab.AppliedFilters = tab.EditedFilters();
        var back = TableTab.Restore(tab.WorkspaceId, TestApp.Kunden, tab.ToState([tab]));
        Assert.True(FilterCondition.Same(tab.EditedFilters(), back.EditedFilters()));
        Assert.Equal(["A ist NULL", "B ist NULL", "hat keine AUFTRAG (STATUS = OFFEN)"], back.FilterTexts());
    }

    /// <summary>The conditions are on the last table: on another one a column of the same name would mean something else.</summary>
    [Fact]
    public void A_step_more_or_less_takes_the_conditions_away_and_the_first_step_stays()
    {
        var relation = Relation(new FilterRow { Column = "STATUS" }).Relation!;

        relation.AddStep(Orders);
        Assert.Empty(relation.Filter.Rows);

        relation.Filter.Add(new FilterRow { Column = "STATUS" });
        relation.RemoveLastStep();
        relation.RemoveLastStep();
        Assert.Empty(relation.Filter.Rows);
        Assert.Single(relation.Steps);
    }

    [Fact]
    public void An_error_of_a_condition_stands_at_that_condition()
    {
        var tab = Tab();
        var (good, bad) = (new FilterRow { Column = "STATUS", Op = FilterOperator.IsNull }, new FilterRow { Column = "ID", Op = FilterOperator.Equals, Value = "abc" });
        var relation = Relation(good, bad);
        tab.AddFilterRow(relation);

        Assert.Null(tab.ValidFilters(_app.KundenDetails, Known));
        Assert.Equal((null, null), (relation.Error, good.Error));
        Assert.NotNull(bad.Error);

        bad.Value = "7";
        Assert.NotNull(tab.ValidFilters(_app.KundenDetails, Known));
        Assert.Null(bad.Error);
    }

    /// <summary>
    /// Only known relationships are followed (decision of the user): one a link brought disabled cannot simply be switched on. What the
    /// grid already shows stays – after a restart the C# model's relationships come later than the tab.
    /// </summary>
    [Fact]
    public void An_unknown_path_is_refused_unless_the_tab_shows_it_already()
    {
        var tab = Tab();
        tab.AddFilterRow(Relation());
        var none = new RelationLookup(_ => [], _ => []);

        Assert.Null(tab.ValidFilters(_app.KundenDetails, none));
        Assert.Contains("AUFTRAG", tab.FilterRows[0].Error!, StringComparison.Ordinal);

        tab.AppliedFilters = tab.EditedFilters();
        Assert.NotNull(tab.ValidFilters(_app.KundenDetails, none));
    }

    [Fact]
    public void Time_travel_takes_it_along_the_data_diff_does_not()
    {
        var tab = Tab();
        tab.AppliedFilters = [Relation().ToCondition()];

        Assert.Null(WorkspaceLifecycle.TimeTravelUnavailable(tab));
        Assert.Contains("Daten-Diff", WorkspaceLifecycle.DataDiffUnavailable(tab)!, StringComparison.Ordinal);

        tab.AppliedFilters = [tab.AppliedFilters[0] with { Enabled = false }];
        Assert.Null(WorkspaceLifecycle.DataDiffUnavailable(tab));
    }

    /// <summary>On Prod the note on a copied link names the values in it – also those inside a relation filter.</summary>
    [Fact]
    public void The_note_on_a_link_from_production_names_the_values_of_its_conditions()
    {
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod);
        var link = TableLink.For(prod, TestApp.Kunden.Ref,
            [Relation(new FilterRow { Column = "STATUS", Op = FilterOperator.Equals, Value = "OFFEN" }).ToCondition()], [], TabMode.Data);

        Assert.Equal(["hat AUFTRAG (STATUS = OFFEN)"], LinkCopy.Notice(prod, link, rowsOnly: false).Values);
        Assert.Empty(LinkCopy.Notice(prod, link with { Filters = [Relation().ToCondition()] }, rowsOnly: false).Values);
    }

    private async Task<ConnectionScope> OpenAsync()
    {
        _app.Tables = [TestApp.Kunden, Auftrag, new("APP_USER", "WEG", TableKind.Table), new("APP_USER", "LEER", TableKind.Table)];
        _app.ForeignKeys = [AuftragKunde];
        _app.OtherDetails["AUFTRAG"] = AuftragDetails;
        _app.OtherDetails["LEER"] = AuftragDetails with { Table = new("APP_USER", "LEER", TableKind.Table), Columns = [] };
        _app.FailDetails = name => name == "WEG" ? new DatabaseException("ORA-00942", "ORA-00942") : null;
        return await _app.OpenAsync(TestApp.Profile("Test"));
    }

    private static FilterCondition Over(string table) => FilterCondition.Over(new(RelationMatch.Has, [Orders with { Table = table }], []));

    /// <summary>
    /// A table that cannot be read leaves the tab usable; the filter over it names it. One without columns is one the user has no
    /// rights on, or that is gone: no structure to add conditions to (code review, 2).
    /// </summary>
    [Fact]
    public async Task A_table_that_cannot_be_read_does_not_keep_the_others_out()
    {
        var scope = await OpenAsync();
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden) { AppliedFilters = [Over("WEG"), Over("LEER"), Relation().ToCondition()] };
        tab.UseRelated(_app.OtherDetails["LEER"]); // there once, dropped since

        var read = await RelatedTableLoader.ReadAsync(scope.Active, RelatedTableLoader.Outdated(scope.Active, tab), TestContext.Current.CancellationToken);
        Assert.Equal(["LEER"], new[] { "WEG", "LEER", "AUFTRAG" }.Where(t => tab.Related.DetailsOf(new("APP_USER", t)) is not null)); // reading touches nothing of the tab (3)
        RelatedTableLoader.Use(tab, read);

        Assert.Equal([("WEG", "ORA-00942"), ("LEER", null)], read.Failures.Select(f => (f.Table.Name, f.Error?.ErrorCode)));
        Assert.Equal([0, 1], QueryBuilder.Validate(_app.KundenDetails, tab.AppliedFilters, tab.Related).Keys);

        // The right granted meanwhile: the schema's cache holds the empty answer, which is asked again (second review, N6).
        _app.OtherDetails["LEER"] = AuftragDetails with { Table = _app.OtherDetails["LEER"].Table };
        Assert.Single((await RelatedTableLoader.ReadAsync(scope.Active, [new("APP_USER", "LEER")], TestContext.Current.CancellationToken)).Tables);
    }

    /// <summary>Second review, N3: a statement under way reads the tables on the pool while the tab gets another – it keeps those it started with.</summary>
    [Fact]
    public void A_filter_keeps_the_tables_it_was_handed_out_with()
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var before = tab.ReadFilter.With(tab.Related);

        tab.UseRelated(AuftragDetails);

        Assert.Null(before.Related.DetailsOf(Auftrag.Ref));
        Assert.NotNull(tab.Related.DetailsOf(Auftrag.Ref));
    }

    /// <summary>Code review, 11: "Apply" and F5 wait only for what is missing or older than the schema, and never for a filter switched off.</summary>
    [Fact]
    public async Task Only_what_a_working_filter_lacks_is_loaded()
    {
        var scope = await OpenAsync();
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden) { AppliedFilters = [Over("WEG") with { Enabled = false }] };
        tab.AddFilterRow(Relation());
        Assert.Equal([Auftrag.Ref], RelatedTableLoader.Outdated(scope.Active, tab));

        RelatedTableLoader.Use(tab, await RelatedTableLoader.ReadAsync(scope.Active, [Auftrag.Ref], TestContext.Current.CancellationToken));
        Assert.Empty(RelatedTableLoader.Outdated(scope.Active, tab));

        await scope.Active.Schema!.RefreshAsync(TestContext.Current.CancellationToken); // DDL, "Reload schema"
        Assert.Equal([Auftrag.Ref], RelatedTableLoader.Outdated(scope.Active, tab));

        // A SQL condition needs none of them (second review, N1); the way back to the filter bar does.
        tab.StartCondition("ID > 1");
        Assert.NotEmpty(RelatedTableLoader.Outdated(scope.Active, tab)); // not applied yet: the grid shows the filter rows
        tab.ApplyCondition();
        Assert.Empty(RelatedTableLoader.Outdated(scope.Active, tab));
        Assert.Equal([Auftrag.Ref], RelatedTableLoader.Outdated(scope.Active, tab, filterRows: true));
    }

    /// <summary>Code review, 10: what a file has in a group or inside another filter shows, but switched off.</summary>
    [Fact]
    public void One_that_cannot_filter_as_written_comes_switched_off()
    {
        var tab = Tab();
        var inGroup = Relation().ToCondition() with { Group = new(1, FilterGroupKind.Any) };
        var nested = FilterCondition.Over(new(RelationMatch.Has, [Orders], [Relation().ToCondition()]));

        tab.SetFilterRows([inGroup, nested]);

        Assert.Equal([false, false], tab.FilterRows.Select(r => r.Enabled));
        Assert.Empty(tab.FilterGroups);
        Assert.Empty(tab.FilterRows[1].Relation!.Filter.Rows);
    }
}
