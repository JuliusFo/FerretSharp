using FerretSharp.Core.Query;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Filter groups in the filter bar of a tab (WP-50): order of the rows, moving, ending a group, texts.</summary>
public sealed class FilterGroupRowsTests
{
    private static readonly Guid Workspace = Guid.NewGuid();

    private static TableTab Tab() => new(Workspace, TestApp.Kunden);

    private static FilterRow Row(string column) => new() { Column = column, Op = FilterOperator.IsNull };

    private static string Columns(TableTab tab) => string.Join(",", tab.FilterRows.Select(r => r.Column));

    [Fact]
    public void Rows_stand_without_a_group_first_then_group_by_group()
    {
        var tab = Tab();
        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        var not = tab.AddFilterGroup(FilterGroupKind.None);
        tab.AddFilterRow(Row("A"), not);
        tab.AddFilterRow(Row("B"), or);
        tab.AddFilterRow(Row("C"));
        tab.AddFilterRow(Row("D"), or);

        Assert.Equal("C,B,D,A", Columns(tab));
        Assert.Equal([1, 2], tab.FilterGroups.Select(g => g.Id));
        Assert.Equal([null, 1, 1, 2], tab.EditedFilters().Select(f => f.Group?.Id));
        Assert.Equal(FilterGroupKind.None, tab.EditedFilters()[3].Group!.Kind);
    }

    [Fact]
    public void A_moved_row_goes_to_the_end_of_its_new_group()
    {
        var tab = Tab();
        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        var a = Row("A");
        tab.AddFilterRow(a);
        tab.AddFilterRow(Row("B"));
        tab.AddFilterRow(Row("C"), or);

        tab.MoveFilterRow(a, or);
        Assert.Equal("B,C,A", Columns(tab));

        tab.MoveFilterRow(a, null);
        Assert.Equal("B,A,C", Columns(tab));
        Assert.Null(a.Group);
    }

    [Fact]
    public void Ending_a_group_keeps_its_rows_combined_with_and()
    {
        var tab = Tab();
        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        tab.AddFilterRow(Row("A"), or);
        tab.AddFilterRow(Row("B"));

        tab.DissolveFilterGroup(or);

        Assert.Empty(tab.FilterGroups);
        Assert.Equal("B,A", Columns(tab));
        Assert.All(tab.EditedFilters(), f => Assert.Null(f.Group));
    }

    [Fact]
    public void Ending_a_disabled_group_keeps_its_rows_disabled()
    {
        // They filtered nothing before; the ✕ applies at once and must not start filtering by them.
        var tab = Tab();
        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        or.Enabled = false;
        tab.AddFilterRow(Row("A"), or);

        tab.DissolveFilterGroup(or);

        Assert.False(Assert.Single(tab.FilterRows).Enabled);
    }

    [Fact]
    public void A_removed_row_stays_removed_when_a_stale_menu_moves_it()
    {
        var tab = Tab();
        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        var a = Row("A");
        tab.AddFilterRow(a);
        tab.RemoveFilterRow(a);

        tab.MoveFilterRow(a, or);

        Assert.Empty(tab.FilterRows);
    }

    [Fact]
    public void Group_ids_from_outside_are_numbered_anew_so_new_groups_stay_apart()
    {
        // A link or a file edited by hand may bring int.MaxValue: one more would overflow and join two groups.
        var tab = Tab();
        tab.SetFilterRows([FilterCondition.Of("NAME", FilterOperator.IsNull) with { Group = new FilterGroup(int.MaxValue, FilterGroupKind.Any) }]);

        var or = tab.AddFilterGroup(FilterGroupKind.Any);
        var not = tab.AddFilterGroup(FilterGroupKind.None);

        Assert.Equal([1, 2, 3], tab.FilterGroups.Select(g => g.Id));
        Assert.NotEqual(or.Id, not.Id);
    }

    [Fact]
    public void Groups_survive_saving_and_restoring_the_tab()
    {
        var tab = Tab();
        var not = tab.AddFilterGroup(FilterGroupKind.None);
        not.Enabled = false;
        tab.AddFilterRow(Row("A"), not);
        tab.AddFilterRow(Row("B"), not);
        tab.AddFilterRow(Row("C"));

        var restored = TableTab.Restore(Workspace, TestApp.Kunden, tab.ToState([tab]));

        Assert.Equal("C,A,B", Columns(restored));
        var group = Assert.Single(restored.FilterGroups);
        Assert.Equal((1, FilterGroupKind.None, false), (group.Id, group.Kind, group.Enabled));
        Assert.Same(restored.FilterRows[1].Group, restored.FilterRows[2].Group);
    }

    [Fact]
    public void The_summary_shows_groups_as_one_text_each()
    {
        var any = new FilterGroup(1, FilterGroupKind.Any);
        var none = new FilterGroup(2, FilterGroupKind.None);
        var tab = Tab();
        tab.AppliedFilters =
        [
            FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1"),
            FilterCondition.Of("NAME", FilterOperator.Equals, "a") with { Group = any },
            FilterCondition.Of("NAME", FilterOperator.Equals, "b") with { Group = any },
            FilterCondition.Of("ORT", FilterOperator.IsNull) with { Group = none },
            FilterCondition.Of("ORT", FilterOperator.Equals, "x") with { Group = none with { Id = 3, Enabled = false } },
        ];

        Assert.Equal(["KUNDE_ID = 1", "(NAME = a | NAME = b)", "¬(ORT ist NULL)"], tab.FilterTexts());
        Assert.Equal(4, tab.ActiveFilterCount);
    }

