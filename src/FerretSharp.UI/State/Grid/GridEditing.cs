using System.Globalization;
using System.Text.Json.Serialization;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>What <see cref="GridEditing"/> needs of the table grid (<c>FerretGrid</c> implements it).</summary>
public interface IEditableGrid
{
    /// <summary>The tab's changes; null while the table cannot be edited.</summary>
    ChangeTracker? Changes { get; }

    /// <summary>
    /// The workspace writes or commits: an edit now could be marked written without being sent, or be cleared by the
    /// commit (review 3.31.0, A3). Edits are refused meanwhile.
    /// </summary>
    bool WriteRunning { get; }

    /// <summary>
    /// A loaded row by its grid index; null if its block is not (or no longer) loaded, or its key was written since: it is read again then.
    /// </summary>
    RowData? RowAt(int rowIndex);

    /// <summary>
    /// <paramref name="row"/> is what the database holds for the workspace since <see cref="ChangeTracker.WrittenAt"/>: read from it just
    /// now, or its block came after that. Right after a write or its undo the grid still holds the rows of before.
    /// </summary>
    bool IsCurrent(int rowIndex, RowData row);

    /// <summary>Grid index of a loaded row by its key; null if it is not (or no longer) loaded.</summary>
    int? IndexOf(RowKey key);

    /// <summary>The grid row of a loaded or new row, with its pending and written values (<see cref="GridRows.Build"/>).</summary>
    Dictionary<string, object?> Draw(RowChange? change, IReadOnlyList<object?>? values);

    Task UpdateRowsAsync(List<GridRowUpdate> updates);

    /// <summary>Sets the new (not yet inserted) rows pinned at the top again.</summary>
    Task SetNewRowsAsync();

    /// <summary>A foreign key typed in: its display name, or "not found" (WP-31).</summary>
    void QueueDisplayNames(IReadOnlyList<object?> values);

    /// <summary>The tab's changes changed: status bar, tab header and form follow.</summary>
    void ChangesMade();

    /// <param name="masked">What the notice history keeps on Prod instead: the text names a typed value (WP-110).</param>
    void Notify(string text, string? masked = null);

    /// <summary>"Row no longer loaded – F5 loads it again."</summary>
    string RowNotLoaded { get; }

    /// <summary>The text Ctrl+C last copied from one cell (<see cref="ShellState.CopiedCell"/>): pasted again, it is one value.</summary>
    string? CopiedCell { get; }

    /// <summary>How many rows the query has, once all of them are loaded; null while more may follow (WP-59: whole columns).</summary>
    int? AllRows { get; }

    /// <summary>
    /// The rows of a range as the database has them, those not loaded read in the background with "Cancel" in the status bar
    /// (<c>CellCopies.RangeRowsAsync</c>) – over a silent VPN such a read held the workspace with no way out (deep review 3.83.0 read
    /// path, A9). Null if a read failed or was cancelled (said), or the rows are not the marked ones any more (<paramref name="refused"/>).
    /// </summary>
    Task<IReadOnlyList<RowData>?> RangeRowsAsync(int from, int to, Action<string> refused, bool all);
}

/// <summary>A command for many cells (WP-59): the loaded rows to redraw, or why nothing was set.</summary>
/// <param name="Error">Why nothing was set; empty if that was said already (a read failed); null if the command ran.</param>
public sealed record GridFill(GridRowUpdate[] Rows, string? Error)
{
    /// <summary>What the notice history keeps of <see cref="Error"/> on Prod: null unless it names the typed value (WP-110).</summary>
    [JsonIgnore]
    public string? Masked { get; private init; }

    public static GridFill Refused(string error) => new([], error);

    /// <summary>The value does not fit the column: the reason names it.</summary>
    public static GridFill RefusedValue(string error) => new([], error) { Masked = ShellText.Notices_ValueRefused };
}

/// <param name="Row">The new row.</param>
/// <param name="Column">The first column that can be typed into; null if none.</param>
/// <param name="PinnedIndex">The row's index among the new rows pinned at the top.</param>
public sealed record AddedRow(RowChange Row, int? Column, int PinnedIndex);

/// <summary>
/// Editing in the table grid (v2, WP-09): typed values, Del, the cell menu's delete and revert, a new row, a LOB's new
/// content – each kept as a pending change of the tab, refused while the workspace writes. R6b (review 3.40.0, B10): out
/// of <c>FerretGrid</c>, which passes JS calls on and draws.
/// </summary>
public sealed class GridEditing(IEditableGrid grid, TableDetails details)
{
    /// <summary>True (and says so) while the workspace writes: the caller changes nothing.</summary>
    public bool StoppedByWrite()
    {
        if (!grid.WriteRunning)
        {
            return false;
        }

        grid.Notify(DataText.WorkspaceWriting);
        return true;
    }

