using System.Globalization;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>Rows whose foreign key leads nowhere.</summary>
/// <param name="Rows">How many rows.</param>
/// <param name="Values">How many different keys they hold.</param>
/// <param name="Examples">The most frequent keys as text, at most <see cref="QualityReads.MaxExamples"/>.</param>
public sealed record Orphans(long Rows, long Values, IReadOnlyList<string> Examples);

/// <summary>Values of a column its C# enum (or converted bool) does not know.</summary>
/// <param name="Values">As the filter bar takes them, to show the rows; without those no filter can hold.</param>
/// <param name="Shown">As the grid shows them, in the same order as found.</param>
/// <param name="Incomplete">The column holds more different values than were read (<see cref="QualityReads.MaxEnumValues"/>).</param>
public sealed record UnknownValues(IReadOnlyList<string> Values, IReadOnlyList<string> Shown, bool Incomplete);

/// <summary>
/// The queries of the data quality check (WP-43, ADR 0077), each a plain query on the read path (<see cref="IDataAccess.ReadSqlAsync"/>): one scan
/// per relationship for the number and the examples together.
/// </summary>
public static class QualityReads
{
    public const int MaxExamples = 5;

    /// <summary>Different values read of an enum column: more than any enum has, and few enough for a column that is none.</summary>
    public const int MaxEnumValues = 1000;

    /// <summary>Tables asked for their highest key in one statement: one round trip instead of one per table over the VPN.</summary>
    public const int MaximaPerStatement = 50;

    public static async Task<Orphans> OrphansAsync(IDataAccess data, ForeignKeyInfo relation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(relation);
        var page = await data.ReadSqlAsync(QueryBuilder.BuildOrphans(relation, MaxExamples) with { LongScan = true }, 0, MaxExamples, cancellationToken);
        var width = relation.FromColumns.Count;
        return page.Rows.Count == 0
            ? new(0, 0, [])
            : new(Whole(page.Rows[0][width + 1]), Whole(page.Rows[0][width + 2]), [.. page.Rows.Select(row => Key(page, row, width))]);
    }

    /// <param name="column">The column with its type, as the model was matched against it.</param>
    public static async Task<UnknownValues> UnknownValuesAsync(
        IDataAccess data, TableRef table, ColumnInfo column, ValueTable values, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(values);
        var page = await data.ReadSqlAsync(QueryBuilder.BuildDistinct(table, column.Name) with { LongScan = true }, 0, MaxEnumValues, cancellationToken);
        var unknown = page.Rows.Select(row => row[0]).OfType<object>().Where(value => values.Present(value).Unknown).ToList();
        return new(
            [.. unknown.Select(value => FkNavigation.FilterValue(column, value)).OfType<string>()],
            [.. unknown.Select(value => CellFormatter.Format(column, value) ?? "")],
            !page.IsLastPage);
    }

    /// <summary>
    /// The sequences of a schema with the highest keys they have to be above, or only <paramref name="name"/>. A sequence that looks behind is
    /// read once more after its highest key: rows added between the two reads raise only the key, and one in order was called behind
    /// (review WP-43, 2).
    /// </summary>
    /// <param name="failed">Told of a table whose highest key could not be read (its finding names it): for the log.</param>
    public static async Task<IReadOnlyList<SequenceFinding>> SequencesAsync(
        ReadSession reads, string owner, string? name, Action<DatabaseException>? failed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var facts = await reads.ReadSchemaAsync((reader, ct) => reader.GetSequencesAsync(owner, ct), cancellationToken);
        var sequences = KeySequences.Of(owner, facts).Where(s => name is null || s.Sequence.Name == name).ToList();
        var findings = await reads.ReadAsync((data, ct) => HighestKeysAsync(data, owner, sequences, failed, ct), cancellationToken);
        if (!findings.Any(f => f.IsBehind))
        {
            return findings;
        }

        var now = (await reads.ReadSchemaAsync((reader, ct) => reader.GetSequenceNumbersAsync(owner, ct), cancellationToken)).ToDictionary(s => s.Name, StringComparer.Ordinal);
        return
        [
            .. findings.Where(f => now.ContainsKey(f.Sequence.Sequence.Name)) // dropped meanwhile
                .Select(f => f with { Sequence = f.Sequence with { Sequence = now[f.Sequence.Sequence.Name] } }),
        ];
    }

    /// <summary>The highest key of each sequence's columns. A statement that fails is asked again table by table, so one broken table hides no other.</summary>
    internal static async Task<IReadOnlyList<SequenceFinding>> HighestKeysAsync(
        IDataAccess data, string owner, IReadOnlyList<KeySequence> sequences, Action<DatabaseException>? failed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(sequences);
        var keys = sequences.Where(s => s.IsComparable).SelectMany(s => s.Targets).Select(t => (t.Key.Table, t.Key.Column)).Distinct().ToList();
        var highest = new Dictionary<(string Table, string Column), decimal?>();
        var errors = new Dictionary<(string Table, string Column), string>();
        foreach (var block in keys.Chunk(MaximaPerStatement))
        {
            try
            {
                await ReadAsync(block);
            }
            catch (DatabaseException ex) when (!ex.IsConnectionLost)
            {
                foreach (var key in block)
                {
                    try
                    {
                        await ReadAsync([key]);
                    }
                    catch (DatabaseException single) when (!single.IsConnectionLost)
                    {
                        failed?.Invoke(single);
                        errors[key] = single.Display;
                    }
                }
            }
        }

        return [.. sequences.Select(Finding)];

        async Task ReadAsync((string Table, string Column)[] block)
        {
            var page = await data.ReadSqlAsync(QueryBuilder.BuildMaxima(owner, block), 0, block.Length, cancellationToken);
            foreach (var row in page.Rows)
            {
                highest[block[(int)Whole(row[0])]] = Number(row[1]);
            }
        }

        SequenceFinding Finding(KeySequence sequence)
        {
            if (!sequence.IsComparable)
            {
                return new(sequence, null, null);
            }

            var top = sequence.Targets.MaxBy(t => highest.GetValueOrDefault((t.Key.Table, t.Key.Column)) ?? decimal.MinValue)!;
            return new(sequence, highest.GetValueOrDefault((top.Key.Table, top.Key.Column)), top,
                sequence.Targets.Select(t => errors.GetValueOrDefault((t.Key.Table, t.Key.Column))).FirstOrDefault(e => e is not null));
        }
    }

    private static string Key(SqlPage page, IReadOnlyList<object?> row, int width)
    {
        var parts = Enumerable.Range(0, width).Select(i => CellFormatter.Format(page.Columns[i].Column, row[i]) ?? "");
        return width == 1 ? parts.Single() : $"({string.Join(", ", parts)})";
    }

    private static long Whole(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    /// <summary>Null also for a number beyond 28 digits: no sequence gets there (its largest value has 28).</summary>
    private static decimal? Number(object? value) => value switch
    {
        null or DBNull => null,
        BigNumber big => decimal.TryParse(big.Invariant, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null,
        _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
    };
}
