using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>
/// Which rows stood where when a menu or dialog over the grid opened. Its commands name rows by their position, and the tab may
/// read others meanwhile – a script of the workspace ends, a linked tab in a window of its own follows another row: "Set value"
/// and "Delete rows" hit rows nobody had chosen (deep review 3.83.0 read path, A3). Asked before each command.
/// </summary>
public sealed class HeldPlaces
{
    private readonly IReadOnlyDictionary<int, RowKey> _keys;

    private HeldPlaces(IReadOnlyDictionary<int, RowKey> keys) => _keys = keys;

    /// <summary>The loaded rows among <paramref name="indexes"/>.</summary>
    /// <param name="rowAt">A loaded row by its grid index; null if its block is not loaded.</param>
    public static HeldPlaces Of(IEnumerable<int> indexes, Func<int, RowData?> rowAt)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        ArgumentNullException.ThrowIfNull(rowAt);
        return new(indexes.Distinct().Select(i => (Index: i, Row: rowAt(i))).Where(p => p.Row is not null).ToDictionary(p => p.Index, p => p.Row!.Key));
    }

    /// <summary>Every one of them still stands there (read again or not).</summary>
    public bool Hold(Func<int, RowData?> rowAt)
    {
        ArgumentNullException.ThrowIfNull(rowAt);
        return _keys.All(place => rowAt(place.Key) is { } row && row.Key.Equals(place.Value));
    }
}