    /// <summary>A typed value for a cell of a loaded or new row: checked and kept as a pending change.</summary>
    public GridEdit Edit(int rowIndex, string? newId, int column, string text)
    {
        if (grid.Changes is not { } changes)
        {
            return new GridEdit(null, GridText.Grid_TableNotEditable);
        }

        if (grid.WriteRunning)
        {
            return new GridEdit(null, DataText.WorkspaceWriting);
        }

        EditResult result;
        if (GridRows.NewRow(changes, newId) is { } added)
        {
            result = changes.SetValue(added, column, text);
            grid.ChangesMade();
            if (result.IsValid)
            {
                grid.QueueDisplayNames(ValuesOf(added));
            }

            return new GridEdit(result.IsValid ? grid.Draw(added, null) : null, result.Error) { NamesValue = !result.IsValid };
        }

        if (newId is not null || grid.RowAt(rowIndex) is not { } row)
        {
            return new GridEdit(null, grid.RowNotLoaded);
        }

        result = changes.SetValue(row, column, text);
        grid.ChangesMade();
        if (result.IsValid)
        {
            grid.QueueDisplayNames(changes.Find(row.Key) is { } change ? ValuesOf(change) : row.Values);
        }

        return new GridEdit(result.IsValid ? Draw(changes, row) : null, result.Error) { NamesValue = !result.IsValid };
    }

    /// <summary>The LOB editor's result: the whole new value; <paramref name="loaded"/> is what it read from the database.</summary>
    /// <param name="row">The loaded row as the editor opened it, or null for <paramref name="newRow"/>.</param>
    /// <param name="since">Since when the grid shows the row under its key (<see cref="RowBlocks.CameAt"/>): only keys written since are followed.</param>
    /// <param name="readAt">When the editor read <paramref name="loaded"/>.</param>
    /// <returns>Why the value was not taken; null if it was.</returns>
    public async Task<string?> SetContentAsync(RowData? row, RowChange? newRow, int column, object? loaded, object? value, long since, long readAt)
    {
        if (grid.Changes is not { } changes)
        {
            return GridText.Grid_TableNotEditable;
        }

        if (grid.WriteRunning)
        {
            return DataText.WorkspaceWriting;
        }

        if (newRow is { } committed && !changes.Tracks(committed))
        {
            // Committed while the editor was open: it is a loaded row now (deep review 3.84.0 write path, A6: the text hung on nothing).
            if (!committed.IsThere || grid.IndexOf(committed.Key) is not { } place || grid.RowAt(place) is not { } stored)
            {
                return grid.RowNotLoaded;
            }

            if (committed.ValueOf(column) is LobValue)
            {
                return GridText.Lob_WrittenMeanwhile; // a trigger filled it: only its preview is known, no reference for a change
            }

            (row, newRow, loaded, since, readAt) = (stored, null, committed.ValueOf(column), ChangeTracker.Now, ChangeTracker.Now);
        }

        EditResult result;
        if (newRow is not null)
        {
            result = changes.SetContent(newRow, column, value);
            if (result.IsValid)
            {
                await grid.SetNewRowsAsync();
            }
        }
        else
        {
            // Its primary key may have been written while the editor was open: the row is found under the new one, as in the form. The row
            // as the grid holds it now, not as the editor opened it: after a commit its other columns showed the values of before.
            if (changes.KeySince(row!.Key, since) is not { } key)
            {
                return DataText.RowGone;
            }

            var target = grid.IndexOf(key) is { } at && grid.RowAt(at) is { } now ? now : row with { Key = key };
            if (!changes.TryFollowLob(key, column, readAt, ref loaded))
            {
                return GridText.Lob_WrittenMeanwhile; // by another window; the editor keeps the text
            }

            result = changes.SetContent(target, column, loaded, value);
            if (result.IsValid && grid.IndexOf(key) is { } index && grid.RowAt(index) is { } shown) // read again meanwhile: it may stand elsewhere (A3)
            {
                await grid.UpdateRowsAsync([new(index, Draw(changes, shown))]);
            }
        }

        grid.ChangesMade();
        return result.Error;
    }

