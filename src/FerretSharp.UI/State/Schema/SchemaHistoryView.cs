using FerretSharp.Core.Compare;
using FerretSharp.Core.Query;

namespace FerretSharp.UI.State;

/// <summary>The entries of the schema history found on one day.</summary>
public sealed record SchemaHistoryDay(DateTimeOffset Day, IReadOnlyList<SchemaHistoryEntry> Entries);

/// <summary>What the dialog of the schema history shows (WP-120); pure.</summary>
public static class SchemaHistoryView
{
    /// <summary>
    /// The history below "new since …": without an entry the user has right above, all of its changes among the new ones. One that is only
    /// partly there (made here, or undone since) stays whole.
    /// </summary>
    public static IReadOnlyList<SchemaHistoryEntry> Older(IReadOnlyList<SchemaHistoryEntry> entries, SchemaChanges? shown, string? owner, string? source)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (shown is null || shown.Count == 0)
        {
            return entries;
        }

        var objects = SinceLastVisitRows.Of(shown.Objects, owner ?? "").Select(SchemaHistoryEntry.Limited).ToDictionary(o => o.Name, StringComparer.Ordinal);
        var units = SinceLastVisitRows.Of(shown.PlSql).ToHashSet();
        var above = entries.Where(e => e.To > shown.Since && e.Owner == owner && e.Source == source && e.More == 0
            && e.Objects.All(StandsAbove) && e.Units.All(units.Contains)).ToHashSet();

        // What happened twice (invalid, valid, invalid again) stands above once: all of it is told below (deep review 3.86.0 schema-objects, A15).
        var twice = above.SelectMany(Said).CountBy(s => s).Where(s => s.Value > 1).Select(s => s.Key).ToHashSet();
        return [.. entries.Where(e => !above.Contains(e) || Said(e).Any(twice.Contains))];

        static IEnumerable<object> Said(SchemaHistoryEntry entry) =>
            entry.Objects.SelectMany(o => o.Lines.Count == 0 ? [(o.Name, o.Change)] : o.Lines.Select(l => (object)(o.Name, l))).Concat(entry.Units.Select(u => (object)u));

        // With all it says: a column that came and went in between, or was changed twice, is not above (review WP-120, K4). An own change never is.
        bool StandsAbove(VisitObjectRow row) =>
            !row.Own && objects.GetValueOrDefault(row.Name) is { } now && now.Change == row.Change && row.MoreLines <= now.MoreLines && row.Lines.All(now.Lines.Contains);
    }

    /// <summary>Only the changes whose object, with its parts, the search finds (<see cref="TextSearch"/>); entries without one are left out.</summary>
    public static IReadOnlyList<SchemaHistoryEntry> Search(IReadOnlyList<SchemaHistoryEntry> entries, string query)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return string.IsNullOrWhiteSpace(query)
            ? entries
            : [.. entries.Select(e => e with { Objects = Search(e.Objects, query), Units = Search(e.Units, query), More = 0 }).Where(e => e.Objects.Count + e.Units.Count > 0)];
    }

    public static IReadOnlyList<VisitObjectRow> Search(IReadOnlyList<VisitObjectRow> objects, string query)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var search = new TextSearch(query);
        return string.IsNullOrWhiteSpace(query) ? objects : [.. objects.Where(o => search.Matches([o.Name, .. o.Lines.Select(l => l.Name)]))];
    }

    public static IReadOnlyList<VisitUnitRow> Search(IReadOnlyList<VisitUnitRow> units, string query)
    {
        ArgumentNullException.ThrowIfNull(units);
        var search = new TextSearch(query);
        return string.IsNullOrWhiteSpace(query) ? units : [.. units.Where(u => search.Matches(u.Unit.Name))];
    }

    /// <summary>
    /// The first entries of a page: <paramref name="entries"/> at most, and no more than <paramref name="rows"/> list rows in all – thirty entries of
    /// a schema imported anew each night drew a hundred thousand elements with each key of the search (deep review 3.86.0 schema-objects, A6).
    /// At least one.
    /// </summary>
    /// <param name="perEntry">Objects and units drawn of one entry.</param>
    public static IReadOnlyList<SchemaHistoryEntry> Page(IReadOnlyList<SchemaHistoryEntry> found, int entries, int rows, int perEntry)
    {
        ArgumentNullException.ThrowIfNull(found);
        var drawn = 0;
        return [.. found.Take(entries).TakeWhile((e, i) => (drawn += e.Objects.Take(perEntry).Sum(o => o.Rows) + Math.Min(e.Units.Count, perEntry)) <= rows || i == 0)];
    }

    /// <summary>By the day the changes were found, newest first, in the time zone here.</summary>
    public static IReadOnlyList<SchemaHistoryDay> ByDay(IEnumerable<SchemaHistoryEntry> entries) =>
        [.. entries.GroupBy(e => e.To.ToLocalTime().Date).Select(day => new SchemaHistoryDay(day.First().To, [.. day]))];

    /// <summary>"10:15 – 10:30", with the date where the check before was on another day.</summary>
    public static string Span(SchemaHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sameDay = entry.From.ToLocalTime().Date == entry.To.ToLocalTime().Date;
        return $"{(sameDay ? TimeText.ShortTime(entry.From) : TimeText.DateAndTime(entry.From))} – {TimeText.ShortTime(entry.To)}";
    }
}
