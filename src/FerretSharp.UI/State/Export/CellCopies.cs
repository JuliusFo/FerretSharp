using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>How marked cells are copied (WP-58).</summary>
public enum MarksCopy
{
    /// <summary>Tab-separated, without a header line (Ctrl+C).</summary>
    Cells,

    /// <summary>
    /// With a header line ("Copy as table"), and HTML beside the text for Teams, Outlook and Word up to
    /// <see cref="CopiedTable.MaxHtmlCells"/> cells (WP-107).
    /// </summary>
    Table,

    /// <summary>A Markdown table with the headers (WP-107).</summary>
    Markdown,

    /// <summary>The database values of one column as an IN list.</summary>
    InList,
}

/// <summary>
/// What a grid hands over to copy its marked cells (WP-58): its columns as presented, its loaded rows and a way to read the
/// rest – a range can reach rows whose block was never loaded (Shift+click far down) or was dropped from the cache – and, for
/// whole columns, all their values read again.
/// </summary>
/// <param name="ColumnOf">A grid column as presented; <see cref="ExportColumn.Source"/> is its index in a row's values.</param>
/// <param name="RowAt">A loaded row by grid index, pending values applied as shown (A21); null if its block is not loaded.</param>
/// <param name="ReadRows">
/// Reads rows from a grid index on (start, count), pending values applied; null if the read failed – the grid has said why –
/// or was cancelled.
/// </param>
/// <param name="AllOf">All values of whole columns, read again; null where the grid cannot read all rows (LINQ console).</param>
/// <param name="PendingIn">Rows with pending changes of the columns: a read of all values does not have them.</param>
/// <param name="WorkspaceId">The workspace whose session <paramref name="ReadRows"/> reads: no commit or write there while it does.</param>
public sealed record MarkedCells(
    Func<int, ExportColumn> ColumnOf,
    Func<int, RowData?> RowAt,
    Func<int, int, CancellationToken, Task<IReadOnlyList<RowData>?>> ReadRows,
    Func<IReadOnlyList<int>, AllColumnValues>? AllOf,
    Func<IReadOnlyList<int>, int> PendingIn,
    Guid? WorkspaceId,
    Action? ResetSession = null)
{
    /// <summary>
    /// The grid still shows the query these cells were marked in: false once another filter or order was applied, or the rows
    /// were read again. Reading the rest of a range then would join rows of two queries (<see cref="CellCopies.RowsAsync"/>).
    /// </summary>
    public Func<bool> IsCurrent { get; init; } = () => true;

    /// <summary>The way out of whole columns with too many cells.</summary>
    public MarksExport? Export { get; init; }
}

/// <summary>What the notice on whole columns with too many cells offers.</summary>
/// <param name="Name">
/// The table or result: in the text, so that the notice history does not take the notices of two for a repeated one, whose links
/// are those of the last (code review, 4).
/// </param>
/// <param name="Links">The export of all rows (<see cref="ExportActions.AllRowsLinks"/>).</param>
public sealed record MarksExport(string Name, Func<IReadOnlyList<NoticeLink>> Links);

/// <summary>
/// Copies the marked cells of a grid (WP-58): a rectangle as shown – pending values included (A21), rows not loaded read
/// first – or whole columns, all their rows read again in the background like the values of a column (WP-57), with a note
/// on pending changes the read does not have. Up to <see cref="ColumnValues.MaxValues"/> cells; beyond that nothing – whole
/// columns whose number of rows is known are not read then, the notice offers the export instead.
/// </summary>
public static class CellCopies
{
    /// <summary>
    /// Rows read at most at a time for a range's rows not loaded: a gap is read in one query where it can (roundtrips over
    /// the VPN are what costs), not block by block.
    /// </summary>
    public const int ReadSize = 5000;

