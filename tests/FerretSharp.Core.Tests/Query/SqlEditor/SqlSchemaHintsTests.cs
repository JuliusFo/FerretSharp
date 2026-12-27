using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Query;

/// <summary>WP-108: hover, enum hints and name markers of the SQL editor from the schema cache.</summary>
public sealed class SqlSchemaHintsTests
{
    private const string Owner = "APP";

    private static readonly TableSummary Kunden = new(Owner, "KUNDEN", TableKind.Table);
    private static readonly TableSummary Auftrag = new(Owner, "AUFTRAG", TableKind.Table);
    private static readonly TableSummary Land = new("STAMM", "LAENDER", TableKind.Table, new SynonymInfo(SynonymInfo.PublicOwner, "LAND"));
    private static readonly TableSummary Alt = new(Owner, "ALT_SICHT", TableKind.View) { IsInvalid = true };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ColumnInfo Column(string name, string type, int position, int? length = null, bool nullable = false, string? comment = null) =>
        new(name, type, length, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, nullable, false, null, position, comment);

    private static readonly ColumnInfo[] KundenColumns =
    [
        Column("ID", "NUMBER", 1),
        Column("STATUS", "VARCHAR2", 2, 1, comment: "O = offen, G = gesperrt"),
        Column("NAME", "VARCHAR2", 3, 100, nullable: true),
        Column("KUNDE_ART", "NUMBER", 4, nullable: true),
        Column("TYPE", "VARCHAR2", 5, 1, nullable: true), // reserved in PL/SQL only: a plain column name (review WP-108, 10)
    ];

    private static readonly ColumnInfo[] AuftragColumns = [Column("ID", "NUMBER", 1), Column("KUNDE_ID", "NUMBER", 2), Column("STATUS", "VARCHAR2", 3, 1)];

    private static readonly ColumnInfo[] LandColumns = [Column("CODE", "VARCHAR2", 1, 2), Column("NAME", "VARCHAR2", 2, 50)];

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();

