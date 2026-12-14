using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// "Ascending" and "Descending" in the column menus of a table and a query result (feat/sort-direction): one query in the
/// wanted direction instead of one or two clicks on the header. Not on yet: sorts by this column alone, as a click on the
/// header does. On (the column sorts so, also as one of several): takes the column out of the order – the others stay.
/// </summary>
/// <param name="Label">The action's name.</param>
/// <param name="Title">What it does (tooltip).</param>
/// <param name="Active">The column sorts in this direction now.</param>
/// <param name="Next">The order after the click, as the grid takes it.</param>
public sealed record SortAction(string Label, string Title, bool Active, IReadOnlyList<GridSort> Next)
{
    private const string Descending = "desc";
    private const string Ascending = "asc";

    /// <param name="sorts">The order the grid shows (<c>GridBase.Sorts</c>), in sort order.</param>
    /// <param name="column">The column's id (<see cref="GridColumn.IdOf"/>).</param>
    /// <param name="descending">The action for descending, else for ascending.</param>
    public static SortAction Of(IReadOnlyList<GridSort> sorts, string column, bool descending)
    {
        ArgumentNullException.ThrowIfNull(sorts);
        var direction = descending ? Descending : Ascending;
        if (sorts.Any(s => s.ColId == column && s.Sort == direction))
        {
            return new(GridText.ColumnMenu_Unsort, GridText.ColumnMenu_UnsortTitle, true, [.. sorts.Where(s => s.ColId != column)]);
        }

        return descending
            ? new(GridText.ColumnMenu_SortDescending, GridText.ColumnMenu_SortDescendingTitle, false, [new GridSort(column, Descending)])
            : new(GridText.ColumnMenu_SortAscending, GridText.ColumnMenu_SortAscendingTitle, false, [new GridSort(column, Ascending)]);
    }
}
