using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// Filter rows picked in the cell menu (WP-106): added to the filter bar and applied; with Shift into an OR group
/// (<see cref="TableTab.AddCellFilter"/>). Several rows – the values of marked cells and NULL – form an OR group.
/// </summary>
public sealed record CellFilterPick(IReadOnlyList<FilterRow> Rows, bool OrGroup)
{
    public CellFilterPick(FilterRow row, bool orGroup) : this([row], orGroup)
    {
    }
}

/// <summary>The filter rows for the values of marked cells (WP-106), or why there are none.</summary>
/// <param name="Rows">
/// IN with the values (each once), = for one, IS NULL if all are NULL; with NULL beside values both, for one OR group
/// (decision of the user: the filter shows the marked values, NULL too). Empty if refused or there are no cells.
/// </param>
public sealed record CellInList(IReadOnlyList<FilterRow> Rows, string? Refusal);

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
        ArgumentNullException.ThrowIfNull(column);
        return Accepts(tab) && !OracleTypeMapper.IsLob(column);
    }

    /// <summary>
    /// The tab filters by rows now: asked again once marked values are read – meanwhile the user may have switched to a SQL
    /// condition, a row would land in the hidden filter bar (review WP-106).
    /// </summary>
    public static bool Accepts(TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return !tab.SqlMode && tab.TimeTravel is null;
    }

    /// <summary>
    /// Why no value of the column can be filtered by: a type <see cref="FkNavigation.FilterValue"/> gives no text for (floats,
    /// INTERVAL, with time zone, BOOLEAN …) or TIMESTAMP(8/9): its cells are read as DateTime without the last digits, also
    /// in a key column (only the row key keeps them). Null if values can be – one may still be refused
    /// (<see cref="Refusal"/>). "In the marked values" is disabled with it, before rows are read over the VPN (review WP-106).
    /// </summary>
    public static string? ColumnRefusal(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        var comparable = ColumnCategories.Of(column) switch
        {
            ColumnCategory.Number => OracleTypes.IsDecimalNumber(column.DataType), // as ReadValue: BINARY_* read as floats
            ColumnCategory.Timestamp => !ColumnCategories.LosesFractionsWhenRead(column),
            ColumnCategory.Text or ColumnCategory.Date or ColumnCategory.Raw => true,
            _ => false,
        };
        return comparable ? null : GridText.CellFilter_NotComparable;
    }

    /// <summary>
    /// A row that keeps rows with a value (=, IN, IS NULL): Shift joins only such rows in an OR group. "≠" and IS NOT NULL
    /// in one would let every row through (≠ A OR ≠ B; review WP-106) – they combine with AND.
    /// </summary>
    public static bool Narrows(FilterRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Op is FilterOperator.Equals or FilterOperator.In or FilterOperator.IsNull;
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
    /// The rows for the values of marked cells of one column, in the order marked: an IN list without repeats, "=" for one
    /// value, <c>IS NULL</c> if every cell is NULL – and beside values (an IN list cannot hold NULL). Refused if a cell's value is pending or cannot be compared, if there are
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

        var isNull = new FilterRow { Column = column.Name, Op = FilterOperator.IsNull };
        if (texts.Count == 0)
        {
            return new(anyNull ? [isNull] : [], null); // no cells: nothing to filter by
        }

        if (texts.Count > FkNavigation.MaxValues)
        {
            return Refused(TextFormat.Format(GridText.CellFilter_TooManyValues, texts.Count, FkNavigation.MaxValues));
        }

        if (texts.Count > 1 && texts.Any(t => t.Contains(FilterRow.ListSeparator, StringComparison.Ordinal)))
        {
            return Refused(TextFormat.Format(QueryText.FkValueContainsSeparator, FilterRow.ListSeparator));
        }

        var values = texts.Count == 1
            ? new FilterRow { Column = column.Name, Op = FilterOperator.Equals, Value = texts[0] }
            : new FilterRow { Column = column.Name, Op = FilterOperator.In, Value = string.Join(FilterRow.ListSeparator + " ", texts) };
        return new(anyNull ? [values, isNull] : [values], null);

        static CellInList Refused(string why) => new([], why);
    }

    /// <summary>
    /// "In the marked values": the filter rows for the marked cells of one column (<see cref="InList"/>), the rows not loaded
    /// read first like a copy of them. Null if refused, failed or cancelled – said in a notice.
    /// </summary>
    /// <param name="grid">The grid's rows as the database has them – not as shown: a pending value is refused, not filtered by.</param>
    /// <param name="stageOf">The stage of the column's value in a row (pending, flushed or neither).</param>
    public static async Task<IReadOnlyList<FilterRow>?> MarkedAsync(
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
            shell.Notify(refusal, on: NoticeSource.Of(connection));
        }

        return list.Rows.Count > 0 ? list.Rows : null;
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
