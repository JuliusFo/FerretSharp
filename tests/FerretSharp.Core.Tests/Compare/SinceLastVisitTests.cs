using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Tests.Compare.TestComparison;

namespace FerretSharp.Core.Tests.Compare;

/// <summary>WP-47: what changed in a schema since the user last looked.</summary>
public class SinceLastVisitTests
{
    private const string Owner = "APP";

    private static ObjectSnapshot Kunden(params ColumnInfo[] extra) =>
        Table("KUNDEN", [Column("ID", "NUMBER", precision: 10, nullable: false), .. extra], [PrimaryKey("PK_KUNDEN", "ID")]);

    [Fact]
    public void Objects_that_are_new_gone_or_changed_count_and_the_same_do_not()
    {
        var seen = Snapshot(Owner, Kunden(), Table("ALT", [Column("ID", "NUMBER")]), Table("GLEICH", [Column("ID", "NUMBER")]));
        var now = Snapshot(Owner, Kunden(Column("FAX", "VARCHAR2", 30)), Table("NEU", [Column("ID", "NUMBER")]), Table("GLEICH", [Column("ID", "NUMBER")]));

        var changes = SinceLastVisit.ObjectChanges(seen, now);

        Assert.Equal(["ALT", "KUNDEN", "NEU"], changes.Select(r => r.Name).Order(StringComparer.Ordinal));
        var kunden = changes.Single(r => r.Name == "KUNDEN");
        Assert.Equal("FAX", Assert.Single(kunden.Children, c => c.Differs).Name);
        Assert.Empty(SinceLastVisit.ObjectChanges(seen, seen));
    }

    /// <summary>Review WP-47: a view counts when it became invalid, not when Oracle compiled it again on its next use.</summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void A_view_counts_when_it_became_invalid_not_when_it_became_valid_again(bool before, bool after, bool counts)
    {
        ObjectSnapshot View(bool invalid) => new("V_KUNDEN", TableKind.View, [Column("ID", "NUMBER")], [], [], Definition: "select id from kunden", Invalid: invalid);

        var changes = SinceLastVisit.ObjectChanges(Snapshot(Owner, View(before)), Snapshot(Owner, View(after)));

        Assert.Equal(counts, changes.Count == 1);
    }

    /// <summary>Deep review 3.84.0 schema-objects, A5, measured: an INSERT into its table makes a materialized view invalid until the next refresh.</summary>
    [Fact]
    public void The_status_of_a_materialized_view_never_counts_its_structure_does()
    {
        ObjectSnapshot View(bool invalid, params ColumnInfo[] extra) =>
            new("MV_UMSATZ", TableKind.MaterializedView, [Column("ID", "NUMBER"), .. extra], [], [], Definition: "select id from umsatz", Invalid: invalid);

        Assert.Empty(SinceLastVisit.ObjectChanges(Snapshot(Owner, View(false)), Snapshot(Owner, View(true))));
        Assert.Single(SinceLastVisit.ObjectChanges(Snapshot(Owner, View(false)), Snapshot(Owner, View(true, Column("NEU", "NUMBER")))));
    }

    [Fact]
    public void Units_that_are_new_gone_or_became_invalid_count_by_name()
    {
        PlSqlObjectSummary Unit(string name, string status = "VALID", string? body = null, PlSqlKind kind = PlSqlKind.Package) => new(Owner, name, kind, status, body);
        var seen = new[] { Unit("PKG_A"), Unit("PKG_B", body: "VALID"), Unit("PKG_C", "INVALID"), Unit("PKG_GONE"), Unit("PKG_D") };
        var now = new[] { Unit("PKG_A"), Unit("PKG_B", body: "INVALID"), Unit("PKG_C", "INVALID"), Unit("PKG_D", "INVALID", kind: PlSqlKind.Procedure), Unit("PKG_NEW") };

        var changes = SinceLastVisit.PlSqlChanges(seen, now);

        Assert.Equal(
            [("PKG_B", PlSqlChangeKind.NowInvalid), ("PKG_D", PlSqlChangeKind.Removed), ("PKG_D", PlSqlChangeKind.Added), ("PKG_GONE", PlSqlChangeKind.Removed), ("PKG_NEW", PlSqlChangeKind.Added)],
            changes.Select(c => (c.Unit.Name, c.Kind)));
    }

    /// <summary>Without a model seen last time every entry of the first one counts as seen, not as new.</summary>
    [Fact]
    public void Model_entries_are_new_only_against_a_model_seen_before()
    {
        ModelIssue Issue(string key) => new(key, ModelIssueKind.TableWithoutEntity, key, null, null);
        var now = new[] { Issue("table|APP.A"), Issue("table|APP.B") };

        Assert.Equal(["table|APP.B"], SinceLastVisit.NewModelIssues(["table|APP.A"], now).Select(i => i.Key));
        Assert.Empty(SinceLastVisit.NewModelIssues(null, now));
    }

    [Fact]
    public void Own_units_leave_out_synonym_targets_and_other_schemas()
    {
        var own = new PlSqlObjectSummary(Owner, "PKG", PlSqlKind.Package, "VALID");
        var units = new[] { own, new PlSqlObjectSummary("LIB", "UTIL", PlSqlKind.Package, "VALID", Synonym: new SynonymInfo(Owner, "UTIL")), own with { Owner = "LIB" } };

        Assert.Equal([own], SinceLastVisit.OwnUnits(units, Owner));
    }

    /// <summary>
    /// Review WP-120, M1 and its second pass, N1: a view seen as invalid, its columns UNDEFINED, is no news once it is valid again – and
    /// news when it breaks once more. A column it did not have before still is.
    /// </summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void A_view_valid_again_is_taken_over_without_a_change(bool another, int changes)
    {
        ColumnInfo Of(string name, string type) => new(name, type, null, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, true, false, null, 1);
        SchemaSnapshot View(bool invalid, params ColumnInfo[] columns) =>
            new("APP", DateTimeOffset.UnixEpoch, [new ObjectSnapshot("V", TableKind.View, columns, [], []) { Definition = "SELECT id FROM t", Invalid = invalid }]);
        var seen = new SeenState("APP", DateTimeOffset.UnixEpoch, View(invalid: true, Of("ID", "UNDEFINED")), [], null);
        var valid = View(invalid: false, another ? [Of("ID", "NUMBER"), Of("NEU", "NUMBER")] : [Of("ID", "NUMBER")]);

        var taken = SinceLastVisit.WithRecovered(seen, valid, []);

        Assert.Equal(changes, SinceLastVisit.ObjectChanges(taken.Snapshot, valid).Count);
        Assert.Single(SinceLastVisit.ObjectChanges(taken.Snapshot, View(invalid: true, Of("ID", "UNDEFINED"))));
        Assert.Same(taken, SinceLastVisit.WithRecovered(taken, valid, [])); // nothing more to take over, nothing to save
    }
}
