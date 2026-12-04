using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-47: the object rows of the changes as the dialog lists them.</summary>
public class SinceLastVisitRowsTests
{
    private const string Owner = "APP";

    private static ColumnInfo Column(string name, string type = "NUMBER", int? length = null) =>
        new(name, type, length, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, true, false, null, 0);

    private static ObjectSnapshot Table(string name, params ColumnInfo[] columns) =>
        new(name, TableKind.Table, columns.Select((c, i) => c with { Position = i + 1 }).ToList(), [], []);

    private static IReadOnlyList<VisitObjectRow> Rows(ObjectSnapshot[] seen, ObjectSnapshot[] now) =>
        SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(
            new SchemaSnapshot(Owner, DateTimeOffset.UnixEpoch, seen), new SchemaSnapshot(Owner, DateTimeOffset.UnixEpoch, now)), Owner);

    [Fact]
    public void Objects_are_new_gone_or_changed_with_what_changed_in_them()
    {
        var rows = Rows(
            [Table("ALT", Column("ID")), Table("KUNDEN", Column("ID"), Column("NAME", "VARCHAR2", 50), Column("FAX", "VARCHAR2", 30))],
            [Table("KUNDEN", Column("ID"), Column("NAME", "VARCHAR2", 100), Column("EMAIL", "VARCHAR2", 200)), Table("NEU", Column("ID"))]);

        Assert.Equal([("ALT", VisitChange.Removed), ("KUNDEN", VisitChange.Changed), ("NEU", VisitChange.Added)], rows.Select(r => (r.Name, r.Change)));
        Assert.Empty(rows[0].Lines);
        Assert.Empty(rows[2].Lines);
        Assert.Equal(new TableRef(Owner, "NEU"), rows[2].Table);
        var lines = rows[1].Lines.OrderBy(l => l.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                (CompareKind.Column, "EMAIL", VisitChange.Added, false, true),
                (CompareKind.Column, "FAX", VisitChange.Removed, true, false),
                (CompareKind.Column, "NAME", VisitChange.Changed, true, true),
            ],
            lines.Select(l => (l.Kind, l.Name, l.Change, l.Before is not null, l.After is not null)));
        Assert.NotEqual(lines[2].Before, lines[2].After);
    }

    /// <summary>A view's query is too long for a line: the dialog only says that it changed.</summary>
    [Fact]
    public void A_changed_query_of_a_view_has_no_text()
    {
        ObjectSnapshot View(string query) => new("V_KUNDEN", TableKind.View, [Column("ID") with { Position = 1 }], [], [], Definition: query);

        var row = Assert.Single(Rows([View("select id from kunden")], [View("select id from kunden where aktiv = 1")]));

        var line = Assert.Single(row.Lines);
        Assert.Equal((CompareKind.Definition, VisitChange.Changed, null, null), (line.Kind, line.Change, line.Before, line.After));
    }
}
