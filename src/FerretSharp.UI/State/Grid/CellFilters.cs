using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>A filter row picked in the cell menu (WP-106): added to the filter bar and applied; with Shift into an OR group.</summary>
public sealed record CellFilterPick(FilterRow Row, bool OrGroup);

/// <summary>The filter row for the values of marked cells (WP-106), or why there is none.</summary>
/// <param name="Row">IN with the values (each once), = for one, IS NULL if all are NULL; null if refused.</param>
/// <param name="NullLeftOut">Some cells are NULL and others are not: an IN list cannot hold NULL, the notice says so.</param>
public sealed record CellInList(FilterRow? Row, bool NullLeftOut, string? Refusal);

/// <summary>
/// The filters the cell menu offers for a cell's value (WP-106) and the inspector's "Filter by this value" (WP-92): the
/// text of a row is the one that parses back to exactly the value (<see cref="FkNavigation.FilterValue"/>), never the shown
/// or edited text.
/// </summary>
public static class CellFilters
{
    /// <summary>
    /// The cell menu's "Filter" group is there: a table tab filtering by rows – not in SQL mode, not in a time travel (as the
    /// inspector) – and not for a LOB.
    /// </summary>
    public static bool Offered(TableTab tab, ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(column);
        return !tab.SqlMode && tab.TimeTravel is null && !OracleTypeMapper.IsLob(column);
    }

    /// <summary>
    /// <c>IS NULL</c>, or <c>=</c> with the value's exact text. Null – nothing offered – for a pending value (the database
    /// does not have it yet, review WP-92) and for a value that cannot be compared for equality (<see cref="Refusal"/>).
    /// </summary>
    public static FilterRow? Of(ColumnInfo column, object? raw, ChangeStage? stage)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (stage == ChangeStage.Pending)
        {
            return null;
        }

        if (raw is null or DBNull)
        {
            return new FilterRow { Column = column.Name, Op = FilterOperator.IsNull };
        }

