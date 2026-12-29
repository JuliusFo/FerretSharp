using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

public class ColumnQuickSearchTests
{
    private static readonly TableSummary Kunden = new("APP", "KUNDEN", TableKind.Table);
    private static readonly TableSummary Auftrag = new("APP", "AUFTRAG", TableKind.Table);
    private static readonly TableSummary Offen = new("APP", "V_KUNDEN_OFFEN", TableKind.View);
    private static readonly TableSummary Alt = new("ALT", "T_KUNDE_ALT", TableKind.Table, new SynonymInfo("APP", "KUNDE_ALT"));

    private static readonly TableColumns[] Tables =
    [
        new(Auftrag, [Column("AUFTRAG_ID"), Column("KUNDE_ID"), Column("LIEFER_ORT")]),
        new(Kunden, [Column("KUNDE_ID"), Column("NAME"), Column("ORT"), Column("SORTE")]),
        new(Offen, [Column("KUNDE_ID"), Column("ORT")]),
        new(Alt, [Column("ID"), Column("WOHNORT")]),
    ];

    private static readonly Dictionary<string, string> Entities = new() { ["KUNDEN"] = "Kunde", ["AUFTRAG"] = "Bestellung" };

    private static readonly Dictionary<(string, string), string> Properties = new()
    {
        [("KUNDEN", "NAME")] = "Firmenname",
        [("AUFTRAG", "LIEFER_ORT")] = "Lieferort",
    };

    private static ColumnInfo Column(string name) => new(name, "VARCHAR2", 50, false, null, null, true, false, null, 1);

    private static List<string> Find(string? query, IEnumerable<TableColumns>? tables = null) =>
        ColumnQuickSearch.Find([.. tables ?? Tables], query, t => Entities.GetValueOrDefault(t.Name), (t, c) => Properties.GetValueOrDefault((t.Name, c)))
            .Select(h => $"{h.Table.DisplayName}.{h.Column.Name}").ToList();

    [Theory]
    [InlineData(null, false)]
    [InlineData("kunde", false)]
    [InlineData(".ort", true)]
    [InlineData("kunde.", true)]
    [InlineData(" kunde . ort ", true)]
    public void A_dot_makes_a_column_query(string? query, bool expected) =>
        Assert.Equal(expected, ColumnQuickSearch.IsColumnQuery(query));

    [Theory]
    [InlineData("kunde.ort", "kunde", "ort")]
    [InlineData(" kunde . ort ", "kunde", "ort")]
    [InlineData(".ort", "", "ort")]
    [InlineData("kunde.", "kunde", "")]
    [InlineData("a.b.c", "a", "b.c")]
    public void The_query_splits_at_the_first_dot(string query, string table, string column) =>
        Assert.Equal((table, column), ColumnQuickSearch.Split(query));

    [Fact]
    public void Without_a_dot_there_is_no_split() => Assert.Null(ColumnQuickSearch.Split("kunde"));

    [Theory]
    [InlineData(null)]
    [InlineData("kunde")]
    [InlineData(".")]
    [InlineData(" . ")]
    public void Nothing_is_found_without_a_dot_or_without_text(string? query) => Assert.Empty(Find(query));

    [Fact]
    public void Columns_of_every_table_by_column_rank_then_list_order()
    {
        // exact ORT first (list order), then a word start (LIEFER_ORT), then the rest (SORTE, WOHNORT)
        Assert.Equal(["KUNDEN.ORT", "V_KUNDEN_OFFEN.ORT", "AUFTRAG.LIEFER_ORT", "KUNDEN.SORTE", "KUNDE_ALT.WOHNORT"], Find(".ort"));
    }

    [Fact]
    public void The_table_part_narrows_the_tables_by_name_shown_and_entity()
    {
        Assert.Equal(["KUNDEN.ORT", "V_KUNDEN_OFFEN.ORT", "KUNDEN.SORTE"], Find("kunden.ort"));
        Assert.Equal(["AUFTRAG.LIEFER_ORT"], Find("bestellung.ort"));
        Assert.Equal(["KUNDE_ALT.WOHNORT"], Find("kunde_alt.ort"));
    }

    [Fact]
    public void Within_a_column_rank_the_better_table_comes_first()
    {
        // ID of KUNDE_ALT is exact; KUNDE_ID starts a word in two tables: KUNDEN (its entity "Kunde" is exact) before
        // V_KUNDEN_OFFEN (a word start); AUFTRAG does not match the table part although it has KUNDE_ID. Whatever the list order
        // (deep review 3.86.0 schema-objects, part C).
        Assert.All([Tables, Tables.Reverse()], tables => Assert.Equal(["KUNDE_ALT.ID", "KUNDEN.KUNDE_ID", "V_KUNDEN_OFFEN.KUNDE_ID"], Find("kunde.id", tables)));
    }

    [Fact]
    public void An_empty_column_part_lists_every_column_of_the_tables_found()
    {
        Assert.Equal(["AUFTRAG.AUFTRAG_ID", "AUFTRAG.KUNDE_ID", "AUFTRAG.LIEFER_ORT"], Find("auftrag."));
    }

    [Theory]
    [InlineData(".firmen", "KUNDEN.NAME")] // property Firmenname
    [InlineData(".firmenname", "KUNDEN.NAME")]
    [InlineData(".lieferort", "AUFTRAG.LIEFER_ORT")] // underscore left out
    [InlineData(".ort liefer", "AUFTRAG.LIEFER_ORT")] // every term must occur
    public void One_column_is_found_by_its_property_name_or_every_term(string query, string expected) =>
        Assert.Equal([expected], Find(query));

    /// <summary>
    /// A quoted name may have a dot (<c>"A.B"</c>): the dot that switches to columns would hide it, so the objects whose shown
    /// name has the whole text come along (review WP-88). Without a dot nothing – the object search finds them.
    /// </summary>
    [Theory]
    [InlineData("a.b", "A.B")]
    [InlineData(" Kunden.Alt ", "KUNDEN.ALT")]
    [InlineData(".alt", "KUNDEN.ALT,X.ALT_SYN")]
    [InlineData("kunden.ort", "")]
    [InlineData("kunden", "")]
    [InlineData("erp.t", "X.ALT_SYN")] // OWNER.NAME as the app copies it (deep review 3.84.0 schema-objects, A21)
    [InlineData("app.", "")] // still the columns of tables with "app"
    [InlineData("rp.t", "")]
    [InlineData("public.weiteres", "X.ALT_SYN")] // by a further synonym of it (code review of R29, 5)
    public void Objects_whose_name_has_the_whole_text_with_its_dot_come_along(string query, string expected)
    {
        TableSummary[] tables =
        [
            Kunden,
            new("APP", "A.B", TableKind.Table),
            new("APP", "KUNDEN.ALT", TableKind.View),
            new("ERP", "T", TableKind.Table, new SynonymInfo("APP", "X.ALT_SYN")),
        ];

        var found = ColumnQuickSearch.ObjectsNamed(tables, t => t.DisplayName, t => t.Owner == "ERP" ? [t.Ref.ToString(), "PUBLIC.WEITERES"] : [t.Ref.ToString()], query);

        Assert.Equal(expected, string.Join(",", found.Select(t => t.DisplayName)));
    }

    [Fact]
    public void A_table_is_found_by_its_further_synonyms_too()
    {
        var hits = ColumnQuickSearch.Find(Tables, "alle_leute.", synonyms: t => t == Kunden.Ref ? [new SynonymInfo("APP", "ALLE_LEUTE")] : []);

        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.Same(Kunden, h.Table));
    }
}
