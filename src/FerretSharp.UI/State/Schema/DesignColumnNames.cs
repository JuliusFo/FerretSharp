using System.Collections;

namespace FerretSharp.UI.State;

/// <summary>
/// The columns a new constraint names. A column of the designed table is held as its row, not by name, so the constraint
/// follows while the row's name is typed – also while the field is empty or shows another column's name for a moment, and
/// when two columns swap names. A column of another table is only its name.
/// </summary>
public sealed class DesignColumnNames : IReadOnlyList<string>
{
    private readonly List<(DesignColumn? Row, string Name)> _entries = [];

    public int Count => _entries.Count;

    public string this[int index] => _entries[index].Row?.DictionaryName ?? _entries[index].Name;

    /// <param name="row">The designed table's row of that name; null for another table's column, or a name no row has.</param>
    public void Add(string name, DesignColumn? row = null) => _entries.Add((row, name));

    /// <summary>Another column at <paramref name="index"/>.</summary>
    public void Replace(int index, string name, DesignColumn? row = null) => _entries[index] = (row, name);

    public void RemoveAt(int index) => _entries.RemoveAt(index);

    public void Clear() => _entries.Clear();

    /// <summary>One of the columns is <paramref name="row"/>.</summary>
    public bool Holds(DesignColumn row) => _entries.Any(e => e.Row == row);

    /// <summary>The rows of a draft laid over the table anew take the place of the old ones; the names stay as they are.</summary>
    /// <param name="next">The new row of an old one (null for a plain name), by the name it has now.</param>
    public void Move(Func<DesignColumn?, string, DesignColumn?> next)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            _entries[i] = (next(_entries[i].Row, this[i]), this[i]);
        }
    }

    public IEnumerator<string> GetEnumerator() => Enumerable.Range(0, Count).Select(i => this[i]).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
