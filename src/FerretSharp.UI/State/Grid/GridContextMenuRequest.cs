using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>Right-click on a grid cell.</summary>
/// <param name="Row">Raw values of the clicked row (not the display text).</param>
/// <param name="Column">Index into <c>TableDetails.Columns</c>.</param>
/// <param name="CellText">Display text of the cell; null for SQL NULL.</param>
/// <param name="Selected">Raw values of all selected rows in grid order (export).</param>
/// <param name="MissingRows">Selected rows whose block is no longer cached; they cannot be exported.</param>
/// <param name="X">Mouse position in CSS pixels, relative to the viewport.</param>
/// <param name="SelectedIndexes">Grid row indexes of the selected rows (delete/revert from the menu).</param>
/// <param name="Marks">
/// The right-click landed in marked cells or columns (WP-58): their own group; the row's entries then take the clicked row.
/// </param>
public sealed record GridContextMenuRequest(
    RowData Row, int Column, string? CellText, IReadOnlyList<RowData> Selected, int MissingRows,
    double X, double Y, double ViewportWidth, double ViewportHeight, IReadOnlyList<int>? SelectedIndexes = null, int RowIndex = -1,
    MarksMenu? Marks = null)
{
    /// <summary>The rows the menu was opened for, at their positions: its commands take those (A3).</summary>
    public HeldPlaces? Places { get; init; }

    /// <summary>
    /// FK jumps start from all selected rows (a right-click into a selection keeps it), else from the clicked row; rows no
    /// longer loaded are left out and mentioned below the jumps.
    /// </summary>
    public IReadOnlyList<RowData> JumpRows => Selected.Count > 0 ? Selected : [Row];

    /// <summary>
    /// The jumps start from one row (also counting those no longer loaded). Only then "Open linked" (WP-113): a linked tab
    /// follows the one focused row, so jumps from a selection would show its rows only until the first follow (review WP-113).
    /// </summary>
    public bool OneJumpRow => Selected.Count + MissingRows <= 1;

    /// <summary>" · 3 rows" after the jump headings if several rows are selected; nothing for one row.</summary>
    public string JumpRowsText => OneJumpRow ? "" : $" · {ExportActions.RowsText(JumpRows.Count)}";
}

/// <summary>The marked cells or columns a right-click landed in (WP-58): what the menu offers for them.</summary>
/// <param name="Copy">Copies them; the menu closes first.</param>
/// <param name="InListUnavailable">Why there is no IN list (several columns, a LOB); null if there is one.</param>
/// <param name="AllRowsTooltip">Whole columns: what reading all their rows means (second line of the tooltips).</param>
/// <param name="FilterRows">
/// Cells of one column in a table tab (WP-106): reads their values – rows not loaded first – and gives the filter rows for
/// them, null if refused or cancelled (said in a notice). Null where "In the marked values" is not offered.
/// </param>
public sealed record MarksMenu(
    GridMarks Marks, Func<MarksCopy, Task> Copy, string? InListUnavailable, string? AllRowsTooltip, Func<Task<IReadOnlyList<FilterRow>?>>? FilterRows = null);
