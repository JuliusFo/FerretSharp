using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>A column whose values the C# model lists: an enum, or a bool the project converts (<c>J</c>/<c>N</c>).</summary>
public sealed record CheckedColumn(TableSummary Table, ColumnInfo Column, ValueTable Values);

/// <summary>The enum columns of the C# model the check looks at (WP-43): those of tables – a view shows the values of its tables.</summary>
public static class CheckedColumns
{
    public static IReadOnlyList<CheckedColumn> Of(ClrModelMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var columns = new List<CheckedColumn>();
        foreach (var table in mapping.Entities.Select(e => e.Table).Where(t => t.Kind == TableKind.Table).DistinctBy(t => t.Ref).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            foreach (var column in mapping.ColumnsOf(table.Ref))
            {
                if (ValueTable.For(mapping.PropertyOf(table.Ref, column.Name), column) is { } values)
                {
                    columns.Add(new(table, column, values));
                }
            }
        }

        return columns;
    }
}
