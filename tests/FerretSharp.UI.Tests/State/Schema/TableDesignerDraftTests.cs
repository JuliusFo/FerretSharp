using FerretSharp.Testing;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Audit;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The edit mode of the "Columns" view (WP-23): fields from and to the dictionary's columns, and the draft they make.</summary>
public sealed class TableDesignerDraftTests
{
    private static ColumnInfo Col(string name, string type, int? length = null, bool charSemantics = false, int? precision = null, int? scale = null,
        bool nullable = true, string? @default = null, string? comment = null, bool identity = false) =>
        new(name, type, length, charSemantics, precision, scale, nullable, identity, @default, 1, comment);

    private static readonly TableDetails Kunde = new(new TableSummary("SHOP", "KUNDE", TableKind.Table),
    [
        Col("ID", "NUMBER", precision: 10, scale: 0, nullable: false),
        Col("NAME", "VARCHAR2", 50, charSemantics: true, nullable: false, comment: "Name"),
        Col("KUERZEL", "CHAR", 3, charSemantics: true),
        Col("BETRAG", "NUMBER", precision: 12, scale: 2, @default: "0 "),
    ], ["ID"], [], false);

    /// <summary>Every kind of type comes back from the fields as it went in: an untouched column is no change.</summary>
    [Theory]
    [InlineData("VARCHAR2", 50, true, null, null)]
    [InlineData("VARCHAR2", 50, false, null, null)]
    [InlineData("NVARCHAR2", 20, true, null, null)]
    [InlineData("CHAR", 1, false, null, null)]
    [InlineData("RAW", 16, false, null, null)]
    [InlineData("NUMBER", null, false, 12, 2)]
    [InlineData("NUMBER", null, false, 10, 0)]
    [InlineData("NUMBER", null, false, null, 0)]
    [InlineData("NUMBER", null, false, null, null)]
    [InlineData("FLOAT", null, false, 126, null)]
    [InlineData("DATE", null, false, null, null)]
    [InlineData("TIMESTAMP(6)", null, false, null, 6)]
    [InlineData("TIMESTAMP(3) WITH TIME ZONE", null, false, null, 3)]
    [InlineData("TIMESTAMP(9) WITH LOCAL TIME ZONE", null, false, null, 9)]
    [InlineData("CLOB", null, false, null, null)]
    [InlineData("INTERVAL DAY(2) TO SECOND(6)", null, false, 2, 6)]
    public void Fields_round_trip_every_type(string type, int? length, bool charSemantics, int? precision, int? scale)
    {
        var column = Col("C", type, length, charSemantics, precision, scale);

        var row = DesignColumn.Of(column);
        var (back, problem) = row.ToColumn();

        Assert.Null(problem);
        Assert.Equal(OracleTypes.DdlType(column), OracleTypes.DdlType(back!));
        Assert.False(row.IsChanged);
    }

    [Fact]
    public void A_timestamp_shows_its_fractional_digits_as_size()
    {
        var row = DesignColumn.Of(Col("T", "TIMESTAMP(3) WITH TIME ZONE"));

        Assert.Equal(("TIMESTAMP WITH TIME ZONE", "3"), (row.Type, row.Size));
        row.Size = "6";
        Assert.Equal("TIMESTAMP(6) WITH TIME ZONE", row.ToColumn().Column!.DataType);
    }

    /// <summary>A new column takes CHAR from the table's text columns; the box shows it only where the type has a choice.</summary>
    [Fact]
    public void The_char_box_shows_the_semantics_of_the_type_and_keeps_the_choice()
    {
        var column = new TableDesignerDraft(Kunde, []).AddColumn();
        Assert.True(column.ShowsCharSemantics);

        column.Type = "NUMBER";
        Assert.False(column.ShowsCharSemantics);
        Assert.False(column.ToColumn().Column!.CharSemantics);

        column.Type = "NVARCHAR2";
        Assert.True(column.ShowsCharSemantics);
        column.Type = "NCLOB";
        Assert.False(column.ShowsCharSemantics);

        column.Type = "VARCHAR2";
        Assert.True(column.ShowsCharSemantics);
    }

    [Fact]
    public void An_untouched_designer_has_no_changes_and_its_draft_writes_nothing()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var (draft, problems) = designer.ToDraft();

