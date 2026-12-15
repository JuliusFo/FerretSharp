using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>R6b (review 3.40.0, B11): one rule for the FK badges of the table grid and the result grid.</summary>
public class ForeignKeyBadgesTests
{
    private static readonly TableRef Auftrag = new("APP", "AUFTRAG");

    private static ForeignKeyInfo Fk(string column, FkSource source) =>
        new("FK_" + column, Auftrag, [column], new("APP", "KUNDE"), ["ID"], source);

    [Fact]
    public void Declared_model_and_inferred_foreign_keys_over_the_column_show_their_badge_an_audit_base_row_none()
    {
        ForeignKeyInfo[] outgoing =
        [
            Fk("KUNDE_ID", FkSource.Declared), Fk("BEARBEITER_ID", FkSource.ClrModel), Fk("LAND", FkSource.Convention),
            Fk("AUFTRAG_ID", FkSource.Convention) with { Audit = AuditRelation.BaseRow },
        ];

        Assert.Equal((true, false, false), ForeignKeyBadges.Of(outgoing, "KUNDE_ID"));
        Assert.Equal((false, true, false), ForeignKeyBadges.Of(outgoing, "BEARBEITER_ID"));
        Assert.Equal((false, false, true), ForeignKeyBadges.Of(outgoing, "LAND")); // WP-87
        Assert.Equal((false, false, false), ForeignKeyBadges.Of(outgoing, "AUFTRAG_ID"));
        Assert.Equal((false, false, false), ForeignKeyBadges.Of(outgoing, "NAME"));
    }
}