    private async Task<SqlSchemaContext> ContextAsync(bool model = true)
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[Kunden, Auftrag, Alt]);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([Land], []));
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(
        [
            new ForeignKeyInfo("FK_AUFTRAG_KUNDE", Auftrag.Ref, ["KUNDE_ID"], Kunden.Ref, ["ID"], FkSource.Declared) { Enforced = true },
        ]);
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns([new PrimaryKeyInfo(Kunden.Ref, ["ID"]), new PrimaryKeyInfo(Auftrag.Ref, ["ID"])]);
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>>
        {
            ["KUNDEN"] = KundenColumns,
            ["AUFTRAG"] = AuftragColumns,
        });
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var table = call.Arg<TableSummary>();
            var columns = table.Name switch { "KUNDEN" => KundenColumns, "AUFTRAG" => AuftragColumns, "LAENDER" => LandColumns, _ => [Column("X", "NUMBER", 1)] };
            return new TableDetails(table, columns, ["ID"], [], false);
        });
        var schema = new SchemaCache(_reader, Owner);
        await schema.LoadAsync(Ct);
        if (!model)
        {
            return new SqlSchemaContext(schema, TablePresentation.Plain, _ => null, null);
        }

        PropertyExport Prop(string name, string column, string type, IReadOnlyList<ValueMapping>? values = null) =>
            new(name, type, false, false, column, null, values is null || type == "KundenArt" ? null : "EnumToString", null, false, values);
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [
                Prop("Id", "ID", "int"),
                Prop("Status", "STATUS", "KundenStatus", [new("Offen", "0", "O"), new("Gesperrt", "1", "G", "Gesperrt (Mahnung)")]),
                Prop("Name", "NAME", "string"),
                Prop("Art", "KUNDE_ART", "KundenArt", [new("Privat", "1", "1"), new("Gewerbe", "2", "2")]),
            ],
            ["Id"], [], "Kunden");
        var auftrag = new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
            [Prop("Id", "ID", "int"), Prop("Besteller", "KUNDE_ID", "int"), Prop("Status", "STATUS", "AuftragStatus", [new("Neu", "0", "N")])],
            ["Id"], [], "Bestellungen");
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(4, "8.0.11", "Shop.AppDbContext", "options", null, [kunde, auftrag]), schema, Ct);
        return new SqlSchemaContext(schema, d => TablePresentation.Create(d, mapping, ClrNameDisplay.Beside),
            t => mapping.EntityOf(t) is { } e ? ClrModelMapping.ShortName(e.Entity.ClrType) : null, mapping);
    }

    private static async Task LoadAsync(SqlSchemaContext context, params TableSummary[] tables)
    {
        foreach (var table in tables)
        {
            await context.Schema.GetDetailsAsync(table, Ct);
        }
    }

    private static int At(string text, string part, int skip = 0) => text.IndexOf(part, StringComparison.Ordinal) + skip;

    // --- names ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Common_table_expressions_are_found_with_and_without_column_lists()
    {
        var names = SqlNames.Of("WITH offen AS (SELECT * FROM kunden), alt (a, b) AS (SELECT 1, 2 FROM dual) SELECT * FROM offen, alt");

        Assert.True(names.Tables.Where(t => t.Reference.Name is "OFFEN" or "ALT").All(t => !names.IsLocalTable(t)));
        Assert.True(names.IsLocalTable(names.Tables.Single(t => t.Reference.Name == "KUNDEN")));
    }

    [Fact]
    public void Table_references_carry_the_tokens_they_are_written_with()
    {
        const string sql = "SELECT * FROM app.kunden k JOIN auftrag a ON a.kunde_id = k.id";
        var names = SqlNames.Of(sql);

        var kunden = names.Tables.Single(t => t.Reference.Name == "KUNDEN");
        Assert.Equal(At(sql, "kunden"), kunden.Name.Start);
        Assert.Equal(At(sql, "app"), kunden.Owner!.Value.Start);
        Assert.Equal(At(sql, " k ", 1), kunden.Alias!.Value.Start);
        Assert.Null(names.Tables.Single(t => t.Reference.Name == "AUFTRAG").Owner);
    }

    [Theory]
    [InlineData("'O'", "O")]
    [InlineData("'O''Neil'", "O'Neil")]
    [InlineData("N'x'", "x")]
    [InlineData("q'[a'b]'", "a'b")]
    [InlineData("42", "42")]
    [InlineData("'offen", null)]
    public void Literals_give_the_value_they_stand_for(string literal, string? expected)
    {
        var token = SqlScript.Tokenize(literal)[0];
        Assert.Equal(expected, SqlNames.LiteralValue(token));
    }

    [Fact]
    public async Task Loaded_details_are_given_only_once_loaded_and_never_load()
    {
        var context = await ContextAsync(model: false);

        Assert.Null(context.Schema.TryGetLoadedDetails(Kunden.Ref));
        await _reader.DidNotReceive().GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());
        await LoadAsync(context, Kunden);
        Assert.Equal("KUNDEN", context.Schema.TryGetLoadedDetails(Kunden.Ref)?.Table.Name);
    }

    // --- hover ---------------------------------------------------------------------------------------------------------

    private static async Task<SqlHover?> HoverAsync(SqlSchemaContext context, string text, string part, int skip = 1) =>
        await SqlSchemaHover.HoverAsync(text, At(text, part, skip), context, Ct);

    [Fact]
    public async Task A_table_shows_what_it_is_and_its_entity()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden k";

        var hover = await HoverAsync(context, sql, "kunden");

        Assert.NotNull(hover);
        Assert.Equal(At(sql, "kunden"), hover.Start);
        Assert.Equal(6, hover.Length);
        Assert.StartsWith("`KUNDEN` · Tabelle", hover.Paragraphs[0], StringComparison.Ordinal);
        Assert.Contains(hover.Paragraphs, p => p.Contains("`Kunde`", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_synonym_names_its_target_and_an_invalid_view_says_so()
    {
        var context = await ContextAsync();

        var land = await HoverAsync(context, "SELECT * FROM land", "land");
        var alt = await HoverAsync(context, "SELECT * FROM alt_sicht", "alt_sicht");

        Assert.Contains("`STAMM.LAENDER`", land!.Paragraphs[0], StringComparison.Ordinal);
        Assert.Contains(alt!.Paragraphs, p => p.Contains("Ungültig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_alias_and_a_qualifier_show_the_table_behind_them()
    {
        var context = await ContextAsync();
        const string sql = "SELECT k.name FROM kunden k";

        var alias = await HoverAsync(context, sql, " k", 1);
        var qualifier = await HoverAsync(context, sql, "k.name", 0);

        Assert.StartsWith("`KUNDEN`", alias!.Paragraphs[0], StringComparison.Ordinal);
        Assert.StartsWith("`KUNDEN`", qualifier!.Paragraphs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_column_shows_type_null_comment_property_and_its_enum_members()
    {
        var context = await ContextAsync();

        var hover = await HoverAsync(context, "SELECT k.status FROM kunden k", "status");

        Assert.NotNull(hover);
        Assert.Equal("`KUNDEN.STATUS` · `VARCHAR2(1)` · NOT NULL", hover.Paragraphs[0]);
        Assert.Equal("O \\= offen\\, G \\= gesperrt", hover.Paragraphs[1]);
        Assert.Contains(hover.Paragraphs, p => p.Contains("`Kunde.Status`", StringComparison.Ordinal) && p.Contains("`KundenStatus`", StringComparison.Ordinal));
        var values = hover.Paragraphs[^1];
        Assert.Contains("`O` Offen", values, StringComparison.Ordinal);
        Assert.Contains("`G` Gesperrt \\(Mahnung\\) (`Gesperrt`)", values, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_column_with_a_foreign_key_names_its_target()
    {
        var context = await ContextAsync();

        var hover = await HoverAsync(context, "SELECT a.kunde_id FROM auftrag a", "kunde_id");

        Assert.Contains(hover!.Paragraphs, p => p == "Verweist auf `KUNDEN.ID`");
    }

    [Fact]
    public async Task An_unqualified_column_is_shown_for_every_table_of_the_statement_that_has_it()
    {
        var context = await ContextAsync();

        var name = await HoverAsync(context, "SELECT name FROM kunden k JOIN land l ON 1 = 1", "name");
        var art = await HoverAsync(context, "SELECT kunde_art FROM kunden k JOIN auftrag a ON a.kunde_id = k.id", "kunde_art");

        Assert.Contains(name!.Paragraphs, p => p.StartsWith("`KUNDEN.NAME`", StringComparison.Ordinal));
        Assert.Contains(name.Paragraphs, p => p.StartsWith("`LAND.NAME`", StringComparison.Ordinal));
        Assert.Single(art!.Paragraphs, p => p.StartsWith('`') && p.Contains(" · NULL", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("WITH x AS (SELECT 1 a FROM dual) SELECT x.a FROM x", "x.a")]
    [InlineData("SELECT 'kunden' FROM dual", "kunden")]
    [InlineData("SELECT upper(name) FROM kunden", "upper")]
    [InlineData("SELECT k.rowid FROM kunden k", "rowid")]
    [InlineData("SELECT * FROM kunden@fern", "kunden")]
    [InlineData("SELECT sum(menge) FROM kunden", "menge")]
    public async Task Names_that_are_no_table_or_column_of_the_cache_get_no_hover(string sql, string part)
    {
        var context = await ContextAsync();

        Assert.Null(await HoverAsync(context, sql, part));
    }

    [Fact]
    public async Task A_hover_in_the_second_statement_of_a_script_has_offsets_of_the_whole_text()
    {
        var context = await ContextAsync();
        const string sql = "SELECT 1 FROM dual;\nSELECT * FROM auftrag";

        var hover = await HoverAsync(context, sql, "auftrag");

        Assert.Equal(At(sql, "auftrag"), hover!.Start);
    }

    // --- enum hints ----------------------------------------------------------------------------------------------------

    private static async Task<IReadOnlyList<SqlInlayHint>> HintsAsync(SqlSchemaContext context, string text) =>
        await SqlEnumHints.HintsAsync(text, 0, text.Length, context, Ct);

    [Fact]
    public async Task Comparisons_with_an_enum_column_show_the_member_after_the_literal()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden k WHERE k.status = 'O' AND 'G' <> status AND kunde_art = 2";

        var hints = await HintsAsync(context, sql);

        Assert.Equal(
            [(At(sql, "'O'", 3), "Offen"), (At(sql, "'G'", 3), "Gesperrt (Mahnung)"), (At(sql, "= 2", 3), "Gewerbe")],
            hints.Select(h => (h.Offset, h.Label)));
    }

    [Fact]
    public async Task Every_value_of_an_in_list_gets_its_member()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden WHERE status NOT IN ('O', 'X', 'G')";

        var hints = await HintsAsync(context, sql);

        Assert.Equal(["Offen", "Gesperrt (Mahnung)"], hints.Select(h => h.Label));
        Assert.Equal(At(sql, "'G'", 3), hints[1].Offset);
    }

    [Fact]
    public async Task Set_and_qualified_columns_of_another_table_find_their_own_members()
    {
        var context = await ContextAsync();

        var hints = await HintsAsync(context, "UPDATE auftrag a SET a.status = 'N' WHERE a.kunde_id IN (SELECT id FROM kunden k WHERE k.status = 'G')");

        Assert.Equal(["Neu", "Gesperrt (Mahnung)"], hints.Select(h => h.Label));
    }

    [Theory]
    [InlineData("SELECT * FROM kunden k JOIN auftrag a ON a.kunde_id = k.id WHERE status = 'O'")] // two tables have STATUS
    [InlineData("SELECT * FROM kunden WHERE name = 'O'")] // no enum
    [InlineData("BEGIN UPDATE kunden SET status = 'O'; END;")] // PL/SQL
    [InlineData("SELECT * FROM kunden WHERE status LIKE 'O'")]
    [InlineData("SELECT * FROM (SELECT k.name AS status FROM kunden k) WHERE status = 'O'")] // the inline view's STATUS (deep review 3.84.0 sql-tools, A22)
    [InlineData("WITH x AS (SELECT name AS status FROM kunden) SELECT * FROM x WHERE status = 'O'")]
    public async Task No_hint_where_the_column_or_its_member_is_not_clear(string sql)
    {
        var context = await ContextAsync();

        Assert.Empty(await HintsAsync(context, sql));
    }

    /// <summary>A22: a table that cannot be read may have the column, too – the other one's member was shown as if it were the only one.</summary>
    [Fact]
    public async Task No_hint_while_a_table_of_the_statement_is_not_readable()
    {
        var context = await ContextAsync();
        _reader.GetDetailsAsync(Auftrag, Arg.Any<CancellationToken>()).Returns<TableDetails>(_ => throw new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942"));

        Assert.Empty(await HintsAsync(context, "SELECT * FROM kunden k JOIN auftrag a ON a.kunde_id = k.id WHERE status = 'O'"));
    }

    /// <summary>A19: each literal of a list walked back to its parenthesis; the time grew with the square of the list.</summary>
    [Fact]
    public void The_column_of_a_long_list_is_found_in_one_pass()
    {
        static SqlNames List(int size) => SqlNames.Of("SELECT * FROM kunden WHERE id = 7 AND status NOT IN (" + string.Join(", ", Enumerable.Range(0, size).Select(i => $"'{i}'")) + ") AND id IN (1, 2)");
        static int Columns(SqlNames names) => Enumerable.Range(0, names.Tokens.Count).Where(k => names.Tokens[k].Kind is SqlTokenKind.Text or SqlTokenKind.Number)
            .Select(names.ColumnComparedWith).Distinct().Count();

        var names = List(3);
        Assert.Equal(["ID", "STATUS", "STATUS", "STATUS", "ID", "ID"], Enumerable.Range(0, names.Tokens.Count)
            .Where(k => names.Tokens[k].Kind is SqlTokenKind.Text or SqlTokenKind.Number).Select(k => names.NameAt(names.ColumnComparedWith(k))));
        Growth.AssertLinear(2_000, List, list => Assert.Equal(3, Columns(list)));
    }

    [Fact]
    public async Task Only_the_range_asked_for_gets_hints()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden WHERE status = 'O';\nSELECT * FROM kunden WHERE status = 'G'";
        var second = At(sql, "\nSELECT", 1);

        var hints = await SqlEnumHints.HintsAsync(sql, second, sql.Length, context, Ct);

        Assert.Equal(["Gesperrt (Mahnung)"], hints.Select(h => h.Label));
    }

    [Fact]
    public async Task A_text_too_long_for_markers_gets_no_hints_either()
    {
        var context = await ContextAsync();
        await LoadAsync(context, Kunden);
        var sql = "SELECT * FROM kunden WHERE status = 'O'" + new string(' ', SqlNameMarkers.MaxLength); // review WP-108, 2

        Assert.Empty(await SqlEnumHints.HintsAsync(sql, 0, sql.Length, context, Ct));
    }

    [Theory] // review WP-108, 7: text from the dictionary stays text
    [InlineData("siehe https://intranet.firma/x", "siehe https\\:\\/\\/intranet\\.firma\\/x")]
    [InlineData("an it@firma.de", "an it\\@firma\\.de")]
    [InlineData("**fett** [link](x)", "\\*\\*fett\\*\\* \\[link\\]\\(x\\)")]
    public void Text_from_the_database_becomes_no_markdown(string text, string expected) => Assert.Equal(expected, MarkdownText.Plain(text));

    [Theory]
    [InlineData("KUNDEN", "`KUNDEN`")]
    [InlineData("a`b", "`` a`b ``")]
    [InlineData("a```b", "```` a```b ````")]
    public void A_code_span_takes_a_fence_longer_than_any_backticks_inside(string text, string expected) => Assert.Equal(expected, MarkdownText.Code(text));

    // --- reading structures (review WP-108, 3, 4, 6) ------------------------------------------------------------------

    [Fact]
    public async Task A_hover_waits_the_time_limit_once_for_all_tables_it_reads()
    {
        var time = new FakeTimeProvider();
        var context = await ContextAsync() with { Time = time };
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<TableDetails>().Task);
        const string sql = "SELECT status FROM kunden, auftrag";

        var hover = SqlSchemaHover.HoverAsync(sql, At(sql, "status"), context, Ct);
        time.Advance(SqlSchemaHover.ReadLimit);

        Assert.Null(await hover.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await _reader.Received(1).GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()); // the second: no time left
    }

    [Fact]
    public async Task A_word_sql_reserves_is_not_looked_up_as_a_column_one_only_plsql_reserves_is()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden WHERE id = 1 AND type = 'P'";

        Assert.Null(await SqlSchemaHover.HoverAsync(sql, At(sql, "AND"), context, Ct));
        await _reader.DidNotReceive().GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());
        var type = await SqlSchemaHover.HoverAsync(sql, At(sql, "type"), context, Ct);

        Assert.StartsWith("`KUNDEN.TYPE`", Assert.IsType<SqlHover>(type).Paragraphs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_structure_that_failed_is_not_read_again_for_hints_but_for_a_hover()
    {
        var context = await ContextAsync();
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<TableDetails>(new DatabaseException("not readable")));
        const string sql = "SELECT * FROM kunden WHERE status = 'O'";

        Assert.Empty(await SqlEnumHints.HintsAsync(sql, 0, sql.Length, context, Ct));
        Assert.Empty(await SqlEnumHints.HintsAsync(sql, 0, sql.Length, context, Ct));
        await _reader.Received(1).GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());
        Assert.True(context.Schema.DetailsFailed(Kunden.Ref));

        Assert.Null(await SqlSchemaHover.HoverAsync(sql, At(sql, "status"), context, Ct));
        await _reader.Received(2).GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_read_that_fails_after_its_callers_gave_up_leaves_nothing_behind()
    {
        var time = new FakeTimeProvider();
        var context = await ContextAsync() with { Time = time };
        var late = new TaskCompletionSource<TableDetails>();
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>())
            .Returns(late.Task, Task.FromResult(new TableDetails(Kunden, KundenColumns, ["ID"], [], false)));
        const string sql = "SELECT * FROM kunden WHERE status = 'O'";

        var hints = SqlEnumHints.HintsAsync(sql, 0, sql.Length, context, Ct);
        time.Advance(SqlSchemaHover.ReadLimit);
        Assert.Empty(await hints.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        late.SetException(new DatabaseException("connection lost"));
        await Wait.UntilAsync(() => context.Schema.DetailsFailed(Kunden.Ref), "the late failure");

        var details = await context.Schema.GetDetailsAsync(Kunden, Ct); // read again, not the old failure

        Assert.Equal((KundenColumns.Length, false), (details.Columns.Count, context.Schema.DetailsFailed(Kunden.Ref)));
    }

    // --- markers -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unknown_table_is_marked_with_the_closest_name()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kundn";

        var marker = Assert.Single(SqlNameMarkers.Markers(sql, context, Ct));

        Assert.Equal((At(sql, "kundn"), 5), (marker.Start, marker.Length));
        Assert.Equal("kunden", marker.Fix);
        Assert.Contains("KUNDN", marker.Message, StringComparison.Ordinal);
        Assert.Contains("kunden", marker.FixTitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entity_name_is_fixed_to_its_table()
    {
        var context = await ContextAsync();

        var marker = Assert.Single(SqlNameMarkers.Markers("SELECT * FROM Bestellungen", context, Ct));

        Assert.Equal("AUFTRAG", marker.Fix);
    }

    [Theory]
    [InlineData("SELECT * FROM dual")]
    [InlineData("SELECT * FROM all_tables")]
    [InlineData("SELECT * FROM v$session")]
    [InlineData("SELECT * FROM land")]
    [InlineData("SELECT * FROM stamm.irgendwas")] // another owner: the cache holds only its synonym targets
    [InlineData("SELECT * FROM gibtsnicht@fern")]
    [InlineData("SELECT * FROM TABLE(sys.odcinumberlist(1, 2))")]
    [InlineData("SELECT * FROM json_table('[]', '$[*]' COLUMNS (a NUMBER PATH '$'))")]
    [InlineData("WITH offen AS (SELECT * FROM kunden) SELECT * FROM offen")]
    [InlineData("SELECT * FROM \"kunden\"")]
    [InlineData("BEGIN DELETE FROM gibtsnicht; END;")]
    [InlineData("CREATE TABLE gibtsnicht (a NUMBER)")]
    [InlineData("SELECT * FROM (SELECT 1 a FROM dual) x")]
    [InlineData("SELECT EXTRACT(YEAR FROM SYSDATE) FROM kunden")] // review WP-108, 1: the FROM of EXTRACT and TRIM takes a value
    [InlineData("SELECT * FROM kunden k WHERE EXTRACT(YEAR FROM erstellt) = 2024 AND TRIM(LEADING '0' FROM name) = 'x'")]
    // Deep review 3.84.0 sql-tools, A18.
    [InlineData("WITH baum (id, pid) AS (SELECT id, id FROM kunden UNION ALL SELECT k.id, b.id FROM kunden k JOIN baum b ON b.id = k.id) SEARCH DEPTH FIRST BY id, pid SET o CYCLE id SET z TO 'J' DEFAULT 'N', namen AS (SELECT 1 a FROM dual) SELECT * FROM namen")]
    [InlineData("SELECT NTH_VALUE(id, 2) FROM FIRST OVER (ORDER BY id) x, name FROM kunden")]
    [InlineData("SELECT NTH_VALUE(id, 2) FROM LAST IGNORE NULLS OVER (ORDER BY id) x FROM kunden")]
    [InlineData("SELECT TRANSLATE(name USING NCHAR_CS) FROM kunden")]
    [InlineData("SELECT TRANSLATE((name || 'x') USING NCHAR_CS) FROM kunden")]
    [InlineData("SELECT CHR(8364 USING NCHAR_CS), PREDICTION(modell USING name, id) FROM kunden")]
    [InlineData("SELECT * FROM recyclebin, database_properties, ora$ptt_zwischen")]
    [InlineData("SELECT * FROM app.pkg_kunden.liste(1)")]
    public async Task Names_the_cache_cannot_judge_are_never_marked(string sql)
    {
        var context = await ContextAsync();

        Assert.Empty(SqlNameMarkers.Markers(sql, context, Ct));
    }

    [Fact]
    public async Task Nothing_is_marked_before_the_schema_is_loaded_or_in_a_text_that_long()
    {
        var context = await ContextAsync();
        var unloaded = context with { Schema = new SchemaCache(_reader, Owner) };

        Assert.Empty(SqlNameMarkers.Markers("SELECT * FROM kundn", unloaded, Ct));
        Assert.Empty(SqlNameMarkers.Markers("SELECT * FROM kundn" + new string(' ', SqlNameMarkers.MaxLength), context, Ct));
        Assert.Throws<OperationCanceledException>(() => SqlNameMarkers.Markers("SELECT * FROM kundn", context, new CancellationToken(true))); // review WP-108, 11
    }

    [Fact]
    public async Task A_qualified_column_is_marked_only_once_its_table_is_in_the_cache()
    {
        var context = await ContextAsync();
        const string sql = "SELECT k.namee FROM kunden k";

        Assert.Empty(SqlNameMarkers.Markers(sql, context, Ct));
        await _reader.DidNotReceive().GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());

        await LoadAsync(context, Kunden);
        var marker = Assert.Single(SqlNameMarkers.Markers(sql, context, Ct));
        Assert.Equal((At(sql, "namee"), "name"), (marker.Start, marker.Fix));
        Assert.Contains("KUNDEN", marker.Message, StringComparison.Ordinal);
        Assert.Empty(SqlNameMarkers.Markers("SELECT k.namee FROM kunden@fern k", context, Ct)); // another database's table (review 3.83.0, C10)
    }

    [Fact]
    public async Task A_property_name_is_fixed_to_its_column()
    {
        var context = await ContextAsync();
        await LoadAsync(context, Auftrag);

        var marker = Assert.Single(SqlNameMarkers.Markers("SELECT a.Besteller FROM auftrag a", context, Ct));
        var inExtract = Assert.Single(SqlNameMarkers.Markers("SELECT EXTRACT(YEAR FROM a.Besteller) FROM auftrag a", context, Ct)); // review WP-108, 1

        Assert.Equal(("KUNDE_ID", "KUNDE_ID"), (marker.Fix, inExtract.Fix));
    }

    [Theory]
    [InlineData("SELECT k.rowid, k.ora_rowscn FROM kunden k")]
    [InlineData("SELECT x.irgendwas FROM (SELECT 1 irgendwas FROM dual) x")]
    [InlineData("SELECT k.\"name\" FROM kunden k")]
    [InlineData("SELECT k.name FROM kunden k JOIN (SELECT * FROM auftrag) k2 ON 1 = 1 WHERE EXISTS (SELECT 1 FROM auftrag k WHERE k.gibts = 1)")]
    [InlineData("SELECT pkg.wert, seq.nextval FROM kunden")]
    [InlineData("SELECT k.gibts(1) FROM kunden k")]
    [InlineData("SELECT name FROM kunden WHERE gibtsnicht = 1")] // unqualified: never marked
    public async Task Columns_that_cannot_be_judged_are_never_marked(string sql)
    {
        var context = await ContextAsync();
        await LoadAsync(context, Kunden, Auftrag);

        Assert.Empty(SqlNameMarkers.Markers(sql, context, Ct));
    }

    [Fact]
    public async Task Markers_of_a_later_statement_have_offsets_of_the_whole_text()
    {
        var context = await ContextAsync();
        const string sql = "SELECT * FROM kunden;\nSELECT * FROM auftrg";

        var marker = Assert.Single(SqlNameMarkers.Markers(sql, context, Ct));

        Assert.Equal(At(sql, "auftrg"), marker.Start);
        Assert.Equal("auftrag", marker.Fix);
    }

    [Theory]
    [InlineData("KUNDN", "KUNDEN")]
    [InlineData("AUFTARG", "AUFTRAG")] // a swap counts once
    [InlineData("KND", null)] // short names: one edit at most
    [InlineData("XYZXYZ", null)]
    public void The_closest_name_is_at_most_one_or_two_edits_away(string name, string? expected)
    {
        Assert.Equal(expected, SqlNameMarkers.Closest(name, ["KUNDEN", "AUFTRAG", "LAND"]));
    }
}
