using FerretSharp.Core.Data;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FerretSharp.UI.Components;

/// <summary>
/// What the table grid (<c>FerretGrid</c>) and the grid of a query result (<c>SqlResultGrid</c>) share (review 3.76.0
/// structure, A15: 23 of 45 commits touched both, and the result grid lagged behind – 3.31 A20, 3.40 A29, R8, WP-73, WP-81,
/// B2): the JS side with its loads, the held blocks, focus and selection as grid.js reports them, copying marked cells, the
/// sort click, the loading panel, and <see cref="GetRows"/> as a template – its prolog here, the read each grid's own.
/// The <c>[JSInvokable]</c> here are found on the derived type (<c>GridContractTests</c> checks them per grid).
/// </summary>
public abstract class GridBase : FerretComponent
{
    [CascadingParameter]
    public ShellState Shell { get; set; } = null!;

    /// <summary>The JS side; the grid creates it in <c>OnInitialized</c> with a reference to itself.</summary>
    protected GridBridge Bridge { get; set; } = null!;

    /// <summary>The raw rows of the blocks grid.js holds.</summary>
    protected RowBlocks Blocks { get; } = new();

    /// <summary>Cancels reads of a marked range's rows when the grid goes away (review of R8); cancelled in the dispose, never disposed.</summary>
    protected CancellationTokenSource Closing { get; } = new();

    /// <summary>For the prolog of <see cref="GetRows"/>.</summary>
    protected abstract ILogger Log { get; }

    /// <summary>The cell with the focus (click, arrow keys, the form's ▲ ▼); null before any.</summary>
    public GridCell? Focused { get; protected set; }

    /// <summary>The focused cell moved: the form follows its row (WP-21).</summary>
    public event Action? FocusChanged;

    /// <summary>Rows were loaded, redrawn or changed: what the form shows may have changed.</summary>
    public event Action? RowsChanged;

    public GridSelection Selection { get; private set; } = GridSelection.None;

    public event Action? SelectionChanged;

    protected void RaiseFocusChanged()
    {
        ReportFocus(moved: true);
        FocusChanged?.Invoke();
    }

    protected void RaiseRowsChanged()
    {
        ReportFocus(moved: false);
        RowsChanged?.Invoke();
    }

    /// <summary>The tab whose linked tabs (WP-113) follow this grid's focused row; null if none does.</summary>
    protected abstract RowFocus? FocusTarget { get; }

    /// <summary>The focused row as linked tabs follow it; null if there is none or its block is not loaded.</summary>
    protected abstract FocusedRow? FocusedRowNow();

    /// <summary>
    /// Tells the linked tabs (WP-113) the focused row: when the focus moved, and when the rows changed (reloaded, written,
    /// the result's sources arrived) – then only if this grid reported last, a second result of the tab does not take over.
    /// </summary>
    protected void ReportFocus(bool moved)
    {
        if (FocusTarget is { } target && Focused is not null)
        {
            target.Move(FocusedRowNow(), this, moved);
        }
    }

    /// <summary>In the dispose: the tab's focus no longer holds this grid with its rows (review WP-113).</summary>
    protected void ForgetFocus() => FocusTarget?.Forget(this);

    /// <summary>The cell grid.js reports as focused; <paramref name="rowIndex"/> is −1 for a new row of a table.</summary>
    protected virtual GridCell? FocusedCell(int rowIndex, string? newId, int? column) => new(rowIndex, newId, column);

    /// <summary>The focused cell moved (grid.js reports the last position after a short pause).</summary>
    [JSInvokable]
    public void OnFocused(int rowIndex, string? newId, string? colId) => Guard(() =>
    {
        Focused = FocusedCell(rowIndex, newId, colId is not null && colId.StartsWith('c') ? GridColumn.IndexOf(colId) : null);
        RaiseFocusChanged();
    });

    /// <summary>
    /// The selection or the marked cells changed (grid.js reports the last state after a short pause); the footer shows it.
    /// </summary>
    [JSInvokable]
    public void OnSelectionChanged(int count, bool toEnd, int markedRows, int markedColumns, bool wholeColumns) => Guard(() =>
    {
        Selection = new GridSelection(count, toEnd, markedRows, markedColumns, wholeColumns);
        SelectionChanged?.Invoke();
    });

    /// <summary>Copies marked cells or columns (Ctrl+C, the cell menu).</summary>
    protected abstract Task CopyMarksAsync(GridMarks marks, MarksCopy kind);

    /// <summary>Ctrl+C on marked cells or columns (WP-58); <paramref name="header"/> copies them as a table.</summary>
    [JSInvokable]
    public Task OnCopyCells(GridMarks marks, bool header) => GuardAsync(() => CopyMarksAsync(marks, header ? MarksCopy.Table : MarksCopy.Cells));

    /// <summary>
    /// Ctrl+C on text marked with the mouse in a cell of a number column: a number goes without the thousands separators
    /// the grid shows ("324.322" → "324322", <see cref="CellFormatter.WithoutGrouping"/>), anything else as marked.
    /// </summary>
    [JSInvokable]
    public Task OnCopyMarkedNumber(string text) => GuardAsync(() => Bridge.CopyTextAsync(Shell, CellFormatter.WithoutGrouping(text)));

    /// <summary>
    /// The order the grid shows, as AG Grid last reported it (a header click, a block it asked for): what "Ascending" and
    /// "Descending" in the column menus start from (<see cref="SortAction"/>).
    /// </summary>
    public IReadOnlyList<GridSort> Sorts { get; private set; } = [];

    /// <summary>
    /// Sorts in this order (a column menu): the grid takes it and reads from the first row – one query, as after a click on
    /// a header, and reported back like one (<see cref="OnSortChanged"/>).
    /// </summary>
    public Task SortAsync(IReadOnlyList<GridSort> sorts) => Bridge.SetSortsAsync([.. sorts]);

    /// <summary>A click on a header sorted the grid: the rows of the old order still loading are no longer wanted.</summary>
    [JSInvokable]
    public void OnSortChanged(GridSort[] sortModel) => Guard(() =>
    {
        Sorts = sortModel;
        Bridge.Loads.Supersede(keep: PageLoads.SortKey(sortModel));
        StateHasChanged();
    });

    /// <summary>Review 3.40.0, A29: a failure went back to grid.js – an empty grid, nothing in the log.</summary>
    [JSInvokable]
    public Task<GridPage> GetRows(int startRow, int endRow, GridSort[] sortModel) => GuardAsync(async () =>
    {
        if (startRow < 0)
        {
            Log.LogWarning("{Grid} asked for rows from {StartRow}: answered without a query", GetType().Name, startRow);
            return GridPage.BeforeFirstRow with { Moves = Blocks.Moves };
        }

        Sorts = sortModel;
        return await GetRowsCoreAsync(startRow, endRow, sortModel) with { Moves = Blocks.Moves };
    }, GridPage.Failure);

    /// <summary>The rows from <paramref name="startRow"/> (≥ 0) in the order of <paramref name="sortModel"/>; a failure the footer explains.</summary>
    protected abstract Task<GridPage> GetRowsCoreAsync(int startRow, int endRow, GridSort[] sortModel);

    /// <summary>A block still loading after <see cref="PageLoads.ShowAfter"/> gets the panel with clock and "Cancel".</summary>
    protected async Task ShowLoadAsync(PageLoad load)
    {
        if (await Bridge.Loads.WaitToShowAsync(load))
        {
            StateHasChanged();
            await LoadShownAsync();
        }
    }

    /// <summary>The loading panel shows now (the table's footer says "loading").</summary>
    protected virtual Task LoadShownAsync() => Task.CompletedTask;
}
