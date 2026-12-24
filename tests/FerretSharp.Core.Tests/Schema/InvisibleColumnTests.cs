using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Data;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>
/// WP-119: INVISIBLE columns are in every column list. What shows them by itself, what writes them into DDL, and what an export
/// leaves out. The statements were tried against Oracle 23 (InvisibleColumnTests of the integration tests).
/// </summary>
public sealed class InvisibleColumnTests
{
    private static ColumnInfo Col(string name, int position, bool invisible = false, bool nullable = true, string? @default = null, string? comment = null) =>
        new(name, "NUMBER", null, false, null, null, nullable, false, @default, position, comment, IsInvisible: invisible);

    private static readonly ColumnInfo Id = Col("ID", 1, nullable: false);
    private static readonly ColumnInfo Betrag = Col("BETRAG", 2);
    private static readonly ColumnInfo Intern = Col("INTERN", 3, invisible: true);

    private static TableDetails Table(params ColumnInfo[] columns) =>
        new(new TableSummary("APP", "KONTO", TableKind.Table), columns, ["ID"], [], false);

    private static readonly TableDetails Konto = Table(Id, Betrag, Intern);

    private static readonly TableRef Ref = new("APP", "KONTO");

    // ---- what is shown ----

    [Fact]
    public void An_invisible_column_shows_by_itself_only_if_the_row_needs_it()
    {
        Assert.False(Konto.ShownByDefault(Intern));
        Assert.True(Konto.ShownByDefault(Betrag));
        Assert.True((Konto with { PrimaryKey = ["INTERN"] }).ShownByDefault(Intern));
        Assert.True(Konto.ShownByDefault(Intern with { Nullable = false })); // an insert without it fails
        Assert.False(Konto.ShownByDefault(Intern with { Nullable = false, Default = "0" }));
        Assert.False(Konto.ShownByDefault(Intern with { Nullable = false, IsIdentity = true }));
        Assert.False(Konto.ShownByDefault(Intern with { Nullable = false, DefaultOnNull = true }));
        Assert.False(Konto.ShownByDefault(Intern with { Nullable = false, DefaultNotRead = true })); // the read of a whole schema
        Assert.True(Konto.ShownByDefault(Intern with { Nullable = false, Default = "null" })); // a default taken away: DEFAULT NULL
        // Nobody inserts into a view here: NOT NULL there says nothing about a new row.
        Assert.False((Konto with { Table = Konto.Table with { Kind = TableKind.View } }).ShownByDefault(Intern with { Nullable = false }));

        Assert.Equal([0, 1], Konto.ShownColumns(invisible: false));
        Assert.Equal([0, 1, 2], Konto.ShownColumns(invisible: true));
    }

    [Fact]
    public void Exports_write_what_is_shown_and_insert_writes_all()
    {
        var rows = new[] { new RowData(RowKey.None.Instance, [1m, 2m, 3m]) };
        var shown = Konto.ShownColumns(invisible: false);

        Assert.Equal("ID;BETRAG\r\n1;2\r\n", DelimitedExport.Build(Konto, rows, ';', shown).Text);
        Assert.Equal("ID;BETRAG;INTERN\r\n1;2;3\r\n", DelimitedExport.Build(Konto, rows, ';').Text);
        Assert.Equal(["ID", "BETRAG"], CopiedTable.Of(Konto, rows, shown).Headers);
        Assert.Equal(["1", "2"], CopiedTable.Of(Konto, rows, shown).Rows[0].Select(c => c.Text));
        Assert.Equal([0, 1], PresentedExport.Columns(TablePresentation.Plain(Konto), DisplayNames.None, shown).Select(c => c.Source));
        Assert.Equal([0, 1], ExportColumn.Raw(Konto, shown).Select(c => c.Source));
        Assert.Contains("(\"ID\", \"BETRAG\", \"INTERN\") VALUES (1, 2, 3)", InsertExport.Build(Konto, rows).Text, StringComparison.Ordinal);
    }

