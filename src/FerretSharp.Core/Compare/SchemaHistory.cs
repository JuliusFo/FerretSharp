using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Compare;

/// <summary>
/// What changed in a schema between two checks (WP-120): an entry of the history of a connection. Only structure, no values of
/// rows. Who changed it the data dictionary does not know, and the time only as the span between the checks.
/// </summary>
/// <param name="Source">The database and login it was read from (<see cref="SchemaStateStore.SourceOf"/>): a connection can be pointed at another.</param>
/// <param name="From">The check before, which had found the schema as it was.</param>
/// <param name="To">The check that found the changes.</param>
/// <param name="Objects">Tables, views and materialized views, by name.</param>
/// <param name="Units">PL/SQL units, by name.</param>
public sealed record SchemaHistoryEntry(
    string Owner,
    string Source,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<VisitObjectRow> Objects,
    IReadOnlyList<VisitUnitRow> Units)
{
    /// <summary>Changes left out beyond <see cref="MaxChanges"/>.</summary>
    public int More { get; init; }

    /// <summary>A delivery can change thousands of objects at once.</summary>
    public const int MaxChanges = 1000;

    /// <summary>A check condition can have 32,000 characters; the history tells that it changed, not all of it.</summary>
    public const int MaxText = 500;

    /// <summary>The changes as they are kept: at most <see cref="MaxChanges"/>, long definitions cut.</summary>
    public SchemaHistoryEntry Limited()
    {
        var objects = Objects.Take(MaxChanges).Select(Limited).ToList();
        var units = Units.Take(MaxChanges - objects.Count).ToList();
        return this with { Objects = objects, Units = units, More = More + Objects.Count + Units.Count - objects.Count - units.Count };
    }

    /// <summary>An object as the history keeps it.</summary>
    public static VisitObjectRow Limited(VisitObjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row with { Lines = [.. row.Lines.Select(l => l with { Before = Cut(l.Before), After = Cut(l.After) })] };
    }

    private static string? Cut(string? text)
    {
        if (text is null || text.Length <= MaxText)
        {
            return text;
        }

        var end = char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText;
        return text[..end] + "…";
    }
}

/// <summary>
/// The changes of the schema of each connection (WP-120), one file per connection (<c>schema-history\{id}.json</c>), newest first.
/// Not in the cache folder: what changed cannot be read again.
/// </summary>
public sealed class SchemaHistoryStore(string directory) : HistoryFileStore<SchemaHistoryEntry>(directory, FileVersion)
{
    public const int MaxEntries = 500;

    /// <summary>The objects and units of all entries together: the file is written anew with each. The newest entry stays, however large. Proposal, not confirmed.</summary>
    public const int MaxChanges = 20_000;

    private const int FileVersion = 1;

    protected override void Add(List<SchemaHistoryEntry> entries, SchemaHistoryEntry entry)
    {
        entries.Insert(0, entry.Limited());
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        }

        var changes = 0;
        var tooMuch = entries.FindIndex(e => (changes += e.Objects.Count + e.Units.Count) > MaxChanges);
        if (tooMuch >= 0)
        {
            tooMuch = Math.Max(tooMuch, 1);
            entries.RemoveRange(tooMuch, entries.Count - tooMuch);
        }
    }

    /// <summary>A file edited by hand: an entry, object or part without what names it is left out.</summary>
    protected override IReadOnlyList<SchemaHistoryEntry> Normalize(IEnumerable<SchemaHistoryEntry> entries) =>
        [.. entries.Where(e => e.Owner is not null).Select(e => e with
        {
            Source = e.Source ?? "",
            Objects = [.. (e.Objects ?? []).Where(o => o is { Name: not null, Table: { Owner: not null, Name: not null } }).Select(o => o with
            {
                Lines = [.. (o.Lines ?? []).Where(l => l is { Name: not null })],
            })],
            Units = [.. (e.Units ?? []).Where(u => u is { Unit: { Owner: not null, Name: not null } })],
        })];
}