    /// <param name="copy">Writes the clipboard from the page (a range: the window is in front); false if it is not available.</param>
    /// <param name="clipboard">Writes the clipboard through the host after a read in the background (whole columns).</param>
    public static async Task CopyAsync(
        ShellState shell, Func<string, Task<bool>> copy, IClipboardService clipboard, ILogger logger, ActiveConnection? connection,
        MarkedCells grid, GridMarks marks, MarksCopy kind)
    {
        var columns = marks.ColumnIndexes;
        if (columns.Count == 0 || (kind == MarksCopy.InList && columns.Count != 1))
        {
            return; // an IN list is offered for one column only
        }

        if (marks.Whole)
        {
            await CopyColumnsAsync(shell, clipboard, logger, connection, grid, marks, columns, kind);
            return;
        }

        if (!CellValues.Fits(marks.Rows, columns.Count))
        {
            shell.Notify(TextFormat.Format(GridText.Marks_TooMany, ColumnValues.MaxValues));
            return;
        }

        var label = marks.Text;
        var (rows, background) = await RangeRowsAsync(shell, logger, connection, grid, marks,
            TextFormat.Format(ShellText.Status_CopyValuesLabel, label), TextFormat.Format(ShellText.Status_CopyValuesTitle, label),
            TextFormat.Format(GridText.Marks_Cancelled, label));
        if (background)
        {
            copy = clipboard.SetTextAsync; // the window may be behind now: the text goes through the host like whole columns
        }

        if (rows is null)
        {
            return;
        }

        if (kind == MarksCopy.InList)
        {
            var column = grid.ColumnOf(columns[0]);
            await ColumnValueCopies.CopyRowsAsync(shell, copy, column, column.Column.Name, ColumnValuesFormat.InList, rows, 0, NoticeSource.Of(connection));
            return;
        }

        // Marked down to the last row, and rows were deleted since: the notice named the marked cells, not the copied ones.
        IReadOnlyList<string> fewer = rows.Count < marks.Rows ? [TextFormat.Format(GridText.Marks_FewerRows, rows.Count, marks.Rows)] : [];
        if (kind == MarksCopy.Cells && rows.Count == 1 && columns.Count == 1)
        {
            await CopyOneAsync(shell, copy, grid.ColumnOf(columns[0]), rows[0], marks, fewer, NoticeSource.Of(connection));
            return;
        }

        var cells = new CellValues([.. columns.Select(grid.ColumnOf)], kind == MarksCopy.Table);
        cells.AddRows(rows.Select(r => r.Values));
        await FinishAsync(shell, copy, clipboard, cells, marks, kind, fewer, NoticeSource.Of(connection));
    }

    /// <summary>
    /// The rows of a marked range for a command on them (copy, filter by their values): the loaded ones at once, rows not
    /// loaded read in the background with their count and "Cancel" in the status bar (review 3.54.0, A5: up to twenty reads
    /// of 5,000 rows, over a silent VPN without end). Null if a read failed, was refused – both said in a notice – or was
    /// cancelled (<paramref name="cancelled"/>); <c>Background</c> if it read, the window may be behind afterwards.
    /// </summary>
    internal static async Task<(IReadOnlyList<RowData>? Rows, bool Background)> RangeRowsAsync(
        ShellState shell, ILogger logger, ActiveConnection? connection, MarkedCells grid, GridMarks marks, string label, string title, string cancelled) =>
        await RangeRowsAsync(shell, logger, connection, grid, marks.FromRow, marks.ToRow, why => shell.Notify(why, on: NoticeSource.Of(connection)),
            label, title, cancelled);

