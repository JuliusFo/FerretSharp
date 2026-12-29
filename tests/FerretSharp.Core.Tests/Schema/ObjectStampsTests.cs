using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>WP-120: what two answers of <c>ALL_OBJECTS</c> say about the schema between them.</summary>
public class ObjectStampsTests
{
    private static readonly DateTime Then = new(2026, 12, 1, 8, 0, 0);

    private static ObjectStamp Stamp(string name, string type, int second = 0, string status = "VALID") => new(name, type, status, Then.AddSeconds(second));

    private static readonly ObjectStamp[] Before =
        [Stamp("KUNDEN", "TABLE"), Stamp("V", "VIEW"), Stamp("MV", "MATERIALIZED VIEW"), Stamp("P", "PROCEDURE"), Stamp("PK", "PACKAGE BODY")];

    [Theory]
    [InlineData("same", false, false)]
    [InlineData("table touched", true, false)] // a column, constraint, index, comment – or a grant
    [InlineData("table new", true, false)]
    [InlineData("table gone", true, false)]
    [InlineData("index new", true, false)] // on a table without a row yet the table itself does not move
    [InlineData("clock back", true, false)] // compared for equality, not for later: the server's clock may jump
    [InlineData("view invalid", true, false)] // DDL on its table does not move its time
    [InlineData("mview invalid", false, false)] // any DML on its table does that
    [InlineData("unit compiled", false, false)]
    [InlineData("unit invalid", false, true)]
    [InlineData("unit valid again", false, true)] // or becoming invalid once more would be no change (review, M1)
    [InlineData("same second", true, false)] // a second DDL in it moves nothing (review, K6)
    [InlineData("unit new", false, true)]
    [InlineData("unit gone", false, true)]
    public void Only_what_can_be_a_change_moves(string what, bool structure, bool units)
    {
        ObjectStamp[] now = what switch
        {
            "table touched" => [Stamp("KUNDEN", "TABLE", 1), .. Before[1..]],
            "table new" => [.. Before, Stamp("P", "TABLE")], // a name of another type is another object
            "index new" => [.. Before, Stamp("IX", "INDEX")],
            "table gone" => Before[1..],
            "clock back" => [Stamp("KUNDEN", "TABLE", -1), .. Before[1..]],
            "view invalid" => [Before[0], Stamp("V", "VIEW", status: "INVALID"), .. Before[2..]],
            "mview invalid" => [.. Before[..2], Stamp("MV", "MATERIALIZED VIEW", status: "INVALID"), .. Before[3..]],
            "unit compiled" => [.. Before[..3], Stamp("P", "PROCEDURE", 5), Before[4]],
            "unit invalid" => [.. Before[..4], Stamp("PK", "PACKAGE BODY", status: "INVALID")],
            "unit new" => [.. Before, Stamp("T", "TRIGGER")],
            "unit gone" => Before[..4],
            _ => [.. Before.Reverse()],
        };

        var before = what switch
        {
            "unit valid again" => [.. Before[..3], Stamp("P", "PROCEDURE", status: "INVALID"), Before[4]],
            "same second" => [Before[0] with { Changed = null }, .. Before[1..]],
            _ => Before,
        };

        Assert.Equal(new StampMove(true, structure, units), ObjectStamps.Compare(before, now));
    }

    /// <summary>Review, K1: a list of units read at another moment than the stamps.</summary>
    [Fact]
    public void A_list_of_units_agrees_only_with_the_same_units_and_statuses()
    {
        ObjectStamp[] stamps = [Stamp("KUNDEN", "TABLE"), Stamp("P", "PROCEDURE"), Stamp("PK", "PACKAGE"), Stamp("PK", "PACKAGE BODY", status: "INVALID")];
        PlSqlObjectSummary[] units =
            [new("APP", "P", PlSqlKind.Procedure, "VALID"), new("APP", "PK", PlSqlKind.Package, "VALID", "INVALID"), new("APP", "T", PlSqlKind.Trigger, PlSqlObjectSummary.HiddenStatus)];

        Assert.True(ObjectStamps.Agree(stamps, units));
        Assert.False(ObjectStamps.Agree(stamps, units[1..]));
        Assert.False(ObjectStamps.Agree([.. stamps, Stamp("NEU", "FUNCTION")], units));
        Assert.False(ObjectStamps.Agree(stamps, [units[0] with { Status = "INVALID" }, .. units[1..]]));
    }

    /// <summary>Not "nothing moved": the structure would never be read again.</summary>
    [Fact]
    public void Without_an_answer_nothing_is_known()
    {
        Assert.False(ObjectStamps.Compare(null, Before).Known);
        Assert.False(ObjectStamps.Compare(Before, null).Known);
        Assert.False(ObjectStamps.Compare([], []).Known);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: a list of now without any object (the rights went) is not "everything is gone".</summary>
    [Fact]
    public void An_empty_list_after_a_full_one_says_nothing() => Assert.Equal(default, ObjectStamps.Compare(Before, []));
}
