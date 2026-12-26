using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Designer changes of a mapped table in the entity and its configuration (WP-41, first stage).</summary>
public sealed class EntityCodeChangesTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-clone");

    internal static readonly string Entity = """
        namespace Shop;

        public class Kunde
        {
            public int KundeId { get; set; }

            /// <summary>The name.</summary>
            [MaxLength(100)]
            public string Name { get; set; } = "";
            public DateTime ErstelltAm { get; set; }
            public decimal? Umsatz { get; set; }
            public bool Gesperrt { get; set; }
            [Required, MaxLength(20)]
            public KundeStatus? Status { get; set; }
            public string? Notiz { get; set; }

            public ICollection<Auftrag> Auftraege { get; set; } = [];
        }
        """.ReplaceLineEndings("\n");

    internal static readonly string Configurations = """
        using Microsoft.EntityFrameworkCore;

        namespace Shop.Data;

        public sealed class AuftragConfiguration : IEntityTypeConfiguration<Auftrag>
        {
            public void Configure(EntityTypeBuilder<Auftrag> builder)
            {
                builder.Property(a => a.Notiz).HasMaxLength(10);
            }
        }

        public sealed class KundeConfiguration : IEntityTypeConfiguration<Kunde>
        {
            public void Configure(EntityTypeBuilder<Kunde> b)
            {
                b.ToTable("KUNDEN");
                b.Property(k => k.Name).HasMaxLength(100).IsRequired();
                b.Property(k => k.Umsatz).HasPrecision(12, 2);
                b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();
                b.HasIndex(k => new { k.Name, k.Notiz });
            }
        }
        """.ReplaceLineEndings("\n");

    private static CodeScan Scan(string? entity = null, string? configurations = null) =>
        CodeScan.Of(Root, [(Path.Combine("Entities", "Kunde.cs"), entity ?? Entity), (Path.Combine("Data", "Configurations.cs"), configurations ?? Configurations)]);

    private static string TextOf(CodeChangePlan plan, string file) => plan.Files.Single(f => f.Relative.EndsWith(file, StringComparison.Ordinal)).NewText;

    private static ColumnInfo Column(string name) => Kunden.Columns.Single(c => c.Name == name);

    [Fact]
    public async Task A_new_column_goes_behind_the_last_property_and_its_line_behind_the_last_property_line_written_as_the_project_writes()
    {
        var mapping = await MappingAsync();
        var rabatt = new ColumnInfo("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 13);
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, rabatt)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Entity.Replace("    public string? Notiz { get; set; }\n", "    public string? Notiz { get; set; }\n    public decimal? Rabatt { get; set; }\n", StringComparison.Ordinal),
            TextOf(plan, "Kunde.cs"));
        Assert.Equal(Configurations.Replace(
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n",
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);\n", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
    }

    /// <summary>
    /// WP-119: a new INVISIBLE column an insert does not need gets no property, only a note – as in the report and "entity from
    /// table"; one it needs is a property like any other.
    /// </summary>
    [Fact]
    public async Task A_new_invisible_column_gets_a_property_only_if_an_insert_needs_it()
    {
        var mapping = await MappingAsync();
        ColumnInfo New(string name, bool nullable) => new(name, "NUMBER", null, false, 5, 0, nullable, false, null, 13, IsInvisible: true);
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, New("INTERN", true)), new ColumnDraft(null, New("PFLICHT", false))] };
        var changes = ColumnChanges.Of(Kunden, draft);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, changes, Scan());

        Assert.Equal([false, true], changes.Select(c => c.ConcernsProject));
        Assert.DoesNotContain("Intern", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        Assert.Contains("public int Pflicht { get; set; }", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        Assert.Contains("INTERN ist unsichtbar, und eine neue Zeile braucht keinen Wert dafür: keine Property.", plan.Notes);
    }

    [Fact]
    public async Task Changed_facets_adjust_what_the_project_configures_and_nothing_else()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
            {
                "NAME" => c with { Column = c.Column with { Length = 150, Nullable = true } },
                "UMSATZ" => c with { Column = c.Column with { Precision = 14, Scale = 3 } },
                "ERSTELLT_AM" => c with { Column = c.Column with { Nullable = true } }, // nothing configured but the type
                "STATUS" => c with { Column = c.Column with { Length = 30 } }, // nullable already: [Required] stays (review WP-41)
                _ => c,
            })],
        };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Entity
                .Replace("[MaxLength(100)]", "[MaxLength(150)]", StringComparison.Ordinal)
                .Replace("public string Name", "public string? Name", StringComparison.Ordinal)
                .Replace("public DateTime ErstelltAm", "public DateTime? ErstelltAm", StringComparison.Ordinal)
                .Replace("[Required, MaxLength(20)]", "[Required, MaxLength(30)]", StringComparison.Ordinal),
            TextOf(plan, "Kunde.cs"));
        Assert.Equal(Configurations
                .Replace("b.Property(k => k.Name).HasMaxLength(100).IsRequired();", "b.Property(k => k.Name).HasMaxLength(150);", StringComparison.Ordinal)
                .Replace("HasPrecision(12, 2)", "HasPrecision(14, 3)", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
        Assert.Empty(plan.Notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // after the DDL the model is laid over the new schema: NAME is no longer mapped (E2E of WP-41)
    public async Task A_dropped_column_takes_its_property_with_comment_and_attribute_and_its_lines_and_names_what_still_uses_it(bool remapped)
    {
        var mapping = await MappingAsync(dropped: remapped ? "NAME" : null);
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original is "NAME" or "MANDANT_ID" ? c with { Dropped = true } : c)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Entity.Replace("""
                /// <summary>The name.</summary>
                [MaxLength(100)]
                public string Name { get; set; } = "";

            """.ReplaceLineEndings("\n"), "", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Equal(Configurations.Replace("        b.Property(k => k.Name).HasMaxLength(100).IsRequired();\n", "", StringComparison.Ordinal), TextOf(plan, "Configurations.cs"));
        // MANDANT_ID is a shadow property: nothing declared, nothing configured – no note.
        Assert.Equal([$"Name steht noch in {Path.Combine("Data", "Configurations.cs")}, Zeile 21: b.HasIndex(k => new {{ k.Name, k.Notiz }});"], plan.Notes);
    }

    [Fact]
    public async Task A_project_without_nullable_reference_types_gets_no_question_mark_on_strings_and_keeps_tabs_and_crlf()
    {
        var mapping = await MappingAsync();
        var entity = "namespace Shop\r\n{\r\n\tpublic class Kunde\r\n\t{\r\n\t\tpublic int KundeId { get; set; }\r\n\t\tpublic string Notiz { get; set; }\r\n\t}\r\n}\r\n";
        var configurations = "namespace Shop\r\n{\r\n\tpublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>\r\n\t{\r\n\t\tpublic void Configure(EntityTypeBuilder<Kunde> builder)\r\n\t\t{\r\n\t\t}\r\n\t}\r\n}\r\n";
        var bemerkung = new ColumnInfo("BEMERKUNG", "VARCHAR2", 40, true, null, null, true, false, null, 13);
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, bemerkung)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity, configurations));

        Assert.Equal(entity.Replace("\t\tpublic string Notiz { get; set; }\r\n", "\t\tpublic string Notiz { get; set; }\r\n\t\tpublic string Bemerkung { get; set; }\r\n", StringComparison.Ordinal),
            TextOf(plan, "Kunde.cs"));
        Assert.Equal(configurations.Replace("\t\t{\r\n\t\t}", "\t\t{\r\n\t\t\tbuilder.Property(x => x.Bemerkung).HasMaxLength(40);\r\n\t\t}", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
    }

    /// <summary>
    /// Review 3.83.0, C5: this writes into the user's working copy. The <c>?</c> of a string follows the column only where the project
    /// annotates reference types, and not at all when something else of the column changed.
    /// </summary>
    [Theory]
    [InlineData(true, "string Name { get; set; } = \"\";", true, 50, "string? Name { get; set; } = \"\";")]
    [InlineData(false, "string Name { get; set; }", true, 50, "string Name { get; set; }")]
    [InlineData(true, "string? Name { get; set; }", false, 50, "string? Name { get; set; }")] // only longer: declared so on purpose
    public async Task The_question_mark_of_a_string_follows_a_column_that_becomes_nullable(bool annotated, string declared, bool nullable, int length, string expected)
    {
        var mapping = await MappingAsync();
        var entity = $"{(annotated ? "#nullable enable\n" : "")}namespace Shop;\n\npublic class Kunde\n{{\n    public int KundeId {{ get; set; }}\n    public {declared}\n    public string{(annotated ? "?" : "")} Notiz {{ get; set; }}\n}}\n";
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NAME" ? c with { Column = c.Column with { Nullable = nullable, Length = length } } : c)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity));

        var text = plan.Files.SingleOrDefault(f => f.Relative.EndsWith("Kunde.cs", StringComparison.Ordinal))?.NewText ?? entity;
        Assert.Equal(entity.Replace(declared, expected, StringComparison.Ordinal), text);
    }

    /// <summary>C5: a string that is never NULL any more is initialized, as the class does it with its others.</summary>
    [Fact]
    public async Task A_string_that_becomes_not_null_loses_its_question_mark_and_gets_an_initializer()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NOTIZ" ? c with { Column = c.Column with { Nullable = false } } : c)] };
        var configurations = Configurations.Replace("        b.HasIndex", "        b.Property(k => k.Notiz).IsRequired(false).IsUnicode();\n        b.HasIndex", StringComparison.Ordinal);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(configurations: configurations));

        Assert.Equal(Entity.Replace("public string? Notiz { get; set; }", "public string Notiz { get; set; } = \"\";", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Equal(configurations.Replace(".IsRequired(false)", "", StringComparison.Ordinal), TextOf(plan, "Configurations.cs")); // it would keep the column optional
    }

    /// <summary>C5: a class without a property to go behind.</summary>
    [Fact]
    public async Task A_new_column_goes_into_an_empty_class()
    {
        var mapping = await MappingAsync();
        const string entity = "namespace Shop;\n\npublic class Kunde\n{\n}\n";
        var rabatt = new ColumnInfo("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 13);
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, rabatt)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity));

        Assert.Equal("namespace Shop;\n\npublic class Kunde\n{\n    public decimal? Rabatt { get; set; }\n}\n", TextOf(plan, "Kunde.cs"));
    }

    [Fact]
    public async Task OnModelCreating_configures_through_a_lambda_or_a_chain_on_the_entity()
    {
        var mapping = await MappingAsync();
        var context = """
            namespace Shop;

            public class Ctx : DbContext
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.Entity<Kunde>(e =>
                    {
                        e.Property(x => x.Name).HasColumnType("VARCHAR2(100 CHAR)");
                    });
                    modelBuilder.Entity<Kunde>().Property(x => x.Umsatz).HasColumnType("number(12, 2)");
                }
            }
            """.ReplaceLineEndings("\n");
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
            {
                "NAME" => c with { Column = c.Column with { Length = 80, CharSemantics = false } },
                "UMSATZ" => c with { Column = c.Column with { Precision = 15 } },
                _ => c,
            })],
        };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(configurations: context));

        Assert.Equal(context
                .Replace("\"VARCHAR2(100 CHAR)\"", "\"VARCHAR2(80 BYTE)\"", StringComparison.Ordinal)
                .Replace("\"number(12, 2)\"", "\"number(15, 2)\"", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
    }

    /// <summary>WP-104: a rename writes the column name, a type EF reads the same way changes nothing, a shadow property is named.</summary>
    [Fact]
    public async Task A_designer_rename_writes_the_column_name_a_shadow_property_is_only_named()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
            {
                "NOTIZ" => c with { Column = c.Column with { Name = "BEMERKUNG" } },
                "ERSTELLT_AM" => c with { Column = c.Column with { DataType = "TIMESTAMP(6)" } },
                "MANDANT_ID" => c with { Column = c.Column with { Precision = 12 } }, // an int no longer holds it
                _ => c,
            })],
        };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());

        Assert.Equal(Configurations.Replace(
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n",
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n        b.Property(k => k.Notiz).HasColumnName(\"BEMERKUNG\");\n", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
        Assert.DoesNotContain(plan.Files, f => f.Relative.EndsWith("Kunde.cs", StringComparison.Ordinal)); // DATE → TIMESTAMP: still a DateTime
        Assert.Equal(
        [
            "MandantId: int fasst eventuell nicht jeden Wert von NUMBER(12) – EF liest die Spalte als long.",
            "NOTIZ → BEMERKUNG: Notiz behält seinen Namen; samt Verwendungen umbenennen geht in Visual Studio (Ctrl+R, R).",
        ], plan.Notes);
    }

    /// <summary>
    /// Review WP-104, M1: another type EF reads as the same C# type (VARCHAR2 → NVARCHAR2) adjusted nothing and said nothing; a
    /// store type naming the old type is the user's.
    /// </summary>
    [Fact]
    public async Task Another_type_with_the_same_CSharp_type_adjusts_the_length_a_store_type_of_the_old_type_is_named()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NAME" ? c with { Column = c.Column with { DataType = "NVARCHAR2", Length = 150 } } : c)] };
        var storeType = Configurations.Replace("HasMaxLength(100).IsRequired()", "HasColumnType(\"VARCHAR2(100)\").IsRequired()", StringComparison.Ordinal);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());
        var named = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(configurations: storeType));

        Assert.Equal(Entity.Replace("[MaxLength(100)]", "[MaxLength(150)]", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Equal(Configurations.Replace("HasMaxLength(100)", "HasMaxLength(150)", StringComparison.Ordinal), TextOf(plan, "Configurations.cs"));
        Assert.DoesNotContain(named.Files, f => f.Relative.EndsWith("Configurations.cs", StringComparison.Ordinal));
        Assert.Contains(named.Notes, n => n.StartsWith("Name: Der Speichertyp in ", StringComparison.Ordinal) && n.EndsWith("NVARCHAR2(150) setzen.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Review WP-104, M2 and K2: an int that no longer holds the column becomes a long – its HasPrecision was removed and its
    /// number replaced, overlapping, and nothing was written; a store type of the same base type gets its new number, with
    /// no "by hand" note. Second pass, K-a: an int that becomes a decimal kept its old HasPrecision, unnamed. A NULL change on
    /// top is written with the new type, not as a second "?" (review 3.76.0 structure, A13).
    /// </summary>
    [Theory]
    [InlineData(".HasPrecision(9)", 12, "long", "")]
    [InlineData(".HasColumnType(\"NUMBER(9)\")", 12, "long", ".HasColumnType(\"NUMBER(12)\")")]
    [InlineData(".HasPrecision(9)", 20, "decimal", ".HasPrecision(20)")]
    [InlineData(".HasPrecision(9)", 12, "long?", "", true)]
    public async Task An_int_that_no_longer_holds_the_column_keeps_only_what_its_new_type_takes_with_the_new_number(
        string configured, int precision, string type, string expected, bool nullable = false)
    {
        var kunden = Kunden with { Columns = [.. Kunden.Columns.Select(c => c.Name == "KUNDE_ID" ? c with { Precision = 9 } : c)] }; // an int
        var mapping = await MappingAsync(kunden: kunden.Columns);
        var configurations = Configurations.Replace("        b.ToTable(\"KUNDEN\");\n", $"        b.ToTable(\"KUNDEN\");\n        b.Property(k => k.KundeId){configured};\n", StringComparison.Ordinal);
        var draft = TableDraft.Of(kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "KUNDE_ID" ? c with { Column = c.Column with { Precision = precision, Nullable = nullable } } : c)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(kunden, draft), Scan(configurations: configurations));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Entity.Replace("public int KundeId", $"public {type} KundeId", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Equal(configurations.Replace($"k.KundeId){configured};", $"k.KundeId){expected};", StringComparison.Ordinal), TextOf(plan, "Configurations.cs"));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("von Hand", StringComparison.Ordinal));
    }

    /// <summary>
    /// Review WP-104, second pass: M-a – a store type in the project's own spelling ("decimal(12,2)" for a NUMBER) got a "by
    /// hand" note on a mere precision change and lost its new number; M-b – one without numbers ("DATE") stayed silent when
    /// the column became a TIMESTAMP.
    /// </summary>
    [Theory]
    [InlineData("Umsatz", "HasColumnType(\"decimal(12,2)\")", "HasColumnType(\"decimal(15,2)\")", false)]
    [InlineData("Umsatz", "HasColumnType(\"NUMBER(12)\")", "HasColumnType(\"NUMBER(15,2)\")", false)] // the column's scale, not written yet
    [InlineData("ErstelltAm", "HasColumnType(\"DATE\")", null, true)]
    [InlineData("Name", "HasColumnType(\"NCHAR VARYING(100)\")", "HasColumnType(\"NCHAR VARYING(150)\")", false)] // a synonym of NVARCHAR2 (fourth pass, K-f)
    public async Task A_store_type_keeps_its_spelling_and_is_named_only_when_the_column_type_changes(string property, string configured, string? expected, bool named)
    {
        var mapping = await MappingAsync();
        var configurations = Configurations.Replace("        b.ToTable(\"KUNDEN\");\n", $"        b.ToTable(\"KUNDEN\");\n        b.Property(k => k.{property}).{configured};\n", StringComparison.Ordinal)
            .Replace("        b.Property(k => k.Umsatz).HasPrecision(12, 2);\n", "", StringComparison.Ordinal);
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
            {
                "UMSATZ" => c with { Column = c.Column with { Precision = 15 } },
                "ERSTELLT_AM" => c with { Column = c.Column with { DataType = "TIMESTAMP(6)" } },
                "NAME" when property == "Name" => c with { Column = c.Column with { DataType = "NVARCHAR2", Length = 150 } },
                _ => c,
            })],
        };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(configurations: configurations));

        var written = plan.Files.Any(f => f.Relative.EndsWith("Configurations.cs", StringComparison.Ordinal)) ? TextOf(plan, "Configurations.cs") : configurations;
        Assert.Contains($"k.{property}).{expected ?? configured};", written, StringComparison.Ordinal);
        Assert.Equal(named, plan.Notes.Any(n => n.StartsWith($"{property}: Der Speichertyp in ", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith($"{property}: Das Projekt konfiguriert keine ", StringComparison.Ordinal)); // the store type configures it
    }

    /// <summary>A new length nothing in the code configures is named, not added (WP-41: adjust what is there, add nothing).</summary>
    [Fact]
    public async Task A_length_nothing_configures_is_named()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NAME" ? c with { Column = c.Column with { Length = 150 } } : c)] };
        var entity = Entity.Replace("[MaxLength(100)]", "", StringComparison.Ordinal);
        var configurations = Configurations.Replace(".HasMaxLength(100)", "", StringComparison.Ordinal);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity, configurations));

        Assert.Empty(plan.Files);
        Assert.Contains(plan.Notes, n => n.StartsWith("Name: Das Projekt konfiguriert keine Länge", StringComparison.Ordinal));
    }

    /// <summary>Review WP-41, K11: a precision without scale got no scale, and a member sharing its line went with a dropped one.</summary>
    [Fact]
    public async Task A_precision_without_scale_gets_it_and_a_member_on_the_same_line_stays()
    {
        var mapping = await MappingAsync();
        var entity = Entity.Replace("    public int KundeId { get; set; }\n", "    public int KundeId { get; set; } public bool? Geprueft { get; set; }\n", StringComparison.Ordinal)
            .Replace("    public DateTime ErstelltAm { get; set; }\n", "    public DateTime ErstelltAm { get; set; } public string? Notiz2 { get; set; }\n", StringComparison.Ordinal);
        var configurations = Configurations.Replace("HasPrecision(12, 2)", "HasPrecision(12)", StringComparison.Ordinal);
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
            {
                "UMSATZ" => c with { Column = c.Column with { Scale = 3 } },
                "GEPRUEFT" => c with { Dropped = true },
                _ => c,
            })],
        };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity, configurations));

        Assert.Equal(configurations.Replace("HasPrecision(12)", "HasPrecision(12, 3)", StringComparison.Ordinal), TextOf(plan, "Configurations.cs"));
        Assert.Equal(entity.Replace(" public bool? Geprueft { get; set; }", "", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
    }

    /// <summary>Review WP-41, M3: the guard against writing twice asked for the plain name, which a navigation had taken.</summary>
    [Fact]
    public async Task A_new_column_whose_name_is_taken_gets_the_unique_name_and_is_added()
    {
        var mapping = await MappingAsync();
        var column = new ColumnInfo("NAME_", "VARCHAR2", 10, true, null, null, true, false, null, 13); // PascalCase: Name, taken
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, column)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan());

        Assert.Contains("    public string? Name2 { get; set; }\n", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        Assert.Contains("        b.Property(k => k.Name2).HasColumnName(\"NAME_\").HasMaxLength(10);\n", TextOf(plan, "Configurations.cs"), StringComparison.Ordinal);
    }

    /// <summary>Review WP-41, M5: the same class in two projects of the clone was changed in both.</summary>
    [Fact]
    public async Task A_class_declared_twice_without_partial_is_a_problem_and_nothing_is_written()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NAME" ? c with { Dropped = true } : c)] };
        var scan = CodeScan.Of(Root, [(Path.Combine("Entities", "Kunde.cs"), Entity), (Path.Combine("Old", "Kunde.cs"), "namespace Shop;\npublic class Kunde { public string Name { get; set; } = \"\"; }\n")]);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), scan);

        Assert.False(plan.CanWrite);
        Assert.Equal([$"Shop.Kunde ist im Arbeits-Klon mehrfach deklariert, nicht als partial class ({Path.Combine("Entities", "Kunde.cs")}, {Path.Combine("Old", "Kunde.cs")}) – unklar, welche das Modell meint. Nichts wird geschrieben."], plan.Problems);
    }

    [Fact]
    public async Task Without_the_class_in_the_work_clone_nothing_can_be_written()
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(c => c.Original == "NAME" ? c with { Dropped = true } : c)] };

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(entity: Entity.Replace("namespace Shop;", "namespace Other;", StringComparison.Ordinal)));

        Assert.False(plan.CanWrite);
        Assert.Equal(["Die Klasse Shop.Kunde ist nicht im Arbeits-Klon."], plan.Problems);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD13: a new property in an existing class may have an enum the class did not use yet. It gets the
    /// <c>using</c> if the clone says where the enum is; found nowhere or twice, or with the usings behind an <c>#if</c>, it is only
    /// named. An enum the class has already needs neither.
    /// </summary>
    [Theory]
    [InlineData("FARBE", "Shop.Enums", null, "using Shop.Enums;\n\n")]
    [InlineData("FARBE", "Shop.Enums", "using System;\n", "using System;\nusing Shop.Enums;\n")]
    [InlineData("FARBE", "Shop.Enums", "using Shop.Enums;\n", "using Shop.Enums;\n")]
    [InlineData("FARBE", "Shop.Enums", "#if !X\nusing System;\n#endif\n", null)]
    [InlineData("FARBE", "Shop.Enums", "#define X\n", null)]
    [InlineData("FARBE", "Shop", null, "")]
    [InlineData("FARBE", null, null, null)]
    [InlineData("ART", null, null, "")]
    public async Task A_new_property_with_an_enum_new_to_the_class_gets_its_using(string column, string? enumNamespace, string? usings, string? expected)
    {
        PropertyExport Enum(string name, string type, string of) => new(name, type, false, false, of, null, null, "int", false, [new("A", "1", "1")]);
        var mapping = await MappingAsync(extra: [new EntityExport("Shop.Auto", "Shop.Auto", false, null, "AUTO", null, null, null,
            [Enum("Farbe", "Farbe", "FARBE"), Enum("Art", "Kundenart", "ART")], [], [])]);
        var draft = TableDraft.Of(Kunden) with
        {
            Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, new ColumnInfo(column, "NUMBER", null, false, 2, 0, false, false, null, 13))],
        };
        var changes = ColumnChanges.Of(Kunden, draft);
        using var clone = new FerretSharp.Testing.TestFolder();
        File.WriteAllText(clone.Combine("Kunde.cs"), usings + (column == "ART" ? Entity.Replace("KundeStatus? Status", "Kundenart? Status", StringComparison.Ordinal) : Entity));
        if (enumNamespace is not null)
        {
            File.WriteAllText(clone.Combine("Farbe.cs"), $"namespace {enumNamespace};\n\npublic enum Farbe {{ A = 1 }}\n");
        }

        var words = EntityCodeChanges.Words(mapping.Model, mapping.EntityOf(Kunden.Table.Ref)!.Entity, changes);
        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, changes, CodeScan.Read(clone.Path, words, TestContext.Current.CancellationToken));

        var text = TextOf(plan, "Kunde.cs");
        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.StartsWith((expected ?? usings) + "namespace Shop;\n", text, StringComparison.Ordinal);
        Assert.Contains(column == "FARBE" ? "public Farbe Farbe { get; set; }" : "public Kundenart Art { get; set; }", text, StringComparison.Ordinal);
        Assert.Equal(expected is null, plan.Notes.Any(n => n.StartsWith("Der Namespace von", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Code review, 9: the foreign key references the table's own key, which the same draft renames – the draft and, after the run, the
    /// schema name it anew, the model as before. The name it gave up belongs to a new column.
    /// </summary>
    [Theory]
    [InlineData("KUNDE_NR", "int")]
    [InlineData("KUNDE_ID", "long")]
    public async Task A_foreign_key_on_a_key_renamed_in_the_same_draft_has_its_type(string references, string type)
    {
        var number = new ColumnInfo("WERBER_ID", "NUMBER", null, false, 10, 0, true, false, null, 13);
        var draft = TableDraft.Of(Kunden) with
        {
            Columns = [.. TableDraft.Of(Kunden).Columns.Select(c => c.Original == "KUNDE_ID" ? c with { Column = c.Column with { Name = "KUNDE_NR" } } : c),
                new ColumnDraft(null, number), new ColumnDraft(null, number with { Name = "KUNDE_ID" })],
            AddedConstraints = [new ConstraintDraft("FK_WERBER", ConstraintType.ForeignKey, ["WERBER_ID"], References: Kunden.Table.Ref, ReferencedColumns: [references])],
        };
        var renamed = Kunden.Columns.Select(c => c.Name == "KUNDE_ID" ? c with { Name = "KUNDE_NR" } : c).ToList();

        foreach (var mapping in new[] { await MappingAsync(), await MappingAsync(kunden: renamed) }) // before and after the run
        {
            var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(), ColumnChanges.ForeignKeysOf(Kunden.Table.Ref, draft));

            Assert.Contains($"    public {type}? WerberId {{ get; set; }}\n", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD9: the property of a new foreign key column was <c>long</c> for its <c>NUMBER(10)</c> while the key
    /// is an <c>int</c> – EF Core builds no model with a navigation over the two. A key the draft has not finished says nothing.
    /// </summary>
    [Theory]
    [InlineData(true, "int")]
    [InlineData(false, "long")]
    public async Task A_new_foreign_key_column_gets_the_type_of_the_key_it_references(bool complete, string type)
    {
        var column = new ColumnInfo("WERBER_ID", "NUMBER", null, false, 10, 0, true, false, null, 13);
        var draft = TableDraft.Of(Kunden) with
        {
            Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, column)],
            AddedConstraints = [new ConstraintDraft("FK_WERBER", ConstraintType.ForeignKey, ["WERBER_ID"], References: Kunden.Table.Ref, ReferencedColumns: complete ? ["KUNDE_ID"] : [])],
        };

        var plan = EntityCodeChanges.Plan(await MappingAsync(), Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), Scan(), ColumnChanges.ForeignKeysOf(Kunden.Table.Ref, draft));

        Assert.Contains($"    public {type}? WerberId {{ get; set; }}\n", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
    }
}