    [Fact]
    public void Preset_lines_name_the_group_of_a_row()
    {
        var any = new FilterGroup(5, FilterGroupKind.Any, Enabled: false);
        var lines = FilterPresetText.FilterLines(
        [
            FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1"),
            FilterCondition.Of("NAME", FilterOperator.Equals, "a") with { Group = any },
        ]);

        Assert.Equal(["KUNDE_ID = 1", "(aus) ODER-Gruppe 1: NAME = a"], lines);
    }
    private static FilterRow Cell(string column, string value, FilterOperator op = FilterOperator.Equals) => new() { Column = column, Op = op, Value = value };

    private static void Add(TableTab tab, FilterRow row, bool orGroup) => tab.AddCellFilter([row], orGroup);

    private static string Groups(TableTab tab) => string.Join(",", tab.FilterRows.Select(r => r.Group is { } g ? $"{r.Value}:{g.Id}{(g.Kind == FilterGroupKind.Any ? "" : "!")}" : r.Value));

    [Fact]
    public void Shift_joins_the_filter_the_cell_menu_added_last_into_an_or_group()
    {
        var tab = Tab();
        tab.AddFilterRow(Cell("ART", "typed"));
        Add(tab, Cell("STATUS", "A"), orGroup: false);

        Add(tab, Cell("STATUS", "B"), orGroup: true); // A stands alone: both into a new OR group
        Assert.Equal("typed,A:1,B:1", Groups(tab));

        Add(tab, Cell("STATUS", "C"), orGroup: true); // B is in the OR group: C joins it
        Assert.Equal("typed,A:1,B:1,C:1", Groups(tab));

        Add(tab, Cell("ORT", "X"), orGroup: false); // without Shift: AND, like a typed row
        Assert.Equal("typed,X,A:1,B:1,C:1", Groups(tab));
    }

    [Theory]
    [InlineData("typed")] // a row the user typed is never pulled into a group
    [InlineData("changed")] // the menu's row, changed by hand since
    [InlineData("removed")]
    [InlineData("not")] // the menu's row in a NOT group: the new one does not change its meaning
    public void Shift_without_the_menu_s_last_filter_unchanged_starts_an_or_group_of_its_own(string before)
    {
        var tab = Tab();
        var last = Cell("STATUS", "A");
        if (before == "typed")
        {
            tab.AddFilterRow(last);
        }
        else
        {
            Add(tab, last, orGroup: false);
        }

        switch (before)
        {
            case "changed":
                last.Value = "Z";
                break;
            case "removed":
                tab.RemoveFilterRow(last);
                break;
            case "not":
                tab.MoveFilterRow(last, tab.AddFilterGroup(FilterGroupKind.None));
                break;
        }

        Add(tab, Cell("STATUS", "B"), orGroup: true);

        Assert.Equal(before switch
        {
            "typed" => "A,B:1",
            "changed" => "Z,B:1",
            "removed" => "B:1",
            _ => "A:1!,B:2",
        }, Groups(tab));

        Add(tab, Cell("STATUS", "C"), orGroup: true); // the next Shift fills that group
        Assert.EndsWith(before == "not" ? "B:2,C:2" : "B:1,C:1", Groups(tab));
    }

    [Theory]
    [InlineData("off", "A:1,B:1,C:2")] // the OR group switched off: C would not count there (review WP-106)
    [InlineData("taken out", "B,A:1,C:2")] // B taken out of the group by hand stays out
    public void Shift_never_joins_a_group_switched_off_or_pulls_back_a_row_taken_out(string change, string expected)
    {
        var tab = Tab();
        Add(tab, Cell("STATUS", "A"), orGroup: false);
        var b = Cell("STATUS", "B");
        Add(tab, b, orGroup: true);
        if (change == "off")
        {
            b.Group!.Enabled = false;
        }
        else
        {
            tab.MoveFilterRow(b, null);
        }

        Add(tab, Cell("STATUS", "C"), orGroup: true);

        Assert.Equal(expected, Groups(tab));
    }

    [Fact]
    public void Not_equals_ignores_shift_and_is_never_joined_marked_values_with_null_form_an_or_group()
    {
        var tab = Tab();
        Add(tab, Cell("STATUS", "A"), orGroup: false);
        Add(tab, Cell("STATUS", "X", FilterOperator.NotEquals), orGroup: true); // ≠ A OR ≠ X would let every row through
        Assert.Equal("A,X", Groups(tab));

        Add(tab, Cell("STATUS", "C"), orGroup: true); // the last row is the ≠: not joined, C starts a group
        Assert.Equal("A,X,C:1", Groups(tab));

        tab.AddCellFilter([Cell("ORT", "O; G", FilterOperator.In), Cell("ORT", "", FilterOperator.IsNull)], orGroup: false);
        Assert.Equal("A,X,C:1,O; G:2,:2", Groups(tab)); // without Shift: their own OR group, ANDed with the rest

        tab.AddCellFilter([Cell("ORT", "K", FilterOperator.In), Cell("ORT", "", FilterOperator.IsNull)], orGroup: true);
        Assert.Equal("A,X,C:1,O; G:2,:2,K:2,:2", Groups(tab)); // with Shift: into the group of the last
    }
}
