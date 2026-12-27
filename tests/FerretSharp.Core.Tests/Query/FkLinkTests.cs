using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

/// <summary>WP-113: the relationship a linked tab follows.</summary>
public class FkLinkTests
{
    private static ColumnInfo Col(string name) => new(name, "NUMBER", null, false, 10, 0, true, false, null, 0);

    private static readonly TableRef AutoRef = new("APP", "AUTO");
    private static readonly TableRef HerstellerRef = new("APP", "HERSTELLER");

    private static readonly TableDetails Auto = new(new TableSummary("APP", "AUTO", TableKind.Table), [Col("ID"), Col("HERSTELLER_ID")], ["ID"], [], false);

    private static readonly TableDetails Hersteller = new(new TableSummary("APP", "HERSTELLER", TableKind.Table), [Col("ID")], ["ID"], [], false);

    private static ForeignKeyInfo AutoHersteller(FkSource source = FkSource.Declared, string toColumn = "ID") =>
        new("FK_AUTO_HERSTELLER", AutoRef, ["HERSTELLER_ID"], HerstellerRef, [toColumn], source);

    private static RowData Row(params object?[] values) => new(RowKey.None.Instance, values);

    [Theory]
    [InlineData(JumpDirection.Outgoing, "HERSTELLER", "ID")] // from a car to its maker
    [InlineData(JumpDirection.Incoming, "AUTO", "HERSTELLER_ID")] // from a maker to its cars
    public void A_link_filters_its_target_by_the_rows_values_in_its_direction(JumpDirection direction, string target, string column)
    {
        var link = new FkLink(AutoHersteller(), direction);
        var (table, row) = direction == JumpDirection.Outgoing ? (Auto, Row(1m, 7m)) : (Hersteller, Row(7m));

        var jump = link.For(table, row);

        Assert.Equal((target, table.Table.Ref), (link.Target.Name, link.RowTable));
        var filter = Assert.Single(jump.Filters);
        Assert.Equal((column, FilterOperator.Equals, "7"), (filter.Column, filter.Op, filter.Values.Single()));
    }

    /// <summary>Read again after a schema reload or a restart, the relationship is another object; a changed one is not it.</summary>
    [Theory]
    [InlineData(JumpDirection.Outgoing, null, true)]
    [InlineData(JumpDirection.Incoming, null, true)]
    [InlineData(JumpDirection.Outgoing, "source", false)] // the same columns from the C# model are another relationship
    [InlineData(JumpDirection.Outgoing, "columns", false)]
    [InlineData(JumpDirection.Outgoing, "gone", false)]
    [InlineData(JumpDirection.Outgoing, "source", true, true)] // WP-87: an inferred one gives way to the model's over its columns
    [InlineData(JumpDirection.Incoming, "source", true, true)]
    [InlineData(JumpDirection.Outgoing, "columns", false, true)]
    [InlineData(JumpDirection.Outgoing, "from", false, true)] // a second relationship to the same table over another column (review 3.83.0, C10)
    public void A_saved_link_finds_its_relationship_as_read_again(JumpDirection direction, string? change, bool found, bool inferred = false)
    {
        var saved = new FkLink(AutoHersteller(inferred ? FkSource.Convention : FkSource.Declared) with { Name = inferred ? "HERSTELLER_ID" : "FK_AUTO_HERSTELLER" }, direction);
        var now = change switch
        {
            "source" => AutoHersteller(FkSource.ClrModel),
            "columns" => AutoHersteller(toColumn: "NR"),
            "from" => AutoHersteller() with { FromColumns = ["VORBESITZER_ID"] },
            _ => AutoHersteller(),
        };
        IEnumerable<ForeignKeyInfo> Read(TableRef table) =>
            change == "gone" ? [] : direction == JumpDirection.Outgoing ? (table == AutoRef ? [now] : []) : (table == HerstellerRef ? [now] : []);

        var link = saved.In(Read, Read);

        Assert.Equal(found, link is not null);
        if (link is not null)
        {
            Assert.Same(now, link.ForeignKey);
            Assert.Equal(direction, link.Direction);
        }
    }

    /// <summary>A query result: the link follows the source it was opened from, else one of its table that still shows the columns.</summary>
    [Theory]
    [InlineData("a2", "a2")]
    [InlineData("gone", "a1")] // the query was changed and run anew: another alias of the same table
    [InlineData(null, "a1")]
    public void A_link_finds_its_row_source_in_a_result_by_name(string? name, string expected)
    {
        var sources = new SqlResultSources([
            new SqlResultSource(Hersteller, [(0, 0)], "h"), // another table
            new SqlResultSource(Auto, [(1, 0)], "a0"), // without the FK column
            new SqlResultSource(Auto, [(2, 0), (3, 1)], "a1"),
            new SqlResultSource(Auto, [(4, 0), (5, 1)], "a2"),
        ]);

        var source = sources.SourceFor(new FkLink(AutoHersteller(), JumpDirection.Outgoing), name);

        Assert.Equal(expected, source?.Name);
    }

    [Fact]
    public void A_result_without_the_links_columns_has_no_source_for_it() =>
        Assert.Null(new SqlResultSources([new SqlResultSource(Auto, [(0, 0)])]).SourceFor(new FkLink(AutoHersteller(), JumpDirection.Outgoing), "AUTO"));

    /// <summary>
    /// Code review of R30, 4: a relationship of the C# model gets its columns into the name once it shares it with another one – a linked tab
    /// saved before was let go without a word.
    /// </summary>
    [Fact]
    public void A_link_over_the_model_follows_its_relationship_to_another_name()
    {
        var saved = new FkLink(AutoHersteller(FkSource.ClrModel), JumpDirection.Outgoing);
        var renamed = saved.ForeignKey with { Name = saved.ForeignKey.Name + " (HERSTELLER_ID)" };
        var other = renamed with { Name = "Auto.Hersteller (VORBESITZER_ID)", FromColumns = ["VORBESITZER_ID"] };

        Assert.Same(renamed, saved.In(_ => [other, renamed], _ => [])!.ForeignKey);
        Assert.Null(saved.In(_ => [other, renamed with { Source = FkSource.Declared }], _ => []));
    }
}
