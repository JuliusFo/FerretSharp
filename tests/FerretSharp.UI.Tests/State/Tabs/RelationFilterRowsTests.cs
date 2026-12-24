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

    /// <summary>A table that cannot be read leaves the tab usable; the filter over it names it.</summary>
    [Fact]
    public async Task A_table_that_cannot_be_read_does_not_keep_the_others_out()
    {
        _app.Tables = [TestApp.Kunden, Auftrag, new("APP_USER", "WEG", TableKind.Table)];
        _app.OtherDetails["AUFTRAG"] = AuftragDetails;
        _app.FailDetails = name => name == "WEG" ? new DatabaseException("ORA-00942", "ORA-00942") : null;
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden)
        {
            AppliedFilters = [FilterCondition.Over(new(RelationMatch.Has, [Orders with { Table = "WEG" }], [])), Relation().ToCondition()],
        };

        var failure = await RelatedTableLoader.LoadAsync(scope.Active, tab);

        Assert.NotNull(failure);
        Assert.Equal([0], QueryBuilder.Validate(_app.KundenDetails, tab.AppliedFilters, tab.Related).Keys);
    }
}