    /// <summary>A gap in the middle (the hidden column before a shown one) must not shift values, nor offer the raw Excel variant.</summary>
    [Fact]
    public void A_hidden_column_before_a_shown_one_does_not_shift_the_values()
    {
        var table = Table(Id, Intern, Betrag with { IsInvisible = true, Nullable = false });
        var rows = new[] { new RowData(RowKey.None.Instance, [1m, 2m, 3m]) };
        var shown = table.ShownColumns(invisible: false);

        Assert.Equal([0, 2], shown);
        Assert.Equal("ID;BETRAG\r\n1;3\r\n", DelimitedExport.Build(table, rows, ';', shown).Text);
        Assert.False(ExportColumn.DiffersFromRaw(PresentedExport.Columns(TablePresentation.Plain(table), DisplayNames.None, shown)));
    }

    [Fact]
    public void The_statement_of_a_tab_names_the_invisible_columns_it_shows()
    {
        const string From = "\n  FROM \"APP\".\"KONTO\" t\n ORDER BY t.\"ID\"";

        Assert.Equal("SELECT t.*" + From, QueryBuilder.BuildSelectStar(Konto, [], []).Sql);
        Assert.Equal("SELECT t.*, t.\"INTERN\"" + From, QueryBuilder.BuildSelectStar(Konto, [], [], invisible: true).Sql);
        Assert.Equal("SELECT t.*, t.\"INTERN\"" + From, QueryBuilder.BuildSelectStar(Table(Id, Betrag, Intern with { Nullable = false }), [], []).Sql);
    }

    // ---- DDL ----

    [Fact]
    public void Invisible_stands_right_behind_the_type()
    {
        Assert.Equal("\"INTERN\" NUMBER INVISIBLE", OracleDdl.ColumnDefinition(Intern));
        Assert.Equal("\"INTERN\" NUMBER INVISIBLE DEFAULT 1 NOT NULL", OracleDdl.ColumnDefinition(Intern with { Default = "1", Nullable = false }));
        Assert.Equal("\"INTERN\" NUMBER INVISIBLE GENERATED ALWAYS AS (\"ID\"+1) VIRTUAL", OracleDdl.ColumnDefinition(Intern with { Default = "\"ID\"+1", IsVirtual = true }));
        Assert.Equal("\"INTERN\" NUMBER INVISIBLE GENERATED ALWAYS AS IDENTITY", OracleDdl.ColumnDefinition(Intern with { IsIdentity = true, IdentityAlways = true }));
    }

    [Theory]
    [InlineData(ChangeIntent.Known)]
    [InlineData(ChangeIntent.Unknown)]
    public void A_change_of_visibility_is_a_statement_of_its_own(ChangeIntent intent)
    {
        var hide = Core.Ddl.ColumnChange.Steps(Ref, Betrag, Betrag with { IsInvisible = true, Precision = 10, Scale = 0, Comment = "x" }, intent);
        // Without knowing the intent no comment: the comparison does not show them (review 3.83.0 schema-compare-audit, A16).
        Assert.Equal([DdlStepKind.ModifyType, DdlStepKind.MakeInvisible, .. intent == ChangeIntent.Known ? [DdlStepKind.Comment] : Array.Empty<DdlStepKind>()], hide.Select(s => s.Kind));
        Assert.Equal("ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"BETRAG\" INVISIBLE)", hide[1].Sql);

        var show = Assert.Single(Core.Ddl.ColumnChange.Steps(Ref, Intern, Intern with { IsInvisible = false }, intent));
        Assert.Equal((DdlStepKind.MakeVisible, "ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"INTERN\" VISIBLE)"), (show.Kind, show.Sql));
        Assert.True(show.IsExecutable);
        Assert.Contains("am Ende der Spaltenreihenfolge", show.Warning, StringComparison.Ordinal);
    }

