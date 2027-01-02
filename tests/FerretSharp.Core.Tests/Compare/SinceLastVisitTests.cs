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

    /// <summary>Deep review 3.86.0 schema-objects, part C: a package is valid again with its body: taken over is both, or it would come back valid each time and never break anew.</summary>
    [Fact]
    public void A_package_whose_body_is_valid_again_is_taken_over_whole()
    {
        PlSqlObjectSummary Package(string body) => new(Owner, "PK", PlSqlKind.Package, "VALID", body);
        var seen = new SeenState(Owner, DateTimeOffset.UnixEpoch, Snapshot(Owner), [Package("INVALID")], null);

        var taken = SinceLastVisit.WithRecovered(seen, seen.Snapshot, [Package("VALID")]);

        Assert.Equal([Package("VALID")], taken.PlSqlObjects);
        Assert.Single(SinceLastVisit.PlSqlChanges(taken.PlSqlObjects, [Package("INVALID")]));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A14 (decision of the user, 2026-12-29): a package without its body counts as invalid, although Oracle leaves
    /// specification and callers valid. Not one that was broken before, and not if the body may only be out of sight.
    /// </summary>
    [Theory]
    [InlineData("VALID", null, false, true)]
    [InlineData("VALID", null, true, false)]
    [InlineData("VALID", "INVALID", true, true)]
    [InlineData("INVALID", null, false, false)]
    [InlineData(null, "VALID", false, false)]
    [InlineData(null, null, false, false)]
    public void A_package_that_lost_its_body_became_invalid(string? before, string? after, bool partial, bool counts)
    {
        PlSqlObjectSummary Package(string? body) => new(Owner, "PK", PlSqlKind.Package, "VALID", body);

        var changes = SinceLastVisit.PlSqlChanges([Package(before)], [Package(after)], partial);

        Assert.Equal(counts ? [PlSqlChangeKind.NowInvalid] : [], changes.Select(c => c.Kind));
    }

    /// <summary>A14: the body is back – no news, but taken over: dropped once more it is told again.</summary>
    [Fact]
    public void A_body_that_is_back_is_taken_over()
    {
        PlSqlObjectSummary Package(string? body) => new(Owner, "PK", PlSqlKind.Package, "VALID", body);
        var seen = new SeenState(Owner, DateTimeOffset.UnixEpoch, Snapshot(Owner), [Package(null)], null);

        var taken = SinceLastVisit.WithRecovered(seen, seen.Snapshot, [Package("VALID")]);

        Assert.Equal([Package("VALID")], taken.PlSqlObjects);
        Assert.Single(SinceLastVisit.PlSqlChanges(taken.PlSqlObjects, [Package(null)]));
        Assert.Same(taken, SinceLastVisit.WithRecovered(taken, seen.Snapshot, [Package("VALID")]));
        Assert.Same(seen, SinceLastVisit.WithRecovered(seen, seen.Snapshot, [Package(null)]));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: a trigger whose status can no longer be seen is not valid again.</summary>
    [Fact]
    public void A_hidden_status_is_not_valid_again()
    {
        PlSqlObjectSummary Trigger(string status) => new(Owner, "TR", PlSqlKind.Trigger, status);
        var seen = new SeenState(Owner, DateTimeOffset.UnixEpoch, Snapshot(Owner), [Trigger("INVALID")], null);

        Assert.Same(seen, SinceLastVisit.WithRecovered(seen, seen.Snapshot, [Trigger(PlSqlObjectSummary.HiddenStatus)]));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A1: the login was given the right to read all, or lost it: what came into sight or left it is no change of the schema. The objects seen
    /// both times are compared.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_sight_of_the_schema_is_no_change(bool wider)
    {
        SchemaSnapshot Sight(bool partial, params ObjectSnapshot[] objects) => TestComparison.Snapshot("APP", objects) with { Partial = partial };
        ObjectSnapshot T(string name, params string[] columns) => TestComparison.Table(name, columns.Select(c => TestComparison.Column(c, "NUMBER")));
        PlSqlObjectSummary U(string name, string status) => new("APP", name, PlSqlKind.Procedure, status);
        var few = Sight(true, T("A", "ID"));
        var all = Sight(false, T("A", "ID", "NEU"), T("B", "ID"));
        var (before, now) = wider ? (few, all) : (all, few);

        var (seen, units) = SinceLastVisit.InSameSight(before, [U("P", "VALID"), .. wider ? new PlSqlObjectSummary[0] : [U("Q", "VALID")]], now, [U("P", "INVALID"), .. wider ? [U("Q", "VALID")] : new PlSqlObjectSummary[0]]);

        Assert.Equal(["A"], SinceLastVisit.ObjectChanges(seen, now).Select(o => o.Name));
        Assert.Equal(["P"], SinceLastVisit.PlSqlChanges(units, [U("P", "INVALID"), .. wider ? [U("Q", "VALID")] : new PlSqlObjectSummary[0]]).Select(u => u.Unit.Name));
        Assert.Equal(now.Partial, seen.Partial); // taken over: the next check compares as usual
        Assert.Same(now, SinceLastVisit.InSameSight(now, [], now, []).Snapshot);
    }
}
