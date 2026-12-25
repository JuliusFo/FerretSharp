using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Entity and configuration from a table the model has no entity for (WP-23, stage 3).</summary>
public sealed class EntityCodeTests
{
    private static ColumnInfo Col(string name, string type, int? length = null, int? precision = null, int? scale = null, bool nullable = true, int position = 1) =>
        new(name, type, length, false, precision, scale, nullable, false, null, position);

    /// <summary>
    /// An order: its key, a foreign key to the mapped KUNDEN, one to a table without entity, a J/N flag. NUMBER(10) is a long
    /// (more than nine digits), except KUNDE_ID: the project maps that column to an int elsewhere.
    /// </summary>
    private static readonly TableDetails Auftrag = new(new TableSummary(Owner, "AUFTRAG", TableKind.Table),
    [
        Col("AUFTRAG_ID", "NUMBER", precision: 10, scale: 0, nullable: false),
        Col("KUNDE_ID", "NUMBER", precision: 10, scale: 0, nullable: false, position: 2),
        Col("LAGER_ID", "NUMBER", precision: 10, scale: 0, position: 3),
        Col("BETRAG", "NUMBER", precision: 12, scale: 2, position: 4),
        Col("BEZAHLT", "CHAR", 1, nullable: false, position: 5),
        Col("NOTIZ", "VARCHAR2", 200, position: 6),
    ], ["AUFTRAG_ID"], [], false);

