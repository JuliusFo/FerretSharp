using FerretSharp.Core.ClrModel;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// FerretSharp.ModelHost against the sample project (samples/FerretSharp.SampleModel, built with these tests): a real
/// EF Core 8 model with a naming convention in code, own converters and navigations – no database needed (ADR 0009).
/// </summary>
public sealed class ModelHostTests
{
    private static readonly string Configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
        StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";

    private static readonly string Root = Repository.Root;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static ClrProjectLink SampleLink(string? context = null) =>
        new(Path.Combine(Root, "samples", "FerretSharp.SampleModel.Data", "FerretSharp.SampleModel.Data.csproj"), Configuration, context);

    /// <summary>tests/FerretSharp.FakeEfModel: contexts that bring their own connection string.</summary>
    internal static ClrProjectLink FakeEfModelLink(string context) =>
        new(Path.Combine(Root, "tests", "FerretSharp.FakeEfModel", "FerretSharp.FakeEfModel.csproj"), Configuration, context);

    /// <summary>One shadow for all tests, as in the app: hosts on the same build share a copy (ADR 0016).</summary>
    internal static readonly BuildOutputShadow Shadow = new(Path.Combine(AppContext.BaseDirectory, "shadow"));

    /// <summary>The built ModelHost; skips the test without it or without .NET 8 (<see cref="Net8"/>).</summary>
    internal static string ModelHostPath => Net8.Require(Path.Combine(Root, "src", "FerretSharp.ModelHost", "bin", Configuration, "net8.0", "FerretSharp.ModelHost.dll"));

    internal static string RepositoryRoot => Root;

    internal static ModelHostRunner Runner(string culture = "de-DE") =>
        new(ModelHostPath, culture: System.Globalization.CultureInfo.GetCultureInfo(culture), shadow: Shadow) { CompleteTimeout = TimeSpan.FromMinutes(1) };

    [Fact]
    public void The_sample_build_output_is_found_with_its_runtime_and_packages()
    {
        var output = BuildOutputLocator.Find(SampleLink());

        Assert.EndsWith("FerretSharp.SampleModel.Data.dll", output.Assembly);
        Assert.Equal(new Version(8, 0), output.TargetFramework);
        Assert.NotEmpty(output.PackageFolders);
        Assert.Empty(output.SharedFrameworks);
    }

    [Fact]
    public async Task Reads_the_sample_model_with_naming_convention_converters_and_navigations()
    {
        var link = SampleLink();
        var steps = new StepRecorder();
        var result = await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct, steps);

        Assert.Null(result.Error);
        // The host reports its steps on stdout as they happen (shown on the model page with their durations).
        Assert.Equal([BuildOutputShadow.CopyStep, "Starte den Hilfsprozess", "Lade die Assemblies", "Erzeuge den DbContext", "Baue das Modell (OnModelCreating)", "Lese das Modell aus"],
            steps.All);
        var model = result.Model!;
        Assert.StartsWith("8.0.", model.EfVersion);
        Assert.Equal("options", model.CreatedBy); // our options and the DbContextOptions constructor, no start-up code
        Assert.Equal("FerretSharp.SampleModel.Data.AppDbContext", model.ContextType);

        var kunde = model.Entities.Single(e => e.ClrType == "FerretSharp.SampleModel.Entities.Kunde");
        Assert.Equal("KUNDEN", kunde.Table); // DbSet name, upper-cased by the convention in code
        Assert.Null(kunde.Schema);
        Assert.Equal(["KundeId"], kunde.PrimaryKey);
        Assert.Equal("Kunden", kunde.DbSet);
        Assert.Equal("KUNDE_ID", kunde.Properties.Single(p => p.Name == "KundeId").Column);
        Assert.Equal("ERSTELLT_AM", kunde.Properties.Single(p => p.Name == "ErstelltAm").Column);

