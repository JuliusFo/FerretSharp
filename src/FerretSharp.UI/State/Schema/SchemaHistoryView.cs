using FerretSharp.Core.Compare;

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
        return [.. entries.Where(e => e.To <= shown.Since || e.Owner != owner || e.Source != source || e.More > 0
            || !e.Objects.All(StandsAbove) || !e.Units.All(units.Contains))];

        // With all it says: a column that came and went in between, or was changed twice, is not above (review WP-120, K4). An own change never is.
        bool StandsAbove(VisitObjectRow row) =>
            !row.Own && objects.GetValueOrDefault(row.Name) is { } above && above.Change == row.Change && row.Lines.All(above.Lines.Contains);
    }

    /// <summary>Only the changes whose object or part has <paramref name="query"/> in its name; entries without one are left out.</summary>
    public static IReadOnlyList<SchemaHistoryEntry> Search(IReadOnlyList<SchemaHistoryEntry> entries, string query)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return string.IsNullOrWhiteSpace(query)
            ? entries
            : [.. entries.Select(e => e with { Objects = Search(e.Objects, query), Units = Search(e.Units, query), More = 0 }).Where(e => e.Objects.Count + e.Units.Count > 0)];
    }

    public static IReadOnlyList<VisitObjectRow> Search(IReadOnlyList<VisitObjectRow> objects, string query) =>
        string.IsNullOrWhiteSpace(query) ? objects : [.. objects.Where(o => Has(o.Name, query) || o.Lines.Any(l => Has(l.Name, query)))];

    public static IReadOnlyList<VisitUnitRow> Search(IReadOnlyList<VisitUnitRow> units, string query) =>
        string.IsNullOrWhiteSpace(query) ? units : [.. units.Where(u => Has(u.Unit.Name, query))];

    private static bool Has(string name, string query) => name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);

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
