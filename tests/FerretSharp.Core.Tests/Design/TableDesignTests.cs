using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Design;

public class TableDesignTests
{
    private const string T = "\"SHOP\".\"KUNDE\"";

    private static readonly ColumnInfo Id = new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1);
    private static readonly ColumnInfo Name = new("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2);
    private static readonly ColumnInfo Status = new("STATUS", "CHAR", 1, false, null, null, false, false, "'A' ", 3, "Status");
    private static readonly ColumnInfo Umsatz = new("UMSATZ", "NUMBER", null, false, 12, 2, true, false, null, 4);
    private static readonly ColumnInfo Notiz = new("NOTIZ", "VARCHAR2", 200, false, null, null, true, false, null, 5);

    private static readonly TableDetails Kunde = new(new TableSummary("SHOP", "KUNDE", TableKind.Table), [Id, Name, Status, Umsatz, Notiz], ["ID"], [], false);

    private static ColumnDraft Same(ColumnInfo c) => new(c.Name, c);

    private static ColumnDraft Changed(ColumnInfo c, Func<ColumnInfo, ColumnInfo> change) => new(c.Name, change(c));

    private static TableDraft Draft(params ColumnDraft[] changes)
    {
        var columns = Kunde.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? Same(c)).ToList();
        columns.AddRange(changes.Where(d => d.IsNew));
        return new TableDraft(columns);
    }

    private static DesignPlan Plan(TableDraft draft, DataFacts? facts = null, IReadOnlyList<ConstraintInfo>? constraints = null, IReadOnlyList<ForeignKeyInfo>? incoming = null) =>
        TableDesign.Plan(new DesignContext(Kunde, constraints ?? [], [], incoming ?? []), draft, facts ?? DataFacts.None);

    private static DataFacts Facts(params (DataQuestion Question, long Count)[] counts) => new(counts.ToDictionary(c => c.Question, c => c.Count));

    private static DataQuestion Nulls(string column) => new(DataQuestionKind.Nulls, column);

    private static DataQuestion Values(string column) => new(DataQuestionKind.Values, column);

    private static readonly DataQuestion Rows = new(DataQuestionKind.Rows);

    private static ColumnInfo NewColumn(string name, string type, int? length = null, bool nullable = true, string? @default = null, string? comment = null, bool identity = false) =>
        new(name, type, length, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, nullable, identity, @default, 0, comment);

    [Fact]
    public void An_unchanged_draft_writes_nothing()
    {
        var plan = Plan(TableDraft.Of(Kunde));

        Assert.Empty(plan.Statements);
        Assert.Empty(plan.Problems);
        Assert.Empty(plan.Warnings);
        Assert.False(plan.CanRun);
        Assert.Empty(TableDesign.Questions(Kunde, TableDraft.Of(Kunde)));
    }

    [Fact]
    public void A_dictionary_default_with_trailing_blank_is_no_change()
    {
        var plan = Plan(Draft(Changed(Status, c => c with { Default = "'A'" })));

        Assert.Empty(plan.Statements);
    }

    // ---- new columns ----

    [Fact]
    public void A_size_or_scale_out_of_range_names_the_field_value_and_range()
    {
        Assert.Equal(["FAX: Größe 50 passt nicht zu NUMBER – erlaubt sind 1 bis 38."],
            Plan(Draft(new ColumnDraft(null, NewColumn("FAX", "NUMBER") with { Precision = 50 }))).Problems);
        Assert.Equal(["FAX: Größe 40000 passt nicht zu VARCHAR2 – erlaubt sind 1 bis 32767."],
            Plan(Draft(new ColumnDraft(null, NewColumn("FAX", "VARCHAR2", 40000)))).Problems);
        Assert.Equal(["FAX: Nachkommastellen 200 passen nicht zu NUMBER – erlaubt sind -84 bis 127."],
            Plan(Draft(new ColumnDraft(null, NewColumn("FAX", "NUMBER") with { Scale = 200 }))).Problems);
        Assert.Empty(Plan(Draft(new ColumnDraft(null, NewColumn("FAX", "FLOAT") with { Precision = 126, Scale = null }))).Problems);
    }

    [Fact]
    public void A_new_column_is_added_with_its_comment_afterwards()
    {
        var plan = Plan(Draft(new ColumnDraft(null, NewColumn("FAX", "VARCHAR2", 30, comment: "Fax-Nummer"))));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD ("FAX" VARCHAR2(30 BYTE))""",
            $"""COMMENT ON COLUMN {T}."FAX" IS 'Fax-Nummer'""",
        ], plan.Statements);
        Assert.True(plan.CanRun);
    }

    [Fact]
    public void A_new_not_null_column_without_default_needs_an_empty_table()
    {
        var draft = Draft(new ColumnDraft(null, NewColumn("PFLICHT", "NUMBER", nullable: false)));

        Assert.Equal([Rows], TableDesign.Questions(Kunde, draft));
        Assert.Equal(["PFLICHT: Die Tabelle hat 3 Zeilen – eine neue NOT-NULL-Spalte braucht für sie einen Default (ORA-01758)."],
            Plan(draft, Facts((Rows, 3))).Problems);
        Assert.True(Plan(draft, Facts((Rows, 0))).CanRun);
        var unknown = Plan(draft);
        Assert.True(unknown.CanRun);
        Assert.Single(unknown.Warnings);
        Assert.Equal($"""ALTER TABLE {T} ADD ("PFLICHT" NUMBER(10) NOT NULL)""", Assert.Single(unknown.Statements));
    }

    [Fact]
    public void A_new_not_null_column_with_default_or_identity_needs_no_check()
    {
        var draft = Draft(
            new ColumnDraft(null, NewColumn("AKTIV", "CHAR", 1, nullable: false, @default: "'J'")),
            new ColumnDraft(null, NewColumn("NR", "NUMBER", nullable: false, identity: true)));

        Assert.Empty(TableDesign.Questions(Kunde, draft));
        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD ("AKTIV" CHAR(1 BYTE) DEFAULT 'J' NOT NULL)""",
            $"""ALTER TABLE {T} ADD ("NR" NUMBER(10) GENERATED BY DEFAULT AS IDENTITY)""",
        ], Plan(draft).Statements);
    }

    [Fact]
    public void A_new_column_without_length_or_type_is_a_problem()
    {
        var plan = Plan(Draft(new ColumnDraft(null, NewColumn("A", "VARCHAR2")), new ColumnDraft(null, NewColumn("B", ""))));

        Assert.Equal(["A: VARCHAR2 braucht eine Länge.", "B: Wähle einen Typ."], plan.Problems);
        Assert.Empty(plan.Statements);
    }

    // ---- names ----

    [Fact]
    public void Names_must_be_there_unique_and_without_quotes()
    {
        var plan = Plan(Draft(
            new ColumnDraft(null, NewColumn("NAME", "NUMBER")),
            new ColumnDraft(null, NewColumn("", "NUMBER")),
            new ColumnDraft(null, NewColumn("A\"B", "NUMBER"))));

        Assert.Equal(
        [
            "Jede Spalte braucht einen Namen.",
            "A\"B: Ein Name darf keine doppelten Anführungszeichen enthalten.",
            "Zwei Spalten heißen NAME.",
        ], plan.Problems);
    }

    [Fact]
    public void A_name_that_needs_quotes_is_a_warning_but_not_for_existing_ones()
    {
        var mixed = Kunde with { Columns = [.. Kunde.Columns, new ColumnInfo("Alt", "NUMBER", null, false, null, null, true, false, null, 6)] };
        var draft = new TableDraft([.. TableDraft.Of(mixed).Columns, new ColumnDraft(null, NewColumn("neu", "NUMBER"))]);

        var plan = TableDesign.Plan(DesignContext.Of(mixed), draft, DataFacts.None);

        Assert.Equal(["neu ist kein einfacher Oracle-Name; SQL und das C#-Modell müssen ihn genau so in doppelten Anführungszeichen schreiben."], plan.Warnings);
    }

    /// <summary>R5b: a reserved word warned nothing in the designer – Oracle reads DATE unquoted as the type.</summary>
    [Fact]
    public void A_reserved_word_needs_quotes()
    {
        var draft = new TableDraft([.. TableDraft.Of(Kunde).Columns, new ColumnDraft(null, NewColumn("DATE", "DATE"))]);

        var plan = TableDesign.Plan(DesignContext.Of(Kunde), draft, DataFacts.None);

        Assert.Equal(["DATE ist kein einfacher Oracle-Name; SQL und das C#-Modell müssen ihn genau so in doppelten Anführungszeichen schreiben."], plan.Warnings);
    }

    // ---- changes of existing columns ----

    [Fact]
    public void Rename_runs_before_the_changes_which_use_the_new_name()
    {
        var plan = Plan(Draft(Changed(Name, c => c with { Name = "NACHNAME", Length = 80, Comment = "Nachname" })));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} RENAME COLUMN "NAME" TO "NACHNAME" """.TrimEnd(),
            $"""ALTER TABLE {T} MODIFY ("NACHNAME" VARCHAR2(80 CHAR))""",
            $"""COMMENT ON COLUMN {T}."NACHNAME" IS 'Nachname'""",
        ], plan.Statements);
        Assert.Equal(["NAME → NACHNAME: Views, PL/SQL und das C#-Modell (HasColumnName) verwenden noch den alten Namen."], plan.Warnings);
    }

    /// <summary>R4a: in column order, NAME → NOTIZ ran while NOTIZ still existed (ORA-00957), after the drops were committed.</summary>
    [Fact]
    public void A_rename_onto_a_name_another_column_gives_up_waits_for_it()
    {
        var plan = Plan(Draft(Changed(Name, c => c with { Name = "NOTIZ" }), Changed(Notiz, c => c with { Name = "BEMERKUNG" })));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} RENAME COLUMN "NOTIZ" TO "BEMERKUNG" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME COLUMN "NAME" TO "NOTIZ" """.TrimEnd(),
        ], plan.Statements);
        Assert.True(plan.CanRun);
    }

    [Fact]
    public void Swapped_names_step_aside_under_a_free_name()
    {
        var plan = Plan(Draft(Changed(Name, c => c with { Name = "NOTIZ" }), Changed(Notiz, c => c with { Name = "NAME" })));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} RENAME COLUMN "NAME" TO "FS_RENAME_1" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME COLUMN "NOTIZ" TO "NAME" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME COLUMN "FS_RENAME_1" TO "NOTIZ" """.TrimEnd(),
        ], plan.Statements);
    }

    [Fact]
    public void A_removed_comment_is_set_to_empty()
    {
        Assert.Equal([$"""COMMENT ON COLUMN {T}."STATUS" IS ''"""], Plan(Draft(Changed(Status, c => c with { Comment = "" }))).Statements);
    }

    [Fact]
    public void Shorter_text_warns_that_long_values_fail()
    {
        var plan = Plan(Draft(Changed(Notiz, c => c with { Length = 100 })));

        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("NOTIZ" VARCHAR2(100 BYTE))"""], plan.Statements);
        Assert.Equal(["NOTIZ: VARCHAR2(200) → VARCHAR2(100) scheitert, wenn ein Wert zu lang dafür ist (ORA-01441)."], plan.Warnings);
    }

    /// <summary>Review 3.40.0, A9: these went through with data and changed the values without a word.</summary>
    [Fact]
    public void Type_changes_that_change_values_say_so()
    {
        var padded = Plan(Draft(Changed(Notiz, c => c with { DataType = "CHAR" })));
        var stamp = new ColumnInfo("ZEIT", "TIMESTAMP(6)", null, true, null, 6, true, false, null, 6);

        Assert.Equal(["NOTIZ: VARCHAR2(200) → CHAR(200) füllt jeden Wert mit Leerzeichen auf die volle Länge auf; Vergleiche mit VARCHAR2-Werten (Beziehungen, Filter) treffen danach womöglich nicht mehr."],
            padded.Warnings);
        Assert.True(padded.CanRun);
        var step = Assert.Single(ColumnChange.Steps(Kunde.Table.Ref, stamp, stamp with { DataType = "DATE", Scale = null }, ChangeIntent.Unknown));
        Assert.Equal((DdlRisk.DataLoss, "Läuft mit Daten durch, aber die Werte verlieren ihre Sekundenbruchteile."), (step.Risk, step.Warning));
    }

    /// <summary>
    /// Review 3.44.0, A7 and A13: CHAR → VARCHAR2 kept the padding without a word (a comparison with the trimmed text finds
    /// nothing after it), and a shorter CHAR named only the values that may fail, not the padding of the rest.
    /// </summary>
    [Fact]
    public void Char_changes_name_the_blanks_in_designer_and_comparison()
    {
        var code = new ColumnInfo("CODE", "CHAR", 3, true, null, null, false, false, null, 7);
        var kept = Plan(Draft(Changed(Notiz, c => c with { Length = 100, DataType = "CHAR" })));

        Assert.Equal(
            [
                "NOTIZ: VARCHAR2(200) → CHAR(100) scheitert, wenn ein Wert zu lang dafür ist (ORA-01441).",
                "NOTIZ: VARCHAR2(200) → CHAR(100) füllt jeden Wert mit Leerzeichen auf die volle Länge auf; Vergleiche mit VARCHAR2-Werten (Beziehungen, Filter) treffen danach womöglich nicht mehr.",
            ],
            kept.Warnings);
        var step = Assert.Single(ColumnChange.Steps(Kunde.Table.Ref, code, code with { DataType = "VARCHAR2" }, ChangeIntent.Unknown));
        Assert.Equal(DdlRisk.DataLoss, step.Risk);
        Assert.StartsWith("Läuft mit Daten durch, aber jeder Wert behält die Leerzeichen", step.Warning);
    }

    [Fact]
    public void A_type_change_that_needs_an_empty_column_asks_for_its_values()
    {
        var draft = Draft(Changed(Umsatz, c => c with { Precision = 8 }));
        Assert.Equal([Values("UMSATZ")], TableDesign.Questions(Kunde, draft));

        Assert.Equal(["UMSATZ: NUMBER(12,2) → NUMBER(8,2) geht nur bei leerer Spalte; sie hat 7 Werte. Neue Spalte anlegen, Werte umkopieren, alte löschen."],
            Plan(draft, Facts((Values("UMSATZ"), 7))).Problems);
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("UMSATZ" NUMBER(8,2))"""], Plan(draft, Facts((Values("UMSATZ"), 0))).Statements);
        Assert.Single(Plan(draft).Warnings); // not counted: it may fail
    }

    [Fact]
    public void To_a_lob_is_not_possible()
    {
        var plan = Plan(Draft(Changed(Notiz, c => c with { DataType = "CLOB", Length = null })));

        Assert.Equal(["NOTIZ: VARCHAR2(200) → CLOB geht nicht per MODIFY (von oder zu einem LOB, ORA-22858). Neue Spalte anlegen, Werte umkopieren, alte löschen."], plan.Problems);
        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void Not_null_asks_for_nulls_and_refuses_with_them()
    {
        var draft = Draft(Changed(Name, c => c with { Nullable = false }));
        Assert.Equal([Nulls("NAME")], TableDesign.Questions(Kunde, draft));

        Assert.Equal(["NAME hat 4 Zeilen mit NULL – erst füllen, dann geht NOT NULL (ORA-02296)."], Plan(draft, Facts((Nulls("NAME"), 4))).Problems);
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("NAME" NOT NULL)"""], Plan(draft, Facts((Nulls("NAME"), 0))).Statements);
    }

    [Fact]
    public void Null_is_written_only_for_a_not_null_column_and_never_for_the_primary_key()
    {
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("STATUS" NULL)"""], Plan(Draft(Changed(Status, c => c with { Nullable = true }))).Statements);
        Assert.Equal(["ID gehört zum Primärschlüssel und kann nicht NULL erlauben (ORA-01451)."], Plan(Draft(Changed(Id, c => c with { Nullable = true }))).Problems);
    }

    [Fact]
    public void Defaults_are_set_and_removed()
    {
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("NAME" DEFAULT 'unbekannt')"""], Plan(Draft(Changed(Name, c => c with { Default = "'unbekannt'" }))).Statements);
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("STATUS" DEFAULT NULL)"""], Plan(Draft(Changed(Status, c => c with { Default = "" }))).Statements);
    }

    /// <summary>
    /// R4a: a typed expression went into the DDL as it was. A ";" at its end made the statement fail the schema path –
    /// halfway through the run, after the drops before it were committed, and as an unhandled programming error.
    /// </summary>
    [Theory]
    [InlineData("SYSDATE;")]
    [InlineData(":heute")]
    [InlineData("TRUNC(SYSDATE")]
    [InlineData("SYSDATE)")]
    [InlineData("'offen")] // the rest of the statement would be part of the literal (review 3.83.0 table-design, A24)
    [InlineData("q'[offen]")]
    [InlineData("0 /* offen")]
    [InlineData("\"NAME")]
    [InlineData("0,5")]
    [InlineData("0, \"Y\" NUMBER")] // added a second column nobody had drafted
    public void A_default_or_check_that_does_not_fit_into_one_statement_is_a_problem(string expression)
    {
        var changed = Plan(Draft(Changed(Name, c => c with { Default = expression })));
        var added = Plan(Draft(new ColumnDraft(null, NewColumn("SEIT", "DATE", @default: expression))));
        var check = Plan(Draft() with { AddedConstraints = [new ConstraintDraft("CK_SEIT", ConstraintType.Check, [], Condition: expression)] });

        Assert.Equal(["NAME: Der Ausdruck darf weder „;“ noch ein Komma außerhalb von Klammern noch Bind-Variablen (:name) enthalten; Klammern, Anführungszeichen und Kommentare müssen geschlossen sein."], changed.Problems);
        Assert.Equal(["SEIT: Der Ausdruck darf weder „;“ noch ein Komma außerhalb von Klammern noch Bind-Variablen (:name) enthalten; Klammern, Anführungszeichen und Kommentare müssen geschlossen sein."], added.Problems);
        Assert.Equal(["CK_SEIT: Der Ausdruck darf weder „;“ noch ein Komma außerhalb von Klammern noch Bind-Variablen (:name) enthalten; Klammern, Anführungszeichen und Kommentare müssen geschlossen sein."], check.Problems);
    }

    [Fact]
    public void Semicolons_and_brackets_inside_literals_and_names_are_part_of_the_expression()
    {
        var plan = Plan(Draft() with { AddedConstraints = [new ConstraintDraft("CK_NAME", ConstraintType.Check, [], Condition: "\"NAME\" <> 'a;b)'")] });

        Assert.Empty(plan.Problems);
        Assert.Equal([$"""ALTER TABLE {T} ADD CONSTRAINT "CK_NAME" CHECK ("NAME" <> 'a;b)')"""], plan.Statements);
    }

    /// <summary>R4a: Oracle keeps a trailing comment in DATA_DEFAULT; written as it was, it swallowed the ")" after it.</summary>
    [Fact]
    public void An_expression_ending_in_a_line_comment_ends_with_a_line_break()
    {
        var plan = Plan(Draft(Changed(Name, c => c with { Default = "'x' -- vorläufig" })));

        Assert.Equal([$"ALTER TABLE {T} MODIFY (\"NAME\" DEFAULT 'x' -- vorläufig\n)"], plan.Statements);
        Assert.True(plan.CanRun);
    }

    [Fact]
    public void Default_on_null_needs_a_value_and_no_nulls()
    {
        var draft = Draft(Changed(Name, c => c with { Default = "'x'", DefaultOnNull = true, Nullable = false }));
        Assert.Equal([Nulls("NAME")], TableDesign.Questions(Kunde, draft));
        Assert.Equal([$"""ALTER TABLE {T} MODIFY ("NAME" DEFAULT ON NULL 'x')"""], Plan(draft, Facts((Nulls("NAME"), 0))).Statements);
        Assert.Single(Plan(draft, Facts((Nulls("NAME"), 2))).Problems);

        Assert.Equal(["NAME: DEFAULT ON NULL braucht einen Default-Wert."], Plan(Draft(Changed(Name, c => c with { DefaultOnNull = true }))).Problems);
    }

    [Fact]
    public void Taking_default_on_null_away_keeps_not_null_when_wanted()
    {
        var onNull = Status with { DefaultOnNull = true };
        var table = Kunde with { Columns = [Id, Name, onNull, Umsatz, Notiz] };
        var draft = new TableDraft([.. TableDraft.Of(table).Columns.Select(c => c.Original == "STATUS" ? c with { Column = onNull with { DefaultOnNull = false } } : c)]);

        Assert.Equal(
        [
            $"""ALTER TABLE {T} MODIFY ("STATUS" DEFAULT 'A')""",
            $"""ALTER TABLE {T} MODIFY ("STATUS" NOT NULL)""",
        ], TableDesign.Plan(DesignContext.Of(table), draft, DataFacts.None).Statements);
    }

    [Fact]
    public void Identity_and_virtual_columns_are_only_renamed_or_commented()
    {
        Assert.Equal(["UMSATZ: Identity-Spalten entstehen nur neu und lassen sich hier nur umbenennen oder kommentieren (ORA-30673)."],
            Plan(Draft(Changed(Umsatz, c => c with { IsIdentity = true }))).Problems);

        var virtualColumn = new ColumnInfo("BRUTTO", "NUMBER", null, false, null, null, true, false, "\"UMSATZ\"*1.19", 6, IsVirtual: true);
        var table = Kunde with { Columns = [.. Kunde.Columns, virtualColumn] };
        TableDraft With(ColumnInfo after) => new([.. TableDraft.Of(Kunde).Columns, new ColumnDraft("BRUTTO", after)]);
        Assert.Equal([$"""ALTER TABLE {T} RENAME COLUMN "BRUTTO" TO "GROSS" """.TrimEnd()],
            TableDesign.Plan(DesignContext.Of(table), With(virtualColumn with { Name = "GROSS" }), DataFacts.None).Statements);
        Assert.Single(TableDesign.Plan(DesignContext.Of(table), With(virtualColumn with { Precision = 10 }), DataFacts.None).Problems);
    }

    // ---- dropping ----

    [Fact]
    public void A_dropped_column_is_dropped_first_with_a_warning()
    {
        var plan = Plan(Draft(Changed(Notiz, c => c) with { Dropped = true }, new ColumnDraft(null, NewColumn("BEMERKUNG", "VARCHAR2", 200))));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} DROP COLUMN "NOTIZ" """.TrimEnd(),
            $"""ALTER TABLE {T} ADD ("BEMERKUNG" VARCHAR2(200 BYTE))""",
        ], plan.Statements);
        Assert.Equal(["NOTIZ wird mit allen Werten gelöscht – ohne Rückweg."], plan.Warnings);
    }

    /// <summary>R4a: Oracle drops an index over several columns with one of them, without a word.</summary>
    [Fact]
    public void Dropping_a_column_warns_of_the_indexes_over_several_columns_it_takes_along()
    {
        var single = new IndexInfo("SHOP", "IX_NOTIZ", "NORMAL", false, "VALID", [new IndexColumn("NOTIZ", false, false)], null, false, true);
        var both = new IndexInfo("SHOP", "IX_NAME_NOTIZ", "NORMAL", false, "VALID", [new IndexColumn("NAME", false, false), new IndexColumn("NOTIZ", false, false)], null, false, true);
        var plan = TableDesign.Plan(new DesignContext(Kunde, [], [single, both], []), Draft(Changed(Notiz, c => c) with { Dropped = true }), DataFacts.None);

        Assert.Equal(
            ["NOTIZ: Oracle löscht auch den Index IX_NAME_NOTIZ, der weitere Spalten umfasst.", "NOTIZ wird mit allen Werten gelöscht – ohne Rückweg."],
            plan.Warnings);
    }

    [Fact]
    public void A_referenced_column_or_one_of_a_multi_column_constraint_is_not_dropped()
    {
        var incoming = new ForeignKeyInfo("FK_AUFTRAG_KUNDE", new TableRef("SHOP", "AUFTRAG"), ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
        var unique = new ConstraintInfo("UK_KUNDE", ConstraintType.Unique, ["NAME", "STATUS"], null, null, [], null, true, true, false, false, false);

        var plan = Plan(Draft(Changed(Id, c => c) with { Dropped = true }, Changed(Name, c => c) with { Dropped = true }), constraints: [unique], incoming: [incoming]);

        Assert.Equal(
        [
            "ID wird von Fremdschlüsseln anderer Tabellen referenziert (FK_AUFTRAG_KUNDE); Oracle löscht die Spalte nicht (ORA-12992).",
            "NAME gehört zu UK_KUNDE, einem Constraint über mehrere Spalten – erst den Constraint löschen (ORA-12991).",
        ], plan.Problems);
    }

    [Fact]
    public void A_table_keeps_at_least_one_column()
    {
        var draft = new TableDraft(TableDraft.Of(Kunde).Columns.Select(c => c with { Dropped = true }).ToList());

        Assert.Contains("Eine Tabelle braucht mindestens eine Spalte.", Plan(draft).Problems);
    }

    // ---- order and the schema path ----

    [Fact]
    public void Statements_run_drops_renames_changes_adds_comments_and_all_pass_the_schema_path()
    {
        var plan = Plan(Draft(
            new ColumnDraft(null, NewColumn("FAX", "VARCHAR2", 30, comment: "Fax")),
            Changed(Name, c => c with { Name = "NACHNAME", Default = "'?'" }),
            Changed(Notiz, c => c) with { Dropped = true },
            Changed(Umsatz, c => c with { Precision = 14 })));

        Assert.Equal(["DROP", "RENAME", "MODIFY", "MODIFY", "ADD", "COMMENT"], plan.Statements.Select(Kind));
        Assert.All(plan.Statements, sql =>
        {
            Assert.True(OracleSession.IsDdlStatement(sql), sql);
            Assert.Equal(new SqlTableReference("SHOP", "KUNDE", null, 0), SqlScript.DdlTableOf(sql));
        });

        static string Kind(string sql) => sql.StartsWith("COMMENT", StringComparison.Ordinal) ? "COMMENT" : sql.Split(' ')[3];
    }

    // ---- constraints ----

    private static readonly ConstraintInfo PkKunde = new("PK_KUNDE", ConstraintType.PrimaryKey, ["ID"], null, null, [], null, true, true, false, false, false);

    private static readonly TableDetails Land = new(new TableSummary("SHOP", "LAND", TableKind.Table),
        [new ColumnInfo("CODE", "VARCHAR2", 2, false, null, null, false, false, null, 1), new ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2)],
        ["CODE"], [["NAME"]], false);

    private static DesignPlan PlanWith(TableDraft draft, DataFacts? facts = null, IReadOnlyList<IndexInfo>? indexes = null, IReadOnlyList<ForeignKeyInfo>? incoming = null) =>
        TableDesign.Plan(new DesignContext(Kunde, [PkKunde], indexes ?? [], incoming ?? []) { Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land } },
            draft, facts ?? DataFacts.None);

    private static TableDraft WithLand(params ConstraintDraft[] constraints) =>
        Draft(new ColumnDraft(null, NewColumn("LAND", "VARCHAR2", 2))) with { AddedConstraints = constraints };

    [Fact]
    public void A_foreign_key_comes_with_its_index_after_the_new_column()
    {
        var plan = PlanWith(WithLand(new ConstraintDraft("FK_KUNDE_LAND", ConstraintType.ForeignKey, ["LAND"], References: Land.Table.Ref, ReferencedColumns: ["CODE"])),
            Facts((Rows, 0)));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD ("LAND" VARCHAR2(2 BYTE))""",
            $"""ALTER TABLE {T} ADD CONSTRAINT "FK_KUNDE_LAND" FOREIGN KEY ("LAND") REFERENCES "SHOP"."LAND" ("CODE")""",
            """CREATE INDEX "SHOP"."IX_KUNDE_LAND" ON "SHOP"."KUNDE" ("LAND")""",
        ], plan.Statements);
        Assert.Empty(plan.Warnings); // an empty table: no rows to check
        Assert.All(plan.Statements, sql => Assert.True(OracleSession.IsDdlStatement(sql), sql));
    }

    [Fact]
    public void A_foreign_key_without_index_is_a_warning_and_a_covering_index_needs_none()
    {
        var noIndex = PlanWith(WithLand(new ConstraintDraft("FK", ConstraintType.ForeignKey, ["LAND"], References: Land.Table.Ref, ReferencedColumns: ["CODE"], WithIndex: false)));
        Assert.Equal(2, noIndex.Statements.Count);
        Assert.Empty(noIndex.NewIndexes); // nothing for the index tablespace to apply to
        Assert.Contains("FK bekommt keinen Index: Löschen oder Ändern eines referenzierten Schlüssels sperrt dann diese ganze Tabelle und durchsucht sie.", noIndex.Warnings);
        Assert.Contains("Neue Constraints prüfen die vorhandenen Zeilen: Duplikate, NULLs, Zeilen gegen einen Check oder ohne Elternzeile lassen sie scheitern (ORA-02437, ORA-02299, ORA-02293, ORA-02298).", noIndex.Warnings);

        var draft = Draft() with { AddedConstraints = [new ConstraintDraft("FK", ConstraintType.ForeignKey, ["NAME"], References: Land.Table.Ref, ReferencedColumns: ["NAME"])] };
        var covering = new IndexInfo("SHOP", "IX_NAME_STATUS", "NORMAL", false, "VALID", [new IndexColumn("NAME", false, false), new IndexColumn("STATUS", false, false)], null, false, true);
        Assert.Single(PlanWith(draft, indexes: [covering]).Statements);

        // A descending index backs no foreign key (WP-67, measured against Oracle 23): the index comes anyway.
        var descending = covering with { Columns = [new IndexColumn("NAME", false, true), new IndexColumn("STATUS", false, false)] };
        Assert.Equal(2, PlanWith(draft, indexes: [descending]).Statements.Count);
    }

    [Fact]
    public void A_new_key_takes_an_ascending_index_of_the_table_and_the_index_tablespace_only_without_one()
    {
        IndexInfo Index(string column, bool descending) => new("SHOP", $"IX_{column}", "NORMAL", false, "VALID", [new IndexColumn(column, false, descending)], null, false, true);
        var draft = Draft() with
        {
            AddedConstraints = [new ConstraintDraft("UK_NAME", ConstraintType.Unique, ["NAME"]), new ConstraintDraft("UK_STATUS", ConstraintType.Unique, ["STATUS"])],
            IndexTablespace = "INDX",
        };

        // With the clause, Oracle would refuse a key on the column list of an index there (ORA-01408) instead of taking it.
        var plan = PlanWith(draft, Facts((Rows, 0)), indexes: [Index("NAME", descending: false), Index("STATUS", descending: true)]);

        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD CONSTRAINT "UK_NAME" UNIQUE ("NAME")""",
            $"""ALTER TABLE {T} ADD CONSTRAINT "UK_STATUS" UNIQUE ("STATUS") USING INDEX TABLESPACE "INDX" """.TrimEnd(),
        ], plan.Statements);
        Assert.Equal(["UK_NAME nutzt den vorhandenen Index IX_NAME – der Index-Tablespace gilt für ihn nicht."], plan.Warnings);
        Assert.Equal([new NewIndex("UK_STATUS")], plan.NewIndexes);
        Assert.All(plan.Statements, sql => Assert.True(OracleSession.IsDdlStatement(sql), sql));

        // Without another index to create, the tablespace is not offered – and nothing speaks of it (review of WP-67).
        var alone = PlanWith(draft with { AddedConstraints = [draft.AddedConstraints[0]] }, Facts((Rows, 0)), indexes: [Index("NAME", descending: false)]);
        Assert.Empty(alone.NewIndexes);
        Assert.Empty(alone.Warnings);
    }

    /// <summary>
    /// Measured against Oracle 23 (review of WP-67): a unique index with further columns or a bitmap index does not back a
    /// new key – Oracle creates one, so the tablespace applies. A key dropped by the plan may leave its index behind (one
    /// created before the key): the new key on its columns takes it, with the clause it would fail (ORA-01408).
    /// </summary>
    [Fact]
    public void Only_an_index_Oracle_takes_for_the_key_keeps_the_index_tablespace_out()
    {
        IndexInfo Index(string name, string type, bool unique, params string[] columns) =>
            new("SHOP", name, type, unique, "VALID", columns.Select(c => new IndexColumn(c, false, false)).ToList(), null, false, true);
        string Clause(DesignPlan plan, string key) => Assert.Single(plan.Statements, s => s.Contains($"\"{key}\"", StringComparison.Ordinal));

        var unique = PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("UK_NAME", ConstraintType.Unique, ["NAME"])], IndexTablespace = "INDX" },
            Facts((Rows, 0)), indexes: [Index("UX_NAME_STATUS", "NORMAL", true, "NAME", "STATUS")]);
        Assert.EndsWith("""USING INDEX TABLESPACE "INDX" """.TrimEnd(), Clause(unique, "UK_NAME"), StringComparison.Ordinal);

        var bitmap = PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("UK_STATUS", ConstraintType.Unique, ["STATUS"])], IndexTablespace = "INDX" },
            Facts((Rows, 0)), indexes: [Index("BX_STATUS_NAME", "BITMAP", false, "STATUS", "NAME")]);
        Assert.EndsWith("""USING INDEX TABLESPACE "INDX" """.TrimEnd(), Clause(bitmap, "UK_STATUS"), StringComparison.Ordinal);

        var uk = new ConstraintInfo("UK_KUNDE_NAME", ConstraintType.Unique, ["NAME"], null, null, [], null, true, true, false, false, false);
        var fk = new ConstraintDraft("FK_KUNDE_LAND", ConstraintType.ForeignKey, ["NOTIZ"], References: Land.Table.Ref, ReferencedColumns: ["CODE"]);
        var swap = Draft() with { DroppedConstraints = ["UK_KUNDE_NAME"], AddedConstraints = [new ConstraintDraft("UK_NAME", ConstraintType.Unique, ["NAME"]), fk], IndexTablespace = "INDX" };
        DesignPlan Swapped(params IndexInfo[] indexes) =>
            TableDesign.Plan(new DesignContext(Kunde, [uk], indexes, []) { Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land } }, swap, Facts((Rows, 0)));
        var swapped = Swapped(Index("UK_KUNDE_NAME", "NORMAL", true, "NAME")); // the foreign key's index comes too: the notes are shown
        Assert.Empty(swapped.Problems);
        Assert.Equal($"""ALTER TABLE {T} ADD CONSTRAINT "UK_NAME" UNIQUE ("NAME")""", Clause(swapped, "UK_NAME"));

        // Whether the index stays is not in the dictionary: an implicit one goes with its key, Oracle then creates one in the
        // default – said even though no other index comes (second review pass).
        Assert.Contains("UK_NAME nutzt den Index UK_KUNDE_NAME, falls er beim Löschen von UK_KUNDE_NAME bleibt (vorher eigens angelegt) – sonst legt Oracle einen neuen im Standard-Tablespace an, nicht im Index-Tablespace.",
            swapped.Warnings);
        Assert.DoesNotContain(swapped.Warnings, w => w.Contains("nutzt den vorhandenen Index", StringComparison.Ordinal));

        // Another index that backs the key stays for sure, whatever comes first: Oracle takes it (third review pass).
        foreach (var order in new[] { new[] { "IX_NAME_STATUS", "UK_KUNDE_NAME" }, ["UK_KUNDE_NAME", "IX_NAME_STATUS"] })
        {
            var both = Swapped([.. order.Select(n => n == "IX_NAME_STATUS" ? Index(n, "NORMAL", false, "NAME", "STATUS") : Index(n, "NORMAL", true, "NAME"))]);
            Assert.Contains("UK_NAME nutzt den vorhandenen Index IX_NAME_STATUS – der Index-Tablespace gilt für ihn nicht.", both.Warnings);
            Assert.DoesNotContain(both.Warnings, w => w.Contains("falls er beim Löschen", StringComparison.Ordinal));
        }
    }

    /// <summary>Code review of WP-67: the key failed on ORA-01408, with and without USING INDEX. In another order Oracle makes its own.</summary>
    [Theory]
    [InlineData("STATUS,NAME", true)]
    [InlineData("NAME,STATUS", false)]
    [InlineData("STATUS", false)]
    public void A_new_key_on_exactly_the_columns_of_a_bitmap_index_is_a_problem(string columns, bool refused)
    {
        var bitmap = new IndexInfo("SHOP", "BX", "BITMAP", false, "VALID", [new IndexColumn("STATUS", false, false), new IndexColumn("NAME", false, false)], null, false, true);

        var plan = PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("UK", ConstraintType.Unique, columns.Split(','))] }, Facts((Rows, 0)), indexes: [bitmap]);

        Assert.Equal(refused ? ["UK: Auf genau diesen Spalten liegt der Bitmap-Index BX. Er kann den Schlüssel nicht stützen, und einen zweiten Index lehnt Oracle ab (ORA-01408) – vorher den Bitmap-Index löschen."] : [],
            plan.Problems);
        Assert.Equal(refused ? 0 : 1, plan.Statements.Count);
    }

    /// <summary>
    /// Code review of WP-67: a foreign key on the columns of a UNIQUE dropped in the same draft got neither an index nor a word
    /// about it. Whether the key's index stays is not in the dictionary.
    /// </summary>
    [Fact]
    public void A_foreign_key_on_the_columns_of_a_dropped_key_warns_that_its_index_may_go()
    {
        static IndexInfo On(string name) => new("SHOP", name, "NORMAL", true, "VALID", [new IndexColumn("NAME", false, false)], null, false, true);
        var uk = new ConstraintInfo("UK_NAME", ConstraintType.Unique, ["NAME"], null, null, [], null, true, true, false, false, false);
        var draft = Draft() with { AddedConstraints = [new ConstraintDraft("FK", ConstraintType.ForeignKey, ["NAME"], References: Land.Table.Ref, ReferencedColumns: ["NAME"])] };
        DesignPlan Plan(TableDraft of, params IndexInfo[] indexes) => TableDesign.Plan(
            new DesignContext(Kunde, [uk], indexes, []) { Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land } }, of, Facts((Rows, 0)));
        const string Warning = "FK hat als Index nur UK_NAME, den Index des gelöschten Schlüssels.";

        var dropped = Plan(draft with { DroppedConstraints = ["UK_NAME"] }, On("UK_NAME"));
        Assert.Contains(dropped.Warnings, w => w.StartsWith(Warning, StringComparison.Ordinal));
        Assert.DoesNotContain(dropped.Statements, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal)); // refused if it stays (ORA-01408)

        // Nothing to say while the key stays, or another index is there for sure.
        Assert.DoesNotContain(Plan(draft, On("UK_NAME")).Warnings, w => w.StartsWith(Warning, StringComparison.Ordinal));
        Assert.DoesNotContain(Plan(draft with { DroppedConstraints = ["UK_NAME"] }, On("UK_NAME"), On("IX_NAME_STATUS") with { Columns = [new IndexColumn("NAME", false, false), new IndexColumn("STATUS", false, false)] }).Warnings,
            w => w.StartsWith(Warning, StringComparison.Ordinal));
    }

    [Fact]
    public void A_temporary_table_s_indexes_get_no_tablespace_and_a_bad_name_is_a_problem()
    {
        // Oracle ignores TABLESPACE on a temporary table's index and fails USING INDEX TABLESPACE with ORA-00600.
        var draft = WithLand(new ConstraintDraft("UK_NAME", ConstraintType.Unique, ["NAME"])) with { IndexTablespace = "INDX" };
        var temporary = TableDesign.Plan(new DesignContext(Kunde, [PkKunde], [], [])
        {
            Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land },
            Tablespaces = Tablespaces.None with { TemporaryTable = true },
        }, draft, Facts((Rows, 0)));
        Assert.Empty(temporary.Problems);
        Assert.Empty(temporary.NewIndexes); // nothing to offer the tablespace for
        Assert.DoesNotContain(temporary.Statements, s => s.Contains("TABLESPACE", StringComparison.Ordinal));

        // A name that is none never reaches the DDL (it would not quote): a problem instead of an exception.
        var bad = TableDesign.PlanNew(Ort with { Tablespace = "DA\"TA" }, NewDraft(NewColumn("ID", "NUMBER")) with { IndexTablespace = "IN\"DX" },
            new Dictionary<TableRef, TableDetails>(), []);
        Assert.Equal(2, bad.Problems.Count);
        Assert.DoesNotContain(bad.Statements, s => s.Contains("TABLESPACE", StringComparison.Ordinal));
    }

    [Fact]
    public void A_foreign_key_needs_a_key_of_the_referenced_table_fitting_types_and_as_many_columns()
    {
        ConstraintDraft Fk(string column, params string[] referenced) => new("FK", ConstraintType.ForeignKey, [column], References: Land.Table.Ref, ReferencedColumns: referenced);

        Assert.Equal(["FK: STATUS ist kein Primär- oder Unique-Schlüssel von LAND (ORA-02270)."], PlanWith(WithLand(Fk("LAND", "STATUS"))).Problems);
        Assert.Equal(["FK: UMSATZ (NUMBER(12,2)) kann nicht auf CODE (VARCHAR2(2)) verweisen – die Typen passen nicht (ORA-02267)."], PlanWith(WithLand(Fk("UMSATZ", "CODE"))).Problems);
        Assert.Equal(["FK: 1 Spalten verweisen auf 2 Spalten – die Anzahl muss gleich sein."], PlanWith(WithLand(Fk("LAND", "CODE", "NAME"))).Problems);
        Assert.Equal(["FK: Wähle die referenzierte Tabelle."], PlanWith(WithLand(new ConstraintDraft("FK", ConstraintType.ForeignKey, ["LAND"]))).Problems);
        Assert.Empty(PlanWith(WithLand(Fk("LAND", "CODE") with { References = new TableRef("SHOP", "NICHT_GELADEN"), ReferencedColumns = ["X"] })).Problems); // Oracle checks it
    }

    [Fact]
    public void A_foreign_key_may_reference_a_new_key_of_the_same_table()
    {
        var draft = Draft(new ColumnDraft(null, NewColumn("CHEF", "NUMBER"))) with
        {
            AddedConstraints =
            [
                new ConstraintDraft("FK_KUNDE_CHEF", ConstraintType.ForeignKey, ["CHEF"], References: Kunde.Table.Ref, ReferencedColumns: ["ID"], DeleteRule: "SET NULL"),
            ],
        };

        var plan = PlanWith(draft);

        Assert.Empty(plan.Problems);
        Assert.Contains($"""ALTER TABLE {T} ADD CONSTRAINT "FK_KUNDE_CHEF" FOREIGN KEY ("CHEF") REFERENCES "SHOP"."KUNDE" ("ID") ON DELETE SET NULL""", plan.Statements);
    }

    [Fact]
    public void A_second_primary_key_or_a_key_on_the_same_columns_is_refused_a_dropped_one_makes_room()
    {
        var pk = new ConstraintDraft("PK_KUNDE_NEU", ConstraintType.PrimaryKey, ["ID", "NAME"]);
        Assert.Equal(["Die Tabelle hat schon einen Primärschlüssel – erst diesen löschen (ORA-02260)."], PlanWith(Draft() with { AddedConstraints = [pk] }).Problems);
        Assert.Equal(["UK_ID: PK_KUNDE ist schon ein Schlüssel auf diesen Spalten (ORA-02261)."],
            PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("UK_ID", ConstraintType.Unique, ["ID"])] }).Problems);

        var replaced = PlanWith(Draft() with { DroppedConstraints = ["PK_KUNDE"], AddedConstraints = [pk] });
        Assert.Equal(
        [
            $"""ALTER TABLE {T} DROP CONSTRAINT "PK_KUNDE" """.TrimEnd(),
            $"""ALTER TABLE {T} ADD CONSTRAINT "PK_KUNDE_NEU" PRIMARY KEY ("ID", "NAME")""",
        ], replaced.Statements);
    }

    [Fact]
    public void A_referenced_key_is_not_dropped()
    {
        var incoming = new ForeignKeyInfo("FK_AUFTRAG_KUNDE", new TableRef("SHOP", "AUFTRAG"), ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);

        Assert.Equal(["PK_KUNDE wird von Fremdschlüsseln anderer Tabellen referenziert (FK_AUFTRAG_KUNDE); Oracle löscht den Schlüssel nicht (ORA-02273)."],
            PlanWith(Draft() with { DroppedConstraints = ["PK_KUNDE"] }, incoming: [incoming]).Problems);
    }

    [Fact]
    public void Dropping_the_primary_key_lets_its_column_allow_null()
    {
        var plan = PlanWith(Draft(Changed(Id, c => c with { Nullable = true })) with { DroppedConstraints = ["PK_KUNDE"] });

        // NOT NULL came with the key and went with it: MODIFY (… NULL) would be ORA-01451 (measured, review 3.83.0 table-design, A9).
        Assert.Equal([$"""ALTER TABLE {T} DROP CONSTRAINT "PK_KUNDE" """.TrimEnd()], plan.Statements);
    }

    /// <summary>Where NOT NULL comes from decides (review 3.83.0 table-design, A9; measured against Oracle 23).</summary>
    [Theory]
    [InlineData("SYS_C1", true, true, "MODIFY (\"ID\" NULL)")] // a NOT NULL of its own stays when the key goes
    [InlineData("SYS_C1", true, false, null)]
    [InlineData(null, false, false, "MODIFY (\"ID\" NOT NULL)")] // only the key kept it NOT NULL, the draft still says so
    [InlineData("NN_ID", false, false, null)] // named by the user, not dropped: it stays
    public void Dropping_the_key_leaves_not_null_as_the_draft_says(string? notNull, bool generated, bool nullable, string? expected)
    {
        var constraints = notNull is null ? new[] { PkKunde }
            : [PkKunde, new ConstraintInfo(notNull, ConstraintType.Check, ["ID"], "\"ID\" IS NOT NULL", null, [], null, true, true, false, false, generated)];

        var plan = TableDesign.Plan(new DesignContext(Kunde, constraints, [], []),
            Draft(Changed(Id, c => c with { Nullable = nullable })) with { DroppedConstraints = ["PK_KUNDE"] }, DataFacts.None);

        Assert.Equal(expected is null ? 1 : 2, plan.Statements.Count);
        Assert.Equal(expected is not null, plan.Statements.Any(s => expected is not null && s.EndsWith(expected, StringComparison.Ordinal)));
    }

    [Fact]
    public void Dropping_a_multi_column_constraint_lets_its_column_go_and_runs_first()
    {
        var unique = new ConstraintInfo("UK_KUNDE", ConstraintType.Unique, ["NAME", "STATUS"], null, null, [], null, true, true, false, false, false);
        var draft = Draft(Changed(Name, c => c) with { Dropped = true }) with { DroppedConstraints = ["UK_KUNDE"] };

        var plan = TableDesign.Plan(new DesignContext(Kunde, [PkKunde, unique], [], []), draft, DataFacts.None);

        Assert.Empty(plan.Problems);
        Assert.Equal(["DROP CONSTRAINT", "DROP COLUMN"], plan.Statements.Select(s => string.Join(' ', s.Split(' ')[3..5])));
    }

    [Fact]
    public void Checks_need_a_condition_and_names_must_be_free()
    {
        Assert.Equal(["CK: Ein Check braucht eine Bedingung."], PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("CK", ConstraintType.Check, [], "  ")] }).Problems);
        Assert.Equal(["Die Tabelle hat schon einen Constraint PK_KUNDE (ORA-02264)."],
            PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("PK_KUNDE", ConstraintType.Check, [], "UMSATZ >= 0")] }).Problems);

        var plan = PlanWith(Draft() with { AddedConstraints = [new ConstraintDraft("", ConstraintType.Check, ["UMSATZ"], "UMSATZ >= 0")] });
        Assert.Equal([$"""ALTER TABLE {T} ADD CHECK (UMSATZ >= 0)"""], plan.Statements); // no name: Oracle names it
    }

    [Fact]
    public void Constraint_columns_must_be_columns_of_the_draft()
    {
        var draft = Draft(Changed(Name, c => c with { Name = "NACHNAME" })) with { AddedConstraints = [new ConstraintDraft("UK", ConstraintType.Unique, ["NAME", "NACHNAME", "NACHNAME"])] };

        Assert.Equal(["UK: Die Tabelle hat keine Spalte NAME.", "UK: NACHNAME ist doppelt gewählt."], PlanWith(draft).Problems);
    }

    [Fact]
    public void New_constraints_ask_for_the_rows()
    {
        Assert.Equal([Rows], TableDesign.Questions(Kunde, Draft() with { AddedConstraints = [new ConstraintDraft("UK", ConstraintType.Unique, ["NAME"])] }));
    }

    [Theory]
    [InlineData(ConstraintType.PrimaryKey, "PK_KUNDE")]
    [InlineData(ConstraintType.Unique, "UK_KUNDE_NAME_STATUS")]
    [InlineData(ConstraintType.Check, "CK_KUNDE_NAME_STATUS")]
    [InlineData(ConstraintType.ForeignKey, "FK_KUNDE_LAND")]
    public void Constraint_names_are_suggested_by_kind(ConstraintType type, string name) =>
        Assert.Equal(name, TableDesign.SuggestConstraintName("Kunde", type, ["NAME", "STATUS"], "LAND", []));

    // ---- new table (stage 3) ----

    private static readonly NewTable Ort = new("SHOP", "ORT", "Orte mit PLZ");

    private static TableDraft NewDraft(params ColumnInfo[] columns) => new(columns.Select(c => new ColumnDraft(null, c)).ToList());

    private static DesignPlan PlanNew(TableDraft draft, NewTable? table = null, params string[] taken) =>
        TableDesign.PlanNew(table ?? Ort, draft, new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land }, taken);

    [Fact]
    public void A_new_table_is_created_with_its_keys_foreign_keys_index_and_comments()
    {
        var draft = NewDraft(
            NewColumn("ID", "NUMBER", nullable: false, identity: true),
            NewColumn("PLZ", "VARCHAR2", 5, nullable: false, comment: "Postleitzahl"),
            NewColumn("LAND", "VARCHAR2", 2, @default: "'DE'")) with
        {
            AddedConstraints =
            [
                new ConstraintDraft("FK_ORT_LAND", ConstraintType.ForeignKey, ["LAND"], References: Land.Table.Ref, ReferencedColumns: ["CODE"]),
                new ConstraintDraft("PK_ORT", ConstraintType.PrimaryKey, ["ID"]),
            ],
        };

        var plan = PlanNew(draft);

        Assert.Empty(plan.Problems);
        Assert.Empty(plan.Warnings); // a new table has no rows to check
        Assert.Equal(
        [
            """
            CREATE TABLE "SHOP"."ORT" (
                "ID" NUMBER(10) GENERATED BY DEFAULT AS IDENTITY,
                "PLZ" VARCHAR2(5 BYTE) NOT NULL,
                "LAND" VARCHAR2(2 BYTE) DEFAULT 'DE')
            """.ReplaceLineEndings("\n"),
            """ALTER TABLE "SHOP"."ORT" ADD CONSTRAINT "PK_ORT" PRIMARY KEY ("ID")""",
            """ALTER TABLE "SHOP"."ORT" ADD CONSTRAINT "FK_ORT_LAND" FOREIGN KEY ("LAND") REFERENCES "SHOP"."LAND" ("CODE")""",
            """CREATE INDEX "SHOP"."IX_ORT_LAND" ON "SHOP"."ORT" ("LAND")""",
            """COMMENT ON TABLE "SHOP"."ORT" IS 'Orte mit PLZ'""",
            """COMMENT ON COLUMN "SHOP"."ORT"."PLZ" IS 'Postleitzahl'""",
        ], plan.Statements);
        Assert.All(plan.Statements, sql => Assert.True(OracleSession.IsDdlStatement(sql), sql));
    }

    [Fact]
    public void A_new_table_needs_a_free_name_and_a_column()
    {
        Assert.Equal(["Gib einen Namen für die Tabelle ein."], PlanNew(NewDraft(NewColumn("ID", "NUMBER")), Ort with { Name = " " }).Problems);
        Assert.Equal(["Das Schema hat schon ein Objekt ORT (ORA-00955)."], PlanNew(NewDraft(NewColumn("ID", "NUMBER")), null, "KUNDE", "ORT").Problems);
        Assert.Equal(["Eine Tabelle braucht mindestens eine Spalte."], PlanNew(NewDraft()).Problems);
        Assert.Single(PlanNew(NewDraft(NewColumn("ID", "NUMBER")), Ort with { Name = "orte" }).Warnings); // needs quotes
    }

    [Fact]
    public void A_new_table_may_reference_itself_and_a_mandatory_column_needs_no_default()
    {
        var draft = NewDraft(NewColumn("ID", "NUMBER", nullable: false), NewColumn("PARENT_ID", "NUMBER")) with
        {
            AddedConstraints =
            [
                new ConstraintDraft("PK_ORT", ConstraintType.PrimaryKey, ["ID"]),
                new ConstraintDraft("FK_ORT_PARENT", ConstraintType.ForeignKey, ["PARENT_ID"], References: Ort.Ref, ReferencedColumns: ["ID"]),
            ],
        };

        var plan = PlanNew(draft);

        Assert.Empty(plan.Problems);
        Assert.Contains("""ALTER TABLE "SHOP"."ORT" ADD CONSTRAINT "FK_ORT_PARENT" FOREIGN KEY ("PARENT_ID") REFERENCES "SHOP"."ORT" ("ID")""", plan.Statements);
    }

    [Fact]
    public void A_new_table_and_the_indexes_it_creates_go_into_the_chosen_tablespaces()
    {
        var draft = NewDraft(NewColumn("ID", "NUMBER", nullable: false), NewColumn("LAND", "VARCHAR2", 2)) with
        {
            AddedConstraints =
            [
                new ConstraintDraft("PK_ORT", ConstraintType.PrimaryKey, ["ID"]),
                new ConstraintDraft("FK_ORT_LAND", ConstraintType.ForeignKey, ["LAND"], References: Land.Table.Ref, ReferencedColumns: ["CODE"]),
            ],
            IndexTablespace = "INDX",
        };
        var quota = Tablespaces.None with { Quota = new HashSet<string> { "DATA" } };

        var plan = TableDesign.PlanNew(Ort with { Comment = null, Tablespace = "DATA" }, draft, new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land }, [], quota);

        Assert.Equal(
        [
            """
            CREATE TABLE "SHOP"."ORT" (
                "ID" NUMBER(10) NOT NULL,
                "LAND" VARCHAR2(2 BYTE)) TABLESPACE "DATA"
            """.ReplaceLineEndings("\n"),
            """ALTER TABLE "SHOP"."ORT" ADD CONSTRAINT "PK_ORT" PRIMARY KEY ("ID") USING INDEX TABLESPACE "INDX" """.TrimEnd(),
            """ALTER TABLE "SHOP"."ORT" ADD CONSTRAINT "FK_ORT_LAND" FOREIGN KEY ("LAND") REFERENCES "SHOP"."LAND" ("CODE")""",
            """CREATE INDEX "SHOP"."IX_ORT_LAND" ON "SHOP"."ORT" ("LAND") TABLESPACE "INDX" """.TrimEnd(),
        ], plan.Statements);
        Assert.All(plan.Statements, sql => Assert.True(OracleSession.IsDdlStatement(sql), sql));
        Assert.Equal([new NewIndex("PK_ORT"), new NewIndex("IX_ORT_LAND", "FK_ORT_LAND")], plan.NewIndexes);
        Assert.Equal(["SHOP hat im Tablespace INDX kein Kontingent: Oracle lehnt die erste Zeile ab (ORA-01950), bei einer leeren Tabelle erst, wenn sie eine bekommt."],
            plan.Warnings); // once for both indexes, none for DATA
    }

    // ---- renamed and changed constraints ----

    private static readonly ConstraintInfo CkUmsatz = new("CK_UMSATZ", ConstraintType.Check, [], "UMSATZ >= 0", null, [], null, true, true, false, false, false);

    private static readonly ConstraintInfo FkLand = new("FK_KUNDE_LAND", ConstraintType.ForeignKey, ["STATUS"], null, Land.Table.Ref, ["CODE"], "NO ACTION", true, true, false, false, false);

    private static IndexInfo UniqueIndex(string name, string column) => new("SHOP", name, "NORMAL", true, "VALID", [new IndexColumn(column, false, false)], null, false, true);

    private static DesignPlan PlanEdits(TableDraft draft, IReadOnlyList<ConstraintInfo>? constraints = null, IReadOnlyList<IndexInfo>? indexes = null, DataFacts? facts = null) =>
        TableDesign.Plan(new DesignContext(Kunde, constraints ?? [PkKunde, CkUmsatz, FkLand], indexes ?? [UniqueIndex("PK_KUNDE", "ID")], []), draft, facts ?? DataFacts.None);

    private static TableDraft Edited(params ConstraintEdit[] edits) => Draft() with { ChangedConstraints = edits };

    [Fact]
    public void A_renamed_key_takes_its_index_of_the_same_name_along()
    {
        var plan = PlanEdits(Edited(new ConstraintEdit("PK_KUNDE", "PK_KUNDEN")));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} RENAME CONSTRAINT "PK_KUNDE" TO "PK_KUNDEN" """.TrimEnd(),
            """ALTER INDEX "SHOP"."PK_KUNDE" RENAME TO "PK_KUNDEN" """.TrimEnd(),
        ], plan.Statements);
        Assert.Empty(plan.Problems);
        Assert.Contains(plan.Warnings, w => w.StartsWith("PK_KUNDE → PK_KUNDEN", StringComparison.Ordinal));
        Assert.All(plan.Statements, sql => Assert.True(OracleSession.IsDdlStatement(sql), sql));

        Assert.Single(PlanEdits(Edited(new ConstraintEdit("PK_KUNDE", "PK_KUNDEN", RenameIndex: false))).Statements);
        Assert.Single(PlanEdits(Edited(new ConstraintEdit("PK_KUNDE", "PK_KUNDEN")), indexes: [UniqueIndex("SYS_C001", "ID")]).Statements); // another name: stays
        Assert.Equal(["Die Tabelle hat schon einen Index IX_KUNDE."],
            PlanEdits(Edited(new ConstraintEdit("PK_KUNDE", "IX_KUNDE")), indexes: [UniqueIndex("PK_KUNDE", "ID"), UniqueIndex("IX_KUNDE", "NAME")]).Problems);
    }

    /// <summary>
    /// Review 3.54.0, A14: names were checked against the table only – the plan looked fine and stopped with ORA-02264 or
    /// ORA-00955 after the drops of its first stage had run.
    /// </summary>
    [Fact]
    public void A_name_another_table_of_the_schema_holds_is_refused()
    {
        var elsewhere = new SchemaNames(new HashSet<string> { "UK_LAND", "FK_ANDERS" }, new HashSet<string> { "IX_LAND" });
        DesignPlan Plan(TableDraft draft, params IndexInfo[] more) =>
            TableDesign.Plan(new DesignContext(Kunde, [PkKunde, CkUmsatz, FkLand], [UniqueIndex("PK_KUNDE", "ID"), .. more], []) { Elsewhere = elsewhere }, draft, DataFacts.None);

        Assert.Equal(["Eine andere Tabelle des Schemas hat schon einen Constraint UK_LAND (ORA-02264)."],
            Plan(Edited(new ConstraintEdit("CK_UMSATZ", "UK_LAND", "UMSATZ >= 0"))).Problems);
        Assert.Equal(["Eine andere Tabelle des Schemas hat schon einen Index IX_LAND (ORA-00955)."],
            Plan(Edited(new ConstraintEdit("PK_KUNDE", "IX_LAND"))).Problems);
        Assert.Contains("Eine andere Tabelle des Schemas hat schon einen Constraint FK_ANDERS (ORA-02264).",
            Plan(Draft() with { AddedConstraints = [new ConstraintDraft("FK_ANDERS", ConstraintType.Unique, ["NAME"])] }).Problems);

        // Review of R8: a new key creates an index of its name – unless an index of the table starts with its columns.
        var newKey = Draft() with { AddedConstraints = [new ConstraintDraft("IX_LAND", ConstraintType.Unique, ["NAME"])] };
        Assert.Equal(["Eine andere Tabelle des Schemas hat schon einen Index IX_LAND (ORA-00955)."], Plan(newKey).Problems);
        Assert.Empty(Plan(newKey, UniqueIndex("IX_KUNDE_NAME", "NAME")).Problems);

        // Not the index of a key the plan drops: it goes with its key, and the new one creates IX_LAND.
        var ukName = new ConstraintInfo("UK_KUNDE_NAME", ConstraintType.Unique, ["NAME"], null, null, [], null, true, true, false, false, false);
        var replacing = TableDesign.Plan(new DesignContext(Kunde, [PkKunde, ukName], [UniqueIndex("PK_KUNDE", "ID"), UniqueIndex("UK_KUNDE_NAME", "NAME")], []) { Elsewhere = elsewhere },
            newKey with { DroppedConstraints = ["UK_KUNDE_NAME"] }, DataFacts.None);
        Assert.Equal(["Eine andere Tabelle des Schemas hat schon einen Index IX_LAND (ORA-00955)."], replacing.Problems);
    }

    [Fact]
    public void A_renamed_check_or_foreign_key_keeps_its_definition()
    {
        var plan = PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_KUNDE_UMSATZ", "UMSATZ >= 0"), new ConstraintEdit("FK_KUNDE_LAND", "FK_LAND")));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} RENAME CONSTRAINT "CK_UMSATZ" TO "CK_KUNDE_UMSATZ" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME CONSTRAINT "FK_KUNDE_LAND" TO "FK_LAND" """.TrimEnd(),
        ], plan.Statements);
        Assert.Empty(PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", " UMSATZ >= 0 "))).Statements); // blanks are no change
    }

    [Fact]
    public void A_new_condition_is_added_before_the_old_check_goes()
    {
        var plan = PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", "UMSATZ >= 0 AND UMSATZ < 1000000")) with
        {
            AddedConstraints = [new ConstraintDraft("UK_NAME", ConstraintType.Unique, ["NAME"])],
        }, facts: Facts((Rows, 3)));

        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD CONSTRAINT "UK_NAME" UNIQUE ("NAME")""",
            $"""ALTER TABLE {T} ADD CONSTRAINT "FS_CHECK_1" CHECK (UMSATZ >= 0 AND UMSATZ < 1000000)""",
            $"""ALTER TABLE {T} DROP CONSTRAINT "CK_UMSATZ" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME CONSTRAINT "FS_CHECK_1" TO "CK_UMSATZ" """.TrimEnd(),
        ], plan.Statements);
        Assert.Contains(plan.Warnings, w => w.StartsWith("CK_UMSATZ: Die neue Bedingung", StringComparison.Ordinal));
        Assert.Contains(plan.Warnings, w => w.StartsWith("Neue Constraints prüfen", StringComparison.Ordinal));
        Assert.Equal([Rows], TableDesign.Questions(Kunde, Edited(new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", "UMSATZ > 0"))));
    }

    [Fact]
    public void A_check_with_a_new_condition_and_name_needs_no_name_in_between()
    {
        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD CONSTRAINT "CK_POSITIV" CHECK (UMSATZ > 0)""",
            $"""ALTER TABLE {T} DROP CONSTRAINT "CK_UMSATZ" """.TrimEnd(),
        ], PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_POSITIV", "UMSATZ > 0"))).Statements);

        var generated = CkUmsatz with { Name = "SYS_C0042", GeneratedName = true };
        Assert.Equal(
        [
            $"""ALTER TABLE {T} ADD CHECK (UMSATZ > 0)""",
            $"""ALTER TABLE {T} DROP CONSTRAINT "SYS_C0042" """.TrimEnd(),
        ], PlanEdits(Edited(new ConstraintEdit("SYS_C0042", "SYS_C0042", "UMSATZ > 0")), [generated]).Statements);

        Assert.Equal(["CK_UMSATZ: Ein Check braucht eine Bedingung."], PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", " "))).Problems);
    }

    [Fact]
    public void A_new_delete_rule_drops_and_adds_the_foreign_key_on_the_renamed_columns()
    {
        var draft = Draft(Changed(Status, c => c with { Name = "LAND" })) with { ChangedConstraints = [new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND", DeleteRule: "CASCADE")] };

        var plan = PlanEdits(draft);

        Assert.Equal(
        [
            $"""ALTER TABLE {T} DROP CONSTRAINT "FK_KUNDE_LAND" """.TrimEnd(),
            $"""ALTER TABLE {T} RENAME COLUMN "STATUS" TO "LAND" """.TrimEnd(),
            $"""ALTER TABLE {T} ADD CONSTRAINT "FK_KUNDE_LAND" FOREIGN KEY ("LAND") REFERENCES "SHOP"."LAND" ("CODE") ON DELETE CASCADE""",
        ], plan.Statements);
        Assert.Contains(plan.Warnings, w => w.StartsWith("FK_KUNDE_LAND wird gelöscht", StringComparison.Ordinal));
        Assert.Empty(PlanEdits(Edited(new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND"))).Statements); // NO ACTION is none
    }

    [Fact]
    public void A_new_constraint_name_must_be_given_and_free()
    {
        Assert.Equal(["Die Tabelle hat schon einen Constraint PK_KUNDE (ORA-02264)."], PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "PK_KUNDE", "UMSATZ >= 0"))).Problems);
        Assert.Equal(["CK_UMSATZ: Gib einen Namen für den Constraint ein."], PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "", "UMSATZ >= 0"))).Problems);

        // Swapped names would need one in between.
        Assert.Equal(2, PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "FK_KUNDE_LAND", "UMSATZ >= 0"), new ConstraintEdit("FK_KUNDE_LAND", "CK_UMSATZ"))).Problems.Count);

        // The name of a dropped one is free; a new constraint cannot take the name a renamed one gets.
        Assert.Empty(PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "FK_KUNDE_LAND", "UMSATZ >= 0")) with { DroppedConstraints = ["FK_KUNDE_LAND"] }).Problems);
        Assert.Equal(["Die Tabelle hat schon einen Constraint CK_NEU (ORA-02264)."], PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_NEU", "UMSATZ >= 0")) with
        {
            AddedConstraints = [new ConstraintDraft("CK_NEU", ConstraintType.Check, [], "NAME IS NOT NULL")],
        }).Problems);
    }

    [Fact]
    public void A_changed_constraint_on_a_dropped_column_is_a_problem_a_rename_is_not()
    {
        var check = CkUmsatz with { Columns = ["UMSATZ"] };
        var dropUmsatz = Draft(Changed(Umsatz, c => c) with { Dropped = true });

        var changed = PlanEdits(dropUmsatz with { ChangedConstraints = [new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", "UMSATZ > 0")] }, [PkKunde, check, FkLand]);
        Assert.Equal(["CK_UMSATZ: Die Spalte UMSATZ wird gelöscht, und Oracle löscht den Constraint mit ihr – die Änderung zurücknehmen oder den Constraint löschen."],
            changed.Problems);
        Assert.Equal(changed.Problems, changed.ConstraintProblems);

        var fk = PlanEdits(Draft(Changed(Status, c => c) with { Dropped = true }) with { ChangedConstraints = [new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND", DeleteRule: "CASCADE")] });
        Assert.Single(fk.Problems);

        var renamed = PlanEdits(dropUmsatz with { ChangedConstraints = [new ConstraintEdit("CK_UMSATZ", "CK_POSITIV", "UMSATZ >= 0")] }, [PkKunde, check, FkLand]);
        Assert.Empty(renamed.Problems);
    }

    [Fact]
    public void Only_edits_that_check_the_rows_again_need_them_counted()
    {
        IReadOnlyList<ConstraintInfo> constraints = [PkKunde, CkUmsatz, FkLand];

        Assert.Empty(TableDesign.Questions(Kunde, Edited(new ConstraintEdit("PK_KUNDE", "PK_KUNDEN"), new ConstraintEdit("CK_UMSATZ", "CK_X", " UMSATZ >= 0")), constraints));
        Assert.Equal([Rows], TableDesign.Questions(Kunde, Edited(new ConstraintEdit("FK_KUNDE_LAND", "FK_KUNDE_LAND", DeleteRule: "SET NULL")), constraints));
        Assert.Empty(TableDesign.Questions(Kunde, Edited(new ConstraintEdit("CK_UMSATZ", "CK_UMSATZ", "UMSATZ > 0")) with { DroppedConstraints = ["CK_UMSATZ"] }, constraints));
        Assert.Equal([Rows], TableDesign.Questions(Kunde, Edited(new ConstraintEdit("PK_KUNDE", "PK_KUNDEN")))); // without the constraints: counted
    }

    [Fact]
    public void Constraint_problems_are_told_apart_from_the_columns()
    {
        var plan = PlanEdits(Draft(Changed(Name, c => c with { Name = "" })) with { ChangedConstraints = [new ConstraintEdit("CK_UMSATZ", "PK_KUNDE", "UMSATZ >= 0")] });

        Assert.Equal(2, plan.Problems.Count);
        Assert.Equal(["Die Tabelle hat schon einen Constraint PK_KUNDE (ORA-02264)."], plan.ConstraintProblems);
    }

    [Fact]
    public void The_edit_of_a_dropped_constraint_is_none()
    {
        var plan = PlanEdits(Edited(new ConstraintEdit("CK_UMSATZ", "CK_NEU", "UMSATZ > 0")) with { DroppedConstraints = ["CK_UMSATZ"] });

        Assert.Equal([$"""ALTER TABLE {T} DROP CONSTRAINT "CK_UMSATZ" """.TrimEnd()], plan.Statements);
    }

    // ---- the table as it is once the steps before ran (review 3.83.0 table-design, B2) ----

    private static IndexInfo Index(string name, params string[] columns) =>
        new("SHOP", name, "NORMAL", false, "VALID", columns.Select(c => new IndexColumn(c, c.Contains('('), false)).ToList(), null, false, true);

    private static ConstraintInfo Constraint(string name, ConstraintType type, string[] columns, TableRef? references = null, string[]? referenced = null) =>
        new(name, type, columns, null, references, referenced ?? [], null, true, true, false, false, false);

    /// <summary>A10: a renamed column was looked for among the old names – its index created again, its key not seen.</summary>
    [Fact]
    public void New_constraints_meet_the_indexes_and_keys_of_renamed_columns()
    {
        var renamed = Draft(Changed(Name, c => c with { Name = "NACHNAME" })) with
        {
            AddedConstraints =
            [
                new ConstraintDraft("FK_A", ConstraintType.ForeignKey, ["NACHNAME"], References: Land.Table.Ref, ReferencedColumns: ["CODE"]),
                new ConstraintDraft("UK_B", ConstraintType.Unique, ["NACHNAME"]),
            ],
        };
        DesignPlan With(TableDraft draft, ConstraintInfo[] constraints, params IndexInfo[] indexes) => TableDesign.Plan(
            new DesignContext(Kunde, constraints, indexes, []) { Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land } }, draft, Facts((Rows, 0)));

        var foreignKey = renamed with { AddedConstraints = [renamed.AddedConstraints[0]] };
        Assert.Contains(With(foreignKey, []).Statements, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal));
        Assert.DoesNotContain(With(foreignKey, [], Index("IX_NAME", "NAME")).Statements, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal)); // ORA-01408
        Assert.Contains(With(renamed, [Constraint("UK_A", ConstraintType.Unique, ["NAME"])]).Problems, p => p.Contains("UK_A", StringComparison.Ordinal)); // ORA-02261
    }

    [Fact]
    public void An_index_that_goes_with_a_dropped_column_covers_no_foreign_key_and_two_foreign_keys_share_one()
    {
        var land = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land, [Land.Table.Ref with { Name = "ORT" }] = Land };
        ConstraintDraft Fk(string name, string table) => new(name, ConstraintType.ForeignKey, ["NAME"], References: Land.Table.Ref with { Name = table }, ReferencedColumns: ["CODE"]);
        var draft = Draft(new ColumnDraft("NOTIZ", Notiz, Dropped: true)) with { AddedConstraints = [Fk("FK_A", "LAND"), Fk("FK_B", "ORT")] };

        var plan = TableDesign.Plan(new DesignContext(Kunde, [], [Index("IX_BOTH", "NAME", "NOTIZ")], []) { Referenced = land }, draft, Facts((Rows, 0)));

        Assert.Empty(plan.Problems);
        Assert.Single(plan.Statements, s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public void A_new_key_replaces_one_that_goes_with_its_column()
    {
        var plan = PlanWith(Draft(new ColumnDraft("ID", Id, Dropped: true)) with { AddedConstraints = [new ConstraintDraft("PK_NEU", ConstraintType.PrimaryKey, ["NAME"])] },
            Facts((Rows, 0)));

        Assert.Empty(plan.Problems); // was "the table has a primary key already"
    }

    /// <summary>A27: the table's own foreign key goes first, then the key it references.</summary>
    [Fact]
    public void A_key_and_the_tables_own_foreign_key_on_it_are_dropped_together()
    {
        var self = new ForeignKeyInfo("FK_VATER", Kunde.Table.Ref, ["UMSATZ"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
        var constraints = new[] { PkKunde, Constraint("FK_VATER", ConstraintType.ForeignKey, ["UMSATZ"], Kunde.Table.Ref, ["ID"]) };
        DesignPlan Drop(params string[] names) => TableDesign.Plan(new DesignContext(Kunde, constraints, [], [self]), Draft() with { DroppedConstraints = names }, DataFacts.None);

        var both = Drop("PK_KUNDE", "FK_VATER");
        Assert.Empty(both.Problems);
        Assert.EndsWith("\"FK_VATER\"", both.Statements[0], StringComparison.Ordinal);
        Assert.Single(Drop("PK_KUNDE").Problems);
    }

    /// <summary>A26, measured against Oracle 23: ORA-54031 for dropping or changing the base of a virtual column, ORA-30556 under a function-based index.</summary>
    [Fact]
    public void Columns_a_virtual_column_or_a_function_index_computes_with_keep_their_type()
    {
        var brutto = new ColumnInfo("BRUTTO", "NUMBER", null, false, null, null, true, false, "\"UMSATZ\"*1.19", 6, IsVirtual: true);
        var table = Kunde with { Columns = [.. Kunde.Columns, brutto] };
        DesignPlan On(IndexInfo[] indexes, params ColumnDraft[] changes) => TableDesign.Plan(new DesignContext(table, [], indexes, []),
            new TableDraft([.. table.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? Same(c))]), Facts((Values("UMSATZ"), 0), (Values("NAME"), 0)));

        Assert.Contains("BRUTTO", Assert.Single(On([], new ColumnDraft("UMSATZ", Umsatz, Dropped: true)).Problems), StringComparison.Ordinal);
        Assert.Contains("BRUTTO", Assert.Single(On([], Changed(Umsatz, c => c with { Precision = 20 })).Problems), StringComparison.Ordinal);
        Assert.Contains(On([], Changed(Umsatz, c => c with { Name = "NETTO" })).Warnings, w => w.Contains("BRUTTO", StringComparison.Ordinal));
        Assert.Empty(On([], Changed(Umsatz, c => c with { Default = "0" })).Problems);

        var both = On([], new ColumnDraft("UMSATZ", Umsatz, Dropped: true), new ColumnDraft("BRUTTO", brutto, Dropped: true));
        Assert.Empty(both.Problems);
        Assert.Equal([$"""ALTER TABLE {T} DROP COLUMN "BRUTTO" """.TrimEnd(), $"""ALTER TABLE {T} DROP COLUMN "UMSATZ" """.TrimEnd()], both.Statements);

        var longer = Changed(Name, c => c with { Length = 100 });
        Assert.Contains("IX_UPPER", Assert.Single(On([Index("IX_UPPER", "UPPER(\"NAME\")")], longer).Problems), StringComparison.Ordinal);
        var descending = Index("IX_DESC", "NAME") with { Columns = [new IndexColumn("NAME", false, true)] };
        Assert.Contains("IX_DESC", Assert.Single(On([descending], longer).Problems), StringComparison.Ordinal);
        Assert.Empty(On([Index("IX_NAME", "NAME")], longer).Problems);
    }

    /// <summary>A28: each measured against Oracle 23, each came only after the statements before it were committed.</summary>
    [Fact]
    public void What_Oracle_refuses_for_certain_is_a_problem_before_anything_runs()
    {
        static string One(DesignPlan plan) => Assert.Single(plan.Problems);
        ColumnDraft Added(ColumnInfo column) => new(null, column);
        ConstraintDraft Unique(string name, string column) => new(name, ConstraintType.Unique, [column]);

        Assert.StartsWith("NR: Eine Identity-Spalte muss NUMBER sein", One(Plan(Draft(Added(NewColumn("NR", "VARCHAR2", 50, identity: true))))), StringComparison.Ordinal);
        Assert.StartsWith("N2: Eine Tabelle kann nur eine Identity-Spalte haben, N1", One(Plan(Draft(Added(NewColumn("N1", "NUMBER", identity: true)), Added(NewColumn("N2", "NUMBER", identity: true))))), StringComparison.Ordinal);
        Assert.StartsWith("SEIT: Größe 50", One(Plan(Draft(Added(NewColumn("SEIT", "TIMESTAMP(50)"))))), StringComparison.Ordinal);
        foreach (var type in new[] { "CLOB", "JSON", "XMLTYPE", "TIMESTAMP(6) WITH TIME ZONE" })
        {
            Assert.StartsWith("UK_X: Ein Schlüssel kann X", One(PlanWith(Draft(Added(NewColumn("X", type))) with { AddedConstraints = [Unique("UK_X", "X")] })), StringComparison.Ordinal);
        }

        Assert.Empty(PlanWith(Draft(Added(NewColumn("X", "TIMESTAMP(6) WITH LOCAL TIME ZONE"))) with { AddedConstraints = [Unique("UK_X", "X")] }).Problems);

        var fk = new ConstraintDraft("FK_NEU", ConstraintType.ForeignKey, ["NAME"], References: Land.Table.Ref, ReferencedColumns: ["CODE"]);
        DesignPlan On(DesignContext context, params ConstraintDraft[] added) =>
            TableDesign.Plan(context with { Referenced = new Dictionary<TableRef, TableDetails> { [Land.Table.Ref] = Land } }, Draft() with { AddedConstraints = added }, Facts((Rows, 0)));
        var bare = DesignContext.Of(Kunde);
        Assert.Contains("FK_ALT", One(On(bare with { Constraints = [Constraint("FK_ALT", ConstraintType.ForeignKey, ["NAME"], Land.Table.Ref, ["CODE"])] }, fk)), StringComparison.Ordinal);
        Assert.Contains("FK_NEU", One(On(bare, fk, fk with { Name = "FK_NOCHMAL", DeleteRule = "CASCADE" })), StringComparison.Ordinal);
        Assert.Contains("temporäre", One(On(bare with { Tablespaces = Tablespaces.None with { TemporaryTable = true } }, fk)), StringComparison.Ordinal);
        Assert.Contains("Index", One(On(bare with { Indexes = [Index("UK_NAME", "UMSATZ")] }, Unique("UK_NAME", "NAME"))), StringComparison.Ordinal);
        Assert.Empty(On(bare with { Indexes = [Index("UK_NAME", "NAME")] }, Unique("UK_NAME", "NAME")).Problems); // Oracle takes it
        Assert.Contains("index-organisierten", One(TableDesign.Plan(new DesignContext(Kunde with { IsIndexOrganized = true }, [PkKunde], [], []),
            Draft() with { DroppedConstraints = ["PK_KUNDE"] }, DataFacts.None)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("VARCHAR2", "CHAR", false)]
    [InlineData("VARCHAR2", "NVARCHAR2", false)]
    [InlineData("DATE", "TIMESTAMP(6)", false)]
    [InlineData("BINARY_FLOAT", "NUMBER", false)]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP(6)", true)]
    [InlineData("FLOAT", "NUMBER", true)]
    public void A_foreign_key_references_only_the_same_type(string from, string to, bool expected) => // measured, ORA-02267
        Assert.Equal(expected, OracleTypes.CanReference(from, to));

    /// <summary>
    /// Review 3.83.0 table-design, C6: a check or foreign key written anew keeps its state, one on the own table follows the
    /// renamed column it references.
    /// </summary>
    [Fact]
    public void A_constraint_written_anew_keeps_its_state()
    {
        var check = new ConstraintInfo("CK_U", ConstraintType.Check, ["UMSATZ"], "UMSATZ > 0", null, [], null, true, false, true, true, false);
        var self = Constraint("FK_SELF", ConstraintType.ForeignKey, ["UMSATZ"], Kunde.Table.Ref, ["ID"]) with { Enabled = false, Validated = false, Deferrable = true };
        var plan = TableDesign.Plan(new DesignContext(Kunde, [check, self], [], []), Draft(Changed(Id, c => c with { Name = "NR" })) with
        {
            ChangedConstraints = [new ConstraintEdit("CK_U", "CK_U", "UMSATZ > 1"), new ConstraintEdit("FK_SELF", "FK_SELF", DeleteRule: "CASCADE")],
        }, Facts((Rows, 0)));

        Assert.EndsWith("CHECK (UMSATZ > 1) DEFERRABLE INITIALLY DEFERRED ENABLE NOVALIDATE", Assert.Single(plan.Statements, s => s.Contains("CHECK (", StringComparison.Ordinal)), StringComparison.Ordinal);
        var foreignKey = Assert.Single(plan.Statements, s => s.Contains("FOREIGN KEY (", StringComparison.Ordinal));
        Assert.Contains("(\"NR\") ON DELETE CASCADE DEFERRABLE", foreignKey, StringComparison.Ordinal);
        Assert.Contains("DISABLE", foreignKey, StringComparison.Ordinal);
    }

    /// <summary>Code review of R18: a unit of EXTRACT or an interval is no column, though a renamed one may be called so.</summary>
    [Theory]
    [InlineData("EXTRACT(YEAR FROM GEAENDERT) > 2000", true)]
    [InlineData("GEAENDERT > DATE '2020-01-01' + INTERVAL '3' YEAR(2)", true)]
    [InlineData("GEAENDERT < DATE '2020-01-01' + INTERVAL '3-1' YEAR TO YEAR", true)]
    [InlineData("YEAR > 2000", false)]
    [InlineData("EXTRACT(YEAR FROM GEAENDERT) > YEAR", false)]
    public void A_condition_naming_a_unit_is_no_condition_naming_a_renamed_column(string condition, bool runs)
    {
        var year = new ColumnInfo("YEAR", "NUMBER", null, false, 4, 0, true, false, null, 9);
        var table = Kunde with { Columns = [.. Kunde.Columns, year] };
        var draft = Draft() with
        {
            Columns = [.. Kunde.Columns.Select(c => new ColumnDraft(c.Name, c)), new ColumnDraft("YEAR", year with { Name = "JAHR" })],
            AddedConstraints = [new ConstraintDraft("CK_D", ConstraintType.Check, [], condition)],
        };

        Assert.Equal(runs, TableDesign.Plan(new DesignContext(table, [], [], []), draft, Facts((Rows, 0))).Problems.Count == 0);
    }

    /// <summary>C7: not counted is not "none" – the plan says so.</summary>
    [Fact]
    public void Not_null_without_a_count_is_a_warning() =>
        Assert.Contains(Plan(Draft(Changed(Name, c => c with { Nullable = false }))).Warnings, w => w.StartsWith("NAME", StringComparison.Ordinal));

    /// <summary>A23: a table that is not there is a problem, one that was not read a warning – neither went without a word before.</summary>
    [Fact]
    public void A_referenced_table_missing_is_a_problem_and_unread_a_warning()
    {
        var draft = Draft() with { AddedConstraints = [new ConstraintDraft("FK_X", ConstraintType.ForeignKey, ["NAME"], References: Land.Table.Ref, ReferencedColumns: ["CODE"])] };

        Assert.Equal(["FK_X: Die Tabelle SHOP.LAND gibt es hier nicht."],
            TableDesign.Plan(DesignContext.Of(Kunde) with { Missing = new HashSet<TableRef> { Land.Table.Ref } }, draft, DataFacts.None).Problems);
        var unread = TableDesign.Plan(DesignContext.Of(Kunde), draft, DataFacts.None);
        Assert.Empty(unread.Problems);
        Assert.Contains("FK_X: Die Struktur von SHOP.LAND wurde nicht gelesen, Schlüssel und Typen sind nicht geprüft.", unread.Warnings);
    }

    /// <summary>A33: the check comes after the rename, when nothing is called so any more (ORA-00904).</summary>
    [Fact]
    public void A_condition_naming_a_renamed_or_dropped_column_is_a_problem()
    {
        var check = new ConstraintInfo("CK_U", ConstraintType.Check, ["UMSATZ"], "\"UMSATZ\">0", null, [], null, true, true, false, false, false);
        DesignPlan With(string condition, ColumnDraft change) => TableDesign.Plan(new DesignContext(Kunde, [check], [], []),
            Draft(change) with { ChangedConstraints = [new ConstraintEdit("CK_U", "CK_U", condition)] }, Facts((Rows, 0)));

        Assert.StartsWith("CK_U: Die Bedingung nennt UMSATZ", Assert.Single(With("umsatz > 1", Changed(Umsatz, c => c with { Name = "ERLOES" })).Problems), StringComparison.Ordinal);
        Assert.Empty(With("ERLOES > 1", Changed(Umsatz, c => c with { Name = "ERLOES" })).Problems);
        Assert.Empty(With("UMSATZ > 1", Changed(Name, c => c with { Name = "NACHNAME" })).Problems);
    }

    /// <summary>A29: names the schema has already, for a new table too – CREATE TABLE was committed, then ORA-02264.</summary>
    [Fact]
    public void A_new_tables_constraint_cannot_take_a_name_of_the_schema()
    {
        var elsewhere = new SchemaNames(new HashSet<string> { "PK_ORT" }, new HashSet<string>());

        var plan = TableDesign.PlanNew(Ort, NewDraft(NewColumn("ID", "NUMBER")) with { AddedConstraints = [new ConstraintDraft("PK_ORT", ConstraintType.PrimaryKey, ["ID"])] },
            new Dictionary<TableRef, TableDetails>(), [], elsewhere: elsewhere);

        Assert.Contains("PK_ORT", Assert.Single(plan.Problems), StringComparison.Ordinal);
    }

    /// <summary>A18: counted with rows that are rolled back before the DDL.</summary>
    [Fact]
    public void Counts_of_an_open_transaction_are_said_to_be_uncertain_only_where_they_count()
    {
        var facts = new DataFacts(new Dictionary<DataQuestion, long> { [Nulls("NAME")] = 0 }) { CountedUncommitted = true };

        Assert.Contains(Plan(Draft(Changed(Name, c => c with { Nullable = false })), facts).Warnings, w => w.Contains("nicht committeten", StringComparison.Ordinal));
        Assert.DoesNotContain(Plan(Draft(Changed(Name, c => c with { Comment = "x" })), facts).Warnings, w => w.Contains("nicht committeten", StringComparison.Ordinal));
    }
}
