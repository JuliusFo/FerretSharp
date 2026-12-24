using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Relations;

/// <summary>
/// The whole LOB values of the rows a copy writes (deep review 3.83.0 copy-export-restore, A17): the traversal reads preview and length,
/// so their size is known before they come over the line – read at once, the documents of one customer were gigabytes in memory.
/// </summary>
public static class GraphLobs
{
    /// <summary>LOBs of one copy at most, in characters and bytes (decision of the user, 2026-12-24, ADR 0032); one alone at most <see cref="LobLimits.MaxLoadLength"/>.</summary>
    public const long MaxLength = 200L * 1024 * 1024;

    /// <summary>Rows per statement: each brings its LOBs with it.</summary>
    private const int Rows = 50;

    /// <exception cref="RefusedException">Too much, or a row is gone since it was found.</exception>
    public static async Task LoadAsync(IDataAccess data, RowGraph graph, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(graph);
        var length = 0L;
        foreach (var table in graph.Tables)
        {
            foreach (var lob in table.Rows.SelectMany(r => r.Values).OfType<LobValue>())
            {
                length += lob.Length;
                if (lob.Length > LobLimits.MaxLoadLength || length > MaxLength)
                {
                    throw new RefusedException(TextFormat.Format(RelationText.CopyLobsTooLarge, table.Table.Name, LobContent.Size(MaxLength), LobContent.Size(LobLimits.MaxLoadLength)));
                }
            }
        }

        foreach (var table in graph.Tables)
        {
            var details = table.Details;
            foreach (var rows in table.Rows.Where(r => r.Values.Any(v => v is LobValue)).Chunk(Rows).ToList())
            {
                var byRowId = rows[0].Key is RowKey.RowId;
                IReadOnlyList<int>? keyColumns = byRowId ? null : [.. details.PrimaryKey.Select(details.IndexOf)];
                IReadOnlyList<IReadOnlyList<object>> keys = [.. rows.Select(r => r.Key switch
                {
                    RowKey.PrimaryKey key => (IReadOnlyList<object>)[.. key.Values.Select(v => v!)],
                    RowKey.RowId rowId => [rowId.Value],
                    _ => throw new InvalidOperationException("Rows of a copy have a key."),
                })];
                var whole = (await data.ReadByKeysAsync(details, keyColumns, keys, wholeLobs: true, maxRows: null, cancellationToken)).ToDictionary(r => r.Key);
                foreach (var row in rows)
                {
                    if (!whole.TryGetValue(row.Key, out var read))
                    {
                        throw new RefusedException(TextFormat.Format(RelationText.CopySourceChanged, table.Table.Name));
                    }

                    // Only the LOBs: the other values are the ones the relationships were followed by.
                    table.Replace(row with { Values = [.. row.Values.Select((v, i) => v is LobValue ? read.Values[i] : v)] });
                }
            }
        }
    }
}
