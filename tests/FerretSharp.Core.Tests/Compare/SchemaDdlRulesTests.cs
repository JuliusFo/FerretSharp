using FerretSharp.Core.Compare;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Tests.Compare.TestComparison;

namespace FerretSharp.Core.Tests.Compare;

/// <summary>
/// What Oracle refuses for certain and what a proposal must not hide or lose, all measured against Oracle 23 (review 3.83.0
/// schema-compare-audit; the names of the findings in the comments).
/// </summary>
public sealed class SchemaDdlRulesTests
{
    private static DdlProposal Align(ObjectSnapshot[] reference, ObjectSnapshot[] target, string referenceOwner = "ERP", string targetOwner = "ERP_TEST") =>
        SchemaDdl.Align(SchemaDiff.Compare([Snapshot(referenceOwner, reference), Snapshot(targetOwner, target)], new CompareOptions(0)), 0, 1);

    private static List<string> Runs(DdlProposal p) => p.Steps.Where(s => s.IsExecutable).Select(s => s.Sql).ToList();

    private static ColumnInfo Id(string name = "ID") => Column(name, "NUMBER", precision: 10, scale: 0, nullable: false);

    [Fact]
    public void A_changed_key_does_not_drop_the_index_of_the_new_key()
    {
        var runs = Runs(Align(
            [Table("KUNDE", [Id(), Id("NR")], [PrimaryKey("PK_KUNDE", "ID", "NR")], [UniqueIndex("ERP", "PK_KUNDE", On("ID"), On("NR"))])],
            [Table("KUNDE", [Id(), Id("NR")], [PrimaryKey("PK_KUNDE", "ID")], [UniqueIndex("ERP_TEST", "PK_KUNDE", On("ID"))])]));
        Assert.DoesNotContain(runs, s => s.StartsWith("DROP INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public void A_key_uses_the_index_the_target_has()
    {
        var runs = Runs(Align(
            [Table("KUNDE", [Id()], [PrimaryKey("PK_KUNDE", "ID")], [UniqueIndex("ERP", "UX_KUNDE", On("ID"))])],
            [Table("KUNDE", [Id()], [], [UniqueIndex("ERP_TEST", "UX_KUNDE", On("ID"))])]));
        Assert.DoesNotContain(runs, s => s.Contains("CREATE UNIQUE INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public void A_key_on_a_plain_index_gets_no_second_index()
    {
        var runs = Runs(Align([Table("T", [Id("A")], [PrimaryKey("PK_T", "A")], [Index("ERP", "IX_T_A", On("A"))])], []));
        Assert.DoesNotContain(runs, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public void A_foreign_key_goes_before_the_key_it_points_to()
    {
        ObjectSnapshot[] Side(string owner, params string[] key) =>
        [
            Table("AUFTRAG", [Id("A"), Id("B")], [PrimaryKey("PK_AUFTRAG", key)]),
            Table("POSITION", [Id("A"), Id("B")], [ForeignKey("FK_POSITION", key, new TableRef(owner, "AUFTRAG"), key)]),
        ];
        var runs = Runs(Align(Side("ERP", "A", "B"), Side("ERP_TEST", "A")));
        Assert.True(runs.FindIndex(s => s.Contains("DROP CONSTRAINT \"FK_POSITION\"")) < runs.FindIndex(s => s.Contains("DROP CONSTRAINT \"PK_AUFTRAG\"")), string.Join("\n", runs));
    }

    [Fact]
    public void Not_null_of_a_key_that_stays_is_not_taken_away()
    {
        var runs = Runs(Align([Table("T", [Column("ID", "NUMBER")])], [Table("T", [Id() with { Precision = null, Scale = null }], [PrimaryKey("PK_T", "ID")])]));
        Assert.DoesNotContain(runs, s => s.Contains("NULL", StringComparison.Ordinal));
    }

    [Fact]
    public void A_constraint_of_another_name_is_not_added_a_second_time()
    {
        var runs = Runs(Align([Table("T", [Id("A")], [Check("CK_A", "A > 0")])], [Table("T", [Id("A")], [Check("CK_B", "A > 0")])]));
        Assert.Empty(runs);
    }

    [Fact]
    public void A_check_that_may_fail_on_values_goes_in_before_the_old_one_goes()
    {
        var steps = Align([Table("T", [Id("A")], [Check("CK_A", "A > 0")])], [Table("T", [Id("A")], [Check("CK_A", "A >= 0")])]).Steps;
        Assert.Collection(steps,
            s => Assert.True(s is { Kind: DdlStepKind.AddCheck, Risk: DdlRisk.MayFailOnValues, IsExecutable: true } && s.Sql.Contains("A > 0", StringComparison.Ordinal)),
            s => Assert.EndsWith("DROP CONSTRAINT \"CK_A\"", s.Sql, StringComparison.Ordinal),
            s => Assert.EndsWith("TO \"CK_A\"", s.Sql, StringComparison.Ordinal));
    }

    /// <summary>
    /// Code review of R19, 1: the new one was only a hint (a line with only a slash, a comment with an odd line end), the drop of the
    /// old one ran all the same – and the confirmation said the old one stays.
    /// </summary>
    [Theory]
    [InlineData("A\n/\n2 > 0")]
    [InlineData("A > 0 -- alt\rneu")]
    public void Nothing_is_dropped_whose_successor_is_only_a_hint(string text)
    {
        Assert.Empty(Runs(Align([Table("T", [Id("A")], [Check("CK_A", text)])], [Table("T", [Id("A")], [Check("CK_A", "A >= 0")])])));

        ObjectSnapshot Indexed(string expression) => Table("T", [Id("A")], [], [Index("ERP", "IX_A", Expression(expression))]);
        Assert.Empty(Runs(Align([Indexed(text)], [Indexed("ABS(\"A\")")], targetOwner: "ERP")));
    }

    /// <summary>A key that has to stay keeps the foreign keys to it: dropped, they could not come back.</summary>
    [Fact]
    public void Foreign_keys_wait_for_the_key_they_point_to()
    {
        // The key's index is called like another one of the target, so the key is a hint – and with it the foreign key made anew.
        ObjectSnapshot[] Side(string owner, string[] key, params IndexInfo[] indexes) =>
        [
            Table("P", [Id("A"), Id("B"), Id("C")], [PrimaryKey("PK_P", key)], indexes),
            Table("K", [Id("A"), Id("B")], [ForeignKey("FK_K", key, new TableRef(owner, "P"), key)]),
        ];
        var proposal = Align(
            Side("ERP", ["A", "B"], UniqueIndex("ERP", "IX_P", On("A"), On("B"))),
            Side("ERP_TEST", ["A"], UniqueIndex("ERP_TEST", "PK_P", On("A")), Index("ERP_TEST", "IX_P", On("C"))));
        Assert.DoesNotContain(Runs(proposal), s => s.Contains("CONSTRAINT", StringComparison.Ordinal));
        Assert.Contains(proposal.Steps, s => !s.IsExecutable && s.Warning!.Contains("IX_P", StringComparison.Ordinal));
        Assert.Contains(Runs(proposal), s => s.StartsWith("CREATE UNIQUE INDEX", StringComparison.Ordinal)); // the next comparison finds it, and the key takes it
    }

    /// <summary>Code review of R19, 9: FK_A points elsewhere, and what it should be is there as FK_B (ORA-02275 after the drop, measured).</summary>
    [Fact]
    public void What_the_target_has_under_another_name_is_not_created_a_second_time()
    {
        var parents = new[] { "P", "Q" }.Select(n => Table(n, [Id("A")], [PrimaryKey("PK_" + n, "A")], [UniqueIndex("ERP", "PK_" + n, On("A"))])).ToArray();
        ConstraintInfo To(string name, string parent) => ForeignKey(name, ["X"], new TableRef("ERP", parent), ["A"]);
        var proposal = Align([.. parents, Table("K", [Id("X")], [To("FK_A", "P")])], [.. parents, Table("K", [Id("X")], [To("FK_A", "Q"), To("FK_B", "P")])], targetOwner: "ERP");
        Assert.Empty(Runs(proposal));
        Assert.Contains(proposal.Steps, s => s.Sql.EndsWith("RENAME CONSTRAINT \"FK_B\" TO \"FK_A\"", StringComparison.Ordinal));

        // Two names changed places: both go before either is added.
        var swapped = Runs(Align([.. parents, Table("K", [Id("X")], [To("FK_A", "P"), To("FK_B", "Q")])], [.. parents, Table("K", [Id("X")], [To("FK_A", "Q"), To("FK_B", "P")])], targetOwner: "ERP"));
        Assert.Equal(["DROP", "DROP", "ADD", "ADD"], swapped.Select(s => s.Contains(" DROP ", StringComparison.Ordinal) ? "DROP" : "ADD"));
    }

    private static ObjectSnapshot Parent(string name, params ConstraintInfo[] keys) => Table(name, [Id("A"), Id("B")], keys);

    /// <summary>
    /// Second code review of R19, 1: the old foreign key went although the new one had to fail – its table is not chosen and missing,
    /// or is there without the key (ORA-00942, ORA-02270).
    /// </summary>
    [Fact]
    public void A_foreign_key_stays_while_what_the_new_one_points_to_is_missing()
    {
        ConstraintInfo To(string parent, string column = "A") => ForeignKey("FK_T", ["X"], new TableRef("ERP", parent), [column]);
        ObjectSnapshot Child(ConstraintInfo key) => Table("T", [Id("X")], [key]);
        var (p, q) = (Parent("P", PrimaryKey("PK_P", "A")), Parent("Q", PrimaryKey("PK_Q", "A")));

        List<string> Of(ObjectSnapshot[] reference, ObjectSnapshot[] target, params string[] chosen)
        {
            var comparison = SchemaDiff.Compare([Snapshot("ERP", reference), Snapshot("ERP", target)], new CompareOptions(0));
            return Runs(SchemaDdl.Align(comparison, 0, 1, comparison.Objects.Where(o => chosen.Contains(o.Name)).ToList()));
        }

        Assert.Empty(Of([p, q, Child(To("P"))], [q, Child(To("Q"))], "T"));
        Assert.Equal(4, Of([p, q, Child(To("P"))], [q, Child(To("Q"))], "T", "P").Count); // the table, its key, the old foreign key, the new one
        Assert.Empty(Of([p, q, Child(To("P"))], [Parent("P"), q, Child(To("Q"))], "T"));
        Assert.Empty(Of([p, q, Child(To("P"))], [Parent("P", PrimaryKey("PK_P", "A") with { Enabled = false }), q, Child(To("Q"))], "T"));
        Assert.Equal(2, Of([p, q, Child(To("P"))], [p, q, Child(To("Q"))], "T").Count);
    }

    /// <summary>The columns of a foreign key may name the key's in another order (measured).</summary>
    [Fact]
    public void A_foreign_key_may_name_the_key_in_another_order()
    {
        ObjectSnapshot[] Side(params ConstraintInfo[] keys) => [Parent("P", PrimaryKey("PK_P", "A", "B")), Table("T", [Id("X"), Id("Y")], keys)];
        Assert.Single(Runs(Align(Side(ForeignKey("FK_T", ["X", "Y"], new TableRef("ERP", "P"), ["B", "A"])), Side(), targetOwner: "ERP")));
    }

    /// <summary>Second code review of R19, 1: a new key that is only a hint takes the foreign keys to it along.</summary>
    [Fact]
    public void A_foreign_key_waits_for_a_new_key_that_does_not_run()
    {
        ObjectSnapshot Child(string parent) => Table("T", [Id("X")], [ForeignKey("FK_T", ["X"], new TableRef("ERP", parent), ["A"])]);
        var q = Parent("Q", PrimaryKey("PK_Q", "A"));
        var reference = Table("P", [Id("A"), Id("B")], [PrimaryKey("PK_P", "A")], [UniqueIndex("ERP", "IX_P", On("A"))]);
        var target = Table("P", [Id("A"), Id("B")], [], [Index("ERP", "IX_P", On("B"))]); // the name of the key's index is taken
        Assert.DoesNotContain(Runs(Align([reference, q, Child("P")], [target, q, Child("Q")], targetOwner: "ERP")), s => s.Contains("CONSTRAINT", StringComparison.Ordinal));
    }

    /// <summary>Second code review of R19, 1: the key went, and the new one names a column no statement adds.</summary>
    [Fact]
    public void A_key_stays_while_a_column_of_the_new_one_is_missing()
    {
        var unread = Id("V") with { DefaultNotRead = true, Comment = "neu" };
        Assert.Empty(Runs(Align([Table("T", [Id("A"), unread], [PrimaryKey("PK_T", "A", "V")])], [Table("T", [Id("A")], [PrimaryKey("PK_T", "A")])])));
        Assert.Empty(Runs(Align([Table("T", [Id("A"), unread], [], [Index("ERP", "IX_T", On("A"), On("V"))])], [Table("T", [Id("A")], [], [Index("ERP", "IX_T", On("A"))])], targetOwner: "ERP")));
        Assert.Equal(4, Runs(Align([Table("T", [Id("A"), Id("V") with { Comment = "neu" }], [PrimaryKey("PK_T", "A", "V")])], [Table("T", [Id("A")], [PrimaryKey("PK_T", "A")])])).Count);
    }

    /// <summary>Second code review of R19, 1: two keys change columns, and a foreign key holds one of them (ORA-02261, measured).</summary>
    [Fact]
    public void Two_keys_that_change_places_wait_for_each_other()
    {
        ObjectSnapshot[] Side(string primary, string unique, string held) =>
        [
            Parent("P", PrimaryKey("PK_P", primary), Unique("UK_P", unique)),
            Table("K", [Id("X")], [ForeignKey("FK_K", ["X"], new TableRef("ERP", "P"), [held])]),
        ];
        var stays = SchemaDiff.Compare([Snapshot("ERP", Side("B", "A", "B")), Snapshot("ERP", Side("A", "B", "B"))], new CompareOptions(0));
        Assert.Empty(Runs(SchemaDdl.Align(stays, 0, 1, stays.Objects.Where(o => o.Name == "P").ToList())));

        var free = SchemaDiff.Compare([Snapshot("ERP", Side("B", "A", "B")[0]), Snapshot("ERP", Side("A", "B", "B")[0])], new CompareOptions(0));
        Assert.Equal(4, Runs(SchemaDdl.Align(free, 0, 1)).Count);
    }

    /// <summary>
    /// Second code review of R19, 2: the comment on a view that is not created failed (ORA-00942), and everything after it was missing.
    /// </summary>
    [Fact]
    public void What_belongs_to_an_object_that_is_not_created_does_not_run_either()
    {
        const string function = "WITH FUNCTION F(X NUMBER) RETURN NUMBER IS BEGIN RETURN X; END; SELECT F(ID) A FROM T";
        var view = Table("V", [Id("A") with { Comment = "Spalte" }], kind: TableKind.View) with { Definition = function, Comment = "Sicht" };
        var above = Table("W", [Id("A")], kind: TableKind.View) with { Definition = "SELECT A FROM V", DependsOn = ["V"] };
        var free = Table("X", [Id("A")], kind: TableKind.View) with { Definition = "SELECT 1 A FROM DUAL", Comment = "frei" };
        Assert.Equal(["X", "X"], Align([view, above, free], []).Steps.Where(s => s.IsExecutable).Select(s => s.Object));

        var table = Table("T", [Id("A"), Column("B", "NUMBER", @default: "1 -- alt\rneu")], [PrimaryKey("PK_T", "A")], [Index("ERP", "IX_T", On("B"))]) with { Comment = "Tabelle" };
        Assert.Empty(Runs(Align([table, Table("K", [Id("X")], [ForeignKey("FK_K", ["X"], new TableRef("ERP", "T"), ["A"])])], [Table("K", [Id("X")])])));

        // One constraint or comment that does not run keeps the table and the rest.
        var partly = table with { Columns = [Id("A"), Id("B")], Constraints = [.. table.Constraints, Check("CK_T", "A\n/\n2 > 0")] };
        Assert.Equal(4, Runs(Align([partly], [])).Count);
    }

    /// <summary>
    /// Third code review of R19, 1: an object that is a hint from the start – not created, then refused – counted as there, and so did
    /// one the target has in another letter case only.
    /// </summary>
    [Theory]
    [InlineData("external")]
    [InlineData("unread")]
    [InlineData("case")]
    public void An_object_that_is_only_a_hint_from_the_start_is_not_there(string how)
    {
        ObjectSnapshot Child(string parent) => Table("T", [Id("X")], [ForeignKey("FK_T", ["X"], new TableRef("ERP", parent), ["A"])]);
        var q = Parent("Q", PrimaryKey("PK_Q", "A"));
        var p = Parent("P", PrimaryKey("PK_P", "A"));
        p = how switch
        {
            "external" => p with { External = true },
            "unread" => p with { Columns = [.. p.Columns, Id("V") with { IsVirtual = true, DefaultNotRead = true }] },
            _ => p,
        };
        ObjectSnapshot[] target = how == "case" ? [Parent("p", PrimaryKey("PK_P", "A")), q, Child("Q")] : [q, Child("Q")];
        Assert.DoesNotContain(Runs(Align([p, q, Child("P")], target, targetOwner: "ERP")), s => s.Contains("FK_T", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_view_over_one_that_is_only_a_hint_waits(bool prebuilt)
    {
        var below = prebuilt
            ? Table("V", [Id("A")], kind: TableKind.MaterializedView) with { Definition = "SELECT 1 A FROM DUAL", MView = new MViewOptions("FORCE", "DEMAND", QueryRewrite: false, Prebuilt: true) }
            : Table("V", [Id("A")], kind: TableKind.View) with { Definition = "SELECT 4\n/\n2 A FROM DUAL" };
        var above = Table("W", [Id("A")], kind: TableKind.View) with { Definition = "SELECT A FROM V", DependsOn = ["V"] };
        Assert.Empty(Runs(Align([below, above], [])));
        Assert.Single(Runs(Align([below, above], [below]))); // it is there
    }

    /// <summary>Third code review of R19, 2 and 6: columns an expression names, as the expression has them and not as the dictionary lists them.</summary>
    [Fact]
    public void An_expression_waits_for_its_columns()
    {
        var unread = Id("N") with { DefaultNotRead = true };
        ObjectSnapshot Indexed(ColumnInfo[] columns, string expression) => Table("T", columns, [], [Index("ERP", "IX_T", Expression(expression))]);
        Assert.Empty(Runs(Align([Indexed([Id("A"), unread], "UPPER(\"N\")")], [Indexed([Id("A")], "UPPER(\"A\")")], targetOwner: "ERP")));
        Assert.Equal(2, Runs(Align([Indexed([Id("A"), unread], "UPPER(\"A\")||'N'")], [Indexed([Id("A")], "LOWER(\"A\")")], targetOwner: "ERP")).Count);

        var virtualColumn = Id("V") with { IsVirtual = true, Default = "\"A\"+\"N\"" };
        Assert.Empty(Runs(Align([Table("T", [Id("A"), unread, virtualColumn])], [Table("T", [Id("A")])])));
        Assert.Equal(2, Runs(Align([Table("T", [Id("A"), Id("N"), virtualColumn])], [Table("T", [Id("A")])])).Count);

        // ALL_CONS_COLUMNS has "ADR"."ORT" for an attribute of an object type (measured).
        var check = Check("CK_T", "\"T\".\"ADR\".\"ORT\" IS NOT NULL AND A > 0") with { Columns = ["A", "\"ADR\".\"ORT\""] };
        ColumnInfo[] columns = [Id("A"), Column("ADR", "ADR_T")];
        Assert.Single(Runs(Align([Table("T", columns, [check])], [Table("T", columns)])));
        Assert.Empty(Runs(Align([Table("T", [Id("A"), unread], [Check("CK_T", "N > 0")])], [Table("T", [Id("A")])])));
    }

    /// <summary>Third code review of R19, 4: Oracle takes a disabled foreign key to a disabled key, and refuses an enabled one (measured).</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void A_disabled_key_does_for_a_disabled_foreign_key(bool enabled, int runs)
    {
        ObjectSnapshot[] Side(params ConstraintInfo[] keys) => [Parent("P", PrimaryKey("PK_P", "A") with { Enabled = false }), Table("T", [Id("X")], keys)];
        var foreignKey = ForeignKey("FK_T", ["X"], new TableRef("ERP", "P"), ["A"]) with { Enabled = enabled };
        Assert.Equal(runs, Runs(Align(Side(foreignKey), Side(), targetOwner: "ERP")).Count);
        Assert.Equal(runs, Runs(Align(Side(foreignKey), [], targetOwner: "ERP")).Count(s => s.Contains("FK_T", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Fourth code review of R19: matched by content, the target's constraint goes for one whose name another table has there – and the
    /// new one is refused (ORA-02264, for an index ORA-00955, measured).
    /// </summary>
    [Fact]
    public void Nothing_goes_for_a_name_another_table_has()
    {
        var p = Parent("P", PrimaryKey("PK_P", "A"));
        ConstraintInfo To(string name, string delete = "NO ACTION") => ForeignKey(name, ["X"], new TableRef("ERP", "P"), ["A"], delete);
        ObjectSnapshot Child(string table, params ConstraintInfo[] keys) => Table(table, [Id("X")], keys);

        List<string> Of(ObjectSnapshot[] reference, ObjectSnapshot[] target)
        {
            var comparison = SchemaDiff.Compare([Snapshot("ERP", reference), Snapshot("ERP", target)], new CompareOptions(0));
            return Runs(SchemaDdl.Align(comparison, 0, 1, comparison.Objects.Where(o => o.Name == "T").ToList()));
        }

        Assert.Empty(Of([p, Child("T", To("FK_X", "CASCADE")), Child("U")], [p, Child("T", To("FK_OLD")), Child("U", To("FK_X"))]));
        Assert.Equal(2, Of([p, Child("T", To("FK_X", "CASCADE")), Child("U")], [p, Child("T", To("FK_OLD")), Child("U")]).Count);
        Assert.Empty(Of([Child("T", Unique("UK_X", "X")), Child("U")], [Child("T", Unique("UK_OLD", "X") with { Validated = false }), Child("U", Unique("UK_X", "X"))]));
        Assert.Empty(Of([Child("T", Check("CK_X", "X > 0")), Child("U")], [Child("T"), Child("U", Check("CK_X", "X > 1"))])); // a new one stops the rest

        ObjectSnapshot Indexed(string table, params IndexInfo[] indexes) => Table(table, [Id("X")], [], indexes);
        Assert.Empty(Of([Indexed("T", UniqueIndex("ERP", "IX_X", On("X"))), Indexed("U")], [Indexed("T", Index("ERP", "IX_OLD", On("X"))), Indexed("U", Index("ERP", "IX_X", On("X")))]));
        Assert.Equal(2, Of([Indexed("T", UniqueIndex("ERP", "IX_X", On("X"))), Indexed("U")], [Indexed("T", Index("ERP", "IX_OLD", On("X"))), Indexed("U")]).Count);

        // The index a key makes has the key's name.
        Assert.Empty(Of([Child("T", PrimaryKey("PK_X", "X")), Child("U")], [Child("T"), Indexed("U", Index("ERP", "PK_X", On("X")))]));
    }

    /// <summary>Second code review of R19, 5: a UNIQUE renamed is no primary key.</summary>
    [Fact]
    public void A_unique_in_the_place_of_the_primary_key_is_not_just_renamed()
    {
        var steps = Align([Table("T", [Id("A")], [PrimaryKey("PK_T", "A")])], [Table("T", [Id("A")], [Unique("UK_T", "A")])]).Steps;
        Assert.All(steps, s => Assert.False(s.IsExecutable));
        Assert.DoesNotContain(steps, s => s.Sql.Contains("RENAME", StringComparison.Ordinal));
        Assert.Contains("DROP CONSTRAINT \"UK_T\"", steps[0].Sql, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT \"PK_T\" PRIMARY KEY", steps[1].Sql, StringComparison.Ordinal);
    }

    /// <summary>Code review of R19, 8.</summary>
    [Fact]
    public void A_new_table_says_which_default_it_lacks_and_adds_no_check_cut_off()
    {
        var cut = Check("CK_LANG", "A IN (" + new string('1', 32767));
        var proposal = Align([Table("T", [Id("A"), Id("B") with { DefaultNotRead = true }], [cut])], []);
        var create = Assert.Single(proposal.Steps, s => s.IsExecutable);
        Assert.Contains("B", create.Warning, StringComparison.Ordinal);
        Assert.Contains("Default", create.Warning, StringComparison.Ordinal);
        Assert.Contains(proposal.Steps, s => !s.IsExecutable && s.Sql.Contains("CK_LANG", StringComparison.Ordinal));

        Assert.Empty(Runs(Align([Table("V", [Id("A"), Id("B") with { IsVirtual = true, DefaultNotRead = true }], [cut])], [])));
    }

    [Fact]
    public void The_key_of_an_index_organized_table_is_not_dropped()
    {
        var runs = Runs(Align([Table("T", [Id("A"), Id("B")], [PrimaryKey("PK_T", "A", "B")], iot: true)], [Table("T", [Id("A"), Id("B")], [PrimaryKey("PK_T", "A")], iot: true)]));
        Assert.DoesNotContain(runs, s => s.Contains("DROP CONSTRAINT", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sequence_default_in_the_own_schema_is_alike()
    {
        ObjectSnapshot Side(string owner) => Table("T", [Column("ID", "NUMBER", @default: $"\"{owner}\".\"SEQ\".\"NEXTVAL\"")]);
        Assert.Empty(Runs(Align([Side("ERP")], [Side("ERP_TEST")])));
    }

    [Fact]
    public void An_object_that_differs_is_not_called_alike()
    {
        ObjectSnapshot View(int length) => Table("V", [Column("N", "VARCHAR2", length)], kind: TableKind.View) with { Definition = "SELECT N FROM T" };
        var comparison = SchemaDiff.Compare([Snapshot("ERP", View(50)), Snapshot("ERP_TEST", View(10))], new CompareOptions(0));
        Assert.True(comparison.Objects[0].HasDifferences);
        Assert.Empty(SchemaDdl.Align(comparison, 0, 1, comparison.Objects).Unchanged);
    }

    [Fact]
    public void A_foreign_key_to_a_table_not_visible_does_not_stop_the_others()
    {
        var hidden = ForeignKey("FK_T", ["A"], new TableRef("HR", "EMP"), []) with { References = null };
        var script = Align([Table("T", [Id("A")], [hidden]), Table("U", [Id("A")])], [Table("T", [Id("A")])]).Script;
        Assert.Contains("\"U\"", script);
    }

    [Fact]
    public void A_comment_only_the_target_has_stays()
    {
        var runs = Runs(Align([Table("T", [Column("N", "VARCHAR2", 50)])], [Table("T", [Column("N", "VARCHAR2", 10, comment: "wichtig")])]));
        Assert.DoesNotContain(runs, s => s.StartsWith("COMMENT", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\r")]
    [InlineData("\u0085")]
    public void A_comment_of_a_view_never_becomes_a_statement(string lineEnd)
    {
        var view = Table("V", [Id("A")], kind: TableKind.View) with { Definition = $"SELECT A FROM T -- old{lineEnd}; DROP TABLE X" };
        var proposal = Align([view], []);
        Assert.Empty(SqlScript.Split(proposal.Script)); // a hint, commented out on every line
        Assert.Contains("ungewöhnlichen Zeilenumbruch", Assert.Single(proposal.Steps).Warning, StringComparison.Ordinal);

        // Anywhere else the text stays as Oracle has it, also in the script (A18: every such character became a line break).
        var literal = Table("V", [Id("A")], kind: TableKind.View) with { Definition = $"SELECT 'x{lineEnd}y' A FROM T" };
        Assert.Contains($"'x{lineEnd}y'", Align([literal], []).Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_with_a_function_does_not_block_the_run()
    {
        var view = Table("V", [Id("A")], kind: TableKind.View) with { Definition = "WITH FUNCTION F(X NUMBER) RETURN NUMBER IS BEGIN RETURN X; END; SELECT F(ID) A FROM T" };
        var table = Table("T", [Id("A")]);
        var proposal = Align([view, table], []);
        Assert.Single(Runs(proposal), sql => sql.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        Assert.Contains(proposal.Steps, s => s is { Object: "V", IsExecutable: false });
    }

    [Fact]
    public void Text_in_q_quotes_is_told_apart()
    {
        ObjectSnapshot Side(string text) => Table("T", [Column("A", "VARCHAR2", 20, @default: text)]);
        Assert.True(SchemaDiff.Compare([Snapshot("ERP", Side("q'[it's A]'")), Snapshot("ERP", Side("q'[it's a]'"))], new CompareOptions(0)).Objects[0].HasDifferences);
    }

    [Fact]
    public void A_column_named_like_a_function_is_told_apart()
    {
        ObjectSnapshot View(string text) => Table("V", [Column("U", "VARCHAR2", 20)], kind: TableKind.View) with { Definition = text };
        Assert.True(SchemaDiff.Compare([Snapshot("ERP", View("SELECT \"USER\" U FROM T")), Snapshot("ERP", View("SELECT USER U FROM T"))], new CompareOptions(0)).Objects[0].HasDifferences);
    }

    /// <summary>A5: an index of its own, created before the key, stays with the key gone; the key's own goes with it.</summary>
    [Fact]
    public void A_key_created_again_says_what_becomes_of_its_index()
    {
        ObjectSnapshot Side(string owner, string index, bool validated) =>
            Table("T", [Id()], [PrimaryKey("PK_T", "ID") with { Validated = validated }], [UniqueIndex(owner, index, On("ID"))]);

        Assert.Equal(
            [
                "ALTER TABLE \"ERP_TEST\".\"T\" DROP CONSTRAINT \"PK_T\" KEEP INDEX",
                "ALTER TABLE \"ERP_TEST\".\"T\" ADD CONSTRAINT \"PK_T\" PRIMARY KEY (\"ID\") ENABLE NOVALIDATE",
            ],
            Runs(Align([Side("ERP", "UX_T", validated: false)], [Side("ERP_TEST", "UX_T", validated: true)])));
    }

    [Fact]
    public void A_changed_key_takes_its_index_along_and_makes_the_new_one()
    {
        ObjectSnapshot Side(string owner, params string[] key) =>
            Table("T", [Id(), Id("NR")], [PrimaryKey("PK_T", key)], [UniqueIndex(owner, "PK_T", [.. key.Select(k => On(k))]) with { IndexType = "NORMAL/REV" }]);

        Assert.Equal(
            [
                "ALTER TABLE \"ERP_TEST\".\"T\" DROP CONSTRAINT \"PK_T\" DROP INDEX",
                "ALTER TABLE \"ERP_TEST\".\"T\" ADD CONSTRAINT \"PK_T\" PRIMARY KEY (\"ID\", \"NR\") USING INDEX (CREATE UNIQUE INDEX \"ERP_TEST\".\"PK_T\" ON \"ERP_TEST\".\"T\" (\"ID\", \"NR\") REVERSE)",
            ],
            Runs(Align([Side("ERP", "ID", "NR")], [Side("ERP_TEST", "ID")])));
    }

    /// <summary>A6: Oracle also takes an index with more columns, and one that is not unique; the key brings it along.</summary>
    [Fact]
    public void A_key_brings_along_the_wider_index_it_uses()
    {
        var runs = Runs(Align([Table("T", [Id("A"), Id("B")], [PrimaryKey("PK_T", "A")], [Index("ERP", "IX_T", On("A"), On("B"))])], []));
        Assert.EndsWith("PRIMARY KEY (\"A\") USING INDEX (CREATE INDEX \"ERP_TEST\".\"IX_T\" ON \"ERP_TEST\".\"T\" (\"A\", \"B\"))", runs[1], StringComparison.Ordinal);
        Assert.Equal(2, runs.Count);
    }

    /// <summary>A7: a foreign key this proposal leaves alone keeps Oracle from dropping the key it points to.</summary>
    [Fact]
    public void A_key_a_staying_foreign_key_points_to_is_only_a_hint()
    {
        ObjectSnapshot[] Side(string owner, bool validated) =>
        [
            Table("AUFTRAG", [Id()], [PrimaryKey("PK_AUFTRAG", "ID") with { Validated = validated }]),
            Table("POSITION", [Id()], [ForeignKey("FK_POSITION", ["ID"], new TableRef(owner, "AUFTRAG"), ["ID"])]),
        ];
        var proposal = Align(Side("ERP", validated: false), Side("ERP_TEST", validated: true));

        Assert.Empty(Runs(proposal));
        Assert.All(proposal.Steps, s => Assert.Contains("POSITION.FK_POSITION", s.Warning, StringComparison.Ordinal));
    }

    [Fact]
    public void The_index_of_a_key_that_stays_is_not_rebuilt_but_shown_and_hidden()
    {
        ObjectSnapshot Side(string owner, string type = "NORMAL", bool visible = true) =>
            Table("T", [Id()], [PrimaryKey("PK_T", "ID")], [UniqueIndex(owner, "PK_T", On("ID")) with { IndexType = type, Visible = visible }]);

        var reverse = Align([Side("ERP", "NORMAL/REV")], [Side("ERP_TEST")]);
        Assert.Empty(Runs(reverse));
        Assert.Contains("ORA-02429", reverse.Steps[0].Warning, StringComparison.Ordinal);
        Assert.Equal(["ALTER INDEX \"ERP_TEST\".\"PK_T\" INVISIBLE"], Runs(Align([Side("ERP", visible: false)], [Side("ERP_TEST")])));
    }

    /// <summary>A38: a disabled key makes no index; the one beside it vanished without a word.</summary>
    [Fact]
    public void The_index_beside_a_disabled_key_is_created()
    {
        var runs = Runs(Align([Table("T", [Id("A")], [Unique("UK_X", "A") with { Enabled = false, Validated = false }], [UniqueIndex("ERP", "UK_X", On("A"))])], [Table("T", [Id("A")])]));
        Assert.Contains("CREATE UNIQUE INDEX \"ERP_TEST\".\"UK_X\" ON \"ERP_TEST\".\"T\" (\"A\")", runs);
    }

    [Fact]
    public void A_unique_index_for_a_plain_one_may_fail_on_values()
    {
        var steps = Align([Table("T", [Id("A")], [], [UniqueIndex("ERP", "UX_A", On("A"))])], [Table("T", [Id("A")], [], [Index("ERP_TEST", "IX_A", On("A"))])]).Steps;
        Assert.Equal([DdlRisk.Safe, DdlRisk.MayFailOnValues], steps.Select(s => s.Risk));
    }

    /// <summary>C6: a primary key or index under another name is renamed by the user, never dropped.</summary>
    [Fact]
    public void Another_name_of_a_key_or_index_is_only_a_rename_hint()
    {
        var steps = Align(
            [Table("T", [Id(), Id("NR")], [PrimaryKey("PK_T", "ID")], [UniqueIndex("ERP", "PK_T", On("ID")), Index("ERP", "Ix_Nr", On("NR"))])],
            [Table("T", [Id(), Id("NR")], [PrimaryKey("T_PK", "ID")], [UniqueIndex("ERP_TEST", "T_PK", On("ID")), Index("ERP_TEST", "IX_NR", On("NR"))])]).Steps;

        Assert.All(steps, s => Assert.False(s.IsExecutable));
        Assert.Equal(3, steps.Count);
        Assert.Contains("bei gleichem Inhalt einen anderen Namen", steps[0].Warning, StringComparison.Ordinal); // A57: not "only in letter case"
        Assert.Contains("nur in anderer Schreibweise", steps.Single(s => s.Sql.Contains("Ix_Nr", StringComparison.Ordinal)).Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_invalid_on_both_sides_is_not_compiled()
    {
        ObjectSnapshot View(string text) => Table("V", [Id("A")], kind: TableKind.View) with { Definition = text, Invalid = true };
        Assert.Empty(Align([View("SELECT A FROM T")], [View("SELECT A FROM T")]).Steps);
    }

    /// <summary>A41: ADD puts the column at the end.</summary>
    [Fact]
    public void An_order_that_differs_after_adding_a_column_is_said()
    {
        var comparison = SchemaDiff.Compare(
            [Snapshot("ERP", Table("T", [Id("A"), Id("X"), Id("B")])), Snapshot("ERP_TEST", Table("T", [Id("A"), Id("B")]))], new CompareOptions(0, ColumnOrder: true));
        Assert.Contains(SchemaDdl.Align(comparison, 0, 1).Steps, s => s.Sql.Contains("(A, X, B)", StringComparison.Ordinal));
    }

    /// <summary>A41: without a reference the left side names the row, and the other case stood at the other side.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void A_view_column_in_another_case_replaces_the_view_from_either_side(int reference, int target)
    {
        ObjectSnapshot View(string column) => Table("V", [Id(column)], kind: TableKind.View) with { Definition = "SELECT A FROM T" };
        var comparison = SchemaDiff.Compare([Snapshot("ERP", View("A")), Snapshot("ERP_TEST", View("a"))], new CompareOptions());
        Assert.StartsWith("CREATE OR REPLACE VIEW", Assert.Single(SchemaDdl.Align(comparison, reference, target).Steps).Sql, StringComparison.Ordinal);
    }

    /// <summary>A17: a plain table of that name would be empty and look alike.</summary>
    [Fact]
    public void An_external_table_is_only_a_hint()
    {
        var external = Table("X", [Id("A")]) with { External = true };
        Assert.False(Assert.Single(Align([external], []).Steps).IsExecutable);
        Assert.False(Assert.Single(Align([external], [Table("X", [Id("A")])]).Steps).IsExecutable);
    }

    /// <summary>A13: a side read by a user without rights on every table.</summary>
    [Fact]
    public void The_script_says_that_a_side_may_not_show_everything()
    {
        var comparison = SchemaDiff.Compare([Snapshot("ERP", Table("T", [Id("A")])), Snapshot("ERP_TEST") with { Partial = true }], new CompareOptions(0));
        Assert.Contains("-- ERP_TEST (Seite 2) wurde mit einem User gelesen", SchemaDdl.Align(comparison, 0, 1).Script, StringComparison.Ordinal);
    }

    /// <summary>A14: Oracle calls the column nullable, so the rule must show as a check.</summary>
    [Fact]
    public void Not_null_without_validating_the_rows_is_a_difference()
    {
        ObjectSnapshot Side(bool nullable, params ConstraintInfo[] checks) => Table("T", [Column("ID", "NUMBER", nullable: nullable)], checks);
        var rule = Check("SYS_C1", "\"ID\" IS NOT NULL") with { Validated = false };

        Assert.Equal(["ALTER TABLE \"ERP_TEST\".\"T\" ADD CHECK (\"ID\" IS NOT NULL) ENABLE NOVALIDATE"], Runs(Align([Side(true, rule)], [Side(true)])));
        Assert.Empty(Align([Side(false, rule with { Validated = true })], [Side(false)]).Steps); // the column says it already
    }

    /// <summary>A40: a side that is not known hides nothing between the others.</summary>
    [Fact]
    public void Sides_that_are_known_are_compared_next_to_an_unknown_one()
    {
        ObjectSnapshot View(string text, bool cut = false) => Table("V", [Id("A")], kind: TableKind.View) with { Definition = text, DefinitionTruncated = cut };
        var row = SchemaDiff.Compare(
            [Snapshot("ERP", View("SELECT A FROM T", cut: true)), Snapshot("ERP", View("SELECT A FROM T")), Snapshot("ERP", View("SELECT A FROM U"))], new CompareOptions(0)).Objects[0];

        Assert.Equal([CellState.Unknown, CellState.Different, CellState.Different], row.Children[0].Cells.Select(c => c.State));
    }

    /// <summary>A43: a default that was not read is not "no default".</summary>
    [Fact]
    public void A_default_that_was_not_read_is_not_compared()
    {
        var unread = Column("N", "NUMBER") with { DefaultNotRead = true };
        var comparison = SchemaDiff.Compare([Snapshot("ERP", Table("T", [unread])), Snapshot("ERP_TEST", Table("T", [Column("N", "NUMBER", @default: "1")]))], new CompareOptions(0));
        Assert.Equal(CellState.Unknown, comparison.Objects[0].Children[0].Cells[0].State);
        Assert.False(comparison.Objects[0].HasDifferences);
    }
}