        // Configured facets for the comparison with the columns; nothing configured stays null (not the provider's default).
        var name = kunde.Properties.Single(p => p.Name == "Name");
        Assert.Equal((100, false, false), (name.MaxLength, name.Nullable, name.ColumnNullable));
        var umsatz = kunde.Properties.Single(p => p.Name == "Umsatz");
        Assert.Equal((12, 2, true), (umsatz.Precision, umsatz.Scale, umsatz.ColumnNullable));
        Assert.Equal(3, kunde.Properties.Single(p => p.Name == "Kuerzel").MaxLength);
        var erstelltAm = kunde.Properties.Single(p => p.Name == "ErstelltAm");
        Assert.Equal(((int?)null, (int?)null, (int?)null), (erstelltAm.MaxLength, erstelltAm.Precision, erstelltAm.Scale));

        var gesperrt = kunde.Properties.Single(p => p.Name == "Gesperrt");
        Assert.Equal(("bool", "JaNeinConverter", "string"), (gesperrt.ClrType, gesperrt.Converter, gesperrt.ProviderClrType));
        Assert.Equal(1, gesperrt.MaxLength); // from HasColumnType("CHAR(1)")
        Assert.Equal([new ValueMapping("false", "False", "N"), new ValueMapping("true", "True", "J")], gesperrt.Values);

        var kundenart = kunde.Properties.Single(p => p.Name == "Kundenart");
        Assert.Null(kundenart.Converter); // EF's own enum-to-number mapping
        Assert.Equal(["Privat=1", "Gewerbe=2", "Behoerde=3"], kundenart.Values!.Select(v => $"{v.Name}={v.ProviderValue}"));
        Assert.False(kundenart.IsFlagsEnum);

        var merkmale = kunde.Properties.Single(p => p.Name == "Merkmale");
        Assert.True(merkmale.IsFlagsEnum);
        Assert.Equal(["Keine=0", "Stammkunde=1", "Newsletter=2", "Lastschrift=4", "Premium=5", "Export=8"],
            merkmale.Values!.Select(v => $"{v.Name}={v.ProviderValue}"));

        var auftrag = model.Entities.Single(e => e.Name.EndsWith(".Auftrag", StringComparison.Ordinal));
        Assert.Equal("AUFTRAG", auftrag.Table);
        Assert.Equal("Auftraege", auftrag.DbSet);
        var status = auftrag.Properties.Single(p => p.Name == "Status");
        Assert.Equal("UpperCaseEnumConverter<AuftragStatus>", status.Converter);
        Assert.Equal(["Offen=OFFEN", "Versandt=VERSANDT", "Storniert=STORNIERT", "Abgeschlossen=ABGESCHLOSSEN"],
            status.Values!.Select(v => $"{v.Name}={v.ProviderValue}"));
        var toKunde = auftrag.ForeignKeys.Single(f => f.PrincipalEntity.EndsWith(".Kunde", StringComparison.Ordinal));
        Assert.Equal(["KundeId"], toKunde.Properties);
        Assert.Equal(("Kunde", "Auftraege"), (toKunde.Navigation, toKunde.InverseNavigation));
        // A navigation without FK constraint in the database (WP-12: navigable "aus C#-Modell").
        var toBearbeiter = auftrag.ForeignKeys.Single(f => f.PrincipalEntity.EndsWith(".Mitarbeiter", StringComparison.Ordinal));
        Assert.Equal(["BearbeiterId"], toBearbeiter.Properties);
        Assert.Equal(["Id"], toBearbeiter.PrincipalProperties);
        Assert.Equal("Bearbeiter", toBearbeiter.Navigation);
        Assert.Equal("BEARBEITER_ID", auftrag.Properties.Single(p => p.Name == "BearbeiterId").Column);

        var position = model.Entities.Single(e => e.Name.EndsWith(".AuftragPosition", StringComparison.Ordinal));
        Assert.Equal("AUFTRAG_POSITION", position.Table);
        Assert.Equal(["AuftragId", "PosNr"], position.PrimaryKey);

