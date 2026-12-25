using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>The model brought in line with the table, whatever changed it (WP-104).</summary>
public sealed class ModelDriftTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-clone");

    /// <summary>KUNDEN as the model knows it: LEGACY_CODE (no property) left out, so only the test's own changes differ.</summary>
    private static IReadOnlyList<ColumnInfo> Columns(Func<ColumnInfo, ColumnInfo?>? change = null, params ColumnInfo[] added) =>
        [.. Kunden.Columns.Where(c => c.Name != "LEGACY_CODE").Select(c => change is null ? c : change(c)).OfType<ColumnInfo>(),
            .. added.Select((c, i) => c with { Position = 20 + i })];

    private static ColumnInfo Clob(string name) => new(name, "CLOB", null, false, null, null, true, false, null, 0);

    /// <summary>KUNDEN changed by DDL while the app ran: its columns not in <see cref="Columns"/> count as new (<see cref="ClrModelMapping.NewColumns"/>).</summary>
    private static async Task<ClrModelMapping> AfterDdlAsync(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<EntityExport>? extra = null) =>
        (await MappingAsync(kunden: columns, extra: extra)).Since(await MappingAsync(kunden: Columns(), extra: extra), schemaChanged: true);

    private static async Task<ModelDrift> DriftAsync(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<EntityExport>? extra = null) =>
        ModelDrift.Of(await AfterDdlAsync(columns, extra), Kunden.Table.Ref)!;

    private static CodeScan Scan(string? entity = null, string? configurations = null) =>
        CodeScan.Of(Root, [(Path.Combine("Entities", "Kunde.cs"), entity ?? EntityCodeChangesTests.Entity),
            (Path.Combine("Data", "Configurations.cs"), configurations ?? EntityCodeChangesTests.Configurations)]);

    private static async Task<CodeChangePlan> PlanAsync(IReadOnlyList<ColumnInfo> columns, DriftChoice? choice = null, CodeScan? scan = null)
    {
        var mapping = await AfterDdlAsync(columns);
        var drift = ModelDrift.Of(mapping, Kunden.Table.Ref)!;
        return EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, drift.Changes(choice ?? DriftChoice.Default), scan ?? Scan());
    }

    private static string TextOf(CodeChangePlan plan, string file) => plan.Files.Single(f => f.Relative.EndsWith(file, StringComparison.Ordinal)).NewText;

    [Fact]
    public async Task A_table_as_the_model_knows_it_has_no_difference()
    {
        var drift = await DriftAsync(Columns());

        Assert.Empty(drift.Rows(DriftChoice.Default));
        Assert.Equal(0, drift.Count);
    }

    [Fact]
    public async Task A_column_without_property_is_added_a_property_without_column_is_removed_only_when_checked()
    {
        // FAX is a number: no pair with the text Geprueft (bool stored as J/N) – a type that does not fit is no rename.
        var drift = await DriftAsync(Columns(c => c.Name == "GEPRUEFT" ? null : c, new ColumnInfo("FAX", "NUMBER", null, false, 10, 0, true, false, null, 0)));

        var rows = drift.Rows(DriftChoice.Default);

        Assert.Equal([("add|FAX", DriftKind.Add, true), ("remove|Geprueft", DriftKind.Remove, false)], rows.Select(r => (r.Id, r.Kind, r.Checked)));
        Assert.Empty(drift.SuggestedRenames);
        Assert.Equal([(ColumnChangeKind.Added, "FAX")], drift.Changes(DriftChoice.Default).Select(c => (c.Kind, c.Column)));
        Assert.Equal([(ColumnChangeKind.Added, "FAX"), (ColumnChangeKind.Dropped, "GEPRUEFT")],
            drift.Changes(DriftChoice.Default.Check("remove|Geprueft", true)).Select(c => (c.Kind, c.Column)));
        Assert.Empty(drift.Changes(DriftChoice.Default.Check("add|FAX", false)));
    }

    [Fact]
    public async Task A_unique_pair_of_property_without_column_and_column_without_property_is_a_rename_checked()
    {
        var drift = await DriftAsync(Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c));

        var row = Assert.Single(drift.Rows(DriftChoice.Default));

        Assert.Equal(("rename|Notiz", DriftKind.Rename, "Notiz", "BEMERKUNG", true), (row.Id, row.Kind, row.Property!.Name, row.Column!.Name, row.Checked));
        var change = Assert.Single(drift.Changes(DriftChoice.Default));
        Assert.Equal((ColumnChangeKind.Renamed, "NOTIZ", "BEMERKUNG"), (change.Kind, change.Column, change.After!.Name));
    }

    [Fact]
    public async Task A_rename_writes_the_new_column_name_in_the_configuration_and_keeps_the_property()
    {
        var plan = await PlanAsync(Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(EntityCodeChangesTests.Configurations.Replace(
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n",
            "        b.Property(k => k.Gesperrt).HasConversion<JaNeinConverter>();\n        b.Property(k => k.Notiz).HasColumnName(\"BEMERKUNG\");\n", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
        Assert.DoesNotContain(plan.Files, f => f.Relative.EndsWith("Kunde.cs", StringComparison.Ordinal));
        Assert.Equal(["NOTIZ → BEMERKUNG: Notiz behält seinen Namen; samt Verwendungen umbenennen geht in Visual Studio (Ctrl+R, R)."], plan.Notes);
    }

    [Fact]
    public async Task A_rename_replaces_a_column_name_the_project_writes_in_an_attribute_or_in_HasColumnName()
    {
        var columns = Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c);
        var entity = EntityCodeChangesTests.Entity.Replace("    public string? Notiz { get; set; }\n", "    [Column(\"NOTIZ\")]\n    public string? Notiz { get; set; }\n", StringComparison.Ordinal);
        var configurations = EntityCodeChangesTests.Configurations.Replace("b.Property(k => k.Name).HasMaxLength(100)", "b.Property(k => k.Name).HasColumnName(\"NAME\").HasMaxLength(100)", StringComparison.Ordinal);

        var attribute = await PlanAsync(columns, scan: Scan(entity: entity));
        var configured = await PlanAsync(Columns(c => c.Name == "NAME" ? c with { Name = "KUNDENNAME" } : c),
            scan: Scan(configurations: configurations));

        Assert.Equal(entity.Replace("[Column(\"NOTIZ\")]", "[Column(\"BEMERKUNG\")]", StringComparison.Ordinal), TextOf(attribute, "Kunde.cs"));
        Assert.DoesNotContain(attribute.Files, f => f.Relative.EndsWith("Configurations.cs", StringComparison.Ordinal));
        Assert.Equal(configurations.Replace("HasColumnName(\"NAME\")", "HasColumnName(\"KUNDENNAME\")", StringComparison.Ordinal), TextOf(configured, "Configurations.cs"));
    }

    [Fact]
    public async Task A_new_column_name_goes_into_an_attribute_where_the_entity_names_its_columns_so()
    {
        var entity = EntityCodeChangesTests.Entity.Replace("    public DateTime ErstelltAm { get; set; }\n", "    [Column(\"ERSTELLT_AM\")]\n    public DateTime ErstelltAm { get; set; }\n", StringComparison.Ordinal);

        var plan = await PlanAsync(Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c), scan: Scan(entity: entity));

        Assert.Equal(entity.Replace("    public string? Notiz { get; set; }\n", "    [Column(\"BEMERKUNG\")]\n    public string? Notiz { get; set; }\n", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
    }

    /// <summary>Review WP-104, M5: <c>[Column]</c> in a file without its using did not build (CS0246).</summary>
    [Fact]
    public async Task Without_a_configuration_or_column_attributes_a_rename_is_only_named()
    {
        var plan = await PlanAsync(Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c),
            scan: Scan(configurations: "namespace Shop.Data;\n"));

        Assert.Empty(plan.Files);
        Assert.Contains(plan.Notes, n => n.Contains("HasColumnName(\"BEMERKUNG\")", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rename_that_also_allows_NULL_is_still_a_pair_and_brings_the_facet_along()
    {
        // NAME → KUNDENNAME, and NULL allowed now (decision of the user: NULL may differ in a pair).
        var plan = await PlanAsync(Columns(c => c.Name == "NAME" ? c with { Name = "KUNDENNAME", Nullable = true } : c));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Contains("    public string? Name { get; set; } = \"\";\n", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        Assert.Contains("b.Property(k => k.Name).HasColumnName(\"KUNDENNAME\").HasMaxLength(100);", TextOf(plan, "Configurations.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_unique_pair_the_user_assigns_the_column()
    {
        var drift = await DriftAsync(Columns(c => c.Name == "NOTIZ" ? null : c, Clob("BEMERKUNG"), Clob("KOMMENTAR")));

        Assert.Empty(drift.SuggestedRenames);
        Assert.Equal(["add|BEMERKUNG", "add|KOMMENTAR", "remove|Notiz"], drift.Rows(DriftChoice.Default).Select(r => r.Id));

        var assigned = DriftChoice.Default.Rename("Notiz", "KOMMENTAR");
        Assert.Equal(["add|BEMERKUNG", "rename|Notiz"], drift.Rows(assigned).Select(r => r.Id));
        Assert.Equal("KOMMENTAR", drift.Rows(assigned).Single(r => r.Kind == DriftKind.Rename).Column!.Name);

        // Back to none: the property stands for itself again, removing it unchecked.
        Assert.Equal(["add|BEMERKUNG", "add|KOMMENTAR", "remove|Notiz"], drift.Rows(assigned.Rename("Notiz", null)).Select(r => r.Id));
    }

    /// <summary>
    /// Review WP-104, M6: the database behind the code, a long-standing column without property fits a new property –
    /// suggested, but checked only for a column that came while the app ran (decision of the user).
    /// </summary>
    [Fact]
    public async Task A_pair_is_checked_only_with_a_column_that_came_while_the_app_ran()
    {
        var columns = Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c);
        var loaded = await MappingAsync(kunden: columns); // BEMERKUNG was there when the model loaded
        var afterDdl = await AfterDdlAsync(columns);
        var reloaded = (await MappingAsync(kunden: columns)).Since(afterDdl, schemaChanged: false); // the model reloaded after a build

        Assert.Equal(("rename|Notiz", false), ModelDrift.Of(loaded, Kunden.Table.Ref)!.Rows(DriftChoice.Default).Select(r => (r.Id, r.Checked)).Single());
        Assert.Empty(ModelDrift.Of(loaded, Kunden.Table.Ref)!.Changes(DriftChoice.Default));
        Assert.True(ModelDrift.Of(afterDdl, Kunden.Table.Ref)!.Rows(DriftChoice.Default).Single().Checked);
        Assert.True(ModelDrift.Of(reloaded, Kunden.Table.Ref)!.Rows(DriftChoice.Default).Single().Checked);
        Assert.True(ModelDrift.Of(loaded, Kunden.Table.Ref)!.Rows(DriftChoice.Default.Rename("Notiz", "BEMERKUNG")).Single().Checked); // the user's own
    }

    /// <summary>
    /// Review WP-104, M3: Oracle reports an outer-joined view column as nullable – only a hint, no row writing <c>int?</c>; an
    /// entity also on a table gets nothing for its view (the two would undo each other).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_view_gives_no_NULL_row_and_nothing_for_an_entity_also_on_a_table(bool alsoOnTable)
    {
        var view = Kunden.Columns.Where(c => c.Name == "KUNDE_ID").Select(c => c with { Nullable = true }).ToList();
        var mapping = await MappingAsync(viewColumns: view, kunde: alsoOnTable ? k => k with { View = "V_KUNDEN" } : null);

        var drift = ModelDrift.Of(mapping, View.Table.Ref);

        if (alsoOnTable)
        {
            Assert.Null(drift);
            Assert.DoesNotContain(View.Table.Ref, ModelDrift.KeysOf(mapping).Keys);
        }
        else
        {
            Assert.Empty(drift!.Rows(DriftChoice.Default));
        }
    }

    [Fact]
    public async Task A_suggested_pair_can_be_undone()
    {
        var drift = await DriftAsync(Columns(c => c.Name == "NOTIZ" ? Clob("BEMERKUNG") with { Position = c.Position } : c));

        Assert.Equal([("add|BEMERKUNG", true), ("remove|Notiz", false)], drift.Rows(DriftChoice.Default.Rename("Notiz", null)).Select(r => (r.Id, r.Checked)));
    }

    [Fact]
    public async Task NULL_allowed_now_adjusts_what_the_project_configures()
    {
        var drift = await DriftAsync(Columns(c => c.Name == "NAME" ? c with { Nullable = true } : c));
        var plan = await PlanAsync(Columns(c => c.Name == "NAME" ? c with { Nullable = true } : c));

        Assert.Equal([("facets|Name", DriftKind.Facets, true)], drift.Rows(DriftChoice.Default).Select(r => (r.Id, r.Kind, r.Checked)));
        Assert.Equal(EntityCodeChangesTests.Entity.Replace("public string Name", "public string? Name", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Equal(EntityCodeChangesTests.Configurations.Replace("HasMaxLength(100).IsRequired();", "HasMaxLength(100);", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
    }

    [Theory]
    [InlineData(100, false, null)] // NAME counts bytes, the model 100 characters: a hint, no number in the code changes
    [InlineData(80, true, "[MaxLength(80)]")] // the column is shorter than the model: the configured length follows
    public async Task A_configured_length_follows_a_shorter_column_a_hint_gives_no_row(int length, bool charSemantics, string? attribute)
    {
        var columns = Columns(c => c.Name == "NAME" ? c with { Length = length, CharSemantics = charSemantics } : c);
        var mapping = await MappingAsync(kunden: columns, kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "Name" ? p with { MaxLength = 100 } : p)] });
        var drift = ModelDrift.Of(mapping, Kunden.Table.Ref)!;

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, drift.Changes(DriftChoice.Default), Scan());

        if (attribute is null)
        {
            Assert.Empty(drift.Rows(DriftChoice.Default));
            return;
        }

        Assert.Equal(["facets|Name"], drift.Rows(DriftChoice.Default).Select(r => r.Id));
        Assert.Equal(EntityCodeChangesTests.Entity.Replace("[MaxLength(100)]", attribute, StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Contains("HasMaxLength(80)", TextOf(plan, "Configurations.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD16: a row names one difference, the change took the whole column – the <c>?</c> of a string
    /// that only got shorter went, a shorter configured length nobody reported grew with a NULL change.
    /// </summary>
    [Theory]
    [InlineData(100, true, false, 200, true, "string? Name { get; set; }", "HasMaxLength(200)", "string? Name { get; set; }", "HasMaxLength(100)")]
    [InlineData(40, false, true, 20, false, "string Name { get; set; } = \"\";", "HasMaxLength(20).IsRequired()", "string? Name { get; set; } = \"\";", "HasMaxLength(20)")]
    [InlineData(40, false, true, 20, false, "string Name { get; set; } = \"\";", "HasColumnType(\"VARCHAR2(20)\").IsRequired()", "string? Name { get; set; } = \"\";", "HasColumnType(\"VARCHAR2(20)\")")]
    public async Task Only_what_the_row_reports_is_changed(
        int length, bool charSemantics, bool nullable, int configured, bool modelNullable, string declared, string statement, string expected, string expectedStatement)
    {
        var columns = Columns(c => c.Name == "NAME" ? c with { Length = length, CharSemantics = charSemantics, Nullable = nullable } : c);
        var mapping = await MappingAsync(kunden: columns, kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "Name" ? p with { MaxLength = configured, Nullable = modelNullable } : p)] });
        var entity = $"namespace Shop;\n\npublic class Kunde\n{{\n    public {declared}\n    public string? Notiz {{ get; set; }}\n}}\n";
        var configurations = EntityCodeChangesTests.Configurations.Replace("HasMaxLength(100).IsRequired()", statement, StringComparison.Ordinal);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ModelDrift.Of(mapping, Kunden.Table.Ref)!.Changes(DriftChoice.Default), Scan(entity, configurations));

        Assert.Equal((entity.Replace(declared, expected, StringComparison.Ordinal), configurations.Replace(statement, expectedStatement, StringComparison.Ordinal)),
            (plan.Files.SingleOrDefault(f => f.Relative.EndsWith("Kunde.cs", StringComparison.Ordinal))?.NewText ?? entity,
             plan.Files.SingleOrDefault(f => f.Relative.EndsWith("Configurations.cs", StringComparison.Ordinal))?.NewText ?? configurations));
    }

    /// <summary>GD16: an identity column is never NULL in the database, the model's int? there is no difference – a type that grows keeps it.</summary>
    [Fact]
    public async Task A_type_that_no_longer_holds_the_column_keeps_a_question_mark_nobody_reported()
    {
        var columns = Columns(c => c.Name == "KUNDE_ID" ? c with { Precision = 12, IsIdentity = true } : c);
        var mapping = await MappingAsync(kunden: columns, kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "KundeId" ? p with { Nullable = true } : p)] });
        var entity = EntityCodeChangesTests.Entity.Replace("public int KundeId", "public int? KundeId", StringComparison.Ordinal);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ModelDrift.Of(mapping, Kunden.Table.Ref)!.Changes(DriftChoice.Default), Scan(entity));

        Assert.Equal(entity.Replace("public int? KundeId", "public long? KundeId", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write (GD, for GW): a type replaced and NULL allowed in one go – the type got its <c>?</c>,
    /// [Required] and IsRequired() stayed, and the difference came back after the build. Attributes of one list that all go take it along.
    /// </summary>
    [Theory]
    [InlineData("    [Required, MaxLength(100)]\n", "")]
    [InlineData("    [Display(Name = \"x\"), Required, MaxLength(100)]\n", "    [Display(Name = \"x\")]\n")]
    [InlineData("    [Required, Display(Name = \"x\"), MaxLength(100)]\n", "    [Display(Name = \"x\")]\n")]
    public async Task A_replaced_type_that_allows_NULL_is_no_longer_required(string attributes, string left)
    {
        var columns = Columns(c => c.Name == "NAME" ? c with { DataType = "NUMBER", Length = null, CharSemantics = false, Precision = 5, Scale = 0, Nullable = true } : c);
        var entity = EntityCodeChangesTests.Entity.Replace("    [MaxLength(100)]\n", attributes, StringComparison.Ordinal);

        var plan = await PlanAsync(columns, scan: Scan(entity));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(EntityCodeChangesTests.Entity.Replace("    [MaxLength(100)]\n", left, StringComparison.Ordinal)
            .Replace("public string Name { get; set; } = \"\";", "public int? Name { get; set; }", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
        Assert.Contains("        b.Property(k => k.Name);\n", TextOf(plan, "Configurations.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_type_replaces_the_property_type_with_initializer_and_calls_of_the_old_type()
    {
        // NAME is a number now: string → long, "= """ and HasMaxLength go, [MaxLength] too; ERSTELLT_AM is text: DateTime → string.
        var columns = Columns(c => c.Name switch
        {
            "NAME" => c with { DataType = "NUMBER", Length = null, CharSemantics = false, Precision = 12, Scale = 0 },
            "ERSTELLT_AM" => c with { DataType = "VARCHAR2", Length = 20, CharSemantics = true },
            _ => c,
        });

        var rows = (await DriftAsync(columns)).Rows(DriftChoice.Default);
        var plan = await PlanAsync(columns);

        Assert.Equal([("type|Name", true), ("type|ErstelltAm", true)], rows.Select(r => (r.Id, r.Checked)));
        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(EntityCodeChangesTests.Entity
                .Replace("    [MaxLength(100)]\n", "", StringComparison.Ordinal)
                .Replace("public string Name { get; set; } = \"\";", "public long Name { get; set; }", StringComparison.Ordinal)
                .Replace("public DateTime ErstelltAm { get; set; }", "public string ErstelltAm { get; set; } = \"\";", StringComparison.Ordinal),
            TextOf(plan, "Kunde.cs"));
        Assert.Equal(EntityCodeChangesTests.Configurations.Replace("b.Property(k => k.Name).HasMaxLength(100).IsRequired();", "b.Property(k => k.Name).IsRequired();", StringComparison.Ordinal),
            TextOf(plan, "Configurations.cs"));
        Assert.Equal(
        [
            "Name: string → long. Verwendungen, die nicht mehr passen, meldet dein Build.",
            "ErstelltAm: DateTime → string. Verwendungen, die nicht mehr passen, meldet dein Build.",
        ], plan.Notes);
    }

    [Fact]
    public async Task An_integer_that_no_longer_holds_the_column_becomes_a_long()
    {
        var plan = await PlanAsync(Columns(c => c.Name == "KUNDE_ID" ? c with { Precision = 12 } : c));

        Assert.Equal(EntityCodeChangesTests.Entity.Replace("public int KundeId", "public long KundeId", StringComparison.Ordinal), TextOf(plan, "Kunde.cs"));
    }

    [Fact]
    public async Task With_a_converter_the_type_is_only_named()
    {
        var plan = await PlanAsync(Columns(c => c.Name == "GESPERRT" ? c with { DataType = "DATE", Length = null } : c));

        Assert.Empty(plan.Files);
        Assert.Equal(["GESPERRT ist jetzt DATE: den Typ von Gesperrt (bool) bitte von Hand prüfen."], plan.Notes);
    }

    /// <summary>
    /// Review WP-104, second pass, M-d: a bool without converter on a text column is a forgotten converter (the check says so)
    /// – the row that would write <c>string</c> is offered, not preselected.
    /// </summary>
    [Fact]
    public async Task A_bool_without_converter_on_a_text_column_is_offered_not_checked()
    {
        var mapping = await MappingAsync(kunden: Columns(),
            kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "Geprueft" ? p with { Converter = null, ProviderClrType = null } : p)] });

        var rows = ModelDrift.Of(mapping, Kunden.Table.Ref)!.Rows(DriftChoice.Default);

        Assert.Equal([("type|Geprueft", false)], rows.Select(r => (r.Id, r.Checked)));
    }

    /// <summary>
    /// Review WP-104, third pass: from the drift, the column before already has the new column type. M-e – a store type of
    /// the old type got the new length silently (VARCHAR2(150) for an NVARCHAR2 column); K-d – an int too small, written as
    /// long, kept NUMBER(9) with a "by hand" note where the designer writes NUMBER(12).
    /// </summary>
    [Theory]
    [InlineData(true, "HasColumnType(\"VARCHAR2(100)\")", true)]
    [InlineData(false, "HasColumnType(\"NUMBER(12)\")", false)]
    public async Task A_store_type_from_the_drift_keeps_another_base_type_and_takes_the_numbers_of_its_own(bool text, string expected, bool named)
    {
        var columns = Columns(c => c.Name switch
        {
            "NAME" when text => c with { DataType = "NVARCHAR2", Length = 150 },
            "KUNDE_ID" when !text => c with { Precision = 12 },
            _ => c,
        });
        var mapping = await MappingAsync(kunden: columns, kunde: k => k with
        {
            Properties = [.. k.Properties.Select(p => p.Name switch
            {
                "Name" when text => p with { MaxLength = 100 },
                "KundeId" when !text => p with { Precision = 9 },
                _ => p,
            })],
        });
        var configurations = text
            ? EntityCodeChangesTests.Configurations.Replace("HasMaxLength(100).IsRequired()", "HasColumnType(\"VARCHAR2(100)\").IsRequired()", StringComparison.Ordinal)
            : EntityCodeChangesTests.Configurations.Replace("        b.ToTable(\"KUNDEN\");\n", "        b.ToTable(\"KUNDEN\");\n        b.Property(k => k.KundeId).HasColumnType(\"NUMBER(9)\");\n", StringComparison.Ordinal);
        var drift = ModelDrift.Of(mapping, Kunden.Table.Ref)!;

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, drift.Changes(DriftChoice.Default), Scan(configurations: configurations));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        var written = plan.Files.Any(f => f.Relative.EndsWith("Configurations.cs", StringComparison.Ordinal)) ? TextOf(plan, "Configurations.cs") : configurations;
        Assert.Contains(expected, written, StringComparison.Ordinal);
        Assert.Equal(named, plan.Notes.Any(n => n.Contains("Der Speichertyp in ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Review WP-104, third pass, K-e: a bool without converter assigned by hand to a text column brought the type change
    /// along with the rename (bool → string) – the row M-d leaves unchecked had no say there.
    /// </summary>
    [Fact]
    public async Task A_bool_without_converter_renamed_by_hand_keeps_its_type()
    {
        var columns = Columns(c => c.Name == "GEPRUEFT" ? null : c, new ColumnInfo("GEPRUEFT_JN", "VARCHAR2", 1, true, null, null, true, false, null, 0));
        var mapping = await MappingAsync(kunden: columns,
            kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "Geprueft" ? p with { Converter = null, ProviderClrType = null, Values = null } : p)] });
        var entity = EntityCodeChangesTests.Entity.Replace("    public int KundeId { get; set; }\n", "    public int KundeId { get; set; }\n    public bool? Geprueft { get; set; }\n", StringComparison.Ordinal);
        var drift = ModelDrift.Of(mapping, Kunden.Table.Ref)!;

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, drift.Changes(DriftChoice.Default.Rename("Geprueft", "GEPRUEFT_JN")), Scan(entity));

        Assert.DoesNotContain(plan.Files, f => f.Relative.EndsWith("Kunde.cs", StringComparison.Ordinal));
        Assert.Contains("b.Property(k => k.Geprueft).HasColumnName(\"GEPRUEFT_JN\")", TextOf(plan, "Configurations.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_leading_entity_of_a_table_is_written_the_others_are_named()
    {
        var adresse = new EntityExport("Shop.Adresse", "Shop.Adresse", true, null, "KUNDEN", null, null, null,
            [new("Strasse", "string", true, false, "STRASSE", null, null, null, false, null)], [], []);

        var drift = await DriftAsync(Columns(), [adresse]);

        Assert.Equal("Shop.Kunde", drift.Entity.Entity.ClrType);
        Assert.Empty(drift.Orphans); // STRASSE is missing for Adresse, not for Kunde
        Assert.Equal(["Adresse"], drift.OtherEntities);
    }

    /// <summary>
    /// Review WP-104, K10: the model report offered the preview at every row of a table with a difference – also at a mere hint
    /// and at another entity's property, which the preview does not show.
    /// </summary>
    [Fact]
    public async Task The_report_offers_the_preview_only_at_what_the_preview_shows()
    {
        var adresse = new EntityExport("Shop.Adresse", "Shop.Adresse", true, null, "KUNDEN", null, null, null,
            [new("Strasse", "string", true, false, "STRASSE", null, null, null, false, null)], [], []);
        // NAME counts bytes, the model 100 characters: a hint; KUNDE_ID no longer fits an int: a row.
        var columns = Columns(c => c.Name switch { "NAME" => c with { CharSemantics = false }, "KUNDE_ID" => c with { Precision = 12 }, _ => c });
        var mapping = await MappingAsync(kunden: columns, extra: [adresse],
            kunde: k => k with { Properties = [.. k.Properties.Select(p => p.Name == "Name" ? p with { MaxLength = 100 } : p)] });

        var drift = ModelDrift.AllOf(mapping)[Kunden.Table.Ref];

        Assert.True(drift.Treats(mapping.ColumnMismatches.First(m => m.Property.Name == "KundeId")));
        Assert.False(drift.Treats(mapping.ColumnMismatches.First(m => m.Property.Name == "Name")));
        Assert.False(drift.Treats(mapping.Issues.Single(i => i is { Kind: MappingIssueKind.PropertyWithoutColumn, Property: "Strasse" })));
    }

    [Fact]
    public async Task New_differences_after_DDL_name_the_table_old_ones_do_not()
    {
        var before = ModelDrift.KeysOf(await MappingAsync()); // LEGACY_CODE without property: an old difference
        var same = ModelDrift.KeysOf(await MappingAsync());
        var after = ModelDrift.KeysOf(await MappingAsync(kunden: [.. Kunden.Columns, Clob("FAX") with { Position = 20 }]));

        Assert.Equal([Kunden.Table.Ref], before.Keys);
        Assert.Empty(ModelDrift.NewIn(before, same));
        Assert.Equal([Kunden.Table.Ref], ModelDrift.NewIn(before, after));
        Assert.Empty(ModelDrift.NewIn(after, before)); // a difference gone is nothing to bring into the project
    }
}
