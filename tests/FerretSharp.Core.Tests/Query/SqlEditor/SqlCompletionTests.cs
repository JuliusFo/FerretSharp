using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using NSubstitute;

namespace FerretSharp.Core.Tests.Query;

public sealed class SqlCompletionTests
{
    private const string Owner = "FERRET";

    private static readonly TableDetails Kunden = new(new TableSummary(Owner, "KUNDEN", TableKind.Table),
        [
            new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new("NAME", "VARCHAR2", 100, true, null, null, false, false, null, 2),
            new("DATE", "DATE", null, false, null, null, true, false, null, 3),
            new("Mixed", "VARCHAR2", 10, true, null, null, true, false, null, 4),
        ],
        ["KUNDE_ID"], [], false);

    private static readonly TableDetails Auftrag = new(new TableSummary(Owner, "AUFTRAG", TableKind.Table),
        [new("AUFTRAG_ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 2)],
        ["AUFTRAG_ID"], [], false);

    private static readonly TableSummary Fremd = new("ANDERE", "PREISE", TableKind.View);
    private static readonly TableSummary Synonym = new("ANDERE", "LAENDER", TableKind.Table, new SynonymInfo(SynonymInfo.PublicOwner, "LAND"));

    private static async Task<SchemaCache> SchemaAsync()
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[Kunden.Table, Auftrag.Table]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([Synonym], []));
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetDetailsAsync(Arg.Is<TableSummary>(t => t.Name == "KUNDEN"), Arg.Any<CancellationToken>()).Returns(Kunden);
        reader.GetDetailsAsync(Arg.Is<TableSummary>(t => t.Name == "AUFTRAG"), Arg.Any<CancellationToken>()).Returns(Auftrag);
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        return schema;
    }

