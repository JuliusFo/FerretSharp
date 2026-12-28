using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-120: which entries of the schema history the dialog shows.</summary>
public class SchemaHistoryViewTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static SchemaHistoryEntry Entry(int hours, params string[] tables) => new("APP", "APP@db", Noon.AddHours(hours - 1), Noon.AddHours(hours),
        [.. tables.Select(t => new VisitObjectRow(t, CompareKind.Table, VisitChange.Changed, [new(CompareKind.Column, t + "_ID", VisitChange.Added, null, "NUMBER")], new TableRef("APP", t)))], []);

    private static SchemaChanges Shown(params string[] tables) =>
        new(Noon, [.. tables.Select(t => new CompareRow(t, CompareKind.Table, t, [], []))], [], []);

    /// <summary>What is new stands above already; an entry with something else in it (made here, undone since) stays, whole.</summary>
    [Fact]
    public void What_is_shown_as_new_is_not_listed_twice()
    {
        SchemaHistoryEntry[] entries = [Entry(3, "NEU"), Entry(2, "MEINE", "NEU"), Entry(1, "NEU") with { Source = "APP@other" }, Entry(0, "NEU")];

        Assert.Equal(entries[1..], SchemaHistoryView.Older(entries, Shown("NEU"), "APP", "APP@db"));
        Assert.Equal(entries, SchemaHistoryView.Older(entries, null, "APP", "APP@db"));
    }

    [Theory]
    [InlineData("neu", "NEU")]
    [InlineData(" ALT_i ", "ALT")] // a column says what happened to its table
    [InlineData("xyz", "")]
    [InlineData("", "ALT NEU")]
    public void A_search_leaves_the_objects_it_means(string query, string expected) =>
        Assert.Equal(expected, string.Join(' ', SchemaHistoryView.Search([Entry(0, "ALT", "NEU")], query).SelectMany(e => e.Objects).Select(o => o.Name)));

    [Fact]
    public void Entries_are_grouped_by_the_day_they_were_found()
    {
        var days = SchemaHistoryView.ByDay([Entry(25, "A"), Entry(24, "B"), Entry(0, "C")]);

        Assert.Equal([2, 1], days.Select(d => d.Entries.Count));
    }
}
