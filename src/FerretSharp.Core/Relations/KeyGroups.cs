using FerretSharp.Core.Data;

namespace FerretSharp.Core.Relations;

/// <summary>
/// Rows grouped by a key they share – the values a relationship or a unique key compares – with the keys to read in the order
/// they first came, and the rows a key read back belongs to: matched as <see cref="RowTraversal.KeyText"/>, CHAR values without
/// their padding where a column is fixed (review 3.54.0, B4: the traversal and the copy's check for existing rows each had a
/// copy).
/// </summary>
/// <param name="trim">
/// By position in the key: a column on either side is CHAR, its values are bound and compared without trailing blanks – only its: a
/// VARCHAR2 value beside it keeps its own (deep review 3.84.0 relations, A21).
/// </param>
internal sealed class KeyGroups(Func<int, bool> trim)
{
    public KeyGroups(bool trim) : this(_ => trim)
    {
    }

    private readonly Dictionary<string, List<RowData>> _rows = new(StringComparer.Ordinal);
    private readonly List<IReadOnlyList<object>> _keys = [];

    /// <summary>The keys to read, each once, as bound.</summary>
    public IReadOnlyList<IReadOnlyList<object>> Keys => _keys;

    /// <summary>The value at a position of the key as bound and compared.</summary>
    /// <remarks>Blanks alone stay: without them the value would be NULL to Oracle and match nothing.</remarks>
    private object Bound(object value, int position) => trim(position) ? WithoutPadding(value) : value;

    /// <summary>A CHAR value without its padding.</summary>
    public static object WithoutPadding(object value) => value is string text && text.TrimEnd(' ') is { Length: > 0 } trimmed ? trimmed : value;

    /// <summary>Adds <paramref name="row"/> under its key (no NULL in it).</summary>
    public void Add(IEnumerable<object> key, RowData row)
    {
        object[] bound = [.. key.Select(Bound)];
        var text = RowTraversal.KeyText(bound, trim);
        if (!_rows.TryGetValue(text, out var list))
        {
            _rows[text] = list = [];
            _keys.Add(bound);
        }

        list.Add(row);
    }

    /// <summary>Rows that share their key with another one added.</summary>
    public int Shared => _rows.Values.Where(r => r.Count > 1).Sum(r => r.Count);

    /// <summary>The rows added under the key <paramref name="key"/> (a key as given to <see cref="Keys"/> or read back); none if unknown.</summary>
    public IReadOnlyList<RowData> RowsOf(IEnumerable<object?> key) =>
        _rows.GetValueOrDefault(RowTraversal.KeyText([.. key.Select((v, i) => Bound(v!, i))], trim)) ?? [];
}
