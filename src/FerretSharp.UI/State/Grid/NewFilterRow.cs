using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>A new filter row of the filter bar or of a relation filter in it (WP-80).</summary>
public static class NewFilterRow
{
    /// <summary>
    /// Adds a row to fill in at the end of <paramref name="group"/>, or of the rows without one, on the first text column:
    /// "contains" on a name is the most common quick filter. Enum columns (C# model) are no names; they get their member list with "=".
    /// </summary>
    public static FilterRow Add(FilterRowSet rows, TablePresentation presentation, FilterRowGroup? group)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(presentation);
        var details = presentation.Details;
        var index = details.Columns.Select((column, i) => (column, i))
            .Where(c => ColumnCategories.Of(c.column) == ColumnCategory.Text && !details.PrimaryKey.Contains(c.column.Name) && presentation.ValuesOf(c.i) is null)
            .Select(c => c.i).FirstOrDefault();
        var chosen = details.Columns[index];
        var row = new FilterRow
        {
            Column = chosen.Name,
            Op = FilterRules.Offered(ColumnCategories.Of(chosen), members: presentation.ValuesOf(index) is not null, null)[0],
        };
        rows.Add(row, group);
        rows.JustAdded = row;
        return row;
    }
}
