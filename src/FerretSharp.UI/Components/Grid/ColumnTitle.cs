using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.Components;

/// <summary>The tooltip of a column's heading outside the grid: its name, its member of the C# model, its comment (review 3.86.0, A17).</summary>
public static class ColumnTitle
{
    public static string Of(ColumnInfo column, ColumnLabel label)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(label);
        return string.Join("\n", new[]
        {
            column.Name + (label.ClrType is { } type ? $" · {label.AlternateName ?? label.Name} · {type}" : ""),
            column.Comment,
        }.OfType<string>());
    }
}