        return TextOf(column, raw, out _) is { } text ? new FilterRow { Column = column.Name, Op = FilterOperator.Equals, Value = text } : null;
    }

    /// <summary>Why <see cref="Of"/> offers nothing for the value; null if it offers a row.</summary>
    public static string? Refusal(ColumnInfo column, object? raw, ChangeStage? stage)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (stage == ChangeStage.Pending)
        {
            return GridText.CellFilter_Pending;
        }

        if (raw is null or DBNull)
        {
            return null;
        }

        TextOf(column, raw, out var refusal);
        return refusal;
    }

    /// <summary>
    /// "≠" for "=", <c>IS NOT NULL</c> for <c>IS NULL</c>. "≠" keeps the rows with NULL, as in the filter bar
    /// (<c>OR c IS NULL</c>, WP-50).
    /// </summary>
    public static FilterRow Opposite(FilterRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new FilterRow
        {
            Column = row.Column,
            Op = row.Op == FilterOperator.IsNull ? FilterOperator.IsNotNull : FilterOperator.NotEquals,
            Value = row.Value,
        };
    }

    /// <summary>
    /// The row for the values of marked cells of one column, in the order marked: an IN list without repeats, "=" for one
    /// value, <c>IS NULL</c> if every cell is NULL. Refused if a cell's value is pending or cannot be compared, if there are
    /// more values than a list takes or one holds the list's separator (the filter bar would split it).
    /// </summary>
    public static CellInList InList(ColumnInfo column, IEnumerable<(object? Value, ChangeStage? Stage)> cells)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(cells);
        var texts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var anyNull = false;
        foreach (var (value, stage) in cells)
        {
            if (stage == ChangeStage.Pending)
            {
                return Refused(GridText.CellFilter_PendingInMarks);
            }

            if (value is null or DBNull)
            {
                anyNull = true;
                continue;
            }

            if (TextOf(column, value, out var refusal) is not { } text)
            {
                return Refused(refusal!);
            }

            if (seen.Add(text))
            {
                texts.Add(text);
            }
        }

        if (texts.Count == 0)
        {
            return anyNull ? new(new FilterRow { Column = column.Name, Op = FilterOperator.IsNull }, false, null) : new(null, false, null); // no cells: nothing to filter by
        }

        if (texts.Count > FkNavigation.MaxValues)
        {
            return Refused(TextFormat.Format(GridText.CellFilter_TooManyValues, texts.Count, FkNavigation.MaxValues));
        }

        if (texts.Count == 1)
        {
            return new(new FilterRow { Column = column.Name, Op = FilterOperator.Equals, Value = texts[0] }, anyNull, null);
        }

        if (texts.Any(t => t.Contains(FilterRow.ListSeparator, StringComparison.Ordinal)))
        {
            return Refused(TextFormat.Format(QueryText.FkValueContainsSeparator, FilterRow.ListSeparator));
        }

        return new(new FilterRow { Column = column.Name, Op = FilterOperator.In, Value = string.Join(FilterRow.ListSeparator + " ", texts) }, anyNull, null);

        static CellInList Refused(string why) => new(null, false, why);
    }

    /// <summary>
    /// "In the marked values": the filter row for the marked cells of one column (<see cref="InList"/>), the rows not loaded
    /// read first like a copy of them. Null if refused, failed or cancelled – said in a notice; a notice also says when NULL
    /// is left out of the list.
    /// </summary>
    /// <param name="grid">The grid's rows as the database has them – not as shown: a pending value is refused, not filtered by.</param>
    /// <param name="stageOf">The stage of the column's value in a row (pending, flushed or neither).</param>
    public static async Task<FilterRow?> MarkedAsync(
        ShellState shell, ILogger logger, ActiveConnection? connection, MarkedCells grid, GridMarks marks, ColumnInfo column, int columnIndex,
        Func<RowData, ChangeStage?> stageOf)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(stageOf);
        if (!CellValues.Fits(marks.Rows, 1))
        {
            shell.Notify(TextFormat.Format(GridText.CellFilter_TooManyCells, ColumnValues.MaxValues));
            return null;
        }

        var label = column.Name;
        var (rows, _) = await CellCopies.RangeRowsAsync(shell, logger, connection, grid, marks,
            TextFormat.Format(GridText.CellFilter_ReadLabel, label), TextFormat.Format(GridText.CellFilter_ReadTitle, label),
            TextFormat.Format(GridText.CellFilter_Cancelled, label));
        if (rows is null)
        {
            return null;
        }

        var list = InList(column, rows.Select(r => (r.Values[columnIndex], stageOf(r))));
        if (list.Refusal is { } refusal)
        {
            shell.Notify(refusal);
        }
        else if (list.NullLeftOut)
        {
            shell.Notify(GridText.CellFilter_NullLeftOut);
        }

        return list.Row;
    }

    /// <summary>
    /// The text a filter row holds for the value; null with the reason if there is none: a type that cannot be compared for
    /// equality (LOB, INTERVAL, floats, NUMBER beyond 28 digits, TIMESTAMP(8/9) read as DateTime …), or blanks at either end
    /// – the filter bar trims a row's value, the row would look for another one.
    /// </summary>
    private static string? TextOf(ColumnInfo column, object value, out string? refusal)
    {
        // TIMESTAMP(8/9) outside a key reads as DateTime with 7 digits: a text of it misses a value with nanoseconds
        // (second review WP-92; a key's PreciseTimestamp FilterValue checks itself).
        if (value is DateTime && ColumnCategories.LosesFractionsWhenRead(column) || FkNavigation.FilterValue(column, value) is not { } text)
        {
            refusal = GridText.CellFilter_NotComparable;
            return null;
        }

        if (text.Trim().Length != text.Length)
        {
            refusal = GridText.CellFilter_Blanks;
            return null;
        }

        refusal = null;
        return text;
    }
}