    /// <inheritdoc cref="RangeRowsAsync(ShellState, ILogger, ActiveConnection?, MarkedCells, GridMarks, string, string, string)"/>
    /// <param name="refused">Takes why the rows are not the marked ones any more.</param>
    /// <param name="all">The range is every row of the query (whole columns).</param>
    internal static async Task<(IReadOnlyList<RowData>? Rows, bool Background)> RangeRowsAsync(
        ShellState shell, ILogger logger, ActiveConnection? connection, MarkedCells grid, int from, int to, Action<string> refused,
        string label, string title, string cancelled, bool all = false)
    {
        var missing = Missing(grid.RowAt, from, to);
        if (missing == 0)
        {
            return (await RowsAsync(grid.RowAt, grid.ReadRows, from, to, refused, CancellationToken.None, all: all, isCurrent: grid.IsCurrent), false);
        }

        // On this thread: the loop reads the grid's loaded rows, each read leaves the thread itself. With the workspace,
        // so no commit or write slips in between two reads (review of R8).
        var read = await shell.CallInBackgroundAsync(logger, connection, label, missing, title, grid.WorkspaceId,
            async (progress, token) =>
            {
                var found = await RowsAsync(grid.RowAt, grid.ReadRows, from, to, refused, token, progress, all, grid.IsCurrent);
                token.ThrowIfCancellationRequested(); // a cancelled read says null, like a failed one
                return found;
            }, grid.ResetSession);
        if (read.Cancelled)
        {
            shell.Notify(cancelled, on: NoticeSource.Of(connection));
            return (null, true);
        }

        return (read.Value, true);
    }

    /// <summary>
    /// One marked cell, copied like Ctrl+C on it (fix-grid-paste): its value, not as presented (an enum's member would be
    /// pasted back as text) and not quoted, and remembered – Ctrl+V gives it back whole, line breaks and NULL included.
    /// </summary>
    private static async Task CopyOneAsync(ShellState shell, Func<string, Task<bool>> copy, ExportColumn column, RowData row, GridMarks marks, IReadOnlyList<string> fewer, NoticeSource? on)
    {
        var cell = ClipboardText.Cell(column.Column, row.Values[column.Source]);
        if (!await copy(cell.Text))
        {
            shell.Notify(CommonText.ClipboardUnavailable, level: NoticeLevel.Warning, on: on);
            return;
        }

        shell.CellCopied(cell.Warnings.Count == 0 ? cell.Text : null);
        shell.Notify(TextFormat.Format(GridText.Marks_Copied, marks.Text), [.. fewer, .. cell.Warnings], on: on);
    }