    /// <summary>
    /// Del in the grid: the new row with the focus disappears, otherwise the selected loaded rows are marked for deletion.
    /// New rows are pinned and never selected, so the last clicked loaded row stays selected while a new row has the
    /// focus – it must not go with it.
    /// </summary>
    /// <param name="rowIndexes">The selected loaded rows.</param>
    /// <param name="focusedNewId">The new row with the focus, or null.</param>
    /// <returns>The loaded rows to redraw (grid.js draws them itself).</returns>
    public async Task<GridRowUpdate[]> DeleteKeyAsync(IReadOnlyList<int> rowIndexes, string? focusedNewId)
    {
        if (grid.Changes is not { } changes || StoppedByWrite())
        {
            return [];
        }

        if (focusedNewId is not null)
        {
            if (GridRows.NewRow(changes, focusedNewId) is { } added)
            {
                changes.Delete(added);
                await grid.SetNewRowsAsync();
                grid.ChangesMade();
            }

            return [];
        }

        var rows = Loaded(rowIndexes);
        if (rows.Count < rowIndexes.Count)
        {
            // Selected and scrolled far away from: marking the others only left the user believing all were (deep review 3.84.0 write path, A25).
            grid.Notify(TextFormat.Format(GridText.Grid_DeleteNotLoaded, (rowIndexes.Count - rows.Count).ToString("N0", CultureInfo.CurrentCulture)));
            return [];
        }

        changes.Delete([.. rows.Select(r => r.Row)]);
        grid.ChangesMade();
        return [.. rows.Select(r => new GridRowUpdate(r.Index, Draw(changes, r.Row)))];
    }

    /// <summary>Deletes or reverts loaded rows from the cell menu; redraws them.</summary>
    public async Task ChangeRowsAsync(IReadOnlyList<int> rowIndexes, bool delete)
    {
        if (grid.Changes is not { } changes || StoppedByWrite())
        {
            return;
        }

        var rows = Loaded(rowIndexes);
        if (delete)
        {
            changes.Delete([.. rows.Select(r => r.Row)]);
        }
        else
        {
            changes.Revert([.. rows.Select(r => r.Row.Key)]);
        }

        await grid.UpdateRowsAsync([.. rows.Select(r => new GridRowUpdate(r.Index, Draw(changes, r.Row)))]);
        grid.ChangesMade();
    }

    /// <summary>An empty new row at the top; null if the table cannot be edited now. The caller focuses or edits it.</summary>
    /// <param name="displayOrder">The columns in the order the grid shows them (pinned first).</param>
    public async Task<AddedRow?> AddRowAsync(IEnumerable<int> displayOrder)
    {
        if (grid.Changes is not { } changes || StoppedByWrite())
        {
            return null;
        }

        var added = changes.AddRow();
        await grid.SetNewRowsAsync();
        var first = displayOrder.FirstOrDefault(i => OracleTypeMapper.NotEditableReason(details, details.Columns[i]) is null, -1);
        grid.ChangesMade();
        return new AddedRow(added, first >= 0 ? first : null, changes.NewRows.Count - 1);
    }

    /// <summary>
    /// A command for marked cells or whole columns (WP-59): Ctrl+Enter in a cell editor, Del, Ctrl+D, the cell menu. A range's
    /// rows not loaded are read first; whole columns only once all rows of the query are loaded (a set-based UPDATE of rows
    /// never seen is not offered). What was set and left out goes to the status bar.
    /// </summary>
    public async Task<GridFill> FillAsync(GridMarks marks, CellFill fill)
    {
        if (marks.Whole && grid.AllRows is null)
        {
            return GridFill.Refused(GridText.Fill_ColumnsNotLoaded);
        }

        var (from, to) = marks.Whole ? (0, grid.AllRows!.Value - 1) : (marks.FromRow, marks.ToRow);
        if (Refusal(to - from + 1, fill) is { } refused)
        {
            return refused;
        }

        var changes = grid.Changes;
        var asked = ChangeTracker.Now;
        string? why = null;
        if (await grid.RangeRowsAsync(from, to, refused => why = refused, marks.Whole) is not { } rows)
        {
            return GridFill.Refused(why ?? ""); // else the read said why
        }

        // Reading rows over the VPN takes a moment: a write may have started meanwhile, or the tab dropped or replaced its
        // changes (commit or rollback on a locked connection, a new structure) – the rows read belong to none of them then.
        if (Refusal(rows.Count, fill) is { } late)
        {
            return late;
        }

        return ReferenceEquals(grid.Changes, changes)
            ? Fill([.. rows.Select((row, i) => (from + i, row))], marks.ColumnIndexes, fill, asked)
            : GridFill.Refused(grid.RowNotLoaded);
    }

    /// <summary>A value for one column of the selected rows (WP-59: Ctrl+Enter in a cell editor, "Set value…" of the cell menu).</summary>
    public GridFill FillRows(IReadOnlyList<int> rowIndexes, int column, CellFill fill)
    {
        if (Refusal(rowIndexes.Count, fill) is { } refused)
        {
            return refused;
        }

        var rows = Loaded(rowIndexes);
        return rows.Count < rowIndexes.Count ? GridFill.Refused(grid.RowNotLoaded) : Fill(rows, [column], fill);
    }

