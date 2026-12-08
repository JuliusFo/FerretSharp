using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>
/// Which held rows a grid draws again, as updates for grid.js (review 3.76.0 structure, A15: four variants in the two grids).
/// <paramref name="draw"/> turns a held row into what grid.js shows (<c>GridRows.Build</c>, <c>SqlResultPresentation.Row</c>).
/// </summary>
public static class GridRedraw
{
    /// <summary>Rows sent to grid.js per call when every held row is drawn again (up to 40 blocks of 500).</summary>
    public const int Batch = 1000;

    /// <summary>The held rows <paramref name="which"/> selects (names arrived for their values, an audit row's versions).</summary>
    public static List<GridRowUpdate> Where(RowBlocks blocks, Func<RowData, bool> which, Func<RowData, Dictionary<string, object?>> draw) =>
        [.. blocks.All().Where(r => which(r.Row)).Select(r => new GridRowUpdate(r.Index, draw(r.Row)))];

    /// <summary>Every held row, in batches of <see cref="Batch"/> (the links changed: names come or go).</summary>
    public static IEnumerable<List<GridRowUpdate>> All(RowBlocks blocks, Func<RowData, Dictionary<string, object?>> draw) =>
        blocks.All().Chunk(Batch).Select(batch => batch.Select(r => new GridRowUpdate(r.Index, draw(r.Row))).ToList());

    /// <summary>
    /// The held rows of changes made outside the grid's own edits (edit history, change overview), each once; a new row not
    /// inserted yet is not held – the grid sets its new rows anew.
    /// </summary>
    public static List<GridRowUpdate> OfChanges(RowBlocks blocks, IEnumerable<RowChange> changes, Func<RowData, Dictionary<string, object?>> draw) =>
    [
        .. changes
            .Where(c => c is not { IsNew: true, IsInserted: false })
            .Select(c => blocks.IndexOf(c.Key))
            .OfType<int>()
            .Distinct()
            .Select(i => (Index: i, Row: blocks.At(i)))
            .Where(r => r.Row is not null)
            .Select(r => new GridRowUpdate(r.Index, draw(r.Row!))),
    ];
}