    /// <summary>The table needs a visible column at every moment (ORA-54039): new and shown ones come before one is hidden.</summary>
    [Fact]
    public void Columns_are_added_and_shown_before_one_is_hidden()
    {
        DdlStep S(DdlStepKind kind) => new("KONTO", kind, "X");

        Assert.Equal(
            [DdlStepKind.AddColumn, DdlStepKind.MakeVisible, DdlStepKind.MakeInvisible, DdlStepKind.AddKey],
            DdlScript.Order([S(DdlStepKind.AddKey), S(DdlStepKind.MakeInvisible), S(DdlStepKind.MakeVisible), S(DdlStepKind.AddColumn)]).Select(s => s.Kind));
    }

    // ---- schema comparison ----

    private static ObjectSnapshot Snapshot(TableKind kind, string? definition, params ColumnInfo[] columns) =>
        new("KONTO", kind, columns, [], [], Definition: definition);

    private static SchemaComparison Compare(ObjectSnapshot reference, ObjectSnapshot target, bool order = false) =>
        SchemaDiff.Compare(
            [new SchemaSnapshot("APP", DateTimeOffset.UnixEpoch, [reference]), new SchemaSnapshot("TEST", DateTimeOffset.UnixEpoch, [target])],
            new CompareOptions(Reference: 0, ColumnOrder: order));

    [Fact]
    public void The_comparison_shows_the_visibility_and_proposes_it()
    {
        var comparison = Compare(Snapshot(TableKind.Table, null, Id, Betrag, Intern), Snapshot(TableKind.Table, null, Id, Betrag, Intern with { IsInvisible = false }));

        var row = Assert.Single(Assert.Single(comparison.Objects).Children, r => r.Name == "INTERN");
        Assert.Equal(["NUMBER NULL INVISIBLE", "NUMBER NULL"], row.Cells.Select(c => c.Definition));
        var step = Assert.Single(SchemaDdl.Align(comparison, 0, 1).Steps);
        Assert.Equal("ALTER TABLE \"TEST\".\"KONTO\" MODIFY (\"INTERN\" INVISIBLE)", step.Sql);
    }

    [Fact]
    public void An_invisible_column_has_no_place_in_the_column_order()
    {
        // INTERN lies between the others on one side: the visible order is the same.
        var comparison = Compare(Snapshot(TableKind.Table, null, Id, Intern, Betrag), Snapshot(TableKind.Table, null, Id, Betrag, Intern), order: true);

        Assert.Empty(SchemaDdl.Align(comparison, 0, 1).Steps);
        Assert.Equal(["NUMBER NOT NULL · #1", "NUMBER NULL INVISIBLE", "NUMBER NULL · #2"],
            Assert.Single(comparison.Objects).Children.Select(r => r.Cells[0].Definition));
    }

    /// <summary>
    /// The column list of a view fits its query: before, an invisible column was missing in it (ORA-01730), and a view that
    /// differs only in the visibility was not replaced.
    /// </summary>
    [Fact]
    public void A_view_is_written_with_its_invisible_columns_in_their_place()
    {
        const string Query = "select id, intern, betrag from konto";
        var reference = Snapshot(TableKind.View, Query, Id, Intern, Betrag);

        var step = Assert.Single(SchemaDdl.Align(Compare(reference, Snapshot(TableKind.View, Query, Id, Intern with { IsInvisible = false }, Betrag)), 0, 1).Steps);

        Assert.Equal("CREATE OR REPLACE VIEW \"TEST\".\"KONTO\" (\"ID\", \"INTERN\" INVISIBLE, \"BETRAG\") AS\n" + Query, step.Sql);
    }

    // ---- designer and rollout ----

    private static DesignPlan Plan(TableDetails table, Func<ColumnInfo, ColumnInfo> change, bool temporary = false) =>
        TableDesign.Plan(
            new DesignContext(table, [], [], []) { Tablespaces = Tablespaces.None with { TemporaryTable = temporary } },
            new TableDraft([.. table.Columns.Select(c => new ColumnDraft(c.Name, change(c)))]), DataFacts.None);

