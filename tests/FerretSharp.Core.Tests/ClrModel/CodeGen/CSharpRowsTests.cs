using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel;

public sealed class CSharpRowsTests
{
    private static RowData Row(int id, string name, object? umsatz = null, object? legacy = null, object? mandant = null, object? status = null) =>
        new(new RowKey.PrimaryKey([(decimal)id]),
            [(decimal)id, name, new DateTime(2026, 10, 5, 14, 2, 13), umsatz, "N", 2m, status, legacy, mandant, null, "J ", null]);

    [Fact]
    public async Task One_row_is_a_variable_nulls_are_left_out()
    {
        var result = CSharpRows.Initializers(await CodeGenerationModel.PresentationAsync(), [Row(4711, "Meier GmbH", umsatz: 1234.50m)]);

        Assert.Equal(
            "var kunde = new Kunde\r\n" +
            "{\r\n" +
            "    KundeId = 4711,\r\n" +
            "    Name = \"Meier GmbH\",\r\n" +
            "    ErstelltAm = new DateTime(2026, 10, 5, 14, 2, 13),\r\n" +
            "    Umsatz = 1234.50m,\r\n" +
            "    Gesperrt = false,\r\n" +
            "    Kundenart = Kundenart.Gewerbe,\r\n" +
            "    Geprueft = true,\r\n" +
            "};",
            result.Text);
        Assert.Empty(result.Warnings);
    }