        // An entity on a view; the convention gives every entity a table name, so it has both (as in the user's project).
        var view = model.Entities.Single(e => e.Name.EndsWith(".KundeAuftraegeView", StringComparison.Ordinal));
        Assert.Equal(("V_KUNDEN_AUFTRAEGE", "KUNDE_AUFTRAEGE_VIEW"), (view.View, view.Table));
        Assert.Equal("KUNDE_ID", view.Properties.Single(p => p.Name == "KundeId").ViewColumn);
        Assert.Null(view.DbSet); // configured without a DbSet property

        // Generic base configuration: the shared master data columns.
        var kategorie = model.Entities.Single(e => e.Name.EndsWith(".Kategorie", StringComparison.Ordinal));
        Assert.Equal("KATEGORIE", kategorie.Table);
        Assert.Contains(kategorie.Properties, p => p is { Name: "GeaendertAm", Column: "GEAENDERT_AM", Nullable: true });
    }

    /// <summary>
    /// Reading the model ran the project's code against the project's own database, at each connect and after each build (deep review
    /// 3.84.0 clr-model, MG-2). Nobody listens at that address, so without the guard an ORA error comes from the attempt. Stopped before
    /// anything is sent, with the reason also where the project wraps the error.
    /// </summary>
    [Theory]
    [InlineData("TouchingInConstructor")]
    [InlineData("TouchingThroughAnother")]
    [InlineData("TouchingOnAThread")] // ends the process: with the reason all the same
    public async Task A_model_that_reaches_for_the_database_is_refused_with_the_reason(string context)
    {
        var link = FakeEfModelLink(context);

        var error = (await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct)).Error!;

        Assert.Equal(ModelHostErrorKind.ModelNeedsDatabase, error.Kind);
        Assert.StartsWith($"{context} greift beim Aufbau des Modells auf die Datenbank zu", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ORA-", error.Detail, StringComparison.Ordinal); // not even tried
    }

    /// <summary>The access was caught, so it is not the reason: the one there is stays in the message (code review, 1).</summary>
    [Fact]
    public async Task Another_failure_after_a_stopped_access_keeps_its_own_reason()
    {
        var link = FakeEfModelLink("TouchingThenFailing");

        var error = (await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct)).Error!;

        Assert.Equal(ModelHostErrorKind.ModelBuildFailed, error.Kind);
        Assert.Contains("Dimensions", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("Vorher hat FerretSharp einen Zugriff des Projekts auf eine Datenbank angehalten.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TouchingWithCare", "WITHOUT_DATABASE")] // catches a DbException (code review, 2)
    [InlineData("TouchingInConverter", "Flag")] // only while the model is exported, and swallowed there
    public async Task A_model_that_does_without_the_database_when_it_is_not_there_is_read(string context, string table)
    {
        var link = FakeEfModelLink(context);
        var steps = new StepRecorder();

        var model = (await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct, steps)).Model!;

        Assert.Contains(model.Entities, e => e.Table == table);
        Assert.Contains("Zugriff des Projekts auf eine Datenbank angehalten", steps.All); // it may be another model than with the database
    }

    /// <summary>What the export left out or named by its CLR type only (deep review 3.84.0 clr-model, MD10, MD11, MD15).</summary>
    [Fact]
    public async Task Reads_what_an_entity_maps_beside_its_properties_and_entities_without_a_class()
    {
        var link = FakeEfModelLink("ShapesContext");
        var result = await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Null(result.Error);
        var model = result.Model!;
        Assert.Null(ModelFile.Problem(model)); // one many-to-many without a class kept the whole model from being exported

        // MD10: a complex type with one inside it, a second table, an owned type stored as JSON.
        var article = model.Entities.Single(e => e.Name.EndsWith(".Article", StringComparison.Ordinal));
        Assert.Equal([new OtherColumnExport("Size.Width", "SIZE_WIDTH"), new OtherColumnExport("Size.Unit.Code", "SIZE_UNIT")], article.OtherColumns!);
        Assert.Equal([new SplitTableExport("ARTICLE_TEXT", null)], article.SplitTables!);
        Assert.Equal((null, false), (article.SetType, article.IsSharedType));
        var extra = model.Entities.Single(e => e.Name.EndsWith(".Extra", StringComparison.Ordinal));
        Assert.Equal([new OtherColumnExport("Extra", "EXTRA")], extra.OtherColumns!);

        // MD11: the join entity of a many-to-many and a closed generic type.
        var join = model.Entities.Single(e => e.Table == "ARTICLE_TAG");
        Assert.Equal(("ArticleTag", "ArticleTag", "Dictionary<string, object>", true), (join.Name, join.ClrType, join.SetType, join.IsSharedType));
        Assert.All(join.Properties, p => Assert.True(p.IsShadow)); // read through an indexer: EF.Property, as for a shadow property
        Assert.Equal("""db.Set<Dictionary<string, object>>("ArticleTag")""", LinqFilter.Source(join));
        var entry = model.Entities.Single(e => e.Table == "ENTRY");
        Assert.Equal(("FerretSharp.FakeEfModel.Entry`1", "Entry<int>", false), (entry.ClrType, entry.SetType, entry.IsSharedType));
        Assert.Equal("db.Set<Entry<int>>()", LinqFilter.Source(entry));
        // Inside a generic class (code review of R21, 2): the export ended with an exception.
        Assert.Equal(["db.Set<Audit<int>.Change<string>>()", "db.Set<Audit<int>.Line>()"],
            model.Entities.Where(e => e.Table?.StartsWith("AUDIT_", StringComparison.Ordinal) == true).OrderBy(e => e.Table).Select(e => LinqFilter.Source(e)));

        // MD15: a target type is a configured conversion, a bool without one stays a number.
        string? Values(string property) => article.Properties.Single(p => p.Name == property).Values is { } values ? string.Join(", ", values.Select(v => $"{v.Name}={v.ProviderValue}")) : null;
        Assert.Equal(("false=0, true=1", "false=0, true=1", null), (Values("Locked"), Values("Sold"), Values("Plain")));
        Assert.True(article.Properties.Single(p => p.Name == "_note").IsShadow); // mapped to a field: no C# property to read
        Assert.False(article.Properties.Single(p => p.Name == "Locked").IsShadow);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD3: a tenant column only the query filter names, a concurrency token and a discriminator
    /// were "unused" – without them every query or save fails.
    /// </summary>
    [Fact]
    public async Task Columns_ef_core_reads_itself_are_marked()
    {
        var link = FakeEfModelLink("FilteredContext");
        var result = await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Null(result.Error);
        string[] Needed(string entity) => [.. result.Model!.Entities.Single(e => e.Name.EndsWith("." + entity, StringComparison.Ordinal)).Properties
            .Where(p => p.NeededByEf == true).Select(p => p.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(["Kind", "OwnerId", "Site", "Tenant", "Version"], Needed("Vehicle"));
        Assert.Equal(["Kind", "OwnerId", "Site", "Tenant", "Version"], Needed("Truck"));
        Assert.Equal(["Name"], Needed("Thing"));
        // MD16: the many-to-many navigation, with the entity of its join table.
        var extras = Assert.Single(result.Model!.Entities.Single(e => e.Name.EndsWith(".Vehicle", StringComparison.Ordinal)).SkipNavigations!);
        Assert.Equal(("Extras", "FerretSharp.FakeEfModel.Thing", "VehicleExtra"), (extras.Name, extras.TargetEntity, extras.JoinEntity));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write: an enum inside its class is named with it (GD14, <c>Size.Large</c> alone does not compile elsewhere), and
    /// the members an object cannot go without are exported, navigations too (GD19). So are a converter inside its class, an abstract
    /// class and the further view of a split entity.
    /// </summary>
    [Fact]
    public async Task A_nested_enum_and_required_members_are_exported_as_code_needs_them()
    {
        var link = FakeEfModelLink("ParcelContext");
        var result = await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Null(result.Error);
        var parcel = result.Model!.Entities.Single(e => e.Name.EndsWith(".Parcel", StringComparison.Ordinal));
        Assert.Equal("Parcel.Size", parcel.Properties.Single(p => p.Name == "ParcelSize").ClrType);
        Assert.Equal(["Label", "Content"], parcel.RequiredMembers!);
        Assert.Null(result.Model.Entities.Single(e => e.Name.EndsWith(".Thing", StringComparison.Ordinal)).RequiredMembers);
        Assert.Equal([("Fragile", "Parcel.YesNo", false), ("Heavy", "Parcel.Inner.YesNo", true), ("Insured", "BoolToStringConverter", true)],
            parcel.Properties.Where(p => p.Converter is not null).Select(p => (p.Name, p.Converter!, p.ConverterNeedsInstance)));
        Assert.Equal(["Carrier"], result.Model.Entities.Where(e => e.IsAbstract).Select(e => ClrModelMapping.ShortName(e.ClrType)));
        Assert.Equal([new SplitTableExport("V_READING_REMARK", null, IsView: true)], result.Model.Entities.Single(e => e.View == "V_READING").SplitTables!);
    }

    [Fact]
    public async Task An_unknown_context_type_is_reported()
    {
        var link = SampleLink("GibtEsNicht");
        var result = await Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Null(result.Model);
        Assert.Equal(ModelHostErrorKind.NoContext, result.Error!.Kind);
        Assert.Contains("GibtEsNicht", result.Error.Message);
    }

    [Fact]
    public async Task A_missing_model_host_is_reported_not_thrown()
    {
        var link = SampleLink();
        var result = await new ModelHostRunner(Path.Combine(Root, "gibt-es-nicht.dll")).ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Equal(ClrModelErrorKind.HostFailed, result.Error!.Kind);
    }

    [Theory]
    [InlineData("de-DE", "Versendet")]
    [InlineData("en-US", "Shipped")]
    public async Task Enum_display_names_come_from_the_projects_resources_in_the_ui_culture(string culture, string versandt)
    {
        var link = SampleLink();
        var result = await Runner(culture).ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        var model = result.Model!;
        var kundenart = model.Entities.Single(e => e.ClrType.EndsWith(".Kunde", StringComparison.Ordinal)).Properties.Single(p => p.Name == "Kundenart");
        // [Display(Name = "Behörde")] without resources; members without the attribute have none.
        Assert.Equal([null, null, "Behörde"], kundenart.Values!.Select(v => v.DisplayName));

        // [Display(ResourceType = typeof(EnumTexts), Name = …)]: neutral resources in the assembly, German ones in de\ (satellite).
        var status = model.Entities.Single(e => e.Name.EndsWith(".Auftrag", StringComparison.Ordinal)).Properties.Single(p => p.Name == "Status");
        Assert.Equal<(string, string?, string?)>(("Versandt", "VERSANDT", versandt), status.Values!.Select(v => (v.Name, v.ProviderValue, v.DisplayName)).ElementAt(1));
    }

    /// <summary>WP-16: the real exported model goes through the cache unchanged, for the build output it came from.</summary>
    [Fact]
    public async Task The_exported_model_survives_the_cache()
    {
        var link = SampleLink();
        var output = BuildOutputLocator.Find(link);
        var model = (await Runner().ReadModelAsync(link, output, Ct)).Model!;
        using var folder = new TestFolder();
        var cache = new ModelCache(folder.Path, ModelHostPath, System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        await cache.SaveAsync(link, output, model, Ct);

        var cached = await cache.TryLoadAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.NotNull(cached);
        Assert.Equal(
            System.Text.Json.JsonSerializer.Serialize(model, ModelHostResult.JsonOptions),
            System.Text.Json.JsonSerializer.Serialize(cached.Model, ModelHostResult.JsonOptions));
    }
}
