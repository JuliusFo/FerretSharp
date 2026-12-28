using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-120: which entries of the schema history the dialog shows.</summary>
public class SchemaHistoryViewTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static SchemaHistoryEntry Entry(int hours, params string[] tables) => new("APP", "APP@db", Noon.AddHours(hours - 1), Noon.AddHours(hours),
        [.. tables.Select(t => new VisitObjectRow(t, CompareKind.Table, VisitChange.Changed, [Added(t + "_ID")], new TableRef("APP", t)))], []);

    private static VisitChangeLine Added(string column) => new(CompareKind.Column, column, VisitChange.Added, null, "NUMBER(10) NULL");

    /// <summary>Each table has the column of <see cref="Entry"/> more.</summary>
    private static SchemaChanges Shown(params string[] tables)
    {
        ColumnInfo Column(string name) => new(name, "NUMBER", null, false, 10, 0, true, false, null, 1);
        SchemaSnapshot Side(bool now) => new("APP", Noon, [.. tables.Select(t => new ObjectSnapshot(t, TableKind.Table, now ? [Column("X"), Column(t + "_ID")] : [Column("X")], [], []))]);
        return new(Noon, SinceLastVisit.ObjectChanges(Side(now: false), Side(now: true)), [], []);
    }

    /// <summary>What is new stands above already; an entry with something else in it (made here, undone since) stays, whole.</summary>
    [Fact]
    public void What_is_shown_as_new_is_not_listed_twice()
    {
        SchemaHistoryEntry[] entries = [Entry(3, "NEU"), Entry(2, "MEINE", "NEU"), Entry(1, "NEU") with { Source = "APP@other" }, Entry(0, "NEU")];

        Assert.Equal(entries[1..], SchemaHistoryView.Older(entries, Shown("NEU"), "APP", "APP@db"));
        Assert.Equal(entries, SchemaHistoryView.Older(entries, null, "APP", "APP@db"));

        // Review, K4: a column that came and went is not above, nor that the user made the change.
        var row = entries[0].Objects[0];
        foreach (var other in new[] { row with { Lines = [.. row.Lines, Added("WEG")] }, row with { Own = true }, row with { Change = VisitChange.Added, Lines = [] } })
        {
            Assert.Single(SchemaHistoryView.Older([entries[0] with { Objects = [other] }], Shown("NEU"), "APP", "APP@db"));
        }
    }

    [Theory]
    [InlineData("neu", "NEU")]
    [InlineData(" ALT_i ", "ALT")] // a column says what happened to its table
    [InlineData("id alt", "ALT")] // every word, in any order and part, as in the explorer (review 3.86.0, A7)
    [InlineData("alt neu", "")]
    [InlineData("xyz", "")]
    [InlineData("", "ALT NEU")]
    public void A_search_leaves_the_objects_it_means(string query, string expected) =>
        Assert.Equal(expected, string.Join(' ', SchemaHistoryView.Search([Entry(0, "ALT", "NEU")], query).SelectMany(e => e.Objects).Select(o => o.Name)));

    [Fact]
    public void Entries_are_grouped_by_the_day_they_were_found()
    {
        var noon = new DateTimeOffset(new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Local)); // by the day here: the time zone of the machine decides
        SchemaHistoryEntry At(int hours, string table) => Entry(0, table) with { From = noon.AddHours(hours - 1), To = noon.AddHours(hours) };

        var days = SchemaHistoryView.ByDay([At(25, "A"), At(24, "B"), At(0, "C")]);

        Assert.Equal([2, 1], days.Select(d => d.Entries.Count));
    }
}