    /// <summary>
    /// The rows of a range: loaded ones as they are, each gap of rows not loaded read at once (up to <see cref="ReadSize"/>).
    /// Null if a read failed. A read that returns fewer rows than asked for ends the range there (the result shrank meanwhile).
    /// Also for changing marked cells (WP-59, <see cref="GridEditing"/>), there with the rows as loaded.
    /// </summary>
    /// <remarks>
    /// A gap is read in a new query, by position: rows committed or deleted since the loaded ones were read shift it, and a
    /// value would go to rows behind the range while marked ones stay as they were (review 3.75.0 write path, A7). So each
    /// read takes the row before the gap and a loaded row after it along; both must be the rows the range has there, or
    /// the range is refused (<paramref name="refused"/>, null). The reads join each other, so one loaded row in or next to
    /// the range checks them all; a range with none – marked, then scrolled far away until its blocks were dropped – would
    /// go unchecked and is refused (code review R11 #4), unless it is every row (<paramref name="all"/>).
    /// </remarks>
    /// <param name="rowAt">A loaded row by grid index; null if its block is not loaded.</param>
    /// <param name="read">Reads rows from a grid index on (start, count); null if the read failed or was cancelled.</param>
    /// <param name="refused">
    /// Called with the notice when a gap no longer lines up with the rows around it or nothing loaded can check it (then null).
    /// </param>
    /// <param name="all">The range is every row of the result (whole columns): there is nothing it could shift onto.</param>
    /// <param name="progress">Rows read so far (not those already loaded).</param>
    /// <param name="isCurrent">
    /// <see cref="MarkedCells.IsCurrent"/>, asked after every wait: a filter applied while the rows were read refuses the range –
    /// the rows around a gap often matched all the same, and the copy held rows of both filters.
    /// </param>
    internal static async Task<IReadOnlyList<RowData>?> RowsAsync(
        Func<int, RowData?> rowAt, Func<int, int, CancellationToken, Task<IReadOnlyList<RowData>?>> read, int from, int to,
        Action<string> refused, CancellationToken cancellationToken, IProgress<long>? progress = null, bool all = false,
        Func<bool>? isCurrent = null)
    {
        if (isCurrent?.Invoke() == false)
        {
            refused(GridText.Marks_Shifted); // it changed while this waited for another read
            return null;
        }

        if (!all && Missing(rowAt, from, to) == to - from + 1 && (from == 0 || rowAt(from - 1) is null) && rowAt(to + 1) is null)
        {
            refused(GridText.Marks_NotLoaded);
            return null;
        }

        long readSoFar = 0;
        var rows = new List<RowData>(to - from + 1);
        for (var i = from; i <= to;)
        {
            if (rowAt(i) is { } row)
            {
                rows.Add(row);
                i++;
                continue;
            }

            var count = 1;
            while (i + count <= to && count < ReadSize && rowAt(i + count) is null)
            {
                count++;
            }

            // The row before: the last one of the range so far, else the loaded one in front of it.
            var before = rows.Count > 0 ? rows[^1] : i > 0 ? rowAt(i - 1) : null;
            var after = rowAt(i + count);
            var start = before is null ? i : i - 1;
            if (await read(start, count + (before is null ? 0 : 1) + (after is null ? 0 : 1), cancellationToken) is not { } found)
            {
                return null;
            }

            if (isCurrent?.Invoke() == false)
            {
                refused(GridText.Marks_Shifted);
                return null;
            }

            var block = found.ToList();
            if (before is not null)
            {
                if (block.Count == 0 || !block[0].IsSameRow(before))
                {
                    refused(GridText.Marks_Shifted);
                    return null;
                }

                block.RemoveAt(0);
            }

            if (after is not null)
            {
                if (block.Count <= count || !block[count].IsSameRow(after))
                {
                    refused(GridText.Marks_Shifted);
                    return null;
                }

                block.RemoveRange(count, block.Count - count);
            }

            rows.AddRange(block);
            readSoFar += block.Count;
            progress?.Report(readSoFar);
            if (block.Count < count)
            {
                break;
            }

            i += count;
        }

        return rows;
    }

    /// <summary>Rows of the range whose block is not loaded.</summary>
    private static int Missing(Func<int, RowData?> rowAt, int from, int to) =>
        Enumerable.Range(from, to - from + 1).Count(i => rowAt(i) is null);

    /// <summary>Whole columns: all their rows read again in the background, copied through the host when the read is done.</summary>
    private static async Task CopyColumnsAsync(
        ShellState shell, IClipboardService clipboard, ILogger logger, ActiveConnection? connection, MarkedCells grid, GridMarks marks,
        IReadOnlyList<int> columns, MarksCopy kind)
    {
        if (grid.AllOf is not { } allOf)
        {
            return;
        }

        if (columns.Any(c => !ColumnValues.CanCopy(grid.ColumnOf(c).Column)))
        {
            shell.Notify(GridText.GridMenu_CopyColumnUnavailable); // a table's read selects only values (BuildColumnValues)
            return;
        }

        var all = allOf(columns);
        // Known before reading (decision of the user, 2026-11-12). Not for an IN list: it takes each value once, and many rows may
        // hold few of them.
        if (kind != MarksCopy.InList && all.Total is { } total && !CellValues.Fits(total, columns.Count))
        {
            shell.Notify(grid.Export is { } export
                ? TextFormat.Format(GridText.Marks_ColumnsTooMany, export.Name, ColumnValues.MaxValues)
                : TextFormat.Format(GridText.Marks_TooMany, ColumnValues.MaxValues), links: grid.Export?.Links(), on: NoticeSource.Of(connection));
            return;
        }

        var extra = ColumnValueCopies.PendingLeftOut(grid.PendingIn(columns));
        var presented = columns.Select((c, i) => grid.ColumnOf(c) with { Source = all.ValueIndexes[i] }).ToList();
        if (kind == MarksCopy.InList)
        {
            await ColumnValueCopies.CopyAllAsync(shell, clipboard, logger, connection, presented[0], presented[0].Column.Name, ColumnValuesFormat.InList, all, extra);
            return;
        }

        var cells = new CellValues(presented, kind == MarksCopy.Table);
        var read = all.Read(false);
        var label = marks.Text;
        var result = await shell.ReadAllRowsAsync(logger, connection,
            TextFormat.Format(ShellText.Status_CopyValuesLabel, label), all.Total, TextFormat.Format(ShellText.Status_CopyValuesTitle, label), all.WorkspaceId,
            read, row => cells.AddRow(row.Values), all.ResetSession);
        if (result.Succeeded)
        {
            await FinishAsync(shell, clipboard.SetTextAsync, clipboard, cells, marks, kind, extra, NoticeSource.Of(connection));
        }
        else if (result.Cancelled)
        {
            shell.Notify(TextFormat.Format(GridText.Marks_Cancelled, label), on: NoticeSource.Of(connection));
        }
        else
        {
            shell.ShowFailure(result, inBackground: true);
        }
    }

