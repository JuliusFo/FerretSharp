using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-48: result columns traced back to their tables read like table columns – C# names, enum members, FK badges.</summary>
public sealed class SqlResultPresentationTests
{
    private const string Owner = "APP";

    private static readonly TableDetails Kunden = new(new TableSummary(Owner, "KUNDEN", TableKind.Table),
        [
            new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new("NAME", "VARCHAR2", 100, true, null, null, false, false, null, 2),
            new("KUNDENART", "NUMBER", null, false, 2, 0, false, false, null, 3, Comment: "1 privat, 2 Gewerbe"),
        ],
        ["KUNDE_ID"], [], false);

    private static readonly TableDetails Auftrag = new(new TableSummary(Owner, "AUFTRAG", TableKind.Table),
        [new("AUFTRAG_ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 2)],
        ["AUFTRAG_ID"], [], false);

    private static readonly ForeignKeyInfo AuftragKunde = new("FK_AUFTRAG_KUNDE", Auftrag.Table.Ref, ["KUNDE_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared);

    private const string Sql = """
        SELECT "a"."AUFTRAG_ID", "a"."KUNDE_ID", "k"."KUNDENART" AS "ART", 1 AS "ONE"
        FROM "AUFTRAG" "a" INNER JOIN "KUNDEN" "k" ON "a"."KUNDE_ID" = "k"."KUNDE_ID"
        """;

    private static ColumnInfo Number(string name, int position) => new(name, "NUMBER", null, false, null, null, true, false, null, position);

    private static readonly IReadOnlyList<SqlColumn> Columns =
    [
        new("AUFTRAG_ID", Number("AUFTRAG_ID", 1), new SqlColumnOrigin(null, "a", "AUFTRAG_ID")),
        new("KUNDE_ID", Number("KUNDE_ID", 2), new SqlColumnOrigin(null, "a", "KUNDE_ID")),
        new("ART", Number("ART", 3), new SqlColumnOrigin(null, "k", "KUNDENART")),
        new("ONE", Number("ONE", 4)),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<SqlResultPresentation> PresentationAsync(ClrNameDisplay names)
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[Kunden.Table, Auftrag.Table]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Is<IReadOnlyList<string>>(o => o.Contains(Owner)), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[AuftragKunde]);
        reader.GetDetailsAsync(Arg.Is<TableSummary>(t => t.Name == "KUNDEN"), Arg.Any<CancellationToken>()).Returns(Kunden);
        reader.GetDetailsAsync(Arg.Is<TableSummary>(t => t.Name == "AUFTRAG"), Arg.Any<CancellationToken>()).Returns(Auftrag);
        reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)
            new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["KUNDEN"] = Kunden.Columns, ["AUFTRAG"] = Auftrag.Columns });
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(Ct);
        // An inferred relationship (WP-87) gets its own badge, as in the table grid.
        schema.SetForeignKeys(FkSource.Convention, [new("AUFTRAG_ID", Auftrag.Table.Ref, ["AUFTRAG_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Convention)]);

        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [
                new("KundeId", "int", false, false, "KUNDE_ID", null, null, null, false, null),
                new("Name", "string", false, false, "NAME", null, null, null, false, null),
                new("Kundenart", "Kundenart", false, false, "KUNDENART", null, null, "int", false,
                    [new("Privat", "1", "1"), new("Gewerbe", "2", "2")]),
            ],
            ["KundeId"], [], "Kunden");
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null, [kunde]), schema, Ct);

        var sources = await SqlResultSources.LoadAsync(Sql, Columns, schema, Ct);
        return new SqlResultPresentation(Columns, sources, d => TablePresentation.Create(d, mapping, names), schema.OutgoingOf);
    }

    [Fact]
    public async Task Traced_columns_carry_the_names_badges_and_origin_of_their_table()
    {
        var columns = (await PresentationAsync(ClrNameDisplay.Beside)).Columns(ColumnHeaderLines.All);

        Assert.True(columns[1].Fk);
        Assert.Equal((false, false, true), (columns[0].Fk, columns[0].FkModel, columns[0].FkInferred));
        Assert.Equal("Aus AUFTRAG.KUNDE_ID", columns[1].Comment);
        Assert.Null(columns[1].Alternate); // AUFTRAG has no entity
        Assert.All(columns, c => Assert.False(c.Pk)); // grid.js would pin key columns to the left

        Assert.Equal(("ART", "Kundenart", "Kundenart"), (columns[2].Label, columns[2].Alternate, columns[2].ClrType));
        Assert.False(columns[2].Numeric); // shown as enum members
        Assert.Equal("Aus KUNDEN.KUNDENART\n1 privat, 2 Gewerbe", columns[2].Comment);
        Assert.All(columns, c => Assert.True(c.ClrLine));

        Assert.Equal(("ONE", null, true, null), (columns[3].Label, columns[3].Alternate, columns[3].Numeric, columns[3].Comment));
    }

    [Fact]
    public async Task With_CSharp_names_in_front_the_property_leads_and_the_result_name_follows()
    {
        var presentation = await PresentationAsync(ClrNameDisplay.Front);

        var art = presentation.Columns(ColumnHeaderLines.All)[2];

        Assert.Equal(("Kundenart", "ART"), (art.Label, art.Alternate));
        Assert.Equal(GridOptions.ClrHeaderHeight, presentation.HeaderHeight(ColumnHeaderLines.All));
    }

    [Fact]
    public async Task Enum_values_read_by_their_member_and_unknown_ones_are_marked()
    {
        var presentation = await PresentationAsync(ClrNameDisplay.Beside);

        var known = presentation.Row([10m, 4711m, 2m, 1m]);
        var unknown = presentation.Row([10m, 4711m, 9m, 1m]);

        Assert.Equal("Gewerbe (2)", known["c2"]);
        Assert.False(known.ContainsKey("__u"));
        Assert.Equal(["c2"], (IEnumerable<string>)unknown["__u"]!);
        Assert.Equal("4.711", known["c1"]);
    }

    [Fact]
    public async Task The_excel_export_takes_property_names_and_members_of_traced_columns()
    {
        var beside = (await PresentationAsync(ClrNameDisplay.Beside)).ExportColumns();
        var off = (await PresentationAsync(ClrNameDisplay.Off)).ExportColumns();

        // AUFTRAG has no entity: its columns keep the result's names.
        Assert.Equal(["AUFTRAG_ID", "KUNDE_ID", "Kundenart", "ONE"], beside.Select(c => c.Header));
        Assert.Equal([0, 1, 2, 3], beside.Select(c => c.Source));
        Assert.Equal("Gewerbe (2)", beside[2].Present!(2m));
        Assert.Equal(9m, beside[2].Present!(9m)); // no member: the number stays a number
        Assert.Equal(["AUFTRAG_ID", "KUNDE_ID", "ART", "ONE"], off.Select(c => c.Header));
        Assert.True(ExportColumn.DiffersFromRaw(off)); // members by name
        Assert.False(ExportColumn.DiffersFromRaw(SqlResultPresentation.Plain(Columns).ExportColumns()));
    }

    /// <summary>
    /// WP-73: a result column with names is laid out for them, its cells carry the name (or "not found") as in a table
    /// grid, and the export writes a name column behind it.
    /// </summary>
    [Fact]
    public async Task A_column_with_names_shows_them_in_cells_and_export_like_a_table()
    {
        var presentation = await PresentationAsync(ClrNameDisplay.Off);
        var names = new Core.Display.DisplayNames([new Core.Display.DisplayLink(1, AuftragKunde, Kunden, 0, [new Core.Display.DisplayPart(1)])],
            (_, _, value) => value as string);
        var lookup = Assert.Single(names.Missing([[1m, 4711m, 2m, 1m], [2m, 13m, 2m, 1m]]));
        names.Found(lookup, [new LookupRow(4711m, ["PetersPizza"])]);

        var columns = presentation.Columns(ColumnHeaderLines.All, names: names);
        var found = presentation.Row([1m, 4711m, 2m, 1m], names);
        var missing = presentation.Row([2m, 13m, 2m, 1m], names);
        var export = presentation.ExportColumns(names);

        Assert.Equal([false, true, false, false], columns.Select(c => c.Named));
        Assert.False(columns[1].Numeric); // left-aligned beside its name
        Assert.Equal("PetersPizza", Assert.IsType<Dictionary<string, string>>(found["__n"])["c1"]);
        Assert.Equal(["c1"], Assert.IsType<List<string>>(missing["__nm"]));
        Assert.Equal(["AUFTRAG_ID", "KUNDE_ID", "KUNDE_ID · NAME", "ART", "ONE"], export.Select(c => c.Header));
        Assert.Equal("PetersPizza", export[2].Present!(4711m));
    }

    [Fact]
    public async Task Form_and_comparison_label_search_and_compare_result_rows_like_the_grid()
    {
        // WP-56: the form and the comparison see the result through the same presentation as the grid.
        var presentation = await PresentationAsync(ClrNameDisplay.Beside);
        IColumnPresentation columns = presentation;

        Assert.Equal(["AUFTRAG_ID", "KUNDE_ID", "ART", "ONE"], columns.Columns.Select(c => c.Name));
        Assert.Equal(new ColumnLabel("ART", "Kundenart", "Kundenart"), presentation.LabelOf(2));
        Assert.Equal(new ColumnLabel("ONE", null, null), presentation.LabelOf(3));
        Assert.Equal("Kundenart", presentation.SearchNameOf(2));
        Assert.Null(presentation.SearchNameOf(3));
        Assert.Equal("Aus KUNDEN.KUNDENART\n1 privat, 2 Gewerbe", presentation.CommentOf(2));
        Assert.Null(presentation.CommentOf(3));

        Core.Forms.FormRow[] rows = [new(new RowData(RowKey.None.Instance, [10m, 4711m, 2m, 1m]), null), new(new RowData(RowKey.None.Instance, [11m, 4711m, 1m, 1m]), null)];
        var fields = Core.Forms.RowComparison.Compare(presentation, rows, [0, 1, 2, 3]);
        Assert.Equal([true, false, true, false], fields.Select(f => f.Differs));
        Assert.Equal(["Gewerbe (2)", "Privat (1)"], fields[2].Cells.Select(c => c.Value.Text));
        var found = Core.Forms.RowComparison.Visible(fields, presentation, new Core.Forms.CompareFilter("kundenart"));
        Assert.Equal(["ART"], found.Fields.Select(f => f.Info.Name)); // found by its property
    }

    [Fact]
    public void A_plain_result_is_shown_as_the_driver_reports_it()
    {
        var presentation = SqlResultPresentation.Plain(Columns);

        Assert.Null(presentation.HeaderHeight(ColumnHeaderLines.All));
        Assert.All(presentation.Columns(ColumnHeaderLines.All), c => Assert.Equal((false, false, null), (c.Fk, c.ClrLine, c.Comment)));
        Assert.Equal("2", presentation.Row([10m, 4711m, 2m, 1m])["c2"]);
    }

    [Fact]
    public async Task Without_type_and_not_null_the_headers_lose_their_last_line()
    {
        var presentation = await PresentationAsync(ClrNameDisplay.Beside);
        var hidden = new ColumnHeaderLines(Types: false, NotNull: false);

        Assert.All(presentation.Columns(hidden), c => Assert.Equal((false, "", "NUMBER"), (c.TypeLine, c.Type, c.TypeHint)));
        Assert.Null(presentation.HeaderHeight(hidden)); // the C# line stays: one line under the name
        Assert.Equal(ColumnHeaderLines.NameOnlyHeight, SqlResultPresentation.Plain(Columns).HeaderHeight(hidden));
        Assert.All(presentation.Columns(ColumnHeaderLines.All), c => Assert.Equal((true, "NUMBER", (string?)null), (c.TypeLine, c.Type, c.TypeHint)));
    }
}