    private static readonly ForeignKeyInfo ToKunde = new("FK_AUFTRAG_KUNDE", Auftrag.Table.Ref, ["KUNDE_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo ToLager = new("FK_AUFTRAG_LAGER", Auftrag.Table.Ref, ["LAGER_ID"], new TableRef(Owner, "LAGER"), ["LAGER_ID"], FkSource.Declared);

    /// <summary>
    /// WP-119, decision of the user: an INVISIBLE column a new row does not need gets no property, only a note – and no
    /// navigation over it; one the row needs is a property like any other.
    /// </summary>
    [Fact]
    public async Task An_invisible_column_gets_a_property_only_if_a_row_needs_it()
    {
        var mapping = await MappingAsync();
        var table = Auftrag with { Columns = [.. Auftrag.Columns.Select(c => c.Name is "KUNDE_ID" or "BEZAHLT" ? c with { IsInvisible = true, Nullable = c.Name == "KUNDE_ID" } : c)] };

        var code = EntityCode.Write(mapping, table, [ToKunde], "Auftrag");

        Assert.DoesNotContain("Kunde", code.Entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Kunde", code.Configuration, StringComparison.Ordinal);
        Assert.Contains("public bool Bezahlt", code.Entity, StringComparison.Ordinal);
        Assert.Contains("KUNDE_ID ist unsichtbar, und eine neue Zeile braucht keinen Wert dafür: keine Property.", code.Notes);
    }

    [Fact]
    public async Task An_entity_with_key_navigation_and_the_projects_converter()
    {
        var mapping = await MappingAsync();

        var code = EntityCode.Write(mapping, Auftrag, [ToKunde, ToLager], "Auftrag");

        Assert.Equal("""
            public class Auftrag
            {
                public long AuftragId { get; set; }
                public int KundeId { get; set; }
                public long? LagerId { get; set; }
                public decimal? Betrag { get; set; }
                public bool Bezahlt { get; set; }
                public string? Notiz { get; set; }

                public Kunde Kunde { get; set; } = null!;
            }
            """.ReplaceLineEndings("\n"), code.Entity);
        Assert.Equal("""
            public class AuftragConfiguration : IEntityTypeConfiguration<Auftrag>
            {
                public void Configure(EntityTypeBuilder<Auftrag> builder)
                {
                    builder.ToTable("AUFTRAG");
                    builder.HasKey(x => x.AuftragId);
                    builder.Property(x => x.Betrag).HasPrecision(12, 2);
                    builder.Property(x => x.Bezahlt).HasConversion<JaNeinConverter>();
                    builder.Property(x => x.Notiz).HasMaxLength(200);
                    builder.HasOne(x => x.Kunde).WithMany().HasForeignKey(x => x.KundeId);
                }
            }
            """.ReplaceLineEndings("\n"), code.Configuration);
        Assert.Contains("FK_AUFTRAG_LAGER verweist auf LAGER, für die es noch keine Entity gibt: keine Navigation.", code.Notes);
        Assert.Contains(code.Notes, n => n.StartsWith("Bezahlt: bool mit JaNeinConverter", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_foreign_keys_to_the_same_entity_are_named_after_their_columns_and_a_table_without_key_is_read_only()
    {
        var mapping = await MappingAsync();
        var table = Auftrag with
        {
            Columns = [.. Auftrag.Columns, Col("RECHNUNGSKUNDE_ID", "NUMBER", precision: 10, scale: 0, position: 7)],
            PrimaryKey = [],
        };
        var second = new ForeignKeyInfo("FK_AUFTRAG_RKUNDE", table.Table.Ref, ["RECHNUNGSKUNDE_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared);

        var code = EntityCode.Write(mapping, table, [ToKunde, second], "Auftrag");

        Assert.Contains("public Kunde Kunde { get; set; } = null!;", code.Entity, StringComparison.Ordinal); // KundeId → Kunde
        Assert.Contains("public Kunde? Rechnungskunde { get; set; }", code.Entity, StringComparison.Ordinal);
        Assert.Contains("builder.HasNoKey();", code.Configuration, StringComparison.Ordinal);
        Assert.Contains("Die Tabelle hat keinen Primärschlüssel: EF Core kann sie nur lesen (HasNoKey).", code.Notes);
    }

    [Fact]
    public async Task A_composite_key_and_a_view()
    {
        var mapping = await MappingAsync();
        var view = new TableDetails(new TableSummary(Owner, "V_UMSATZ", TableKind.View),
            [Col("JAHR", "NUMBER", precision: 4, scale: 0, nullable: false), Col("MONAT", "NUMBER", precision: 2, scale: 0, nullable: false, position: 2)],
            ["JAHR", "MONAT"], [], false);

        var code = EntityCode.Write(mapping, view, [], "Umsatz");

        Assert.Contains("builder.ToView(\"V_UMSATZ\");", code.Configuration, StringComparison.Ordinal);
        Assert.Contains("builder.HasKey(x => new { x.Jahr, x.Monat });", code.Configuration, StringComparison.Ordinal);
    }

    /// <summary>R4a: a property made unique whose type has its name ("DateTime DateTime") got the type renamed instead.</summary>
    [Fact]
    public async Task A_property_made_unique_keeps_its_type()
    {
        var table = new TableDetails(new TableSummary(Owner, "TERMIN", TableKind.Table),
            [Col("TERMIN_ID", "NUMBER", precision: 9, scale: 0, nullable: false), Col("DATE_TIME", "DATE", nullable: false, position: 2)],
            ["TERMIN_ID"], [], false);

        var code = EntityCode.Write(await MappingAsync(), table, [], "DateTime");

        Assert.Contains("public DateTime DateTime2 { get; set; }", code.Entity, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ADRESSEN", "Adresse")] // the project has KUNDEN → Kunde
    [InlineData("AUFTRAG", "Auftrag")]
    [InlineData("AUFTRAG_POSITION", "AuftragPosition")]
    [InlineData("ZEN", "Zen")] // too short to lose the ending
    public async Task Entity_names_follow_the_projects_plural_pattern(string table, string name) =>
        Assert.Equal(name, EntityCode.SuggestName((await MappingAsync()).Model, table));

    /// <summary>
    /// Deep review 3.84.0 code-write, GD9: a foreign key column under another name than elsewhere got the type of its precision
    /// (<c>long</c> for NUMBER(10)) while the key is an <c>int</c> – EF Core refuses that relationship when it builds the model
    /// (measured), and with it the whole context.
    /// </summary>
    [Fact]
    public async Task A_foreign_key_property_takes_the_type_of_the_key_it_references()
    {
        var mapping = await MappingAsync();
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Col("RECHNUNGSKUNDE_ID", "NUMBER", precision: 10, scale: 0, position: 7)] };
        var second = ToKunde with { Name = "FK_AUFTRAG_RKUNDE", FromColumns = ["RECHNUNGSKUNDE_ID"] };

        var code = EntityCode.Write(mapping, table, [ToKunde, second], "Auftrag");

        Assert.Contains("public int? RechnungskundeId { get; set; }", code.Entity, StringComparison.Ordinal);
        Assert.Contains("HasForeignKey(x => x.RechnungskundeId);", code.Configuration, StringComparison.Ordinal);
    }

    /// <summary>GD9: a key type the column cannot hold leaves no relationship EF accepts – no navigation, and a note why.</summary>
    [Fact]
    public async Task Without_a_common_type_with_the_key_there_is_no_navigation()
    {
        var mapping = await MappingAsync(kunde: e => e with { Properties = [.. e.Properties.Select(p => p.Name == "KundeId" ? p with { ClrType = "Guid" } : p)] });

        var code = EntityCode.Write(mapping, Auftrag, [ToKunde], "Auftrag");

        Assert.DoesNotContain("HasOne", code.Configuration, StringComparison.Ordinal);
        Assert.DoesNotContain("public Kunde", code.Entity, StringComparison.Ordinal);
        Assert.Contains("FK_AUFTRAG_KUNDE: KundeId (int) passt nicht zum Schlüssel Kunde.KundeId (Guid) – keine Navigation, EF Core braucht denselben Typ.", code.Notes);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD20: a foreign key to a unique key whose column has no property lost its
    /// <c>HasPrincipalKey</c> – EF joined to the primary key, another row.
    /// </summary>
    [Fact]
    public async Task A_foreign_key_to_a_column_without_property_gets_no_navigation()
    {
        var mapping = await MappingAsync();
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Col("KUNDE_CODE", "VARCHAR2", 10, position: 7)] };
        var byCode = new ForeignKeyInfo("FK_AUFTRAG_CODE", table.Table.Ref, ["KUNDE_CODE"], Kunden.Table.Ref, ["LEGACY_CODE"], FkSource.Declared);

        var code = EntityCode.Write(mapping, table, [byCode], "Auftrag");

        Assert.DoesNotContain("HasOne", code.Configuration, StringComparison.Ordinal);
        Assert.Contains("FK_AUFTRAG_CODE verweist auf KUNDEN.LEGACY_CODE, die keine Property hat: keine Navigation.", code.Notes);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD10: a table of another schema was mapped without it – EF read the connection's schema
    /// (ORA-00942, or another table of that name). A synonym of the own schema is found without one, under its own name.
    /// </summary>
    [Fact]
    public async Task A_table_of_another_schema_is_mapped_with_it()
    {
        var mapping = await MappingAsync();
        TableDetails Lager(TableKind kind, SynonymInfo? synonym = null) => new(new TableSummary("ERP", "LAGER", kind, synonym),
            [Col("LAGER_ID", "NUMBER", precision: 9, scale: 0, nullable: false)], ["LAGER_ID"], [], false);

        Assert.Contains("builder.ToTable(\"LAGER\", \"ERP\");", EntityCode.Write(mapping, Lager(TableKind.Table), [], "Lager").Configuration, StringComparison.Ordinal);
        Assert.Contains("builder.ToView(\"LAGER\", \"ERP\");", EntityCode.Write(mapping, Lager(TableKind.View), [], "Lager").Configuration, StringComparison.Ordinal);
        Assert.Contains("builder.ToTable(\"LAGERORT\");",
            EntityCode.Write(mapping, Lager(TableKind.Table, new SynonymInfo(Owner, "LAGERORT")), [], "Lager").Configuration, StringComparison.Ordinal);
    }

    /// <summary>GD10: also where the project names its tables by convention – the convention knows no schema.</summary>
    [Fact]
    public async Task A_table_of_another_schema_is_named_under_a_convention_too()
    {
        var mapping = await MappingAsync(extra:
            [.. Enumerable.Range(1, 60).Select(i => new EntityExport($"Shop.E{i}", $"Shop.E{i}", false, null, $"E{i}", null, null, null, [], [], []))]);
        var lager = new TableDetails(new TableSummary("ERP", "LAGER", TableKind.Table), [Col("LAGER_ID", "NUMBER", precision: 9, scale: 0, nullable: false)], ["LAGER_ID"], [], false);
        var own = lager with { Table = lager.Table with { Owner = Owner } };

        Assert.DoesNotContain("ToTable", EntityCode.Write(mapping, own, [], "Lager").Configuration, StringComparison.Ordinal);
        Assert.Contains("builder.ToTable(\"LAGER\", \"ERP\");", EntityCode.Write(mapping, lager, [], "Lager").Configuration, StringComparison.Ordinal);
    }

    /// <summary>GD9: a property copied on its own fits the key too, and a navigation whose property has another type is only a reason.</summary>
    [Fact]
    public async Task A_copied_property_takes_the_type_of_its_key_and_a_navigation_that_cannot_be_says_why()
    {
        var column = Col("KUNDEN_REF", "NUMBER", precision: 10, scale: 0);
        var reference = new ForeignKeyInfo("FK_KUNDEN_REF", Kunden.Table.Ref, ["KUNDEN_REF"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared);
        var mapping = await MappingAsync(kunden: [.. Kunden.Columns, column]);
        var mapped = await MappingAsync(kunden: [.. Kunden.Columns, column], kunde: e => e with
        {
            Properties = [.. e.Properties, new PropertyExport("KundenRef", "long", true, false, "KUNDEN_REF", null, null, null, false, null)],
        });

        Assert.Contains("public int? KundenRef { get; set; }", EntityCode.Property(mapping, mapping.EntityOf(Kunden.Table.Ref)!, column, [reference]), StringComparison.Ordinal);
        Assert.Contains("HasForeignKey(x => x.KundenRef);", EntityCode.Navigation(mapping, reference, [reference])!, StringComparison.Ordinal);
        Assert.Equal("// Kunde\n// FK_KUNDEN_REF: KundenRef (long) passt nicht zum Schlüssel Kunde.KundeId (int) – keine Navigation, EF Core braucht denselben Typ.",
            EntityCode.Navigation(mapped, reference, [reference]));
    }

    /// <summary>
    /// A foreign key over two columns to a unique key: each column takes the type of its own key column, and
    /// <c>HasPrincipalKey</c> names them – without it EF joins to the primary key, another row.
    /// </summary>
    [Fact]
    public async Task A_foreign_key_to_a_unique_key_of_two_columns_names_it_and_takes_the_type_of_each()
    {
        var mapping = await MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name == "MandantId" ? p with { ClrType = "long", IsShadow = false } : p)],
        });
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Col("MANDANT_NR", "NUMBER", precision: 5, scale: 0, nullable: false, position: 7)] };
        var unique = ToKunde with { FromColumns = ["KUNDE_ID", "MANDANT_NR"], ToColumns = ["KUNDE_ID", "MANDANT_ID"] };

        var code = EntityCode.Write(mapping, table, [unique], "Auftrag");

        Assert.Contains("public long MandantNr { get; set; }", code.Entity, StringComparison.Ordinal);
        Assert.Contains("HasForeignKey(x => new { x.KundeId, x.MandantNr }).HasPrincipalKey(x => new { x.KundeId, x.MandantId });", code.Configuration, StringComparison.Ordinal);
    }

    /// <summary>A key of a type of its own (<c>KundenNr</c>): the foreign key's property needs its converter as well as its type.</summary>
    [Fact]
    public async Task A_foreign_key_property_takes_the_converter_of_the_key()
    {
        var mapping = await MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name == "KundeId" ? p with { ClrType = "KundenNr", Converter = "KundenNrConverter", ProviderClrType = "int" } : p)],
        });
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Col("BESTELLER", "NUMBER", precision: 9, scale: 0, position: 7)] };

        var code = EntityCode.Write(mapping, table, [ToKunde with { FromColumns = ["BESTELLER"] }], "Auftrag");

        Assert.Contains("public KundenNr? Besteller { get; set; }", code.Entity, StringComparison.Ordinal);
        Assert.Contains("builder.Property(x => x.Besteller).HasConversion<KundenNrConverter>();", code.Configuration, StringComparison.Ordinal);
    }
}
