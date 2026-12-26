using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.ClrModel;

public class PropertyCodeTests
{
    private static PropertyExport Prop(string name, string type, string column, string? converter = null, string? provider = null) =>
        new(name, type, true, false, column, null, converter, provider, false, null);

    private static ModelExport Model(params PropertyExport[] properties) =>
        new(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null,
            [new EntityExport("Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, properties, [], [])]);

    /// <summary>A project that names its columns by convention and stores bools as J/N with its own converter.</summary>
    private static readonly ModelExport Shop = Model(
        Prop("KundenId", "int", "KUNDEN_ID"),
        Prop("Name", "string", "NAME"),
        Prop("Aktiv", "bool", "AKTIV", "JaNeinConverter", "string"),
        Prop("Gesperrt", "bool", "GESPERRT", "JaNeinConverter", "string"),
        Prop("ErstelltAm", "DateTime", "ERSTELLT_AM"),
        Prop("Lieferscheinnr", "string", "LIEFERSCHEIN_NR"));

    private static ColumnInfo Col(string name, string type, int? length = null, int? precision = null, int? scale = null, bool nullable = true) =>
        new(name, type, length, false, precision, scale, nullable, false, null, 1);

    [Fact]
    public void A_text_column_becomes_a_string_with_its_length_and_no_column_name_under_a_convention()
    {
        var suggestion = PropertyCode.Suggest(Shop with { Entities = [.. Shop.Entities] }, Col("FAX_NUMMER", "VARCHAR2", 30));

        Assert.Equal("FaxNummer", suggestion.Name);
        Assert.Equal("public string? FaxNummer { get; set; }", suggestion.Declaration);
        Assert.Equal("builder.Property(x => x.FaxNummer).HasColumnName(\"FAX_NUMMER\").HasMaxLength(30);", suggestion.Configuration); // LIEFERSCHEIN_NR breaks the convention
        Assert.Empty(suggestion.Notes);
    }

    [Fact]
    public void Under_a_convention_the_column_name_is_left_out()
    {
        var model = Model(Prop("KundenId", "int", "KUNDEN_ID"), Prop("Name", "string", "NAME"), Prop("ErstelltAm", "DateTime", "ERSTELLT_AM"));

        Assert.Equal("builder.Property(x => x.FaxNummer).HasMaxLength(30);", PropertyCode.Suggest(model, Col("FAX_NUMMER", "VARCHAR2", 30)).Configuration);
        Assert.Equal("builder.Property(x => x.Fax2).HasColumnName(\"FAX_2\");", PropertyCode.Suggest(model, Col("FAX_2", "NUMBER")).Configuration.Replace(".HasPrecision(", "", StringComparison.Ordinal)); // FAX_2 is no UpperSnake of Fax2
    }

    [Fact]
    public void A_one_character_column_takes_the_projects_yes_no_converter()
    {
        var suggestion = PropertyCode.Suggest(Shop, Col("STAMMKUNDE", "CHAR", 1, nullable: false));

        Assert.Equal("public bool Stammkunde { get; set; }", suggestion.Declaration);
        Assert.EndsWith(".HasConversion<JaNeinConverter>();", suggestion.Configuration, StringComparison.Ordinal);
        Assert.Equal(["bool mit JaNeinConverter wie bei 2 Properties des Projekts (Spalte mit einem Zeichen)."], suggestion.Notes);
    }

    [Fact]
    public void The_same_column_elsewhere_gives_name_type_and_converter()
    {
        var suggestion = PropertyCode.Suggest(Shop, Col("LIEFERSCHEIN_NR", "VARCHAR2", 20));

        Assert.Equal("public string? Lieferscheinnr { get; set; }", suggestion.Declaration);
        Assert.Equal(["Name und Typ wie bei LIEFERSCHEIN_NR in einer anderen Entity des Projekts."], suggestion.Notes);
    }

    /// <summary>
    /// Found in the WP-23 E2E: the sample maps AKTIV as NUMBER(1) to a bool without converter; a new AKTIV CHAR(1) must not
    /// copy that (EF Core would read a number), but take the project's yes/no converter.
    /// </summary>
    [Fact]
    public void The_same_column_elsewhere_counts_only_if_its_property_can_read_this_one()
    {
        var model = Model(
            Prop("Aktiv", "bool", "AKTIV"),
            Prop("Gesperrt", "bool", "GESPERRT", "JaNeinConverter", "string"));
        var number = new ColumnInfo("AKTIV", "NUMBER", null, false, 1, 0, false, false, null, 1);

        Assert.Equal("builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", PropertyCode.Suggest(model, Col("AKTIV", "CHAR", 1, nullable: false)).Configuration);
        Assert.Equal("builder.Property(x => x.Aktiv);", PropertyCode.Suggest(model, number).Configuration); // NUMBER(1): as elsewhere
    }

    /// <summary>
    /// Review since 3.84.0, E: <c>new BoolToStringConverter("N", "J")</c> was suggested as <c>HasConversion&lt;BoolToStringConverter&gt;()</c>,
    /// which EF Core cannot create. An older export names the converter only.
    /// </summary>
    [Theory]
    [InlineData("BoolToStringConverter", true, false)]
    [InlineData("BoolToStringConverter", false, false)]
    [InlineData("JaNeinConverter", true, false)]
    [InlineData("JaNeinConverter", false, true)]
    public void A_converter_that_needs_arguments_is_left_to_the_user(string converter, bool needsInstance, bool written)
    {
        var known = new PropertyExport("Aktiv", "bool", false, false, "AKTIV", null, converter, "string", false, [new("false", "False", "N"), new("true", "True", "J")]) { ConverterNeedsInstance = needsInstance };
        var model = new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null, [new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, [known], [], [])]);

        foreach (var column in new[] { "AKTIV", "GESPERRT" }) // like the same column, like the project's other yes/no columns
        {
            var suggestion = PropertyCode.Suggest(model, new ColumnInfo(column, "CHAR", 1, false, null, null, false, false, null, 1));

            Assert.Equal(written, suggestion.Configuration.Contains($".HasConversion<{converter}>()", StringComparison.Ordinal));
            Assert.Equal(!written, suggestion.Notes.Contains($"Das Projekt konvertiert inline ({converter}) – die Konvertierung von Hand ergänzen."));
        }
    }

    [Fact]
    public void An_inline_converter_is_left_to_the_user()
    {
        var model = Model(Prop("Aktiv", "bool", "AKTIV", "ValueConverter<bool, string>", "string"));

        var suggestion = PropertyCode.Suggest(model, Col("AKTIV", "CHAR", 1));

        Assert.DoesNotContain("HasConversion", suggestion.Configuration, StringComparison.Ordinal);
        Assert.Contains("Das Projekt konvertiert inline (ValueConverter<bool, string>) – die Konvertierung von Hand ergänzen.", suggestion.Notes);
    }

    [Theory]
    [InlineData("NUMBER", null, 5, 0, true, "public int? A { get; set; }", "")]
    [InlineData("NUMBER", null, 12, 0, false, "public long A { get; set; }", "")]
    [InlineData("NUMBER", null, 12, 2, true, "public decimal? A { get; set; }", ".HasPrecision(12, 2)")]
    [InlineData("NUMBER", null, null, null, true, "public decimal? A { get; set; }", "")]
    [InlineData("DATE", null, null, null, false, "public DateTime A { get; set; }", "")]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", null, null, null, true, "public DateTimeOffset? A { get; set; }", "")]
    [InlineData("RAW", 16, null, null, false, "public Guid A { get; set; }", "")]
    [InlineData("BLOB", null, null, null, false, "public byte[] A { get; set; } = [];", "")]
    [InlineData("VARCHAR2", 10, null, null, false, "public string A { get; set; } = \"\";", ".HasMaxLength(10).IsRequired()")]
    public void Types_as_ef_core_reads_them(string type, int? length, int? precision, int? scale, bool nullable, string declaration, string facets)
    {
        var suggestion = PropertyCode.Suggest(Model(Prop("B", "int", "B")), Col("A", type, length, precision, scale, nullable));

        Assert.Equal(declaration, suggestion.Declaration);
        Assert.Equal($"builder.Property(x => x.A){facets};", suggestion.Configuration);
    }

    [Theory]
    [InlineData("KundenId", "KUNDEN_ID")]
    [InlineData("PLZ", "PLZ")]
    [InlineData("HttpUrl2", "HTTP_URL2")]
    [InlineData("XMLDaten", "XML_DATEN")]
    [InlineData("ÄnderungAm", "ÄNDERUNG_AM")]
    public void Upper_snake(string name, string column) => Assert.Equal(column, PropertyCode.UpperSnake(name));

    [Theory]
    [InlineData("KUNDEN_ID", "KundenId")]
    [InlineData("FAX", "Fax")]
    [InlineData("Nummer", "Nummer")]
    [InlineData("raw col", "RawCol")]
    // R4a: always a C# identifier – Nr# and Betrag$ did not compile.
    [InlineData("NR#", "Nr")]
    [InlineData("BETRAG$", "Betrag")]
    [InlineData("KUNDEN#NR", "KundenNr")]
    [InlineData("1A", "_1a")]
    [InlineData("Größe (cm)", "GrößeCm")]
    public void Pascal_case(string column, string name) => Assert.Equal(name, PropertyCode.PascalCase(column));

    /// <summary>
    /// R4a: EF wrote what the database fills in itself – a virtual column (ORA-54013), an identity GENERATED ALWAYS
    /// (ORA-32795) – and sent DateTime.MinValue instead of leaving a default to the database.
    /// </summary>
    [Fact]
    public void Columns_the_database_fills_say_so_in_the_configuration()
    {
        var model = Model(Prop("KundeId", "int", "KUNDE_ID"));
        var number = new ColumnInfo("NR", "NUMBER", null, false, 9, 0, false, false, null, 1);

        Assert.Equal("builder.Property(x => x.Brutto).HasPrecision(12, 2).HasComputedColumnSql(\"\\\"NETTO\\\"*1.19\");",
            PropertyCode.Suggest(model, new ColumnInfo("BRUTTO", "NUMBER", null, false, 12, 2, true, false, "\"NETTO\"*1.19 ", 2, IsVirtual: true)).Configuration);
        Assert.Equal("builder.Property(x => x.Nr).ValueGeneratedOnAdd();",
            PropertyCode.Suggest(model, number with { IsIdentity = true, Default = "\"APP\".\"ISEQ$$_7\".nextval" }).Configuration);
        Assert.Equal("builder.Property(x => x.Angelegt).HasDefaultValueSql(\"SYSDATE\");",
            PropertyCode.Suggest(model, new ColumnInfo("ANGELEGT", "DATE", null, false, null, null, false, false, "SYSDATE\n", 3)).Configuration);
    }

    /// <summary>The model exports <c>@event</c> as <c>event</c>; taken over, it needs its <c>@</c> again.</summary>
    [Fact]
    public void A_keyword_from_the_project_gets_an_at() =>
        Assert.Equal("public string? @event { get; set; }", PropertyCode.Suggest(Model(Prop("event", "string", "EVENT")), Col("EVENT", "VARCHAR2", 5)).Declaration);

    /// <summary>
    /// Deep review 3.84.0 code-write, GD1 (measured with EF Core 8.0.34 and the Oracle provider 8.23): with
    /// <c>HasDefaultValueSql</c> EF leaves a property at its CLR default out of the INSERT – <c>Aktiv = false</c> was stored as
    /// 'J', a priority of 0 as 5. Where that default is a value of its own, the database's default is only named.
    /// </summary>
    [Theory]
    [InlineData("AKTIV", "CHAR", 1, null, null, "'J'", "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", "false")]
    [InlineData("PRIO", "NUMBER", null, 3, 0, "5", "builder.Property(x => x.Prio);", "0")]
    [InlineData("BETRAG", "NUMBER", null, 12, 2, "7.5 ", "builder.Property(x => x.Betrag).HasPrecision(12, 2);", "0")]
    [InlineData("FAKTOR", "BINARY_DOUBLE", null, null, null, "1", "builder.Property(x => x.Faktor);", "0")]
    [InlineData("DAUER", "INTERVAL DAY(2) TO SECOND(6)", null, null, null, "INTERVAL '1' DAY", "builder.Property(x => x.Dauer);", "TimeSpan.Zero")]
    [InlineData("ART", "NUMBER", null, 3, 0, "2", "builder.Property(x => x.Art);", "0")]
    [InlineData("AKTIV", "CHAR", 1, null, null, "('J') \n", "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", "false")] // as DATA_DEFAULT has it
    [InlineData("PRIO", "NUMBER", null, 3, 0, "(( -1.5e2 ))", "builder.Property(x => x.Prio);", "0")]
    [InlineData("AKTIV", "BOOLEAN", null, null, null, "TRUE", "builder.Property(x => x.Aktiv);", "false")]
    // Second code review of R22, B: DATA_DEFAULT keeps comments (measured) – such a literal counted as computed.
    [InlineData("AKTIV", "CHAR", 1, null, null, "'J' /* ja */", "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", "false", "'J'")]
    [InlineData("PRIO", "NUMBER", null, 3, 0, "5 -- x\n", "builder.Property(x => x.Prio);", "0", "5")]
    [InlineData("AKTIV", "CHAR", 1, null, null, "q'[J]'", "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", "false")]
    [InlineData("AKTIV", "CHAR", 1, null, null, "'a--b'", "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();", "false")] // no comment
    public void A_default_the_database_would_store_for_false_or_zero_too_is_only_named(
        string column, string type, int? length, int? precision, int? scale, string @default, string configuration, string clrDefault, string? shown = null)
    {
        var suggestion = PropertyCode.Suggest(Defaults, Col(column, type, length, precision, scale, nullable: false) with { Default = @default });

        Assert.Equal(configuration, suggestion.Configuration);
        Assert.Contains(suggestion.Notes, n => n.Contains($"DB-Default {shown ?? @default.Trim()} ", StringComparison.Ordinal) && n.Contains($"statt {clrDefault} ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Code review of R22, finding 1 (measured with EF Core 8.0.34 and the Oracle provider 8.23): without
    /// <c>HasDefaultValueSql</c> EF writes 0 into a column a sequence fills – also into a <c>decimal</c> key, which no convention
    /// generates. What the database computes stays in the configuration; the note asks for no initializer.
    /// </summary>
    [Theory]
    [InlineData(null, null, "\"APP\".\"ISEQ\".\"NEXTVAL\"", "decimal")]
    [InlineData(18, 0, "\"APP\".\"ISEQ\".\"NEXTVAL\" \n", "long")]
    [InlineData(9, 0, "SEQ_LAUF.NEXTVAL", "int")]
    [InlineData(9, 0, "(seq_lauf.nextval)", "int")]
    [InlineData(9, 0, "TO_NUMBER('5')", "int")]
    [InlineData(9, 0, "(1)+(2)", "int")]
    public void A_default_the_database_computes_stays_in_the_configuration(int? precision, int? scale, string @default, string type)
    {
        var suggestion = PropertyCode.Suggest(Defaults, Col("LAUF_NR", "NUMBER", precision: precision, scale: scale, nullable: false) with { Default = @default });

        Assert.Equal($"public {type} LaufNr {{ get; set; }}", suggestion.Declaration);
        Assert.Equal($"builder.Property(x => x.LaufNr).HasDefaultValueSql({CSharpCode.String(@default.Trim())});", suggestion.Configuration);
        Assert.Equal([$"Die Datenbank berechnet den Default ({@default.Trim()}), deshalb bleibt er in der Konfiguration: Bei 0 überlässt EF Core ihr den Wert, jeder andere wird gespeichert wie gesetzt."], suggestion.Notes);
    }

    private static readonly ModelExport Defaults = Model(
        Prop("KundeId", "int", "KUNDE_ID"),
        Prop("Gesperrt", "bool", "GESPERRT", "JaNeinConverter", "string") with { Values = [new("false", "False", "N"), new("true", "True", "J")] },
        Prop("Art", "Kundenart", "ART", provider: "int") with { Values = [new("Privat", "0", "0"), new("Gewerbe", "2", "2")] });

    /// <summary>GD1: the same default on both sides loses nothing and needs no note; a nullable property and a date have no value of their own as default.</summary>
    [Theory]
    [InlineData("AKTIV", "CHAR", 1, "'N'", false, "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();")]
    [InlineData("PRIO", "NUMBER", null, "0", false, "builder.Property(x => x.Prio);")]
    [InlineData("PRIO", "NUMBER", null, "(0)", false, "builder.Property(x => x.Prio);")]
    // Second code review of R22, C: the same value written otherwise.
    [InlineData("PRIO", "NUMBER", null, "0.0", false, "builder.Property(x => x.Prio);")]
    [InlineData("PRIO", "NUMBER", null, "+0", false, "builder.Property(x => x.Prio);")]
    [InlineData("PRIO", "NUMBER", null, "00 /* none */", false, "builder.Property(x => x.Prio);")]
    [InlineData("AKTIV", "CHAR", 1, "N'N'", false, "builder.Property(x => x.Aktiv).HasConversion<JaNeinConverter>();")]
    [InlineData("AKTIV", "BOOLEAN", null, "FALSE", false, "builder.Property(x => x.Aktiv);")]
    [InlineData("DAUER", "INTERVAL DAY(2) TO SECOND(6)", null, "INTERVAL '0 00:00:00' DAY TO SECOND", false, "builder.Property(x => x.Dauer);")]
    // NULL takes a default back (MODIFY … DEFAULT NULL, measured): none, whatever the type.
    [InlineData("PRIO", "NUMBER", null, "NULL", false, "builder.Property(x => x.Prio);")]
    [InlineData("PRIO", "NUMBER", null, "(null) -- none", true, "builder.Property(x => x.Prio);")]
    [InlineData("SEIT", "DATE", null, "NULL", false, "builder.Property(x => x.Seit);")]
    [InlineData("SEIT", "DATE", null, "SYSDATE -- now", false, "builder.Property(x => x.Seit).HasDefaultValueSql(\"SYSDATE\");")]
    [InlineData("PRIO", "NUMBER", null, "5", true, "builder.Property(x => x.Prio).HasDefaultValueSql(\"5\");")]
    [InlineData("SEIT", "DATE", null, "SYSDATE", false, "builder.Property(x => x.Seit).HasDefaultValueSql(\"SYSDATE\");")]
    public void A_default_that_loses_no_value_needs_no_note(string column, string type, int? length, string @default, bool nullable, string configuration)
    {
        var suggestion = PropertyCode.Suggest(Defaults, Col(column, type, length, type == "NUMBER" ? 3 : null, type == "NUMBER" ? 0 : null, nullable) with { Default = @default });

        Assert.Equal(configuration, suggestion.Configuration);
        Assert.DoesNotContain(suggestion.Notes, n => n.Contains("DB-Default", StringComparison.Ordinal));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD8: an enum stored as text by EF's own conversion (<c>HasConversion&lt;string&gt;()</c>) names
    /// no converter in the export; without that line EF reads a number from the text column (measured: InvalidCastException).
    /// </summary>
    [Fact]
    public void An_enum_stored_as_text_elsewhere_keeps_its_conversion()
    {
        var model = Model(Prop("Status", "AuftragStatus", "STATUS", provider: "string") with { Values = [new("Offen", "0", "Offen")] });
        var byConverter = Model(Prop("Status", "AuftragStatus", "STATUS", "StatusConverter", "string") with { Values = [new("Offen", "0", "O")] });
        var number = Model(Prop("Status", "AuftragStatus", "STATUS", provider: "int") with { Values = [new("Offen", "0", "0")] });

        Assert.Equal("builder.Property(x => x.Status).HasConversion<string>();", PropertyCode.Suggest(model, Col("STATUS", "VARCHAR2", 20)).Configuration);
        Assert.Equal("builder.Property(x => x.Status).HasConversion<StatusConverter>();", PropertyCode.Suggest(byConverter, Col("STATUS", "VARCHAR2", 20)).Configuration);
        Assert.Equal("builder.Property(x => x.Status);", PropertyCode.Suggest(number, Col("STATUS", "NUMBER", precision: 3, scale: 0)).Configuration);
    }

    /// <summary>
    /// The same for other target types (<c>HasConversion&lt;long&gt;()</c>): a TimeSpan stored as ticks was read as an interval. What
    /// the provider stores anyway (measured with 8.23) needs no line – the export names it all the same.
    /// </summary>
    [Theory]
    [InlineData("TimeSpan", "long", 19, "5", ".HasConversion<long>()")]
    [InlineData("DateTime", "long", 19, null, ".HasConversion<long>()")]
    [InlineData("bool", "int", 1, "0", ".HasConversion<int>()")]
    [InlineData("uint", "long", 10, null, "")]
    [InlineData("ulong", "decimal", 20, null, "")]
    [InlineData("Kundenart", "int", 3, null, "")]
    [InlineData("long", "int", 18, null, "")] // from HasColumnType("NUMBER(10)") at the other column: 3000000000 became negative
    public void Another_type_ef_stores_by_its_own_converter_keeps_its_conversion(string type, string provider, int precision, string? @default, string conversion)
    {
        IReadOnlyList<ValueMapping>? values = type switch
        {
            "bool" => [new("false", "False", "0"), new("true", "True", "1")],
            "Kundenart" => [new("Privat", "0", "0")],
            _ => null,
        };
        var model = Model(Prop("Wert", type, "WERT", provider: provider) with { Values = values });

        var suggestion = PropertyCode.Suggest(model, Col("WERT", "NUMBER", precision: precision, scale: 0, nullable: false) with { Default = @default });

        Assert.Equal($"public {type} Wert {{ get; set; }}", suggestion.Declaration);
        Assert.Equal($"builder.Property(x => x.Wert){conversion};", suggestion.Configuration);
        Assert.Equal(@default == "5", suggestion.Notes.Any(n => n.Contains("statt TimeSpan.Zero", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Review of the last fixes, B1: EF casts a <c>decimal</c> on <c>HasColumnType("NUMBER(10)")</c> to int by itself. Taken for the
    /// project's choice, the line went to a column with decimals and cut them off.
    /// </summary>
    [Fact]
    public void A_cast_ef_makes_for_a_column_without_decimals_does_not_go_to_one_with_them()
    {
        var model = Model(Prop("Betrag", "decimal", "BETRAG", provider: "int"));

        var suggestion = PropertyCode.Suggest(model, Col("BETRAG", "NUMBER", precision: 12, scale: 2, nullable: false));

        Assert.Equal("public decimal Betrag { get; set; }", suggestion.Declaration);
        Assert.Equal("builder.Property(x => x.Betrag).HasPrecision(12, 2);", suggestion.Configuration);
    }

    /// <summary>The driver reads these two only as their own type (its code; second pass of the review, B).</summary>
    [Theory]
    [InlineData("decimal", "double", "BINARY_DOUBLE", ".HasConversion<double>()")]
    [InlineData("double", "float", "BINARY_FLOAT", ".HasConversion<float>()")]
    [InlineData("decimal", "double", "NUMBER", "")]
    public void A_binary_number_keeps_the_conversion_to_its_own_type(string type, string stored, string dataType, string conversion) =>
        Assert.Equal($"builder.Property(x => x.Wert){conversion};",
            PropertyCode.Suggest(Model(Prop("Wert", type, "WERT", provider: stored)), Col("WERT", dataType, nullable: false)).Configuration);

    /// <summary>
    /// Code review of R22, finding 3: only enums and bools kept <c>HasConversion&lt;string&gt;()</c> – a Guid stored as text was
    /// mapped to RAW(16), as the same column elsewhere and as the key a foreign key references. EF stores a char as text anyway.
    /// </summary>
    [Theory]
    [InlineData("Guid", 36, ".HasConversion<string>()")]
    [InlineData("int", 10, ".HasConversion<string>()")]
    [InlineData("char", 1, "")]
    [InlineData("List<string>", 200, "")] // JSON by itself
    public void A_type_stored_as_text_by_ef_keeps_its_conversion(string type, int length, string conversion)
    {
        var key = Prop("DateiId", type, "DATEI_ID", provider: "string");
        var model = Model(key);

        var elsewhere = PropertyCode.Suggest(model, Col("DATEI_ID", "VARCHAR2", length, nullable: false));
        var foreignKey = PropertyCode.Suggest(model, Col("ANHANG_ID", "VARCHAR2", length, nullable: false), (model.Entities[0], key));

        Assert.Equal($"public {type} DateiId {{ get; set; }}", elsewhere.Declaration);
        Assert.Equal($"builder.Property(x => x.DateiId){conversion};", elsewhere.Configuration);
        Assert.Equal($"public {type} AnhangId {{ get; set; }}", foreignKey.Declaration);
        Assert.Equal($"builder.Property(x => x.AnhangId){conversion};", foreignKey.Configuration);
    }
}
