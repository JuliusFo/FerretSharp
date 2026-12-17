using FerretSharp.Core.Forms;

namespace FerretSharp.UI.State;

/// <summary>A grid whose rows the form shows and the comparison reads (<c>FerretGrid</c>, <c>SqlResultGrid</c>).</summary>
public interface IFocusGrid
{
    /// <summary>The cell with the focus; null before any.</summary>
    GridCell? Focused { get; }

    /// <inheritdoc cref="IFormGrid.RowAt"/>
    FormRow? RowAt(int rowIndex);

    /// <summary>Moves the grid's focus to a row; <paramref name="select"/> also selects it.</summary>
    Task FocusRowAsync(GridCell cell, bool keepFocus, bool select = false);
}

/// <summary>Where the form of a grid opens and closes: the tab of a table (<c>TabView</c>) or a query result (<c>SqlResultGrid</c>).</summary>
public interface IFormHost
{
    /// <summary>The grid has a form at all (a query result of a tab that offers none has not).</summary>
    bool HasForm { get; }

    /// <summary>The grid's form is in the dock now.</summary>
    bool FormShown { get; }

    /// <summary>Opens or closes the form in the dock, and renders what shows it.</summary>
    Task SetFormOpenAsync(bool open);

    /// <summary>The grid; null while it is not created.</summary>
    IFocusGrid? Grid { get; }
}

/// <summary>
/// The form's actions of a grid – Alt+Enter, "Open form" in the cell menu, the comparison of selected rows and the form's ✕ –
/// in one place for the table and the query result (review 3.76.0 structure, A15: each grid had its copy, and they drifted,
/// B16). Opening on a row focuses it; whether it also selects it stays each grid's own (<paramref name="selectsRow"/>: the
/// query result does, the table does not – decision of the user, question 7).
/// </summary>
public sealed class GridFormActions(ShellState shell, IFormHost host, bool selectsRow)
{
    /// <summary>The selected rows side by side, while the comparison is open.</summary>
    public RowCompareRequest? Compared { get; private set; }

    /// <summary>Alt+Enter in the grid: several selected rows are compared, otherwise the form opens or closes.</summary>
    public Task KeyAsync(IReadOnlyList<int> selected)
    {
        if (selected.Count > 1)
        {
            Compare(selected);
            return Task.CompletedTask;
        }

        return !host.HasForm ? Task.CompletedTask
            : host.FormShown ? CloseAsync()
            : host.SetFormOpenAsync(true);
    }

    /// <summary>The selected rows side by side; rows no longer loaded are counted, not compared (a note says so).</summary>
    public void Compare(IReadOnlyList<int> selected)
    {
        if (host.Grid is not { } grid)
        {
            return;
        }

        var (request, refusal) = RowCompareRequest.Of(selected, grid.RowAt);
        if (refusal is not null)
        {
            shell.Notify(refusal);
        }

        Compared = request;
    }

    /// <summary>
    /// The comparison's ✕ or Escape: closed, the keyboard back in the grid where it was – the dialog had the focus, and it
    /// fell to the page (E2E R12). The selection of the compared rows stays.
    /// </summary>
    public async Task CloseComparisonAsync()
    {
        if (Compared is not { } compared)
        {
            return;
        }

        Compared = null;
        if (host.Grid is { } grid)
        {
            await grid.FocusRowAsync(grid.Focused ?? new GridCell(compared.Rows[0].Index, null, null), keepFocus: false);
        }
    }

    /// <summary>A compared row's heading: the comparison closes, the form shows that row.</summary>
    public Task ShowComparedAsync(int rowIndex)
    {
        Compared = null;
        return OpenAsync(rowIndex, null);
    }

    /// <summary>The cell menu or a compared row's heading: the form on that row.</summary>
    public async Task OpenAsync(int rowIndex, int? column)
    {
        if (!host.HasForm)
        {
            return;
        }

        if (!host.FormShown)
        {
            await host.SetFormOpenAsync(true);
        }

        if (host.Grid is { } grid)
        {
            await grid.FocusRowAsync(new GridCell(rowIndex, null, column), keepFocus: false, select: selectsRow);
        }
    }

    /// <summary>The form's ✕ (or Alt+Enter in it): closed, the keyboard back in the grid on the row it showed.</summary>
    public async Task CloseAsync()
    {
        if (!host.HasForm)
        {
            return;
        }

        await host.SetFormOpenAsync(false);
        if (host.Grid is { } grid)
        {
            await grid.FocusRowAsync(grid.Focused ?? new GridCell(0, null, null), keepFocus: false);
        }
    }
}