        Assert.False(designer.HasChanges);
        Assert.Empty(problems);
        Assert.Empty(TableDesign.Plan(DesignContext.Of(Kunde), draft, DataFacts.None).Statements);
    }

    [Fact]
    public void Edited_fields_make_the_draft()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var name = designer.Columns[1];
        name.Name = "NACHNAME";
        name.Size = "80";
        designer.Columns[3].Default = "";
        designer.ToggleDrop(designer.Columns[2]);
        var fax = designer.AddColumn();
        fax.Name = "FAX";
        fax.Size = "30";

        var (draft, problems) = designer.ToDraft();
        var plan = TableDesign.Plan(DesignContext.Of(Kunde), draft, DataFacts.None);

        Assert.Empty(problems);
        Assert.True(designer.HasChanges);
        Assert.Equal(
        [
            """ALTER TABLE "SHOP"."KUNDE" DROP COLUMN "KUERZEL" """.TrimEnd(),
            """ALTER TABLE "SHOP"."KUNDE" RENAME COLUMN "NAME" TO "NACHNAME" """.TrimEnd(),
            """ALTER TABLE "SHOP"."KUNDE" MODIFY ("NACHNAME" VARCHAR2(80 CHAR))""",
            """ALTER TABLE "SHOP"."KUNDE" MODIFY ("BETRAG" DEFAULT NULL)""",
            """ALTER TABLE "SHOP"."KUNDE" ADD ("FAX" VARCHAR2(30 CHAR))""", // CHAR like most text columns of the table
        ], plan.Statements);
    }

    /// <summary>A name typed without quotes is upper case in Oracle, as in SQL; in quotes it stays as typed (feedback of a colleague).</summary>
    [Theory]
    [InlineData("neue_spalte", "NEUE_SPALTE", false)]
    [InlineData(" Fax ", "FAX", false)]
    [InlineData("\"neue_spalte\"", "neue_spalte", true)]
    public void A_new_column_s_name_is_read_as_oracle_reads_it(string typed, string name, bool warned)
    {
        var designer = new TableDesignerDraft(Kunde, []);
        designer.AddColumn().Name = typed;

        var plan = TableDesign.Plan(DesignContext.Of(Kunde), designer.ToDraft().Draft, DataFacts.None);

        Assert.Equal([$"""ALTER TABLE "SHOP"."KUNDE" ADD ("{name}" VARCHAR2(50 CHAR))"""], plan.Statements);
        Assert.Equal(warned, plan.Warnings.Any(w => w.Contains(name, StringComparison.Ordinal)));
        Assert.Contains(name, designer.ColumnNames);
    }

    /// <summary>An existing lower-case column and constraint show in quotes, so that untouched they are no rename.</summary>
    [Fact]
    public void An_existing_lower_case_name_shows_in_quotes_and_stays()
    {
        var table = Kunde with { Columns = [.. Kunde.Columns, Col("neue_spalte", "NUMBER")] };
        var check = CkBetrag with { Name = "ck_klein" };
        var designer = new TableDesignerDraft(table, [check]);

        Assert.Equal(("\"neue_spalte\"", "\"ck_klein\""), (designer.Columns[^1].Name, designer.Existing[0].Name));
        Assert.False(designer.HasChanges);

        designer.Columns[^1].Name = "neue_spalte"; // typed without quotes: a rename to upper case
        Assert.Equal(
            ["""ALTER TABLE "SHOP"."KUNDE" RENAME COLUMN "neue_spalte" TO "NEUE_SPALTE" """.TrimEnd()],
            TableDesign.Plan(DesignContext.Of(table), designer.ToDraft().Draft, DataFacts.None).Statements);
    }

    /// <summary>What the view hands to code usage and property lines: dictionary names, nothing for a blank name (review).</summary>
    [Fact]
    public void Renamed_and_new_columns_go_on_by_their_dictionary_names()
    {
        var table = Kunde with { Columns = [.. Kunde.Columns, Col("alt", "NUMBER")] };
        var designer = new TableDesignerDraft(table, []);
        Assert.Empty(designer.RenamedOrDropped()); // "alt" untouched

        designer.Columns[1].Name = "nachname";
        designer.ToggleDrop(designer.Columns[2]);
        designer.AddColumn().Name = "fax";
        designer.AddColumn().Name = "\"   \"";

        Assert.Equal([("NAME", "NACHNAME"), ("KUERZEL", null)], designer.RenamedOrDropped());
        Assert.Equal(["FAX"], designer.NewColumns().Select(c => c.Name));
        Assert.Equal(["ID", "NACHNAME", "BETRAG", "alt", "FAX"], designer.ColumnNames);
    }

    [Fact]
    public void Numbers_that_are_none_are_a_problem_and_the_column_stays()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        designer.Columns[1].Size = "viel";

        var (draft, problems) = designer.ToDraft();

        Assert.Equal(["NAME: Größe und Nachkommastellen müssen ganze Zahlen sein."], problems);
        Assert.Empty(TableDesign.Plan(DesignContext.Of(Kunde), draft, DataFacts.None).Statements);
    }

    [Fact]
    public void A_new_column_goes_away_an_existing_one_is_dropped_and_kept_again()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var added = designer.AddColumn();
        designer.ToggleDrop(added);
        Assert.Equal(4, designer.Columns.Count);

        designer.ToggleDrop(designer.Columns[2]);
        Assert.True(designer.Columns[2].Dropped);
        Assert.DoesNotContain("KUERZEL", designer.ColumnNames);
        designer.ToggleDrop(designer.Columns[2]);
        Assert.False(designer.HasChanges);
    }

    [Fact]
    public void An_identity_column_keeps_its_definition_only_name_and_comment_change()
    {
        var identity = Kunde with { Columns = [Col("ID", "NUMBER", identity: true, nullable: false, @default: "\"SHOP\".\"ISEQ$$_1\".nextval")] };
        var designer = new TableDesignerDraft(identity, []);
        var row = designer.Columns[0];
        Assert.True(row.OnlyNameAndComment);
        row.Comment = "Schlüssel";

        var plan = TableDesign.Plan(DesignContext.Of(identity), designer.ToDraft().Draft, DataFacts.None);

        Assert.Equal(["""COMMENT ON COLUMN "SHOP"."KUNDE"."ID" IS 'Schlüssel'"""], plan.Statements);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void Constraints_get_names_by_kind_and_columns_until_one_is_typed()
    {
        var existing = new ConstraintInfo("UK_KUNDE_NAME", ConstraintType.Unique, ["NAME"], null, null, [], null, true, true, false, false, false);
        var designer = new TableDesignerDraft(Kunde, [existing]);
        var unique = designer.AddConstraint(ConstraintType.Unique);
        unique.Columns.Add("NAME");
        designer.SuggestName(unique);
        Assert.Equal("UK_KUNDE_NAME_2", unique.Name);

        unique.Name = "uk_eigen"; // typed: it no longer follows
        unique.Columns.Add("KUERZEL");
        designer.SuggestName(unique);
        Assert.Equal("UK_EIGEN", designer.ToDraft().Draft.AddedConstraints[0].Name); // typed without quotes: upper case
    }

    /// <summary>
    /// Backlog (review of small-designer-name-case): a new constraint kept the old name of a column renamed after it, and the plan
    /// refused the draft. It follows the field letter by letter, also through another column's name and an empty field.
    /// </summary>
    [Fact]
    public void A_new_constraint_follows_a_column_renamed_after_it()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var unique = designer.AddConstraint(ConstraintType.Unique);
        designer.AddColumn(unique, "KUERZEL");
        var other = designer.AddConstraint(ConstraintType.Unique);
        designer.AddColumn(other, "NAME");
        Type(designer, "KUERZEL", "KURZ");
        Assert.Equal(
            [
                "ALTER TABLE \"SHOP\".\"KUNDE\" RENAME COLUMN \"KUERZEL\" TO \"KURZ\"",
                """ALTER TABLE "SHOP"."KUNDE" ADD CONSTRAINT "UK_KUNDE_KURZ" UNIQUE ("KURZ")""",
                """ALTER TABLE "SHOP"."KUNDE" ADD CONSTRAINT "UK_KUNDE_NAME" UNIQUE ("NAME")""",
            ],
            TableDesign.Plan(DesignContext.Of(Kunde), designer.ToDraft().Draft, DataFacts.None).Statements);

        var self = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.AddColumn(self, "BETRAG");
        designer.Reference(self, Kunde.Table.Ref);

        Type(designer, "KUERZEL", "KUERZE", "", "NAME", "NAME_KURZ");
        Type(designer, "ID", "", "NR");
        Assert.Equal("UK_KUNDE_NAME_KURZ (NAME_KURZ)", Of(unique));
        Assert.Equal("UK_KUNDE_NAME (NAME)", Of(other));
        Assert.Equal(["NR"], self.ReferencedColumns);

        // Two columns swap their names: each constraint stays with its column.
        Type(designer, "NAME", "NAME_KURZ");
        Type(designer, "KUERZEL", "NAME");
        Assert.Equal(["NAME"], unique.Columns);
        Assert.Equal(["NAME_KURZ"], other.Columns);

        // Laid over the table anew (the tab built again), the new rows are followed.
        var again = designer.Rebase(Kunde, []);
        Type(again, "KUERZEL", "KURZ");
        Type(again, "ID", "NUMMER");
        Assert.Equal("UK_KUNDE_KURZ (KURZ)", Of(again.AddedConstraints[0]));
        Assert.Equal(["NUMMER"], again.AddedConstraints[2].ReferencedColumns);
        var later = again.AddConstraint(ConstraintType.ForeignKey); // the key by its drafted name, too
        again.AddColumn(later, "BETRAG");
        again.Reference(later, Kunde.Table.Ref);
        Assert.Equal(["NUMMER"], later.ReferencedColumns);

        static string Of(DesignConstraint constraint) => $"{constraint.Name} ({string.Join(", ", constraint.Columns)})";

        // As the name field does it, one input after the other.
        static void Type(TableDesignerDraft draft, string column, params string[] inputs)
        {
            var row = draft.Columns.Single(c => c.Before!.Name == column);
            foreach (var input in inputs)
            {
                row.Name = input;
                draft.Renamed(row);
            }
        }
    }

    /// <summary>R4b: a cleared name follows type and columns again – the same rule as for a new index.</summary>
    [Fact]
    public void A_cleared_name_follows_type_and_columns_again()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var constraint = designer.AddConstraint(ConstraintType.Unique);
        constraint.Name = "UK_EIGEN";

        designer.SetType(constraint, ConstraintType.Check);
        Assert.Equal("UK_EIGEN", constraint.Name); // typed: does not follow the type

        constraint.Name = "";
        designer.AddColumn(constraint, "BETRAG");
        Assert.Equal("CK_KUNDE_BETRAG", constraint.Name);
        designer.SetType(constraint, ConstraintType.Unique);
        Assert.Equal("UK_KUNDE_BETRAG", constraint.Name); // follows again
    }

    private static readonly TableDetails Land = new(new TableSummary("SHOP", "LAND", TableKind.Table),
        [Col("CODE", "VARCHAR2", 2, nullable: false), Col("ISO", "CHAR", 3, nullable: false), Col("NAME", "VARCHAR2", 50)], ["CODE", "ISO"], [], false);

    /// <summary>R4b (out of the view): a foreign key's referenced columns follow the referenced table's key, column by column not used yet.</summary>
    [Fact]
    public void A_foreign_key_takes_the_referenced_key_once_the_table_is_known()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var fk = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.AddColumn(fk, "KUERZEL");
        designer.AddColumn(fk, "KUERZEL"); // twice: ignored
        designer.AddColumn(fk, "");

        designer.Reference(fk, Land.Table.Ref);
        Assert.Equal(("FK_KUNDE_LAND", true), (fk.Name, fk.ReferencedColumns.Count == 0)); // not loaded yet
        Assert.Null(designer.ColumnsOf(Land.Table.Ref));

        designer.Learn(Land);
        Assert.Equal(["CODE"], fk.ReferencedColumns);
        Assert.Equal(["CODE", "ISO", "NAME"], designer.ColumnsOf(Land.Table.Ref));

        designer.AddColumn(fk, "NAME"); // the key's second column
        designer.AddColumn(fk, "BETRAG"); // beyond the key: none
        Assert.Equal(["CODE", "ISO", ""], fk.ReferencedColumns);

        designer.SetReferenced(fk, 2, "NAME");
        designer.RemoveColumn(fk, 0);
        Assert.Equal(["NAME", "BETRAG"], fk.Columns);
        Assert.Equal(["ISO", "NAME"], fk.ReferencedColumns);

        designer.Reference(fk, Land.Table.Ref); // chosen again: the key afresh, the table is known by now
        Assert.Equal(["CODE", "ISO"], fk.ReferencedColumns);

        // Known across a run that stopped halfway, and this table's own columns as drafted.
        var rest = designer.Rebase(Kunde, []);
        Assert.Same(Land, rest.Referenced[Land.Table.Ref]);
        Assert.Equal(["ID", "NAME", "KUERZEL", "BETRAG"], rest.ColumnsOf(Kunde.Table.Ref));
    }

    /// <summary>
    /// The table of a new foreign key follows its columns until one is chosen: the one clear suggestion with its key at once
    /// (loaded after, for the column lists), not one of two; a table chosen by the user or taken from a relationship stays.
    /// </summary>
    [Fact]
    public void A_foreign_key_takes_the_clear_suggestion_until_a_table_is_chosen()
    {
        var ort = new TableRef("SHOP", "ORT");
        var designer = new TableDesignerDraft(Kunde, [])
        {
            TargetsFor = columns => columns switch
            {
                ["KUERZEL"] => [new(Land.Table.Ref, ["CODE"], ForeignKeyTargetReason.Convention)],
                ["NAME"] => [new(Land.Table.Ref, ["CODE"], ForeignKeyTargetReason.KeyName), new(ort, ["ID"], ForeignKeyTargetReason.KeyName)],
                ["BETRAG"] => [new(ort, ["ID"], ForeignKeyTargetReason.Convention)],
                _ => [],
            },
        };
        var fk = designer.AddConstraint(ConstraintType.Unique);
        designer.AddColumn(fk, "KUERZEL");
        Assert.Null(fk.References); // not a foreign key yet
        Assert.Empty(designer.Suggestions(fk));

        designer.SetType(fk, ConstraintType.ForeignKey);
        Assert.Equal((Land.Table.Ref, "FK_KUNDE_LAND"), (fk.References, fk.Name));
        Assert.Equal(["CODE"], fk.ReferencedColumns);
        Assert.Equal([Land.Table.Ref], designer.UnknownReferences());

        designer.RemoveColumn(fk, 0);
        Assert.Equal((null, 0), (fk.References, fk.ReferencedColumns.Count));
        designer.AddColumn(fk, "NAME"); // two tables alike: the user chooses
        Assert.Null(fk.References);
        Assert.Equal(2, designer.Suggestions(fk).Count);

        designer.RemoveColumn(fk, 0);
        designer.AddColumn(fk, "BETRAG");
        Assert.Equal(ort, fk.References);

        designer.Reference(fk, Land.Table.Ref);
        designer.RemoveColumn(fk, 0);
        designer.AddColumn(fk, "BETRAG");
        Assert.Equal(Land.Table.Ref, fk.References); // chosen: stays

        designer.Reference(fk, null); // none chosen: follows again
        designer.RemoveColumn(fk, 0);
        designer.AddColumn(fk, "BETRAG");
        Assert.Equal(ort, fk.References);

        // Picking a suggestion takes its key – a relationship's columns, not the primary key once the table is known (code
        // review: a relationship to a unique key referenced the primary key, a two-column one swapped its pairs).
        designer.TargetsFor = _ => [new(Land.Table.Ref, ["ISO"], ForeignKeyTargetReason.Relation)];
        designer.Reference(fk, Land.Table.Ref);
        designer.Learn(Land);
        Assert.Equal(["ISO"], fk.ReferencedColumns);

        var fromModel = designer.AddForeignKey(new ForeignKeyInfo("Kunde.Land", Kunde.Table.Ref, ["KUERZEL"], Land.Table.Ref, ["ISO"], FkSource.ClrModel))!;
        designer.RemoveColumn(fromModel, 0);
        Assert.Equal(Land.Table.Ref, fromModel.References);
        Assert.Same(designer.TargetsFor, designer.Rebase(Kunde, []).TargetsFor);
    }

    /// <summary>
    /// "Create constraint" at a relationship of the C# model: the foreign key starts with the relationship's columns on both
    /// sides – not the referenced key's order once the table is known – and with an index; asked for again, it is not doubled.
    /// </summary>
    [Fact]
    public void A_foreign_key_from_a_relationship_keeps_its_columns_and_comes_once()
    {
        var pk = new ConstraintInfo("PK_KUNDE", ConstraintType.PrimaryKey, ["ID"], null, null, [], null, true, true, false, false, false);
        var designer = new TableDesignerDraft(Kunde, [pk]);
        var relation = new ForeignKeyInfo("Kunde.Land", Kunde.Table.Ref, ["KUERZEL", "NAME"], Land.Table.Ref, ["ISO", "CODE"], FkSource.ClrModel);
        var self = new ForeignKeyInfo("Kunde.Werber", Kunde.Table.Ref, ["BETRAG"], Kunde.Table.Ref, ["ID"], FkSource.ClrModel);

        var fk = designer.AddForeignKey(relation)!;
        designer.AddForeignKey(self);

        Assert.Equal(DesignerSection.Constraints, designer.Section);
        Assert.Equal(("FK_KUNDE_LAND", true), (fk.Name, fk.WithIndex));
        Assert.Equal([Land.Table.Ref], designer.UnknownReferences()); // its own table is the draft's

        designer.Learn(Land);
        Assert.Equal(["KUERZEL", "NAME"], fk.Columns);
        Assert.Equal(["ISO", "CODE"], fk.ReferencedColumns);
        Assert.Empty(designer.UnknownReferences());

        designer.Section = DesignerSection.Columns;
        Assert.Same(fk, designer.AddForeignKey(relation));
        // The same pairs in another order (code review: a key filled in the referenced key's order looked new – ORA-02275).
        Assert.Same(fk, designer.AddForeignKey(relation with { FromColumns = ["NAME", "KUERZEL"], ToColumns = ["CODE", "ISO"] }));
        Assert.Equal(2, designer.AddedConstraints.Count);
        Assert.Equal(DesignerSection.Constraints, designer.Section);

        var plan = TableDesign.Plan(new DesignContext(Kunde, [pk], [], []) { Referenced = designer.Referenced }, designer.ToDraft().Draft, DataFacts.None);
        Assert.Empty(plan.Problems);
        Assert.Contains(plan.Statements, s => s.Contains("FOREIGN KEY (\"KUERZEL\", \"NAME\") REFERENCES \"SHOP\".\"LAND\" (\"ISO\", \"CODE\")", StringComparison.Ordinal));
        Assert.Contains(plan.Statements, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal) && s.Contains("(\"KUERZEL\", \"NAME\")", StringComparison.Ordinal));
    }

    /// <summary>
    /// A column added to a prefilled foreign key while its table still loads gets the key's first column not used yet once
    /// the table is known; the given ones stay (code review: only a foreign key without any got them, and by position the
    /// key column given out of order came twice).
    /// </summary>
    [Fact]
    public void A_column_added_before_the_referenced_table_is_known_gets_its_key_column_after()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var fk = designer.AddForeignKey(new ForeignKeyInfo("Kunde.Land", Kunde.Table.Ref, ["KUERZEL"], Land.Table.Ref, ["ISO"], FkSource.ClrModel))!;
        designer.AddColumn(fk, "NAME");
        Assert.Equal(["ISO"], fk.ReferencedColumns);

        designer.Learn(Land);

        Assert.Equal(["ISO", "CODE"], fk.ReferencedColumns); // the key's column not used yet; the given one stays
    }

    /// <summary>
    /// A foreign key on the table itself (a hierarchy) gets its primary key – the own table is never loaded as a referenced
    /// one, so it got none and the plan stopped (code review of the model constraints; on main it was loaded).
    /// </summary>
    [Fact]
    public void A_foreign_key_on_the_table_itself_takes_its_primary_key()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var fk = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.AddColumn(fk, "BETRAG");

        designer.Reference(fk, Kunde.Table.Ref);

        Assert.Equal(["ID"], fk.ReferencedColumns);
        Assert.Empty(designer.UnknownReferences());
    }

    /// <summary>
    /// A second column of a foreign key on a table with a key of one column got that key's column again. It gets the column of its own
    /// name if the table has one, else none: the plan asks for it. On the table itself its own name would be the column itself.
    /// </summary>
    [Fact]
    public void A_column_beyond_the_referenced_key_gets_the_one_of_its_name_or_none()
    {
        var land = Land with { PrimaryKey = ["CODE"] };
        var designer = new TableDesignerDraft(Kunde, []);
        designer.Learn(land);
        var fk = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.Reference(fk, land.Table.Ref);
        designer.AddColumn(fk, "KUERZEL");
        designer.AddColumn(fk, "NAME");
        Assert.Equal(["CODE", "NAME"], fk.ReferencedColumns);

        designer.AddColumn(fk, "BETRAG");
        Assert.Equal(["CODE", "NAME", ""], fk.ReferencedColumns);
        var plan = TableDesign.Plan(new DesignContext(Kunde, [], [], []) { Referenced = designer.Referenced }, designer.ToDraft().Draft, DataFacts.None);
        Assert.Contains(plan.Problems, p => p.EndsWith("Wähle die Spalte, auf die BETRAG verweist.", StringComparison.Ordinal));

        var self = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.Reference(self, Kunde.Table.Ref);
        designer.AddColumn(self, "KUERZEL");
        designer.AddColumn(self, "NAME");
        Assert.Equal(["ID", ""], self.ReferencedColumns);
    }

    /// <summary>
    /// A referenced table dropped since the schema was read comes without columns: its key column stays empty and the plan
    /// says the key does not fit – it crashed the tab (code review of the model constraints).
    /// </summary>
    [Fact]
    public void A_referenced_table_without_columns_leaves_the_referenced_column_empty()
    {
        var gone = Land with { Columns = [], PrimaryKey = [] };
        var designer = new TableDesignerDraft(Kunde, []);
        var fk = designer.AddConstraint(ConstraintType.ForeignKey);
        designer.AddColumn(fk, "KUERZEL");
        designer.Reference(fk, gone.Table.Ref);

        designer.Learn(gone);
        designer.AddColumn(fk, "NAME");

        Assert.Equal(["", ""], fk.ReferencedColumns);
        var plan = TableDesign.Plan(new DesignContext(Kunde, [], [], []) { Referenced = designer.Referenced }, designer.ToDraft().Draft, DataFacts.None);
        Assert.NotEmpty(plan.Problems);
    }

    /// <summary>A foreign key the table has already is not added from a relationship again – unless the draft drops it.</summary>
    [Fact]
    public void A_relationship_the_table_has_as_foreign_key_adds_nothing_unless_it_is_dropped()
    {
        var relation = new ForeignKeyInfo("Kunde.Land", Kunde.Table.Ref, ["KUERZEL"], Land.Table.Ref, ["CODE"], FkSource.ClrModel);
        var designer = new TableDesignerDraft(Kunde, [FkLand]);

        Assert.Null(designer.AddForeignKey(relation));
        Assert.Empty(designer.AddedConstraints);

        designer.ToggleDropConstraint(FkLand.Name);
        Assert.NotNull(designer.AddForeignKey(relation));
    }

    /// <summary>A new column starts as VARCHAR2(50); as a NUMBER the 50 would be a precision Oracle refuses.</summary>
    [Fact]
    public void Another_type_for_a_new_column_drops_a_size_it_cannot_take()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        var column = designer.AddColumn();
        column.Name = "BLA";

        column.Type = "NUMBER";
        Assert.Equal("", column.Size);
        Assert.Empty(designer.ToDraft().Problems);

        column.Size = "12";
        column.Scale = "2";
        column.Type = "VARCHAR2"; // 12 fits a length; the scale is not used and stays
        Assert.Equal(("12", "2"), (column.Size, column.Scale));

        column.Type = "TIMESTAMP"; // 12 fractional digits do not fit
        Assert.Equal("", column.Size);

        var existing = designer.Columns[1]; // VARCHAR2(50) in the table: kept, the user sees the change
        existing.Type = "NUMBER";
        Assert.Equal("50", existing.Size);
    }

    [Fact]
    public void An_existing_constraint_is_dropped_and_kept_again()
    {
        var check = new ConstraintInfo("CK_BETRAG", ConstraintType.Check, ["BETRAG"], "BETRAG >= 0", null, [], null, true, true, false, false, false);
        var designer = new TableDesignerDraft(Kunde, [check]);

        designer.ToggleDropConstraint("CK_BETRAG");
        Assert.Equal(["CK_BETRAG"], designer.ToDraft().Draft.DroppedConstraints);

        designer.ToggleDropConstraint("CK_BETRAG");
        Assert.Empty(designer.ToDraft().Draft.DroppedConstraints);
    }

    private static readonly ConstraintInfo CkBetrag = new("CK_BETRAG", ConstraintType.Check, ["BETRAG"], "BETRAG >= 0 ", null, [], null, true, true, false, false, false);

    private static readonly ConstraintInfo FkLand = new("FK_KUNDE_LAND", ConstraintType.ForeignKey, ["KUERZEL"], null, Land.Table.Ref, ["CODE"], "NO ACTION", true, true, false, false, false);

    [Fact]
    public void Existing_constraints_become_edits_once_renamed_or_changed()
    {
        var designer = new TableDesignerDraft(Kunde, [CkBetrag, FkLand]);
        var (check, fk) = (designer.Existing[0], designer.Existing[1]);
        Assert.Equal(("BETRAG >= 0", ""), (check.Condition, fk.DeleteRule)); // trimmed; NO ACTION is none
        Assert.False(designer.HasChanges);
        Assert.Empty(designer.ToDraft().Draft.ChangedConstraints);

        check.Name = "ck_betrag"; // typed without quotes: the same name
        Assert.False(check.IsChanged);

        check.Name = "ck_betrag_positiv";
        fk.DeleteRule = "CASCADE";
        fk.RenameIndex = false;
        Assert.True(designer.ConstraintsChanged);
        Assert.False(designer.ColumnsChanged);
        Assert.Equal(
        [
            new ConstraintEdit("CK_BETRAG", "CK_BETRAG_POSITIV", "BETRAG >= 0"),
            new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND", DeleteRule: "CASCADE", RenameIndex: false),
        ], designer.ToDraft().Draft.ChangedConstraints);

        designer.ToggleDropConstraint("CK_BETRAG"); // dropped: its edit goes
        Assert.Equal(["FK_KUNDE_LAND"], designer.ToDraft().Draft.ChangedConstraints.Select(e => e.Original));
    }

    /// <summary>Also a name typed in lower case for a new constraint (review of small-designer-name-case).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_suggested_name_avoids_the_names_existing_constraints_get(bool typedOnANewOne)
    {
        var designer = new TableDesignerDraft(Kunde, [CkBetrag]);
        if (typedOnANewOne)
        {
            designer.AddConstraint(ConstraintType.Check).Name = "uk_kunde_name";
        }
        else
        {
            designer.Existing[0].Name = "UK_KUNDE_NAME";
        }

        var unique = designer.AddConstraint(ConstraintType.Unique);
        designer.AddColumn(unique, "NAME");

        Assert.Equal("UK_KUNDE_NAME_2", unique.Name);
    }

    /// <summary>
    /// A check replaced halfway: the new one is in under the name in between, the old one went or not. A lower-case name
    /// stays as it is (review of small-designer-name-case).
    /// </summary>
    [Theory]
    [InlineData("CK_BETRAG")]
    [InlineData("ck_betrag")]
    public void A_check_replaced_halfway_goes_on_with_drop_and_rename(string name)
    {
        var check = CkBetrag with { Name = name };
        var designer = new TableDesignerDraft(Kunde, [check]);
        designer.Existing[0].Condition = "BETRAG > 0";
        var replacement = check with { Name = "FS_CHECK_1", Condition = "BETRAG > 0" };

        var dropFailed = designer.Rebase(Kunde, [check, replacement]);
        Assert.Equal(
        [
            $"""ALTER TABLE "SHOP"."KUNDE" DROP CONSTRAINT "{name}" """.TrimEnd(),
            $"""ALTER TABLE "SHOP"."KUNDE" RENAME CONSTRAINT "FS_CHECK_1" TO "{name}" """.TrimEnd(),
        ], Plan(dropFailed, [check, replacement]));

        var renameFailed = designer.Rebase(Kunde, [replacement]);
        Assert.Equal([$"""ALTER TABLE "SHOP"."KUNDE" RENAME CONSTRAINT "FS_CHECK_1" TO "{name}" """.TrimEnd()], Plan(renameFailed, [replacement]));
    }

    /// <summary>
    /// A foreign key with a new delete rule that was dropped, but not added again: it is still to add – on the column's new
    /// name, also when typed in lower case (review of small-designer-name-case).
    /// </summary>
    [Theory]
    [InlineData("LAND")]
    [InlineData("land")]
    public void A_foreign_key_dropped_halfway_is_added_again(string typed)
    {
        var designer = new TableDesignerDraft(Kunde, [FkLand]);
        designer.Existing[0].DeleteRule = "CASCADE";
        designer.Columns[2].Name = typed; // renamed too, before the run stopped

        var rest = designer.Rebase(Kunde with { Columns = [Kunde.Columns[0], Kunde.Columns[1], Kunde.Columns[2] with { Name = "LAND" }, Kunde.Columns[3]] }, []);

        var fk = Assert.Single(rest.AddedConstraints);
        Assert.Equal(("FK_KUNDE_LAND", "CASCADE", false), (fk.Name, fk.DeleteRule, fk.WithIndex));
        Assert.Equal(["LAND"], fk.Columns);
        Assert.Equal(["CODE"], fk.ReferencedColumns);

        // The table's own foreign key: chosen, a suggestion never replaces its table (code review).
        Assert.True(fk.ReferenceChosen);
        rest.TargetsFor = _ => [new(new TableRef("SHOP", "ORT"), ["ID"], ForeignKeyTargetReason.Convention)];
        rest.RemoveColumn(fk, 0);
        rest.AddColumn(fk, "LAND");
        Assert.Equal(FkLand.References, fk.References);
    }

    private static IReadOnlyList<string> Plan(TableDesignerDraft designer, IReadOnlyList<ConstraintInfo> constraints) =>
        TableDesign.Plan(new DesignContext(Kunde, constraints, [], []), designer.ToDraft().Draft, DataFacts.None).Statements;

    [Fact]
    public void Edits_of_existing_constraints_and_the_tab_shown_survive_a_rebase()
    {
        var designer = new TableDesignerDraft(Kunde, [CkBetrag, FkLand]) { Section = DesignerSection.Constraints };
        designer.Existing[0].Name = "CK_POSITIV";
        designer.Existing[1].DeleteRule = "SET NULL";

        // The rename ran, the foreign key did not.
        var rest = designer.Rebase(Kunde, [CkBetrag with { Name = "CK_POSITIV" }, FkLand]);

        Assert.Equal(DesignerSection.Constraints, rest.Section);
        Assert.Equal([new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND", DeleteRule: "SET NULL")], rest.ToDraft().Draft.ChangedConstraints);
    }

    [Fact]
    public void The_index_tablespace_and_what_was_read_survive_a_rebase_and_empty_is_the_default()
    {
        var read = Tablespaces.None with { Names = ["INDX", "USERS"] };
        var designer = new TableDesignerDraft(Kunde, []) { IndexTablespace = "INDX", Tablespaces = read };

        var rest = designer.Rebase(Kunde, []);

        Assert.Equal("INDX", rest.ToDraft().Draft.IndexTablespace);
        Assert.Same(read, rest.Tablespaces);
        Assert.Null(new TableDesignerDraft(Kunde, []).ToDraft().Draft.IndexTablespace);
    }

    // ---- the draft of a new index (R4b, out of IndexesView) ----

    private static readonly IndexInfo IxName = new("SHOP", "IX_KUNDE_NAME", "NORMAL", false, "VALID", [new IndexColumn("NAME", false, false)], null, false, true);

    [Fact]
    public void An_index_draft_names_itself_after_its_columns_until_a_name_is_typed()
    {
        var editor = IndexDraftEditor.Start(Kunde.Table.Ref, [IxName], null);
        Assert.Equal("", editor.Name);
        Assert.Empty(editor.Steps());

        editor.Add("NAME");
        Assert.Equal("IX_KUNDE_NAME_2", editor.Name); // the table has one of that name
        editor.Add("KUERZEL");
        editor.Move(1, -1);
        Assert.Equal(["KUERZEL", "NAME"], editor.Columns);
        Assert.Equal("IX_KUNDE_KUERZEL_NAME", editor.Name);

        editor.TypeName("ix_eigen");
        editor.Remove(0);
        Assert.Equal("IX_EIGEN", editor.Draft.Name); // typed without quotes: upper case, and it stays
        editor.Unique = true;
        Assert.Equal("""CREATE UNIQUE INDEX "SHOP"."IX_EIGEN" ON "SHOP"."KUNDE" ("NAME")""", Assert.Single(editor.Steps()).Sql);

        editor.TypeName("");
        editor.SuggestName(); // leaving the cleared field
        Assert.Equal("IX_KUNDE_NAME_2", editor.Name);
    }

    [Fact]
    public void An_index_draft_sorts_a_column_descending_until_it_is_taken_out_and_takes_the_tablespace()
    {
        var editor = IndexDraftEditor.Start(Kunde.Table.Ref, [IxName], null);
        editor.Add("KUERZEL");
        editor.Add("NAME");
        editor.ToggleDescending("NAME");
        editor.Tablespace = "INDX";

        Assert.Equal("""CREATE INDEX "SHOP"."IX_KUNDE_KUERZEL_NAME" ON "SHOP"."KUNDE" ("KUERZEL", "NAME" DESC) TABLESPACE "INDX" """.TrimEnd(),
            Assert.Single(editor.Steps()).Sql);

        editor.Tablespace = "IN\"DX"; // a name that would not quote: no statement (the check names the problem)
        Assert.Empty(editor.Steps());
        editor.Tablespace = "INDX";

        editor.Remove(1);
        editor.Add("NAME"); // back again: ascending, as a new column
        editor.ToggleDescending("BETRAG"); // not in the index: nothing
        Assert.Empty(editor.Draft.Descending);
    }

    [Fact]
    public void An_index_draft_for_a_foreign_key_starts_with_its_columns()
    {
        var foreignKey = new ForeignKeyInfo("FK_KUNDE_LAND", Kunde.Table.Ref, ["KUERZEL"], Land.Table.Ref, ["CODE"], FkSource.Declared);

        var editor = IndexDraftEditor.Start(Kunde.Table.Ref, [IxName], IndexDesign.ForForeignKey(foreignKey, [IxName]));

        Assert.Equal(["KUERZEL"], editor.Columns);
        Assert.Equal(("IX_KUNDE_KUERZEL", false), (editor.Name, editor.Unique));
    }

    /// <summary>
    /// DDL that stopped halfway (WP-23 E2E): rename and drop ran, the new column and the key did not. Laid over the table
    /// as it is now, the draft writes only what is left – also with the new name typed in lower case (review of
    /// small-designer-name-case: it was found by the name as typed and came back as a new column).
    /// </summary>
    [Theory]
    [InlineData("NACHNAME")]
    [InlineData("nachname")]
    public void A_draft_laid_over_the_table_after_a_partial_run_writes_only_the_rest(string typed)
    {
        var designer = new TableDesignerDraft(Kunde, []);
        designer.Columns[1].Name = typed;
        designer.ToggleDrop(designer.Columns[2]);
        designer.AddColumn().Name = "FAX";
        designer.AddConstraint(ConstraintType.Unique).Columns.Add("NACHNAME");
        var plan = TableDesign.Plan(DesignContext.Of(Kunde), designer.ToDraft().Draft, DataFacts.None);
        Assert.Equal(4, plan.Statements.Count);

        var now = Kunde with { Columns = [Kunde.Columns[0], Kunde.Columns[1] with { Name = "NACHNAME" }, Kunde.Columns[3]] };
        var rest = designer.Rebase(now, []);

        Assert.Equal(["ID", "NACHNAME", "BETRAG", "FAX"], rest.Columns.Select(c => c.DictionaryName));
        Assert.Equal(
        [
            """ALTER TABLE "SHOP"."KUNDE" ADD ("FAX" VARCHAR2(50 CHAR))""",
            """ALTER TABLE "SHOP"."KUNDE" ADD CONSTRAINT "UK_KUNDE" UNIQUE ("NACHNAME")""",
        ], TableDesign.Plan(DesignContext.Of(now), rest.ToDraft().Draft, DataFacts.None).Statements);
    }

    [Fact]
    public void Laid_over_an_unchanged_table_the_draft_stays_whole()
    {
        var designer = new TableDesignerDraft(Kunde, []);
        designer.Columns[1].Name = "NACHNAME";
        designer.ToggleDrop(designer.Columns[2]);

        var again = designer.Rebase(Kunde, []);

        Assert.Equal(
            TableDesign.Plan(DesignContext.Of(Kunde), designer.ToDraft().Draft, DataFacts.None).Statements,
            TableDesign.Plan(DesignContext.Of(Kunde), again.ToDraft().Draft, DataFacts.None).Statements);
    }

    /// <summary>WP-26: the audit box survives a run that stopped halfway – the rest of the audit steps still belong to the plan.</summary>
    [Fact]
    public void The_audit_box_survives_a_rebase()
    {
        var designer = new TableDesignerDraft(Kunde, []) { WithAudit = true };

        Assert.True(designer.Rebase(Kunde, []).WithAudit);
        Assert.Null(new TableDesignerDraft(Kunde, []).Rebase(Kunde, []).WithAudit);
    }

    /// <summary>Code review: a box ticked before creating was switched off survives a rebase but puts no audit into the plan.</summary>
    [Fact]
    public void A_ticked_audit_box_takes_part_only_where_the_audit_may_be_planned()
    {
        var designer = new TableDesignerDraft(Kunde, []) { WithAudit = true }.Rebase(Kunde, []);

        Assert.False(designer.AuditTakesPart(hasAuditTable: false, createAllowed: false));
        Assert.True(designer.AuditTakesPart(hasAuditTable: false, createAllowed: true));
        Assert.True(designer.AuditTakesPart(hasAuditTable: true, createAllowed: false));
        Assert.False(new TableDesignerDraft(Kunde, []) { WithAudit = false }.AuditTakesPart(hasAuditTable: true, createAllowed: true));
        Assert.False(new TableDesignerDraft(Kunde, []).AuditTakesPart(hasAuditTable: true, createAllowed: true));
    }

    /// <summary>
    /// Reading the audit objects failed (connection lost): taken as "no audit table" the box started off for good, and opened
    /// for the audit the plan created an existing audit table (ORA-00955) – now the box takes no part and starts once read.
    /// </summary>
    [Fact]
    public void An_audit_state_that_could_not_be_read_keeps_the_box_out_and_undecided()
    {
        var ticked = new TableDesignerDraft(Kunde, []) { WithAudit = true };

        Assert.False(AuditDesignRules.CanAudit(null, createAllowed: true));
        Assert.False(ticked.AuditTakesPart(null, createAllowed: true));
        Assert.Null(AuditDesignRules.AuditAtStart(openedForAudit: true, null, syncByDefault: true, createAllowed: true));
        Assert.True(AuditDesignRules.AuditAtStart(openedForAudit: true, false, syncByDefault: true, createAllowed: true));
    }

    [Fact]
    public void Not_null_check_constraints_belong_to_their_columns_and_are_not_listed()
    {
        var notNull = new ConstraintInfo("SYS_C001", ConstraintType.Check, ["NAME"], "\"NAME\" IS NOT NULL", null, [], null, true, true, false, false, true);
        var check = new ConstraintInfo("CK_BETRAG", ConstraintType.Check, ["BETRAG"], "BETRAG >= 0", null, [], null, true, true, false, false, false);

        Assert.Equal(["CK_BETRAG"], new TableDesignerDraft(Kunde, [notNull, check]).Existing.Select(c => c.Name));
    }

    // ---- what is left of a draft at every stop of its run (review 3.83.0 table-design, A1, A5, A30, A31) ----

    private static readonly ConstraintInfo[] KundeConstraints =
    [
        new("PK_KUNDE", ConstraintType.PrimaryKey, ["ID"], null, null, [], null, true, true, false, false, false),
        new("UK_KUNDE", ConstraintType.Unique, ["KUERZEL"], null, null, [], null, true, true, false, false, false),
        CkBetrag with { Columns = ["BETRAG"] },
        FkLand with { Deferrable = true, InitiallyDeferred = true },
    ];

    public static TheoryData<string> Drafts => ["drop, rename onto it", "swap", "chain", "column anew", "key moved", "key dropped, not null kept", "default on null gone", "check and foreign key", "foreign keys with index"];

    private static TableDesignerDraft Drafted(string kind)
    {
        var draft = new TableDesignerDraft(Kunde with { PrimaryKey = ["ID"] }, KundeConstraints);
        var (id, name, kuerzel, betrag) = (draft.Columns[0], draft.Columns[1], draft.Columns[2], draft.Columns[3]);
        draft.AddColumn().Name = "NEU"; // a statement after the renames, one the run can stop at
        switch (kind)
        {
            case "drop, rename onto it":
                draft.ToggleDrop(betrag);
                draft.ToggleDropConstraint("CK_BETRAG");
                name.Name = "BETRAG";
                name.Comment = "war NAME";
                break;
            case "swap":
                (name.Name, betrag.Name) = ("BETRAG", "NAME");
                break;
            case "chain":
                (name.Name, betrag.Name) = ("BETRAG", "SUMME");
                break;
            case "column anew":
                draft.ToggleDrop(name);
                var anew = draft.AddColumn();
                (anew.Name, anew.Type, anew.Size, anew.Comment) = ("NAME", "NUMBER", "5", "neu");
                break;
            case "key moved":
                draft.ToggleDropConstraint("UK_KUNDE");
                var key = draft.AddConstraint(ConstraintType.Unique);
                draft.AddColumn(key, "NAME");
                key.Name = "UK_KUNDE";
                break;
            case "key dropped, not null kept":
                draft.ToggleDropConstraint("PK_KUNDE");
                break;
            case "default on null gone":
                draft = new TableDesignerDraft(Kunde with { Columns = [Kunde.Columns[0], Kunde.Columns[1] with { Default = "'x'", DefaultOnNull = true, Nullable = false }, .. Kunde.Columns.Skip(2)] }, KundeConstraints);
                draft.Columns[1].DefaultOnNull = false;
                draft.Columns[2].Comment = "danach";
                break;
            case "check and foreign key":
                betrag.Name = "SUMME";
                draft.Existing.Single(c => c.Before.Name == "CK_BETRAG").Condition = "SUMME > 5";
                draft.Existing.Single(c => c.Before.Name == "FK_KUNDE_LAND").DeleteRule = "CASCADE";
                break;
            default:
                foreach (var column in new[] { "NAME", "BETRAG" })
                {
                    var foreignKey = draft.AddConstraint(ConstraintType.ForeignKey);
                    draft.AddColumn(foreignKey, column);
                    draft.Reference(foreignKey, new TableRef("SHOP", column));
                    draft.SetReferenced(foreignKey, 0, "ID");
                }

                break;
        }

        return draft;
    }

    private static DesignPlan PlanOf(TableDesignerDraft draft, SimulatedTable there) => TableDesign.Plan(there.Context, draft.ToDraft().Draft, DataFacts.None);

    /// <summary>
    /// The run stopped after k statements: the rest is exactly the others, in the same order – whichever names were given up and
    /// taken again. "Drop BETRAG, rename NAME to it" left a DROP COLUMN "BETRAG", which held the data of NAME by then.
    /// </summary>
    [Theory, MemberData(nameof(Drafts))]
    public void Stopped_at_any_statement_the_rest_is_exactly_what_did_not_run(string kind)
    {
        var draft = Drafted(kind);
        SimulatedTable There() => new(draft.Table, KundeConstraints, []);
        var whole = PlanOf(draft, There());
        Assert.Empty(whole.Problems);
        for (var ran = 0; ran <= whole.Steps.Count; ran++)
        {
            var there = There();
            foreach (var step in whole.Steps.Take(ran))
            {
                there.Run(step, draft.ToDraft().Draft);
            }

            foreach (var uncertain in new[] { false, true }) // the statement lost with the session did run: the table says so
            {
                if (uncertain && ran == 0)
                {
                    continue;
                }

                var known = uncertain ? ran - 1 : ran;
                var progress = DesignProgress.Of(Kunde.Table.Ref, whole.Steps, known, uncertain, there.Table, there.Constraints);
                var rest = PlanOf(draft.Rebase(there.Table, there.Constraints, progress), there);

                Assert.Empty(rest.Problems);
                if (!uncertain || whole.Steps[ran - 1].Kind is not (DdlStepKind.Comment or DdlStepKind.CreateIndex))
                {
                    // A check's replacement and an index left over come in another place than in the whole run: neither waits for the other.
                    var anyOrder = kind is "check and foreign key" or "foreign keys with index";
                    Assert.Equal(anyOrder ? whole.Statements.Skip(ran).Order(StringComparer.Ordinal) : whole.Statements.Skip(ran),
                        anyOrder ? rest.Statements.Order(StringComparer.Ordinal) : rest.Statements);
                }
            }
        }
    }

    /// <summary>The view is built again without a run (a window of its own, another tab's DDL): the draft stays what it was.</summary>
    [Theory, MemberData(nameof(Drafts))]
    public void Without_a_run_the_draft_stays_whole_whatever_its_names(string kind)
    {
        var draft = Drafted(kind);
        var there = new SimulatedTable(draft.Table, KundeConstraints, []);

        Assert.Equal(PlanOf(draft, there).Statements, PlanOf(draft.Rebase(draft.Table, KundeConstraints), there).Statements);
    }

    [Fact]
    public void What_others_changed_meanwhile_is_no_part_of_the_draft()
    {
        var draft = new TableDesignerDraft(Kunde, KundeConstraints);
        draft.Columns[0].Comment = "Schlüssel";
        draft.Columns[3].Comment = "weg";
        var now = Kunde with { Columns = [Kunde.Columns[0], Kunde.Columns[1] with { Length = 100, Comment = "von anderen" }, Kunde.Columns[2]] };

        var again = draft.Rebase(now, KundeConstraints);

        Assert.Equal(["""COMMENT ON COLUMN "SHOP"."KUNDE"."ID" IS 'Schlüssel'"""], TableDesign.Plan(DesignContext.Of(now), again.ToDraft().Draft, DataFacts.None).Statements);
        Assert.Equal(["BETRAG"], again.Gone); // said, not created anew
    }

    [Fact]
    public void A_condition_Oracle_wrote_anew_after_a_rename_is_no_edit()
    {
        var draft = new TableDesignerDraft(Kunde, [CkBetrag with { Condition = "\"BETRAG\" > 0 -- nur positiv" }]);
        draft.Columns[3].Name = "SUMME";
        var now = Kunde with { Columns = [.. Kunde.Columns.Take(3), Kunde.Columns[3] with { Name = "SUMME" }] };

        var rest = draft.Rebase(now, [CkBetrag with { Condition = "\"SUMME\">0" }]);

        Assert.False(rest.HasChanges);
        Assert.Equal("SUMME", rest.EarlierRenames["BETRAG"]); // the audit table follows it still
    }

    /// <summary>Stopped after the new check, before the old one goes: one Oracle named keeps the name Oracle gave the new one (C6).</summary>
    [Fact]
    public void A_replaced_check_with_a_generated_name_is_not_renamed_to_the_old_one()
    {
        var check = CkBetrag with { Name = "SYS_C1", GeneratedName = true };
        var draft = new TableDesignerDraft(Kunde, [check]);
        draft.Existing[0].Condition = "BETRAG > 5";

        var rest = draft.Rebase(Kunde, [check, check with { Name = "SYS_C2", Condition = "BETRAG > 5" }]).ToDraft().Draft;

        Assert.Equal(["SYS_C1"], rest.DroppedConstraints);
        Assert.Empty(rest.ChangedConstraints);
    }

    [Fact]
    public void A_foreign_key_recreated_after_a_stop_keeps_its_state()
    {
        var draft = Drafted("check and foreign key");
        var there = new SimulatedTable(Kunde, KundeConstraints, []);
        var whole = PlanOf(draft, there);
        there.Run(whole.Steps[0], draft.ToDraft().Draft);

        var rest = draft.Rebase(there.Table, there.Constraints, DesignProgress.Of(Kunde.Table.Ref, whole.Steps, 1, false, there.Table, there.Constraints));

        Assert.Contains(PlanOf(rest, there).Statements, s => s.Contains("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED", StringComparison.Ordinal));
    }

    /// <summary>Code review of R18: laid over once more without a run, the chain NAME → BETRAG → SUMME had NAME end in SUMME.</summary>
    [Fact]
    public void Earlier_renames_of_a_chain_stay_as_they_are_when_the_draft_is_laid_over_again()
    {
        var table = Kunde with { Columns = [Kunde.Columns[0], Kunde.Columns[3], Kunde.Columns[1]] }; // BETRAG before NAME
        var draft = new TableDesignerDraft(table, KundeConstraints);
        draft.Columns[1].Name = "SUMME";
        draft.Columns[2].Name = "BETRAG";
        var there = new SimulatedTable(table, KundeConstraints, []);
        var whole = PlanOf(draft, there);
        foreach (var step in whole.Steps)
        {
            there.Run(step, draft.ToDraft().Draft);
        }

        var once = draft.Rebase(there.Table, there.Constraints, DesignProgress.Of(table.Table.Ref, whole.Steps, whole.Steps.Count, false, there.Table, there.Constraints));
        var twice = once.Rebase(there.Table, there.Constraints);

        Dictionary<string, string> expected = new() { ["BETRAG"] = "SUMME", ["NAME"] = "BETRAG" };
        Assert.Equivalent(expected, once.EarlierRenames, strict: true);
        Assert.Equivalent(expected, twice.EarlierRenames, strict: true);
    }

    /// <summary>Code review of R18: an unnamed check that went through as the session was lost was added a second time.</summary>
    [Fact]
    public void An_unnamed_check_whose_end_is_not_known_is_looked_up_by_its_text()
    {
        var draft = new TableDesignerDraft(Kunde, KundeConstraints);
        var check = draft.AddConstraint(ConstraintType.Check);
        (check.Name, check.Condition) = ("", "BETRAG < 9");
        var there = new SimulatedTable(Kunde, KundeConstraints, []);
        var step = Assert.Single(PlanOf(draft, there).Steps);

        Assert.False(DesignProgress.Of(Kunde.Table.Ref, [step], 0, true, there.Table, there.Constraints).HasAdded(0));
        there.Run(step, draft.ToDraft().Draft);
        Assert.True(DesignProgress.Of(Kunde.Table.Ref, [step], 0, true, there.Table, there.Constraints).HasAdded(0));
    }

    [Fact]
    public void Closing_a_tab_with_a_new_index_drafted_asks()
    {
        var tab = new TableTab(Guid.NewGuid(), Kunde.Table) { IndexDraft = IndexDraftEditor.Start(Kunde.Table.Ref, [IxName], null) };
        Assert.Null(CloseTabQuestion.For(tab, typedValue: false)); // nothing chosen yet

        tab.IndexDraft = IndexDraftEditor.Start(Kunde.Table.Ref, [IxName], new IndexDraft("", ["NAME"]));
        Assert.Equal(CloseTabLoss.TableDraft, CloseTabQuestion.For(tab, typedValue: false)?.Loss);
    }
}