    private static async Task<IReadOnlyList<SqlCompletionItem>> ItemsAsync(string marked, bool lowercase = false)
    {
        var cursor = marked.IndexOf('|', StringComparison.Ordinal);
        var text = marked.Remove(cursor, 1);
        return await SqlCompletion.ItemsAsync(text, cursor, SqlCompletion.AtLineEnd(text, cursor), await SchemaAsync(), TablePresentation.Plain,
            table => table.Name == "KUNDEN" ? "Kunde" : null, lowercase, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("SELECT * FROM ku|", true)]
    [InlineData("SELECT * FROM ku|\r\nWHERE 1 = 1", true)]
    [InlineData("SELECT * FROM ku|\nWHERE 1 = 1", true)]
    [InlineData("SELECT * FROM ku| WHERE 1 = 1", false)]
    [InlineData("SELECT * FROM ku|;", false)]
    [InlineData("SELECT * FROM ku|nden", false)]
    [InlineData("SELECT * FROM ku|)", false)]
    public void A_space_follows_only_at_the_end_of_a_line(string marked, bool expected)
    {
        var cursor = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.Equal(expected, SqlCompletion.AtLineEnd(marked.Remove(cursor, 1), cursor));
    }

    [Fact]
    public async Task Tables_and_clause_keywords_end_with_a_space_at_the_end_of_a_line()
    {
        var tables = await ItemsAsync("SELECT * FROM ku|");
        var elsewhere = await ItemsAsync("SELECT * FROM kunden WHERE |");

        Assert.All(tables, i => Assert.EndsWith(" ", i.InsertText, StringComparison.Ordinal));
        Assert.Equal("KUNDEN ", tables.Single(i => i.Label == "KUNDEN").InsertText);
        Assert.Equal("ORDER BY ", elsewhere.Single(i => i.Label == "ORDER BY").InsertText);
        Assert.Equal("IS NOT NULL ", elsewhere.Single(i => i.Label == "IS NOT NULL").InsertText);
    }

    /// <summary>
    /// "Completion in lower case" (feedback 2026-12-10: "SELECT * FROM mat"): names go in lower case, a quoted name keeps its
    /// case and quotes, keywords stay upper case; the label stays as the dictionary has it.
    /// </summary>
    [Theory]
    [InlineData("SELECT * FROM ku|", "KUNDEN", "kunden ")]
    [InlineData("SELECT k.| FROM kunden k", "KUNDE_ID", "kunde_id")]
    [InlineData("SELECT k.| FROM kunden k", "DATE", "\"DATE\"")]
    [InlineData("SELECT k.| FROM kunden k", "Mixed", "\"Mixed\"")]
    [InlineData("SELECT * FROM kunden WHERE |", "ORDER BY", "ORDER BY ")]
    [InlineData("SELECT * FROM kunden WHERE |", "SYSDATE", "SYSDATE")]
    public async Task Names_can_go_in_lower_case(string marked, string label, string inserted)
    {
        Assert.Equal(inserted, (await ItemsAsync(marked, lowercase: true)).Single(i => i.Label == label).InsertText);
    }

    [Theory]
    [InlineData("APP.KUNDEN", "app.kunden")]
    [InlineData("APP.\"Kunden\".NAME", "app.\"Kunden\".name")]
    [InlineData("\"A\"\"B\".C$1", "\"A\"\"B\".c$1")]
    public void Only_names_outside_quotes_go_in_lower_case(string names, string lower) =>
        Assert.Equal(lower, SqlCompletion.LowerUnquoted(names));

    [Fact]
    public async Task Columns_values_and_functions_get_no_space()
    {
        var items = await ItemsAsync("SELECT * FROM kunden WHERE |");

        Assert.All(items.Where(i => i.Kind == SqlCompletionKind.Column), i => Assert.DoesNotContain(" ", i.InsertText, StringComparison.Ordinal));
        Assert.Equal(["NULL", "DESC", "COUNT(*)", "SYSDATE", "NVL"],
            new[] { "NULL", "DESC", "COUNT(*)", "SYSDATE", "NVL" }.Select(k => items.Single(i => i.Label == k).InsertText));
    }

    [Fact]
    public async Task Nothing_gets_a_space_when_text_follows_on_the_line()
    {
        var items = await ItemsAsync("SELECT * FROM ku| WHERE 1 = 1");

        Assert.Equal("KUNDEN", items.Single(i => i.Label == "KUNDEN").InsertText);
    }

    [Theory]
    [InlineData("SELECT * FROM |")]
    [InlineData("SELECT * FROM ku|")]
    [InlineData("SELECT * FROM kunden k JOIN |")]
    [InlineData("SELECT * FROM kunden k, |")]
    [InlineData("UPDATE |")]
    [InlineData("INSERT INTO |")]
    public async Task After_from_join_into_come_tables(string marked)
    {
        var items = await ItemsAsync(marked);

        Assert.Equal(["AUFTRAG", "KUNDEN", "LAND"], items.Select(i => i.Label).Order(StringComparer.Ordinal));
        Assert.Equal("Tabelle · Entity Kunde", items.Single(i => i.Label == "KUNDEN").Detail);
        Assert.Equal((SqlCompletionKind.Synonym, "Synonym → ANDERE.LAENDER (öffentlich)"), (items.Single(i => i.Label == "LAND").Kind, items.Single(i => i.Label == "LAND").Detail));
    }

    [Fact]
    public async Task After_an_alias_and_a_dot_come_its_columns_quoted_where_needed()
    {
        var items = await ItemsAsync("SELECT k.| FROM kunden k JOIN auftrag a ON a.kunde_id = k.kunde_id");

        Assert.Equal(["KUNDE_ID", "NAME", "\"DATE\"", "\"Mixed\""], items.Select(i => i.InsertText));
        Assert.Equal("NUMBER(10)", items[0].Detail);
        Assert.All(items, i => Assert.Equal(SqlCompletionKind.Column, i.Kind));
    }

    [Fact]
    public async Task Elsewhere_come_the_columns_of_all_named_tables_then_keywords()
    {
        var items = await ItemsAsync("SELECT * FROM kunden k JOIN auftrag a ON a.kunde_id = k.kunde_id WHERE |");

        Assert.Equal(6, items.Count(i => i.Kind == SqlCompletionKind.Column));
        Assert.Equal("KUNDEN · NUMBER(10)", items.First(i => i.Label == "KUNDE_ID").Detail);
        Assert.Contains(items, i => i is { Kind: SqlCompletionKind.Keyword, Label: "ORDER BY" });
        Assert.DoesNotContain(items, i => i.Kind == SqlCompletionKind.Table);
    }

    [Theory]
    [InlineData("SELECT * FROM kunden WHERE name = 'FROM |")]
    [InlineData("SELECT * FROM kunden -- FROM |")]
    [InlineData("SELECT * FROM kunden /* | */")]
    public async Task Nothing_inside_strings_and_comments(string marked) => Assert.Empty(await ItemsAsync(marked));

    [Fact]
    public void Names_are_quoted_only_where_oracle_needs_it() =>
        Assert.Equal(["KUNDEN", "\"Kunden\"", "\"DATE\"", "\"A B\"", "K$1"],
            new[] { "KUNDEN", "Kunden", "DATE", "A B", "K$1" }.Select(SqlCompletion.Quote));

    /// <summary>
    /// Deep review 3.84.0 sql-tools, A16: the alias means the table of the query the cursor is in – the other branch of a UNION, a common table
    /// expression of a table's name and a table over a link gave the columns of another table.
    /// </summary>
    [Theory]
    [InlineData("SELECT k.name FROM kunden k UNION ALL SELECT k.| FROM auftrag k", "AUFTRAG_ID")]
    [InlineData("SELECT * FROM kunden k WHERE EXISTS (SELECT 1 FROM auftrag k WHERE k.|)", "AUFTRAG_ID")]
    [InlineData("SELECT * FROM kunden k WHERE EXISTS (SELECT 1 FROM auftrag a WHERE a.kunde_id = k.|)", "KUNDE_ID,NAME,DATE,Mixed")]
    [InlineData("WITH auftrag AS (SELECT 1 x FROM dual) SELECT auftrag.| FROM auftrag", "")]
    [InlineData("SELECT k.| FROM kunden@prod k", "")]
    public async Task An_alias_means_the_table_of_its_own_query(string marked, string columns)
    {
        var items = (await ItemsAsync(marked)).Where(i => i.Kind == SqlCompletionKind.Column).Select(i => i.Label).ToList();

        Assert.Equal(columns, columns == "AUFTRAG_ID" ? items[0] : string.Join(",", items));
        Assert.True(columns != "AUFTRAG_ID" || items.Count == 2);
    }

    /// <summary>
    /// Code review of R31, 1: with nothing to replace the whole list came up behind a bind's name or a number, and Enter made
    /// <c>:vonKUNDE_ID</c> of <c>:von</c>.
    /// </summary>
    [Theory]
    [InlineData("SELECT * FROM kunden k WHERE k.kunde_id = :von|")]
    [InlineData("SELECT * FROM kunden k WHERE k.kunde_id = 12|")]
    public async Task Behind_a_bind_or_a_number_nothing_is_offered(string marked) => Assert.Empty(await ItemsAsync(marked));

    /// <summary>Code review of R31, 9: the first branch of a set operation is no query around the others; a table being typed is none yet.</summary>
    [Fact]
    public async Task The_branches_of_a_set_operation_stand_beside_each_other()
    {
        var branch = (await ItemsAsync("SELECT name FROM kunden UNION ALL SELECT | FROM auftrag")).Where(i => i.Kind == SqlCompletionKind.Column).Select(i => i.Label);
        var insert = (await ItemsAsync("INSERT INTO kunden (kunde_id) SELECT | FROM auftrag")).Where(i => i.Kind == SqlCompletionKind.Column).Select(i => i.Label);

        Assert.Equal(["AUFTRAG_ID", "KUNDE_ID"], branch);
        Assert.Contains("NAME", insert);
        Assert.Contains(await ItemsAsync("DELETE kun|"), i => i.Label == "KUNDEN");

        // In a parenthesis the statement is the query around every branch (second pass, 1).
        Assert.Contains(await ItemsAsync("SELECT * FROM kunden k WHERE EXISTS (SELECT 1 FROM auftrag a UNION ALL SELECT 1 FROM auftrag r WHERE r.x = k.|)"), i => i.Label == "NAME");
    }

    /// <summary>
    /// A15: what an item replaces. Monaco's word ends at a quote, $ and #: <c>"Auf</c> became <c>""Auftrag"</c>.
    /// </summary>
    [Theory]
    [InlineData("SELECT * FROM ku|", "ku", false)]
    [InlineData("SELECT * FROM k WHERE k.KUNDE#N|", "KUNDE#N", false)]
    [InlineData("SELECT * FROM \"Auf|\"", "\"Auf\"", true)]
    [InlineData("SELECT * FROM \"Auf|", "\"Auf", true)]
    [InlineData("SELECT * FROM \"Auftrag\"|", "", false)]
    [InlineData("SELECT * FROM |", "", false)]
    public void An_item_replaces_the_name_being_typed(string marked, string replaced, bool quoted)
    {
        var cursor = marked.IndexOf('|', StringComparison.Ordinal);
        var text = marked.Remove(cursor, 1);

        var typed = SqlCompletion.TypedAt(text, cursor);

        Assert.Equal((replaced, quoted), (text[typed.Start..typed.End], typed.Quoted));
    }

    [Fact]
    public async Task Within_quotes_a_name_is_exact_and_quoted_and_no_keyword_offered()
    {
        var items = await ItemsAsync("SELECT k.\"Mi|\" FROM kunden k", lowercase: true);

        Assert.Equal(["\"KUNDE_ID\"", "\"NAME\"", "\"DATE\"", "\"Mixed\""], items.Select(i => i.InsertText));
        Assert.DoesNotContain(await ItemsAsync("SELECT \"Mi| FROM kunden k"), i => i.Kind == SqlCompletionKind.Keyword);
    }

    /// <summary>A23: one table that cannot be read took all columns and keywords away.</summary>
    [Fact]
    public async Task A_table_that_cannot_be_read_costs_only_its_own_columns()
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[Kunden.Table, Auftrag.Table]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<TableSummary>().Name == "KUNDEN" ? Kunden : throw new FerretSharp.Core.Connections.DatabaseException("ORA-01031: insufficient privileges", "ORA-01031"));
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        const string sql = "SELECT  FROM kunden k JOIN auftrag a ON a.kunde_id = k.kunde_id";

        var items = await SqlCompletion.ItemsAsync(sql, 7, atLineEnd: false, schema, TablePresentation.Plain, _ => null, lowercaseNames: false, TestContext.Current.CancellationToken);

        Assert.Contains(items, i => i.Label == "NAME");
        Assert.Contains(items, i => i.Kind == SqlCompletionKind.Keyword);
    }
}
