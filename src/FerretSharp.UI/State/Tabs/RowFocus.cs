using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// The row with the focus in a tab's grid, for the tabs linked to it (WP-113): the grid reports it when the focus moves and
/// when its rows change (a reload, a write, the result's sources arriving late). A tab's grids stay mounted while it is hidden,
/// so a linked tab learns of every move, also while the source is not shown. Used from the UI thread only.
/// </summary>
public sealed class RowFocus
{
    /// <summary>The focused row as last reported; null before any, or while the grid holds none (reloading).</summary>
    public FocusedRow? Row { get; private set; }

    /// <summary>The grid reported a row (also the same one again: its values may have changed).</summary>
    public event Action? Moved;

    /// <summary>The tab left its workspace (closed, replaced by a preview jump): its linked tabs let go.</summary>
    public event Action? Ended;

    /// <summary>The grid that reported last: rows changing in another grid of the tab (a kept result) move nothing.</summary>
    private object? _reporter;

    /// <param name="row">
    /// The row; null while the grid holds none (a reload, a result whose row sources are still traced) – the last one stays
    /// what linked tabs show. The focus moving there makes the grid the reporter all the same: its rows coming later count.
    /// </param>
    /// <param name="reporter">The grid that reports.</param>
    /// <param name="moved">The focus moved there; false: the grid's rows changed, which counts only from the grid that reported last.</param>
    public void Move(FocusedRow? row, object reporter, bool moved)
    {
        ArgumentNullException.ThrowIfNull(reporter);
        if (!moved && _reporter is not null && !ReferenceEquals(reporter, _reporter))
        {
            return;
        }

        _reporter = reporter;
        if (row is null)
        {
            return;
        }

        Row = row;
        Moved?.Invoke();
    }

    /// <summary>
    /// The grid is gone (result removed, run again or kept, view rebuilt): not kept alive with its rows. Only a focus move
    /// makes the next reporter – rows changing in an older result of the tab move nothing (second review of WP-113).
    /// </summary>
    public void Forget(object reporter)
    {
        if (ReferenceEquals(reporter, _reporter))
        {
            _reporter = Gone;
        }
    }

    /// <summary>Stands for a reporter that is gone: <see cref="Move"/> with moved false matches no grid.</summary>
    private static readonly object Gone = new();

    public void End()
    {
        Row = null;
        _reporter = null;
        Ended?.Invoke();
        Moved = null;
        Ended = null;
    }
}

/// <summary>A focused row as a source of linked tabs reports it (<see cref="RowFocus"/>).</summary>
public abstract record FocusedRow;

/// <summary>A row of a table grid, with its changes: a new row and a pending key are not followed (ui-grid.md).</summary>
public sealed record FocusedTableRow(TableDetails Table, FormRow Row) : FocusedRow;

/// <summary>A row of a query result and the result's row sources (WP-48): the link takes its values from one of them.</summary>
public sealed record FocusedResultRow(SqlResultSources Sources, RowData Row) : FocusedRow;
