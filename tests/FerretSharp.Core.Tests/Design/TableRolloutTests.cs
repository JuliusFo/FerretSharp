using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.Design;

public class TableRolloutTests
{
    private static readonly ColumnInfo Id = new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1);
    private static readonly ColumnInfo Name = new("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2);
    private static readonly ColumnInfo Kunde = new("KUNDE_ID", "NUMBER", null, false, 10, 0, true, false, null, 3);

    private static TableDetails Table(string owner, params ColumnInfo[] columns) =>
        new(new TableSummary(owner, "PROJEKT", TableKind.Table), columns, ["ID"], [], false);

    private static readonly TableDetails Dev = Table("DEV", Id, Name, Kunde);

    private static ColumnInfo Budget(bool nullable = true, string? @default = null, int precision = 12, int scale = 2) =>
        new("BUDGET", "NUMBER", null, false, precision, scale, nullable, false, @default, 0);

    private static TableDraft Draft(TableDetails table, params ColumnDraft[] changes)
    {
        var columns = table.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? new ColumnDraft(c.Name, c)).ToList();
        columns.AddRange(changes.Where(d => d.IsNew));
        return new TableDraft(columns);
    }

    private static TableChange Change(params ColumnDraft[] changes) => new(Dev, [], Draft(Dev, changes));

    private static DesignPlan PlanOn(TableDetails target, RolloutDraft laid, IReadOnlyList<ConstraintInfo>? constraints = null) =>
        TableDesign.Plan(new DesignContext(target, constraints ?? [], [], []), laid.Draft!, DataFacts.None);

    private static ConstraintInfo Check(string name, string condition, bool generated = false) =>
        new(name, ConstraintType.Check, [], condition, null, [], null, true, true, false, false, generated);

    // --- Reach ------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_new_column_with_null_or_a_default_extends()
    {
        Assert.Equal(ChangeReach.Extending, Change(new ColumnDraft(null, Budget())).Reach);
        Assert.Equal(ChangeReach.Extending, Change(new ColumnDraft(null, Budget(nullable: false, @default: "0"))).Reach);
    }

    [Fact]
    public void A_new_mandatory_column_without_default_changes()
    {
        Assert.Equal(ChangeReach.Changing, Change(new ColumnDraft(null, Budget(nullable: false))).Reach);
    }

    [Fact]
    public void A_longer_column_and_a_comment_extend()
    {
        Assert.Equal(ChangeReach.Extending, Change(new ColumnDraft("NAME", Name with { Length = 100 })).Reach);
        Assert.Equal(ChangeReach.Extending, Change(new ColumnDraft("ID", Id with { Precision = 12 })).Reach);
        Assert.Equal(ChangeReach.Extending, Change(new ColumnDraft("NAME", Name with { Comment = "Projektname" })).Reach);
    }

    [Theory]
    [InlineData("shorter")]
    [InlineData("decimals")]
    [InlineData("not null")]
    [InlineData("default")]
    [InlineData("renamed")]
    [InlineData("other type")]
    [InlineData("unconstrained")] // NUMBER(10) → NUMBER takes decimals too (review WP-105)
    public void Changing_an_existing_column_otherwise_changes(string how)
    {
        var draft = how switch
        {
            "shorter" => new ColumnDraft("NAME", Name with { Length = 20 }),
            "decimals" => new ColumnDraft("ID", Id with { Precision = 12, Scale = 2 }),
            "not null" => new ColumnDraft("NAME", Name with { Nullable = false }),
            "default" => new ColumnDraft("NAME", Name with { Default = "'x'" }),
            "renamed" => new ColumnDraft("NAME", Name with { Name = "TITEL" }),
            "unconstrained" => new ColumnDraft("ID", Id with { Precision = null, Scale = null }),
            _ => new ColumnDraft("NAME", Name with { DataType = "CLOB", Length = null }),
        };

        Assert.Equal(ChangeReach.Changing, Change(draft).Reach);
    }

    [Fact]
    public void Dropping_a_column_changes()
    {
        Assert.Equal(ChangeReach.Changing, Change(new ColumnDraft("NAME", Name, Dropped: true)).Reach);
    }

    [Fact]
    public void A_constraint_on_an_existing_table_changes()
    {
        var draft = Draft(Dev) with
        {
            AddedConstraints = [new ConstraintDraft("FK_PROJEKT_KUNDE", ConstraintType.ForeignKey, ["KUNDE_ID"], References: new TableRef("DEV", "KUNDE"), ReferencedColumns: ["ID"])],
        };

        Assert.Equal(ChangeReach.Changing, new TableChange(Dev, [], draft).Reach);
    }

    [Fact]
    public void A_new_table_extends_with_its_constraints()
    {
        var draft = new TableDraft([new ColumnDraft(null, Id)])
        {
            AddedConstraints = [new ConstraintDraft("CK_X", ConstraintType.Check, [], Condition: "ID > 0")],
        };
        var change = new TableChange(Table("DEV"), [], draft, new NewTable("DEV", "PROJEKT"));

        Assert.Equal(ChangeReach.Extending, change.Reach);
    }

    // --- Onto -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_column_missing_there_is_added_in_the_targets_schema()
    {
        var test = Table("TEST", Id, Name, Kunde);

        var laid = TableRollout.Onto(Change(new ColumnDraft(null, Budget())), test, []);
        var plan = PlanOn(test, laid);

        Assert.Empty(laid.Conflicts);
        Assert.Empty(laid.Differences);
        Assert.Equal(["ALTER TABLE \"TEST\".\"PROJEKT\" ADD (\"BUDGET\" NUMBER(12,2))"], plan.Statements);
        Assert.Equal(ChangeReach.Extending, TableRollout.Reach(test, [], laid.Draft!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Freigegeben")] // the comment there stays – the change gave none (review WP-105)
    public void A_column_there_already_leaves_nothing_to_do(string? commentThere)
    {
        var test = Table("TEST", Id, Name, Kunde, Budget() with { Position = 4, Comment = commentThere });

        var laid = TableRollout.Onto(Change(new ColumnDraft(null, Budget())), test, []);

        Assert.Empty(laid.Differences);
        Assert.Empty(PlanOn(test, laid).Statements);
    }

    [Fact]
    public void A_column_there_with_another_type_is_a_difference_and_made_like_the_new_one()
    {
        // Its comment there stays and is no difference – the change gives none (review WP-105).
        var test = Table("TEST", Id, Name, Kunde, Budget(precision: 10, scale: 0) with { Position = 4, Comment = "Freigegeben" });

        var laid = TableRollout.Onto(Change(new ColumnDraft(null, Budget())), test, []);

        Assert.Equal(["BUDGET ist dort NUMBER(10), nicht NUMBER(12,2)."], laid.Differences);
        Assert.Equal(["ALTER TABLE \"TEST\".\"PROJEKT\" MODIFY (\"BUDGET\" NUMBER(12,2))"], PlanOn(test, laid).Statements);
        Assert.Equal(ChangeReach.Changing, TableRollout.Reach(test, [], laid.Draft!)); // gets decimals there
    }

    [Fact]
    public void Only_what_the_change_touched_is_carried_over()
    {
        // The comment changed here; there the column is longer – it stays so.
        var test = Table("TEST", Id, Name with { Length = 200 }, Kunde);

        var laid = TableRollout.Onto(Change(new ColumnDraft("NAME", Name with { Comment = "Projektname" })), test, []);

        Assert.Equal(["COMMENT ON COLUMN \"TEST\".\"PROJEKT\".\"NAME\" IS 'Projektname'"], PlanOn(test, laid).Statements);
    }

    [Fact]
    public void A_longer_column_that_is_longer_there_is_a_difference_and_would_shorten()
    {
        var test = Table("TEST", Id, Name with { Length = 200 }, Kunde);

        var laid = TableRollout.Onto(Change(new ColumnDraft("NAME", Name with { Length = 100 })), test, []);

        Assert.Equal(["NAME ist dort VARCHAR2(200 CHAR), nicht VARCHAR2(50 CHAR)."], laid.Differences);
        Assert.Equal(ChangeReach.Changing, TableRollout.Reach(test, [], laid.Draft!));
    }

    /// <summary>A rename (false) or a dropped column (true) done there already: no conflict, no statement (review 3.75.0, C13).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_done_there_already_is_no_conflict_and_no_statement(bool dropped)
    {
        var test = dropped ? Table("TEST", Id, Kunde) : Table("TEST", Id, Name with { Name = "TITEL" }, Kunde);
        var column = dropped ? new ColumnDraft("NAME", Name, Dropped: true) : new ColumnDraft("NAME", Name with { Name = "TITEL" });

        var laid = TableRollout.Onto(Change(column), test, []);

        Assert.Empty(laid.Conflicts);
        Assert.Empty(PlanOn(test, laid).Statements);
    }

    [Fact]
    public void A_column_the_change_alters_but_that_is_missing_there_is_a_conflict()
    {
        var test = Table("TEST", Id, Kunde);

        var laid = TableRollout.Onto(Change(new ColumnDraft("NAME", Name with { Length = 100 })), test, []);

        Assert.Equal(["Die Spalte NAME fehlt dort."], laid.Conflicts);
    }

    [Fact]
    public void A_foreign_key_to_a_table_of_the_same_schema_refers_to_the_targets_schema()
    {
        var test = Table("TEST", Id, Name, Kunde);
        var change = new TableChange(Dev, [], Draft(Dev) with
        {
            AddedConstraints = [new ConstraintDraft("FK_PROJEKT_KUNDE", ConstraintType.ForeignKey, ["KUNDE_ID"], References: new TableRef("DEV", "KUNDE"), ReferencedColumns: ["ID"], WithIndex: false)],
        });

        var laid = TableRollout.Onto(change, test, []);

        Assert.Equal(new TableRef("TEST", "KUNDE"), Assert.Single(laid.Draft!.AddedConstraints).References);
    }

    [Fact]
    public void A_constraint_there_already_is_not_added_again()
    {
        var test = Table("TEST", Id, Name, Kunde);
        var change = new TableChange(Dev, [], Draft(Dev) with { AddedConstraints = [new ConstraintDraft("CK_NAME", ConstraintType.Check, [], Condition: "NAME IS NOT NULL")] });

        Assert.Empty(TableRollout.Onto(change, test, [Check("CK_NAME", "NAME IS NOT NULL")]).Draft!.AddedConstraints);
        Assert.Equal(["Den Constraint CK_NAME gibt es dort schon, er prüft etwas anderes."], TableRollout.Onto(change, test, [Check("CK_NAME", "NAME <> 'x'")]).Conflicts);
    }

    [Fact]
    public void A_constraint_Oracle_named_is_found_there_by_what_it_checks()
    {
        var test = Table("TEST", Id, Name, Kunde);
        var change = new TableChange(Dev, [Check("SYS_C001", "ID > 0", generated: true)], Draft(Dev) with { DroppedConstraints = ["SYS_C001"] });

        var laid = TableRollout.Onto(change, test, [Check("SYS_C777", "ID > 0", generated: true)]);

        Assert.Equal(["SYS_C777"], laid.Draft!.DroppedConstraints);
        Assert.Empty(laid.Differences);
    }

    [Fact]
    public void A_dropped_constraint_Oracle_named_that_is_written_otherwise_there_is_named_not_taken_as_done()
    {
        var test = Table("TEST", Id, Name, Kunde);
        var before = Check("SYS_C001", "ID > 0", generated: true) with { Columns = ["ID"] };
        var change = new TableChange(Dev, [before], Draft(Dev) with { DroppedConstraints = ["SYS_C001"] });

        var laid = TableRollout.Onto(change, test, [Check("SYS_C777", "id>0", generated: true) with { Columns = ["ID"] }]);

        Assert.Empty(laid.Draft!.DroppedConstraints);
        Assert.Equal(["SYS_C001 ist dort nach seinem Inhalt nicht zu finden, auf denselben Spalten steht aber SYS_C777 – ist es derselbe, im Schema-Vergleich löschen."],
            laid.Differences);
    }

    [Fact]
    public void An_edit_done_there_already_is_left_out_and_one_missing_there_is_a_conflict()
    {
        var change = new TableChange(Dev, [Check("CK_ID", "ID > 0")], Draft(Dev) with { ChangedConstraints = [new ConstraintEdit("CK_ID", "CK_ID", "ID >= 0")] });

        Assert.Empty(TableRollout.Onto(change, Dev with { Table = Dev.Table with { Owner = "TEST" } }, [Check("CK_ID", "ID >= 0")]).Draft!.ChangedConstraints);
        Assert.Single(TableRollout.Onto(change, Dev, [Check("CK_ID", "ID > 0")]).Draft!.ChangedConstraints);
        Assert.Equal(["Der Constraint CK_ID fehlt dort."], TableRollout.Onto(change, Dev, []).Conflicts);
    }

    [Fact]
    public void A_new_table_there_already_is_done_or_different()
    {
        var change = new TableChange(Table("DEV"), [], new TableDraft([new ColumnDraft(null, Id), new ColumnDraft(null, Name)]), new NewTable("DEV", "PROJEKT"));

        var same = TableRollout.Onto(change, Table("TEST", Id, Name), []);
        var other = TableRollout.Onto(change, Table("TEST", Id), []);

        Assert.Empty(PlanOn(Table("TEST", Id, Name), same).Steps); // nothing left to do
        Assert.Empty(same.Differences);
        Assert.Equal(["Die Tabelle gibt es dort schon mit anderen Spalten – angleichen im Schema-Vergleich."], other.Differences);
    }

    // --- Done there already (review 3.83.0 table-design, A3, A7, A8) ----------------------------------------------------

    private static readonly TableRef KundeRef = new("DEV", "KUNDE");

    private static ConstraintInfo Info(string name, ConstraintType type, string[] columns, TableRef? references = null, bool generated = false, string? condition = null) =>
        new(name, type, columns, condition, references, references is null ? [] : ["ID"], null, true, true, false, false, generated);

    private static readonly ConstraintInfo[] DevConstraints =
        [Info("PK_PROJEKT", ConstraintType.PrimaryKey, ["ID"]), Info("UK_PROJEKT", ConstraintType.Unique, ["NAME"]), Info("SYS_C1", ConstraintType.Check, ["KUNDE_ID"], generated: true, condition: "KUNDE_ID > 0"),
            Info("CK_NAME", ConstraintType.Check, ["NAME"], condition: "NAME <> 'x'"), Info("FK_LAND", ConstraintType.ForeignKey, ["ID"], new TableRef("DEV", "LAND"))];

    public static TheoryData<string> Kinds => ["replaced column", "drop and rename onto it", "swap", "chain", "identity", "default taken away", "float", "default on null",
        "key moved", "generated check edited", "generated check edited, column renamed", "foreign key with index", "constraint and column renamed",
        "check edited", "generated check edited and named", "same type anew, with comment and check", "drop, rename onto it and a new one", "longer chain", "foreign key edited",
        "primary key dropped", "not on null any more"];

    private static TableChange Made(string kind)
    {
        ColumnDraft Renamed(ColumnInfo c, string to) => new(c.Name, c with { Name = to });
        var draft = kind switch
        {
            "replaced column" => Draft(Dev, new ColumnDraft("NAME", Name, Dropped: true), new ColumnDraft(null, Name with { DataType = "NUMBER", Length = null, Precision = 5 })) with { DroppedConstraints = ["UK_PROJEKT"] },
            "drop and rename onto it" => Draft(Dev, new ColumnDraft("KUNDE_ID", Kunde, Dropped: true), Renamed(Name, "KUNDE_ID")),
            "swap" => Draft(Dev, Renamed(Name, "KUNDE_ID"), Renamed(Kunde, "NAME")),
            "chain" => Draft(Dev, Renamed(Name, "KUNDE_ID"), Renamed(Kunde, "KUNDE_NR")),
            "identity" => Draft(Dev, new ColumnDraft(null, new ColumnInfo("NR", "NUMBER", null, false, null, null, false, true, null, 0))),
            "default taken away" => Draft(Dev, new ColumnDraft("NAME", Name with { Default = null })),
            "float" => Draft(Dev, new ColumnDraft(null, new ColumnInfo("F", "FLOAT", null, false, null, null, true, false, null, 0))),
            "default on null" => Draft(Dev, new ColumnDraft(null, Budget(@default: "0") with { DefaultOnNull = true })),
            "key moved" => Draft(Dev) with { DroppedConstraints = ["UK_PROJEKT"], AddedConstraints = [new ConstraintDraft("UK_PROJEKT", ConstraintType.Unique, ["NAME", "KUNDE_ID"])] },
            "generated check edited" => Draft(Dev) with { ChangedConstraints = [new ConstraintEdit("SYS_C1", "SYS_C1", "KUNDE_ID > 1")] },
            "generated check edited, column renamed" => Draft(Dev, Renamed(Kunde, "KUNDE_NR")) with { ChangedConstraints = [new ConstraintEdit("SYS_C1", "SYS_C1", "KUNDE_NR > 1")] },
            "check edited" => Draft(Dev) with { ChangedConstraints = [new ConstraintEdit("CK_NAME", "CK_NAME", "NAME <> 'y'")] },
            "generated check edited and named" => Draft(Dev) with { ChangedConstraints = [new ConstraintEdit("SYS_C1", "CK_K", "KUNDE_ID > 1")] },
            "same type anew, with comment and check" => Draft(Dev, new ColumnDraft("KUNDE_ID", Kunde, Dropped: true), new ColumnDraft(null, Kunde with { Default = "0", Nullable = false, Comment = "neu" })) with
            {
                AddedConstraints = [new ConstraintDraft("CK_K", ConstraintType.Check, [], "KUNDE_ID < 5"), new ConstraintDraft("", ConstraintType.Check, [], "KUNDE_ID > 1")],
            },
            "drop, rename onto it and a new one" => Draft(Dev, new ColumnDraft("KUNDE_ID", Kunde, Dropped: true), Renamed(Name, "KUNDE_ID"), new ColumnDraft(null, Name with { Length = 20 })),
            "longer chain" => Draft(Dev, Renamed(Id, "NAME"), Renamed(Name, "KUNDE_ID"), Renamed(Kunde, "KUNDE_NR"), new ColumnDraft(null, Id with { DataType = "DATE", Precision = null, Scale = null, Nullable = true })),
            "primary key dropped" => Draft(Dev) with { DroppedConstraints = ["PK_PROJEKT"] },
            "not on null any more" => Draft(Dev, new ColumnDraft("NAME", Name with { Default = "'x'", Nullable = false })),
            "foreign key edited" => Draft(Dev) with { ChangedConstraints = [new ConstraintEdit("FK_LAND", "FK_LAND", DeleteRule: "CASCADE")] },
            "foreign key with index" => Draft(Dev) with { AddedConstraints = [new ConstraintDraft("FK_K", ConstraintType.ForeignKey, ["KUNDE_ID"], References: KundeRef, ReferencedColumns: ["ID"])] },
            _ => Draft(Dev, Renamed(Name, "TITEL")) with { ChangedConstraints = [new ConstraintEdit("UK_PROJEKT", "UK_TITEL")] },
        };
        var before = kind switch
        {
            "default taken away" => Dev with { Columns = [Id, Name with { Default = "'x'" }, Kunde] },
            "not on null any more" => Dev with { Columns = [Id, Name with { Default = "'x'", DefaultOnNull = true, Nullable = false }, Kunde] },
            _ => Dev,
        };
        return new TableChange(before, DevConstraints, draft);
    }

    private static (DesignPlan Plan, TableDraft Draft) Laid(TableChange change, SimulatedTable there)
    {
        var laid = TableRollout.Onto(change, there.Table, there.Constraints, there.Indexes);
        Assert.Empty(laid.Conflicts);
        return (TableDesign.Plan(there.Context, laid.Draft!, DataFacts.None), laid.Draft!);
    }

    /// <summary>
    /// The run there, then the check after it: nothing is left. "Drop and create anew" was planned a second time and dropped the
    /// new column with the rows filled meanwhile; an identity or a default taken away was never done.
    /// </summary>
    [Theory, MemberData(nameof(Kinds))]
    public void A_change_that_ran_there_leaves_nothing_to_run(string kind)
    {
        var change = Made(kind);
        var test = new SimulatedTable(change.Before with { Table = change.Before.Table with { Owner = "TEST" } }, DevConstraints, []);
        var (plan, draft) = Laid(change, test);
        Assert.Empty(plan.Problems);
        Assert.NotEmpty(plan.Steps);
        foreach (var step in plan.Steps)
        {
            test.Run(step, draft);
        }

        var after = Laid(change, test).Plan;
        Assert.Empty(after.Statements);
        Assert.Empty(after.Problems); // an identity column there was "only created new"
    }

    /// <summary>
    /// Stopped after any step, the rest is worked out against what is there: it runs through, and the table is what the whole
    /// change makes of it – no column is dropped twice. Not for a foreign key dropped and not added again: that it was there
    /// only the run itself knows, a conflict says it is missing.
    /// </summary>
    public static TheoryData<string> Stoppable => [.. Kinds.Select(k => k.Data).Where(k => k != "foreign key edited")];

    [Theory, MemberData(nameof(Stoppable))]
    public void A_change_that_stopped_there_goes_on_with_the_rest(string kind)
    {
        var change = Made(kind);
        SimulatedTable There() => new(change.Before with { Table = change.Before.Table with { Owner = "TEST" } }, DevConstraints, []);
        var (whole, draft) = Laid(change, There());
        for (var stop = 1; stop < whole.Steps.Count; stop++)
        {
            var there = There();
            foreach (var step in whole.Steps.Take(stop))
            {
                there.Run(step, draft);
            }

            var (rest, left) = Laid(change, there);
            Assert.Empty(rest.Problems);
            Assert.Equal(whole.Steps.Skip(stop).Count(s => s.Kind == DdlStepKind.DropColumn), rest.Steps.Count(s => s.Kind == DdlStepKind.DropColumn));
            foreach (var step in rest.Steps)
            {
                there.Run(step, left);
            }

            Assert.Empty(Laid(change, there).Plan.Statements);
        }
    }

    /// <summary>Review 3.83.0 table-design, C5: each was left out without a word when broken.</summary>
    [Fact]
    public void What_does_not_fit_there_is_a_conflict_and_owner_and_semantics_are_carried_over()
    {
        var renamed = new TableChange(Dev, [], Draft(Dev, new ColumnDraft("NAME", Name with { Name = "TITEL" })));
        Assert.Contains("TITEL", Assert.Single(TableRollout.Onto(renamed, Table("TEST", Id, Name, Name with { Name = "TITEL" }), []).Conflicts), StringComparison.Ordinal);

        var bytes = Dev with { Columns = [Id, Name with { CharSemantics = false }, Kunde] };
        var chars = new TableChange(bytes, [], Draft(bytes, new ColumnDraft("NAME", Name)));
        Assert.True(TableRollout.Onto(chars, bytes, []).Draft!.Columns[1].Column.CharSemantics);

        var fk = new ConstraintDraft("FK_K", ConstraintType.ForeignKey, ["KUNDE_ID"], References: KundeRef, ReferencedColumns: ["ID"], DeleteRule: "CASCADE");
        var there = Info("FK_K", ConstraintType.ForeignKey, ["KUNDE_ID"], new TableRef("TEST", "KUNDE"));
        Assert.Single(TableRollout.Onto(new TableChange(Dev, [], Draft(Dev) with { AddedConstraints = [fk] }), Table("TEST", Id, Name, Kunde), [there]).Conflicts);

        var created = new TableChange(Table("DEV"), [], new TableDraft([new ColumnDraft(null, Kunde)]) { AddedConstraints = [fk, fk with { Name = "FK_S", References = new TableRef("SHARED", "LAND") }] },
            new NewTable("DEV", "PROJEKT"));
        Assert.Equal([new TableRef("TEST", "KUNDE"), new TableRef("SHARED", "LAND")], TableRollout.NewOnto(created, "TEST", null, null).Draft.AddedConstraints.Select(c => c.References));
    }

    [Fact]
    public void A_column_replaced_by_one_that_is_neither_there_is_a_conflict_not_a_drop()
    {
        var there = Table("TEST", Id, Name with { DataType = "DATE", Length = null }, Kunde);

        var laid = TableRollout.Onto(Made("replaced column"), there, []);

        Assert.StartsWith("NAME ist vor der Änderung eine andere Spalte als danach", Assert.Single(laid.Conflicts), StringComparison.Ordinal);
        Assert.DoesNotContain(laid.Draft!.Columns, c => c.Dropped);
    }

    /// <summary>Code review: each was taken as done, or as to do, where neither could be told – a column with its data was dropped or kept.</summary>
    [Fact]
    public void Where_the_names_do_not_tell_how_far_the_target_is_nothing_is_planned_for_them()
    {
        RolloutDraft On(TableDraft draft, params ColumnInfo[] there) => TableRollout.Onto(new TableChange(Dev, [], draft), Table("TEST", there), []);
        var onto = Draft(Dev, new ColumnDraft("KUNDE_ID", Kunde, Dropped: true), new ColumnDraft("NAME", Name with { Name = "KUNDE_ID" }));

        Assert.StartsWith("KUNDE_ID ist vor", Assert.Single(On(onto, Id, Kunde).Conflicts), StringComparison.Ordinal); // never had NAME: this is the old one
        Assert.Empty(On(onto, Id, Name with { Name = "KUNDE_ID" }).Conflicts); // ran

        var alike = Kunde with { Name = "NAME" };
        var both = new TableChange(Dev with { Columns = [Id, alike, Kunde] }, [],
            new TableDraft([new ColumnDraft("ID", Id), new ColumnDraft("KUNDE_ID", Kunde, Dropped: true), new ColumnDraft("NAME", Kunde), new ColumnDraft(null, alike)]));
        var laid = TableRollout.Onto(both, Table("TEST", Id, alike, Kunde), []);
        Assert.Single(laid.Conflicts);
        Assert.DoesNotContain(laid.Draft!.Columns, c => c.Dropped || c.IsNew);

        var chain = Draft(Dev, new ColumnDraft("NAME", Name with { Name = "KUNDE_ID" }), new ColumnDraft("KUNDE_ID", Kunde with { Name = "KUNDE_NR" }));
        Assert.Equal(["Dort gibt es KUNDE_ID und KUNDE_NR – welche ist gemeint?"], On(chain, Id, Name, Kunde, Kunde with { Name = "KUNDE_NR" }).Conflicts);
    }

    /// <summary>Code review: the dictionary names a check's columns, the draft mostly none – a whole table was a conflict, an unnamed check came twice.</summary>
    [Theory]
    [InlineData("CK_X")]
    [InlineData("")]
    public void A_new_table_there_with_its_check_is_done(string name)
    {
        var change = new TableChange(Table("DEV"), [], new TableDraft([new ColumnDraft(null, Id), new ColumnDraft(null, Kunde)])
        {
            AddedConstraints = [new ConstraintDraft("PK_PROJEKT", ConstraintType.PrimaryKey, ["ID"]), new ConstraintDraft(name, ConstraintType.Check, [], "KUNDE_ID > 0")],
        }, new NewTable("DEV", "PROJEKT"));
        var there = new SimulatedTable(Table("TEST", Id, Kunde),
            [Info("PK_PROJEKT", ConstraintType.PrimaryKey, ["ID"]), Info(name.Length > 0 ? name : "SYS_C9", ConstraintType.Check, ["KUNDE_ID"], generated: name.Length == 0, condition: "KUNDE_ID > 0")], []);

        Assert.Empty(Laid(change, there).Plan.Statements);
    }

    [Fact]
    public void A_renamed_column_there_tells_its_audit_table_of_the_rename()
    {
        var there = Table("TEST", Id, Name with { Name = "TITEL" }, Kunde);

        var laid = TableRollout.Onto(new TableChange(Dev, [], Draft(Dev, new ColumnDraft("NAME", Name with { Name = "TITEL" }))), there, []);

        Assert.Equal("TITEL", laid.Draft!.EarlierRenames["NAME"]);
        Assert.Equal("TITEL", FerretSharp.Core.Audit.AuditPlanner.After(laid.Draft!).Renamed["NAME"]);
    }

    /// <summary>A7: a run that stopped after CREATE TABLE counted as "there already", its keys and indexes never came.</summary>
    [Fact]
    public void A_new_table_there_without_its_key_and_foreign_key_gets_them()
    {
        var draft = new TableDraft([new ColumnDraft(null, Id with { Nullable = true }), new ColumnDraft(null, Kunde with { Comment = "Kunde" })])
        {
            AddedConstraints =
            [
                new ConstraintDraft("PK_PROJEKT", ConstraintType.PrimaryKey, ["ID"]),
                new ConstraintDraft("FK_K", ConstraintType.ForeignKey, ["KUNDE_ID"], References: KundeRef, ReferencedColumns: ["ID"]),
            ],
        };
        var change = new TableChange(Table("DEV"), [], draft, new NewTable("DEV", "PROJEKT"));
        var there = new SimulatedTable(Table("TEST", Id with { Nullable = true }, Kunde) with { PrimaryKey = [] }, [], []);

        var (rest, left) = Laid(change, there);

        Assert.Equal(["ADD CONSTRAINT \"PK_PROJEKT\"", "ADD CONSTRAINT \"FK_K\"", "CREATE INDEX", "COMMENT ON COLUMN"],
            rest.Statements.Zip(["ADD CONSTRAINT \"PK_PROJEKT\"", "ADD CONSTRAINT \"FK_K\"", "CREATE INDEX", "COMMENT ON COLUMN"]).Select(s => s.First.Contains(s.Second, StringComparison.Ordinal) ? s.Second : s.First));
        Assert.Contains("REFERENCES \"TEST\".\"KUNDE\"", rest.Statements[1], StringComparison.Ordinal);
        foreach (var step in rest.Steps)
        {
            there.Run(step, left);
        }

        Assert.Empty(Laid(change, there).Plan.Statements);
    }

    [Fact]
    public void What_the_change_overwrites_there_is_named()
    {
        var change = new TableChange(Dev, [], Draft(Dev, new ColumnDraft("NAME", Name with { Default = "'neu'", Comment = "Neu" })));

        var laid = TableRollout.Onto(change, Table("TEST", Id, Name with { Default = "'eigen'", Comment = "Eigener" }, Kunde), []);

        Assert.Equal(2, laid.Differences.Count);
        Assert.Contains("'eigen'", laid.Differences[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_mandatory_column_with_default_null_changes() => // every INSERT must fill it (A40)
        Assert.Equal(ChangeReach.Changing, Change(new ColumnDraft(null, Budget(nullable: false, @default: "NULL"))).Reach);

    // --- SameAs (WP-118) -----------------------------------------------------------------------------------------------

    [Fact]
    public void A_draft_built_again_item_by_item_is_the_same_and_an_edit_is_not()
    {
        static TableDraft Build(string condition, string column = "ID") => Draft(Dev, new ColumnDraft(null, Budget())) with
        {
            AddedConstraints = [new ConstraintDraft("CK_BUDGET", ConstraintType.Check, [column], condition)],
            DroppedConstraints = ["CK_OLD"],
            ChangedConstraints = [new ConstraintEdit("CK_ID", "CK_ID2")],
        };

        Assert.True(Build("BUDGET > 0").SameAs(Build("BUDGET > 0"))); // other lists, same items
        Assert.False(Build("BUDGET > 0").SameAs(Build("BUDGET >= 0")));
        Assert.False(Build("BUDGET > 0").SameAs(Build("BUDGET > 0", "NAME")));
        Assert.False(Build("BUDGET > 0").SameAs(Build("BUDGET > 0") with { IndexTablespace = "IDX" }));
        Assert.False(Build("BUDGET > 0").SameAs(Draft(Dev, new ColumnDraft(null, Budget(nullable: false)))));
        // Review 3.83.0, C10: a dropped or changed constraint edited after a run that stopped halfway counted as unchanged.
        Assert.False(Build("BUDGET > 0").SameAs(Build("BUDGET > 0") with { DroppedConstraints = [] }));
        Assert.False(Build("BUDGET > 0").SameAs(Build("BUDGET > 0") with { ChangedConstraints = [new ConstraintEdit("CK_ID", "CK_ID3")] }));
    }
}