    [Fact]
    public void The_designer_hides_and_shows_a_column_and_says_what_that_means()
    {
        var hide = Plan(Konto, c => c.Name == "BETRAG" ? c with { IsInvisible = true } : c);
        Assert.Equal(["ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"BETRAG\" INVISIBLE)"], hide.Statements);
        Assert.Contains("wird unsichtbar", Assert.Single(hide.Warnings), StringComparison.Ordinal);
        Assert.True(hide.CanRun);

        var show = Plan(Konto, c => c.Name == "INTERN" ? c with { IsInvisible = false } : c);
        Assert.Equal(["ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"INTERN\" VISIBLE)"], show.Statements);
        Assert.Contains("am Ende der Spaltenreihenfolge", Assert.Single(show.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void The_designer_changes_the_visibility_of_identity_and_virtual_columns_too()
    {
        var table = Table(Id with { IsIdentity = true }, Betrag, Betrag with { Name = "BRUTTO", IsVirtual = true, Default = "\"BETRAG\"*2" });

        var plan = Plan(table, c => c.Name == "BETRAG" ? c : c with { IsInvisible = true });

        Assert.Empty(plan.Problems);
        Assert.Equal(["ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"ID\" INVISIBLE)", "ALTER TABLE \"APP\".\"KONTO\" MODIFY (\"BRUTTO\" INVISIBLE)"], plan.Statements);
    }

    [Fact]
    public void The_designer_refuses_what_oracle_refuses()
    {
        Assert.Equal(["Eine Tabelle braucht mindestens eine sichtbare Spalte."], Plan(Konto, c => c with { IsInvisible = true }).Problems); // ORA-54039
        Assert.Equal(["BETRAG: Eine temporäre Tabelle kann keine unsichtbare Spalte haben."], // ORA-54042
            Plan(Table(Id, Betrag), c => c.Name == "BETRAG" ? c with { IsInvisible = true } : c, temporary: true).Problems);

        var draft = new TableDraft([new ColumnDraft(null, Intern)]);
        var create = TableDesign.PlanNew(new NewTable("APP", "NEU"), draft, new Dictionary<TableRef, TableDetails>(), []);
        Assert.Contains("Eine Tabelle braucht mindestens eine sichtbare Spalte.", create.Problems);
    }

    /// <summary>
    /// Review WP-119: drops run first, so the last visible column would go before another one is there (ORA-12983) – with the
    /// constraints dropped before it already committed.
    /// </summary>
    [Fact]
    public void The_designer_refuses_to_drop_every_visible_column_before_another_one_is_there()
    {
        const string Problem = "Alle sichtbaren Spalten würden gelöscht, bevor eine neue da ist – das lehnt Oracle ab. Lege zuerst eine Spalte an oder mache eine sichtbar, führe das aus und lösche die anderen danach.";
        var table = Table(Betrag, Intern) with { PrimaryKey = [] };
        DesignPlan Draft(ColumnInfo intern, bool drop, params ColumnInfo[] added) => TableDesign.Plan(
            DesignContext.Of(table),
            new TableDraft([new ColumnDraft("BETRAG", Betrag, drop), new ColumnDraft("INTERN", intern), .. added.Select(c => new ColumnDraft(null, c))]), DataFacts.None);

        Assert.Equal([Problem], Draft(Intern with { IsInvisible = false }, drop: true).Problems);
        Assert.Equal([Problem], Draft(Intern, drop: true, Col("NEU", 0)).Problems);
        Assert.Empty(Draft(Intern with { IsInvisible = false }, drop: false).Problems);
        // Another visible column stays: fine.
        Assert.Empty(TableDesign.Plan(DesignContext.Of(Konto with { PrimaryKey = [] }),
            new TableDraft([new ColumnDraft("ID", Id), new ColumnDraft("BETRAG", Betrag, Dropped: true), new ColumnDraft("INTERN", Intern)]), DataFacts.None).Problems);
    }

    /// <summary>Review WP-119: a visible virtual column stands before the invisible one it computes from – added first, it failed (ORA-00904).</summary>
    [Fact]
    public void A_virtual_column_is_added_after_the_invisible_column_it_computes_from()
    {
        var anzeige = Col("ANZEIGE", 2, @default: "\"ROH\"*2") with { IsVirtual = true };
        var roh = Col("ROH", 3, invisible: true);
        string[] expected = ["ALTER TABLE \"TEST\".\"KONTO\" ADD (\"ROH\" NUMBER INVISIBLE)", "ALTER TABLE \"TEST\".\"KONTO\" ADD (\"ANZEIGE\" NUMBER GENERATED ALWAYS AS (\"ROH\"*2) VIRTUAL)"];

        var proposal = SchemaDdl.Align(Compare(Snapshot(TableKind.Table, null, Id, anzeige, roh), Snapshot(TableKind.Table, null, Id)), 0, 1);
        var script = AddColumnsScript.Write(Ref, new TableRef("TEST", "KONTO"), [anzeige, roh], []);

        Assert.Equal(expected, proposal.Steps.Select(s => s.Sql));
        Assert.True(script.IndexOf(expected[0], StringComparison.Ordinal) is >= 0 and var first && first < script.IndexOf(expected[1], StringComparison.Ordinal), script);
    }

    /// <summary>A view lists an invisible column in its place; what shows a row puts it last (decision of the user).</summary>
    [Fact]
    public void Invisible_columns_are_shown_last_unless_pinned()
    {
        var view = Konto with { Columns = [Id, Intern, Betrag] };

        Assert.Equal([0, 2, 1], Core.Workspaces.ColumnPinning.DisplayOrder(view, []));
        Assert.Equal([0, 1, 2], Core.Workspaces.ColumnPinning.DisplayOrder(view, ["INTERN"]));
    }

    private static RolloutDraft Onto(TableDetails target, params ColumnDraft[] changes)
    {
        var columns = Konto.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? new ColumnDraft(c.Name, c)).Concat(changes.Where(d => d.IsNew)).ToList();
        return TableRollout.Onto(new TableChange(Konto, [], new TableDraft(columns)), target, []);
    }

    [Fact]
    public void A_rollout_carries_the_visibility_over()
    {
        var laid = Onto(Konto, new ColumnDraft("BETRAG", Betrag with { IsInvisible = true }));
        Assert.True(laid.Draft!.Columns.Single(c => c.Original == "BETRAG").Column.IsInvisible);

        // There already, but visible: a difference, and made like the change.
        var neu = Col("NEU", 0, invisible: true);
        var there = Onto(Table(Id, Betrag, Intern, neu with { IsInvisible = false }), new ColumnDraft(null, neu));
        Assert.Contains("NUMBER INVISIBLE", Assert.Single(there.Differences), StringComparison.Ordinal);
        Assert.True(there.Draft!.Columns.Single(c => c.Original == "NEU").Column.IsInvisible);
    }

    [Fact]
    public void A_new_invisible_column_extends_and_another_visibility_changes()
    {
        ChangeReach Reach(params ColumnDraft[] changes) =>
            TableRollout.Reach(Konto, [], new TableDraft([.. Konto.Columns.Select(c => changes.FirstOrDefault(d => d.Original == c.Name) ?? new ColumnDraft(c.Name, c)), .. changes.Where(d => d.IsNew)]));

        Assert.Equal(ChangeReach.Extending, Reach(new ColumnDraft(null, Col("NEU", 0, invisible: true))));
        Assert.Equal(ChangeReach.Changing, Reach(new ColumnDraft("BETRAG", Betrag with { IsInvisible = true })));
        Assert.Equal(ChangeReach.Changing, Reach(new ColumnDraft("INTERN", Intern with { IsInvisible = false })));
    }
}