    /// <param name="copy">Writes text: from the page, or through the host after a read in the background.</param>
    /// <param name="clipboard">Writes a table with HTML beside the text – only the host can (WP-107).</param>
    private static async Task FinishAsync(
        ShellState shell, Func<string, Task<bool>> copy, IClipboardService clipboard, CellValues cells, GridMarks marks, MarksCopy kind,
        IReadOnlyList<string> extra, NoticeSource? on)
    {
        if (cells.TooMany)
        {
            shell.Notify(cells.TooLong
                ? TextFormat.Format(GridText.ColumnValues_TooLong, ColumnValues.MaxCharacters)
                : TextFormat.Format(GridText.Marks_TooMany, ColumnValues.MaxValues), extra, on: on);
            return;
        }

        var text = cells.Finish();
        List<string> warnings = [.. text.Warnings, .. extra];
        if (text.Rows == 0)
        {
            shell.Notify(TextFormat.Format(GridText.Marks_None, marks.Text), warnings, on: on);
        }
        else if (!await CopyAsync(copy, clipboard, text, kind, warnings))
        {
            shell.Notify(CommonText.ClipboardUnavailable, level: NoticeLevel.Warning, on: on);
        }
        else if (marks.Whole)
        {
            shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
            var copied = kind switch
            {
                MarksCopy.Table => GridText.Marks_ColumnsCopiedAsTable,
                MarksCopy.Markdown => GridText.Marks_ColumnsCopiedAsMarkdown,
                _ => GridText.Marks_ColumnsCopied,
            };
            shell.Notify(TextFormat.Format(copied, marks.Text, ExportActions.RowsText(text.Rows)), warnings, on: on);
        }
        else
        {
            shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
            var copied = kind switch
            {
                MarksCopy.Table => GridText.Marks_CopiedAsTable,
                MarksCopy.Markdown => GridText.Marks_CopiedAsMarkdown,
                _ => GridText.Marks_Copied,
            };
            shell.Notify(TextFormat.Format(copied, marks.Text), warnings, on: on);
        }
    }

    /// <summary>
    /// The text of the kind: Markdown as text; a table with HTML beside it through the host up to
    /// <see cref="CopiedTable.MaxHtmlCells"/> cells, beyond only the text, said in <paramref name="warnings"/> (WP-107) as are NUL characters left out (<see cref="ClipboardText"/>).
    /// </summary>
    private static Task<bool> CopyAsync(
        Func<string, Task<bool>> copy, IClipboardService clipboard, CellValuesText text, MarksCopy kind, List<string> warnings)
    {
        if (kind == MarksCopy.Markdown)
        {
            return copy(ClipboardText.Of(text.Table.Markdown(), warnings));
        }

        if (kind != MarksCopy.Table)
        {
            return copy(ClipboardText.Of(text.Text, warnings));
        }

        return ExportActions.PutTableAsync(copy, clipboard, text.Text, text.Table.Rows.Count, text.Table.Headers.Count, () => text.Table, warnings);
    }
}