    /// <summary>As "Copy as INSERT": EF would send a set key of an identity GENERATED ALWAYS (ORA-32795); a seed needs it.</summary>
    [Fact]
    public async Task Initializers_leave_out_what_the_database_fills_itself_a_seed_keeps_it()
    {
        var table = CodeGenerationModel.Kunden with
        {
            Columns = [.. CodeGenerationModel.Kunden.Columns.Select(c => c.Name switch
            {
                "KUNDE_ID" => c with { IsIdentity = true, IdentityAlways = true },
                "UMSATZ" => c with { IsVirtual = true },
                _ => c,
            })],
        };
        var presentation = TablePresentation.Create(table, await CodeGenerationModel.MappingAsync(), ClrNameDisplay.Beside);

        var objects = CSharpRows.Initializers(presentation, [Row(4711, "Meier GmbH", umsatz: 1234.50m)]);
        var seed = CSharpRows.HasData(presentation, [Row(4711, "Meier GmbH", umsatz: 1234.50m)]);

        Assert.StartsWith("var kunde = new Kunde\r\n{\r\n    Name = \"Meier GmbH\",\r\n", objects.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Umsatz", objects.Text, StringComparison.Ordinal);
        Assert.Empty(objects.Warnings);
        Assert.Contains("KundeId = 4711,", seed.Text, StringComparison.Ordinal);
        Assert.Contains("Umsatz = 1234.50m,", seed.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_rows_are_a_list_gaps_become_comments()
    {
        var result = CSharpRows.Initializers(await CodeGenerationModel.PresentationAsync(),
            [Row(1, "A", legacy: "X1", mandant: 3m), Row(2, "B", status: "WEG")]);

        Assert.Equal(
            "List<Kunde> kunden =\r\n" +
            "[\r\n" +
            "    new()\r\n" +
            "    {\r\n" +
            "        KundeId = 1,\r\n" +
            "        Name = \"A\",\r\n" +
            "        ErstelltAm = new DateTime(2026, 10, 5, 14, 2, 13),\r\n" +
            "        Gesperrt = false,\r\n" +
            "        Kundenart = Kundenart.Gewerbe,\r\n" +
            "        // LEGACY_CODE = 'X1' (keine Property)\r\n" +
            "        // MandantId = 3 (Shadow-Property)\r\n" +
            "        Geprueft = true,\r\n" +
            "    },\r\n" +
            "    new()\r\n" +
            "    {\r\n" +
            "        KundeId = 2,\r\n" +
            "        Name = \"B\",\r\n" +
            "        ErstelltAm = new DateTime(2026, 10, 5, 14, 2, 13),\r\n" +
            "        Gesperrt = false,\r\n" +
            "        Kundenart = Kundenart.Gewerbe,\r\n" +
            "        // Status: 'WEG' ist kein Wert von KundeStatus\r\n" +
            "        Geprueft = true,\r\n" +
            "    },\r\n" +
            "];",
            result.Text);
        Assert.Equal(
            [
                "LEGACY_CODE: keine Property – als Kommentar.",
                "MandantId: Shadow-Property, im Initializer nicht setzbar – als Kommentar.",
                "Status: 'WEG' ist kein Wert von KundeStatus – als Kommentar.",
            ],
            result.Warnings);
    }

    /// <summary>Review 3.83.0, A1: a note of several lines in a column without property, or a value a property cannot take, was code after its first line.</summary>
    [Fact]
    public async Task A_line_break_in_a_value_stays_in_its_comment()
    {
        var result = CSharpRows.Initializers(await CodeGenerationModel.PresentationAsync(), [Row(1, "A", legacy: "X1\nEvil();", status: "W\u2028Evil();")]);

        Assert.Contains("    // LEGACY_CODE = 'X1 Evil();' (keine Property)\r\n", result.Text, StringComparison.Ordinal);
        Assert.Contains("    // Status: 'W Evil();' ist kein Wert von KundeStatus\r\n", result.Text, StringComparison.Ordinal);
    }

    /// <summary>WP-29: comments in the generated code and the warnings follow the UI language; a gap in several rows is counted.</summary>
    [Fact]
    public async Task Comments_and_warnings_in_English()
    {
        var presentation = await CodeGenerationModel.PresentationAsync();
        using (UiCulture.Use("en"))
        {
            var result = CSharpRows.Initializers(presentation, [Row(1, "A", legacy: "X1"), Row(2, "B", legacy: "X2", status: "WEG")]);

            Assert.Contains("        // LEGACY_CODE = 'X1' (no property)\r\n", result.Text, StringComparison.Ordinal);
            Assert.Contains("        // Status: 'WEG' is not a value of KundeStatus\r\n", result.Text, StringComparison.Ordinal);
            Assert.Equal(
                [
                    "LEGACY_CODE: no property (2 rows) – as a comment.",
                    "Status: 'WEG' is not a value of KundeStatus – as a comment.",
                ],
                result.Warnings);
        }
    }

    [Fact]
    public async Task Without_a_db_set_the_list_is_named_after_the_entity()
    {
        var result = CSharpRows.Initializers(await CodeGenerationModel.PresentationAsync(dbSet: null), [Row(1, "A"), Row(2, "B")]);

        Assert.StartsWith("List<Kunde> kundeList =", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Seed_rows_with_shadow_values_are_anonymous()
    {
        var result = CSharpRows.HasData(await CodeGenerationModel.PresentationAsync(), [Row(1, "A"), Row(2, "B", mandant: 3m)]);

        Assert.StartsWith("builder.HasData(\r\n    new Kunde\r\n    {\r\n        KundeId = 1,", result.Text, StringComparison.Ordinal);
        Assert.Contains("},\r\n    new\r\n    {\r\n        KundeId = 2,", result.Text, StringComparison.Ordinal);
        Assert.Contains("        MandantId = 3,\r\n", result.Text, StringComparison.Ordinal);
        Assert.EndsWith("    });", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Seeding_needs_a_keyed_entity_on_a_table()
    {
        var mapping = await CodeGenerationModel.MappingAsync();

        Assert.Null(CSharpRows.HasDataUnavailable(TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Off)));
        Assert.Equal("HasData braucht einen Schlüssel – die Entity ist keyless.",
            CSharpRows.HasDataUnavailable(TablePresentation.Create(CodeGenerationModel.View, mapping, ClrNameDisplay.Off)));
    }

    [Fact]
    public async Task Single_cells()
    {
        var presentation = await CodeGenerationModel.PresentationAsync();

        Assert.Equal("Kundenart.Behoerde", CSharpRows.Cell(presentation, CodeGenerationModel.Index("KUNDENART"), 3m).Code);
        Assert.Equal("true", CSharpRows.Cell(presentation, CodeGenerationModel.Index("GESPERRT"), "J").Code);
        Assert.Equal("null", CSharpRows.Cell(presentation, CodeGenerationModel.Index("UMSATZ"), null).Code);
        Assert.Equal("LEGACY_CODE hat keine Property im C#-Modell.", CSharpRows.Cell(presentation, CodeGenerationModel.Index("LEGACY_CODE"), "X").Problem);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD5: a NULL is left out of the object – where the property is not nullable, the object holds 0
    /// or an empty text then, and a seed writes that. The row says so.
    /// </summary>
    [Fact]
    public async Task Null_in_a_property_that_is_not_nullable_is_named()
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name != "Umsatz" ? p : p with { Nullable = false })],
        });
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside);

        var objects = CSharpRows.Initializers(presentation, [Row(1, "A")]);
        var seed = CSharpRows.HasData(presentation, [Row(1, "A")]);

        Assert.Contains("    // Umsatz: NULL, die Property ist aber nicht nullbar\r\n", objects.Text, StringComparison.Ordinal);
        Assert.Contains("        // Umsatz: NULL, die Property ist aber nicht nullbar\r\n", seed.Text, StringComparison.Ordinal);
        Assert.Equal(["Umsatz: NULL, die Property ist aber nicht nullbar – als Kommentar."], objects.Warnings);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD7: in an anonymous object a literal has its own type – EF refuses an <c>int</c> for a
    /// <c>long</c>, <c>byte</c> or <c>double</c> when it builds the model (measured). An object of the entity converts it.
    /// </summary>
    [Theory]
    [InlineData("long", "(long)4711")]
    [InlineData("byte", null)]
    [InlineData("short", "(short)4711")]
    [InlineData("ulong", "(ulong)4711")]
    [InlineData("double", "(double)4711")]
    [InlineData("int", "4711")]
    [InlineData("decimal", "4711m")]
    [InlineData("float", "4711f")]
    public async Task Numbers_of_an_anonymous_seed_have_the_type_of_the_property(string type, string? code)
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name != "KundeId" ? p : p with { ClrType = type })],
        });
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside);

        var anonymous = CSharpRows.HasData(presentation, [Row(type == "byte" ? 47 : 4711, "A", mandant: 3m)]).Text;
        var typed = CSharpRows.HasData(presentation, [Row(47, "A")]).Text;

        Assert.Contains($"        KundeId = {code ?? "(byte)47"},\r\n", anonymous, StringComparison.Ordinal);
        Assert.DoesNotContain($"({type})", typed, StringComparison.Ordinal);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD19: an object without one of its <c>required</c> members does not compile (CS9035). NULL is
    /// written where the property takes it; a member the row has no value for – also a navigation – is named. An
    /// anonymous seed has no members to require.
    /// </summary>
    [Fact]
    public async Task Required_members_are_set_or_named()
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with { RequiredMembers = ["Name", "Umsatz", "Kundenart", "Betreuer"] });
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside);

        var objects = CSharpRows.Initializers(presentation, [Row(1, "A")]);
        var anonymous = CSharpRows.HasData(presentation, [Row(1, "A", mandant: 3m)]);

        Assert.Contains("    Umsatz = null,\r\n", objects.Text, StringComparison.Ordinal);
        Assert.Contains("    // Betreuer: required, bitte von Hand setzen\r\n", objects.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("// Name", objects.Text, StringComparison.Ordinal);
        Assert.Contains("Betreuer: required, bitte von Hand setzen – als Kommentar.", objects.Warnings);
        Assert.DoesNotContain("required", anonymous.Text, StringComparison.Ordinal);
    }

    /// <summary>A column an owned type of the entity maps: the entity has no such property to set.</summary>
    [Fact]
    public async Task A_value_of_another_entity_on_the_table_is_a_comment()
    {
        var codes = new EntityExport("Shop.Kunde.Codes#Codes", "Shop.Codes", true, null, "KUNDEN", null, null, null,
            [new("Alt", "string", true, false, "LEGACY_CODE", null, null, null, false, null)], [], []);
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, await CodeGenerationModel.MappingAsync(extra: [codes]), ClrNameDisplay.Beside);

        var result = CSharpRows.Initializers(presentation, [Row(1, "A", legacy: "X1")]);

        Assert.Contains("    // LEGACY_CODE = 'X1' (Property Alt eines anderen Entity-Typs der Tabelle)\r\n", result.Text, StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains("Property Alt eines anderen Entity-Typs", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>new ArtikelTag { … }</c> and <c>new Entry { … }</c> do not compile: a join entity without a class is a dictionary, whose
    /// entries keep the literal's own type (EF casts the <c>object</c> to <c>long</c>), a generic class needs its argument.
    /// </summary>
    [Fact]
    public async Task An_entity_whose_name_is_no_type_is_written_with_the_type_of_its_set()
    {
        async Task<TablePresentation> Of(string setType, bool shadow)
        {
            var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with
            {
                SetType = setType, RequiredMembers = ["Betreuer"],
                Properties = [.. e.Properties.Where(p => p.Name is "KundeId" or "Name").Select(p => p with { IsShadow = shadow, ClrType = p.Name == "Name" ? "string" : "long" })],
            });
            return TablePresentation.Create(CodeGenerationModel.Kunden with { Columns = [.. CodeGenerationModel.Kunden.Columns.Take(2)] }, mapping, ClrNameDisplay.Beside);
        }

        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m, "A"]);
        var bag = await Of("Dictionary<string, object>", shadow: true);
        var one = CSharpRows.Initializers(bag, [row]);

        Assert.Equal("var kunde = new Dictionary<string, object>\r\n{\r\n    [\"KundeId\"] = (long)1,\r\n    [\"Name\"] = \"A\",\r\n};", one.Text);
        Assert.Empty(one.Warnings);
        Assert.StartsWith("List<Dictionary<string, object>> kunden =\r\n[\r\n    new()\r\n    {\r\n        [\"KundeId\"] = (long)1,", CSharpRows.Initializers(bag, [row, row]).Text, StringComparison.Ordinal);
        Assert.StartsWith("builder.HasData(\r\n    new\r\n    {\r\n        KundeId = (long)1,", CSharpRows.HasData(bag, [row]).Text, StringComparison.Ordinal);
        Assert.StartsWith("var kunde = new Entry<int>\r\n{\r\n    KundeId = 1,", CSharpRows.Initializers(await Of("Entry<int>", shadow: false), [row]).Text, StringComparison.Ordinal);
    }

    /// <summary>An abstract class has no objects (CS0144), and which derived class a row belongs to is not known.</summary>
    [Fact]
    public async Task Rows_of_an_abstract_entity_are_not_written()
    {
        var mapping = await CodeGenerationModel.MappingAsync(kunde: e => e with { IsAbstract = true });
        var presentation = TablePresentation.Create(CodeGenerationModel.Kunden, mapping, ClrNameDisplay.Beside);

        const string reason = "Kunde ist abstrakt – die Zeilen sind Objekte einer abgeleiteten Klasse.";
        Assert.Equal((reason, reason), (CSharpRows.InitializersUnavailable(presentation), CSharpRows.HasDataUnavailable(presentation)));
        Assert.Throws<InvalidOperationException>(() => CSharpRows.Initializers(presentation, [Row(1, "A")]));
        Assert.Null(CSharpRows.InitializersUnavailable(await CodeGenerationModel.PresentationAsync()));
    }
}
