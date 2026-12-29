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
        foreach (var other in new[] { row with { Lines = [.. row.Lines, Added("WEG")] }, row with { Own = true }, row with { Change = VisitChange.Added, Lines = [] }, row with { MoreLines = 1 } })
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

    /// <summary>Deep review 3.86.0 schema-objects, part C: an entry is above only if it is of this schema, whole, found since, and all its units and texts are.</summary>
    [Fact]
    public void An_entry_with_anything_not_shown_as_new_stays()
    {
        var entry = Entry(3, "NEU");
        var unit = new VisitUnitRow(new("APP", "P", PlSqlKind.Procedure), PlSqlChangeKind.Added);
        IReadOnlyList<SchemaHistoryEntry> Older(SchemaHistoryEntry e, SchemaChanges shown) => SchemaHistoryView.Older([e], shown, "APP", "APP@db");

        Assert.Empty(Older(entry, Shown("NEU")));
        Assert.Single(Older(entry with { Owner = "ERP" }, Shown("NEU")));
        Assert.Single(Older(entry with { More = 1 }, Shown("NEU")));
        Assert.Single(Older(entry with { To = Noon }, Shown("NEU")));
        Assert.Single(Older(entry with { Units = [unit] }, Shown("NEU")));
        Assert.Empty(Older(entry with { Units = [unit] }, Shown("NEU") with { PlSql = [new(new PlSqlObjectSummary("APP", "P", PlSqlKind.Procedure, "VALID"), PlSqlChangeKind.Added)] }));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the history holds a long text cut: it is still the one shown as new above.</summary>
    [Fact]
    public void An_entry_with_a_text_cut_is_not_listed_twice()
    {
        SchemaSnapshot Side(string condition) => new("APP", Noon, [new ObjectSnapshot("NEU", TableKind.Table, [new ColumnInfo("X", "NUMBER", null, false, 10, 0, true, false, null, 1)],
            [new ConstraintInfo("CK", ConstraintType.Check, [], condition, null, [], null, true, true, false, false, false)], [])]);
        var shown = new SchemaChanges(Noon, SinceLastVisit.ObjectChanges(Side("X > 0"), Side("X IN (" + new string('1', 2 * SchemaHistoryEntry.MaxText) + ")")), [], []);
        var kept = new SchemaHistoryEntry("APP", "APP@db", Noon, Noon.AddHours(1), SinceLastVisitRows.Of(shown.Objects, "APP"), []).Limited();
        Assert.EndsWith("…", kept.Objects.Single().Lines.Single().After, StringComparison.Ordinal);

        Assert.Empty(SchemaHistoryView.Older([kept], shown, "APP", "APP@db"));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: units are searched by their name, as tables are.</summary>
    [Fact]
    public void A_search_leaves_the_units_it_means()
    {
        VisitUnitRow Unit(string name) => new(new("APP", name, PlSqlKind.Procedure), PlSqlChangeKind.Added);

        var found = Assert.Single(SchemaHistoryView.Search([Entry(0) with { Units = [Unit("P_ALT"), Unit("P_NEU")] }], "neu"));

        Assert.Equal(["P_NEU"], found.Units.Select(u => u.Unit.Name));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the check before was days ago: the span says so.</summary>
    [Fact]
    public void A_span_over_several_days_names_the_day_it_began()
    {
        var noon = new DateTimeOffset(new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Local));
        var entry = Entry(0, "A") with { From = noon.AddDays(-2), To = noon };

        Assert.Equal($"{TimeText.DateAndTime(entry.From)} – {TimeText.ShortTime(entry.To)}", SchemaHistoryView.Span(entry));
        Assert.Equal($"{TimeText.ShortTime(noon.AddMinutes(-15))} – {TimeText.ShortTime(entry.To)}", SchemaHistoryView.Span(entry with { From = noon.AddMinutes(-15) }));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A15: broken, repaired, broken again: above it stands once, so both times are told below.</summary>
    [Fact]
    public void What_happened_twice_is_told_both_times()
    {
        var broken = new VisitUnitRow(new("APP", "P", PlSqlKind.Procedure), PlSqlChangeKind.NowInvalid);
        SchemaHistoryEntry[] entries = [Entry(3) with { Units = [broken] }, Entry(2, "NEU"), Entry(1) with { Units = [broken] }];
        var shown = Shown("NEU") with { PlSql = [new(new("APP", "P", PlSqlKind.Procedure, "INVALID"), broken.Change)] };

        Assert.Equal([entries[0], entries[2]], SchemaHistoryView.Older(entries, shown, "APP", "APP@db"));
        Assert.Empty(SchemaHistoryView.Older(entries[..2], shown, "APP", "APP@db"));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A6: a page is as long as what it draws – the lines count. Code review of R38, K1: each further page has
    /// at least one entry more, or "Older" did nothing for some clicks.
    /// </summary>
    [Fact]
    public void A_page_ends_with_the_rows_it_draws()
    {
        VisitObjectRow Row(string name, int lines) => new(name, CompareKind.Table, VisitChange.Changed, [.. Enumerable.Range(0, lines).Select(i => Added("C" + i))], new("APP", name));
        SchemaHistoryEntry Long(int hour, int objects) => Entry(hour) with { Objects = [.. Enumerable.Range(0, objects).Select(i => Row("T" + i, 29))] }; // 30 rows each
        IEnumerable<int> Pages(params SchemaHistoryEntry[] found) => Enumerable.Range(1, 4).Select(p => SchemaHistoryView.Page(found, p, 3, perEntry: 100).Count);

        Assert.Equal([1, 2, 3, 3], Pages(Long(3, 100), Long(2, 100), Long(1, 100)));
        Assert.Equal([2, 4, 4, 4], Pages(Long(4, 30), Long(3, 30), Long(2, 30), Long(1, 30)));
        Assert.Equal([3, 4, 4, 4], Pages(Long(4, 1), Long(3, 1), Long(2, 1), Long(1, 1)));

        Assert.Equal(66, SchemaHistoryView.Drawn(Long(1, 100).Objects, 300).Count);
        Assert.Equal(5, SchemaHistoryView.Drawn(Long(1, 100).Objects, 5).Count);
        Assert.Equal(39, SchemaHistoryView.Drawn([.. Enumerable.Range(0, 60).Select(i => Row("T" + i, 5000))], 300).Count); // 50 lines of each are drawn
    }
}
