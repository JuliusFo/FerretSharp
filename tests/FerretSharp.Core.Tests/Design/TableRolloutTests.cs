using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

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

        Assert.Null(same.Draft);
        Assert.Empty(same.Differences);
        Assert.Equal(["Die Tabelle gibt es dort schon mit anderen Spalten – angleichen im Schema-Vergleich."], other.Differences);
    }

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
