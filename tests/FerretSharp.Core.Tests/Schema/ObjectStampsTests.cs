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

        Assert.Equal(new StampMove(true, structure, units), ObjectStamps.Compare(Before, now));
    }

    /// <summary>Not "nothing moved": the structure would never be read again.</summary>
    [Fact]
    public void Without_an_answer_nothing_is_known()
    {
        Assert.False(ObjectStamps.Compare(null, Before).Known);
        Assert.False(ObjectStamps.Compare(Before, null).Known);
        Assert.False(ObjectStamps.Compare([], []).Known);
    }
}