    /// <summary>
    /// Ctrl+V on a cell that is not being edited: one pasted value (<see cref="ClipboardCell"/>) for the marked cells, the
    /// focused column of the selected rows, or the focused cell – as Ctrl+Enter with the value typed in. Why nothing was
    /// set goes to the status bar.
    /// </summary>
    /// <param name="text">
    /// The clipboard's text; empty if the clipboard is empty, null if it holds something else (a picture, files).
    /// </param>
    /// <param name="selectedRows">The selected rows if the focused row is one of several, else empty.</param>
    /// <returns>The loaded rows to redraw (grid.js draws them itself); new rows are set again here.</returns>
    public async Task<GridRowUpdate[]> PasteAsync(int rowIndex, string? newId, int column, string? text, GridMarks? marks, IReadOnlyList<int> selectedRows)
    {
        // Ctrl+C on NULL leaves the clipboard empty: right after that copy it is NULL, otherwise there is nothing to paste.
        if (text is null || (text.Length == 0 && grid.CopiedCell is not ""))
        {
            grid.Notify(GridText.Fill_PasteNoText);
            return [];
        }

        if (ClipboardCell.ValueOf(text, grid.CopiedCell) is not { } value)
        {
            grid.Notify(GridText.Fill_PasteSeveral);
            return [];
        }

        if (marks is not null || selectedRows.Count > 1)
        {
            var fill = marks is not null ? await FillAsync(marks, CellFill.Value(value)) : FillRows(selectedRows, column, CellFill.Value(value));
            if (fill.Error is { Length: > 0 } error)
            {
                grid.Notify(error, fill.Masked);
            }

            return fill.Rows;
        }

        var edit = Edit(rowIndex, newId, column, value);
        if (edit.Error is not null)
        {
            grid.Notify(edit.Error, edit.NamesValue ? ShellText.Notices_ValueRefused : null);
        }

        if (edit.Row is not { } row)
        {
            return [];
        }

        if (newId is not null)
        {
            await grid.SetNewRowsAsync();
            return [];
        }

        return [new GridRowUpdate(rowIndex, row)];
    }

    /// <summary>Why a command for so many rows cannot run now; null if it can.</summary>
    private GridFill? Refusal(int rows, CellFill fill)
    {
        if (grid.Changes is null)
        {
            return GridFill.Refused(GridText.Grid_TableNotEditable);
        }

        if (grid.WriteRunning)
        {
            return GridFill.Refused(DataText.WorkspaceWriting);
        }

        // Before reading rows that are not loaded: the tracker would refuse them anyway.
        return ChangeTracker.FillRefusal(rows, fill) is { } refusal ? GridFill.Refused(refusal) : null;
    }

    /// <param name="asked">When the rows were asked for: a write that ended since makes none of them current. Null: they are the grid's.</param>
    private GridFill Fill(IReadOnlyList<(int Index, RowData Row)> rows, IReadOnlyList<int> columns, CellFill fill, long? asked = null)
    {
        var changes = grid.Changes!;
        if (asked is null || asked >= changes.WrittenAt)
        {
            // Rows of blocks not loaded were read just now: compared with a value of before F5, the same one counted as no change (R26).
            changes.SeeAgain(rows.Where(r => grid.IsCurrent(r.Index, r.Row)).Select(r => r.Row));
        }

        var result = changes.SetCells([.. rows.Select(r => r.Row)], columns, fill);
        if (result.Error is not null)
        {
            return GridFill.RefusedValue(result.Error); // Refusal said everything else before
        }

        grid.ChangesMade();
        var changed = result.Changed.ToHashSet();
        var updates = new List<GridRowUpdate>();
        foreach (var (index, row) in rows.Where(r => changed.Contains(r.Row.Key)))
        {
            grid.QueueDisplayNames(changes.Find(row.Key) is { } change ? ValuesOf(change) : row.Values);

            // Sorted or reloaded while rows were read: another row may stand at the index now – only the row itself is drawn.
            if (grid.RowAt(index) is { } shown && shown.Key.Equals(row.Key))
            {
                updates.Add(new GridRowUpdate(index, Draw(changes, row)));
            }
        }

        grid.Notify(FillNotice.Text(result), FillNotice.Text(result, reasons: false));
        return new GridFill([.. updates], null);
    }

    /// <summary>The loaded rows of grid indexes, in order; indexes whose block is gone are left out.</summary>
    private List<(int Index, RowData Row)> Loaded(IEnumerable<int> rowIndexes) =>
        [.. rowIndexes.Select(i => (Index: i, Row: grid.RowAt(i))).Where(r => r.Row is not null).Select(r => (r.Index, r.Row!))];

    private Dictionary<string, object?> Draw(ChangeTracker changes, RowData row) => grid.Draw(changes.Find(row.Key), row.Values);

    /// <summary>The values of a row with its pending ones (the display names look them up).</summary>
    private IReadOnlyList<object?> ValuesOf(RowChange change) => Enumerable.Range(0, details.Columns.Count).Select(change.ValueOf).ToList();
}
