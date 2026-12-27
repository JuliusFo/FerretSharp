using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.ClrModel;

public sealed class ClrModelMappingTests
{
    private const string Owner = "APP";

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private readonly Dictionary<string, IReadOnlyList<string>> _columns = [];
    private readonly Dictionary<string, IReadOnlyList<ColumnInfo>> _typedColumns = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PropertyExport Prop(string name, string? column, string type = "int") =>
        new(name, type, false, false, column, null, null, null, false, null);

    private static ColumnInfo Column(
        string name, string dataType, int? length = null, bool charSemantics = false, int? precision = null, int? scale = null,
        bool nullable = false, bool identity = false, int position = 1) =>
        new(name, dataType, length, charSemantics, precision, scale, nullable, identity, null, position);

    private static EntityExport Entity(string clrType, string? table, params PropertyExport[] properties) =>
        new(clrType, clrType, false, null, table, null, null, null, properties, [], []);

    private static ModelExport Model(params EntityExport[] entities) => new(1, "8.0.11", "Shop.AppDbContext", "options", null, entities);

    private async Task<SchemaCache> SchemaAsync(params TableSummary[] tables)
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns(tables.Where(t => t.Synonym is null).ToList());
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets(tables.Where(t => t.Synonym is not null).ToList(), []));
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        // The comparison reads all columns of a schema at once, never the details of each table. Tables given by name
        // only get NUMBER(10) NOT NULL columns.
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)_columns
                .ToDictionary(c => c.Key, c => (IReadOnlyList<ColumnInfo>)c.Value.Select((name, i) => Column(name, "NUMBER", precision: 10, scale: 0, position: i + 1)).ToList())
                .Concat(_typedColumns)
                .ToDictionary(c => c.Key, c => c.Value));
        var schema = new SchemaCache(_reader, Owner);
        await schema.LoadAsync(Ct);
        return schema;
    }

    [Fact]
    public async Task Entities_and_properties_map_to_tables_and_columns_and_differences_are_listed()
    {
        _columns["KUNDEN"] = ["KUNDE_ID", "NAME", "ANZAHL"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        var model = Model(
            Entity("Shop.Kunde", "KUNDEN", Prop("KundeId", "KUNDE_ID"), Prop("Name", "NAME", "string"), Prop("Email", "EMAIL", "string")),
            Entity("Shop.Newsletter", "NEWSLETTER", Prop("Id", "ID")));

        var mapping = await ClrModelMapping.BuildAsync(model, schema, Ct);

        var kunden = new TableRef(Owner, "KUNDEN");
        Assert.Equal("Shop.Kunde", mapping.EntityOf(kunden)!.Entity.ClrType);
        Assert.Equal("Name", mapping.PropertyOf(kunden, "NAME")!.Name);
        Assert.Null(mapping.PropertyOf(kunden, "ANZAHL"));
        Assert.Equal(
            [
                (MappingIssueKind.EntityWithoutTable, "Newsletter: Tabelle NEWSLETTER gibt es nicht."),
                (MappingIssueKind.PropertyWithoutColumn, "Kunde.Email: Spalte KUNDEN.EMAIL gibt es nicht."),
                (MappingIssueKind.ColumnWithoutProperty, "KUNDEN.ANZAHL: keine Property in Kunde."),
            ],
            mapping.Issues.Select(i => (i.Kind, i.Message)));
        // One query for the schema's columns, none per table (minutes for 400 tables over a VPN).
        await _reader.Received(1).GetColumnsAsync(Owner, Arg.Any<CancellationToken>());
        await _reader.DidNotReceive().GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// WP-119, decision of the user: an INVISIBLE column without property is missed only if an insert needs it; a property on
    /// one maps to it – before, its column counted as missing.
    /// </summary>
    [Fact]
    public async Task An_invisible_column_without_property_is_missed_only_if_an_insert_needs_it()
    {
        ColumnInfo Invisible(string name, bool nullable) => new(name, "NUMBER", null, false, null, null, nullable, false, null, 0, IsInvisible: true);
        _typedColumns["KUNDEN"] = [new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), Invisible("INTERN", true), Invisible("PFLICHT", false), Invisible("VERSION", true),
            Invisible("STAND", false) with { DefaultNotRead = true }]; // NOT NULL with a default, as the read of a whole schema says it
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"), Prop("Version", "VERSION"))), schema, Ct);

        Assert.Equal([(MappingIssueKind.ColumnWithoutProperty, "PFLICHT")], mapping.Issues.Select(i => (i.Kind, i.Column)));
        Assert.Equal("Version", mapping.PropertyOf(new TableRef(Owner, "KUNDEN"), "VERSION")!.Name);
    }

    [Fact]
    public async Task An_unqualified_name_finds_a_synonym_of_the_schema()
    {
        _columns["KUNDEN"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary("STAMM", "KUNDEN", TableKind.Table, new SynonymInfo(Owner, "KUNDEN")));

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"))), schema, Ct);

        Assert.Equal("Shop.Kunde", mapping.EntityOf(new TableRef("STAMM", "KUNDEN"))!.Entity.ClrType);
        Assert.Empty(mapping.Issues);
    }

    [Fact]
    public async Task Names_differing_only_in_case_are_matched_but_reported()
    {
        _columns["KUNDEN"] = ["KUNDE_ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "Kunden", Prop("KundeId", "Kunde_Id"))), schema, Ct);

        Assert.Equal("KundeId", mapping.PropertyOf(new TableRef(Owner, "KUNDEN"), "KUNDE_ID")!.Name);
        Assert.Equal([MappingIssueKind.CaseMismatch, MappingIssueKind.CaseMismatch], mapping.Issues.Select(i => i.Kind));
        Assert.Contains("EF Core quotet Namen", mapping.Issues[0].Message);
    }

    [Fact]
    public async Task Entities_sharing_a_table_count_their_columns_together_and_the_owner_wins()
    {
        _columns["KUNDEN"] = ["ID", "STRASSE"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        var owned = Entity("Shop.Adresse", "KUNDEN", Prop("Strasse", "STRASSE", "string")) with { IsOwned = true };

        var mapping = await ClrModelMapping.BuildAsync(Model(owned, Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"))), schema, Ct);

        Assert.Equal("Shop.Kunde", mapping.EntityOf(new TableRef(Owner, "KUNDEN"))!.Entity.ClrType);
        Assert.Equal("Strasse", mapping.PropertyOf(new TableRef(Owner, "KUNDEN"), "STRASSE")!.Name);
        Assert.Empty(mapping.Issues);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD1 (code-write, GD11): the export is sorted by name, and the first entity stood for the table –
    /// <c>db.Autos</c> for all vehicles, with EF's discriminator it reads only the cars.
    /// </summary>
    [Fact]
    public async Task The_root_of_a_hierarchy_stands_for_its_table()
    {
        _columns["FAHRZEUG"] = ["ID", "HALTER_ID", "LADUNG"];
        _columns["HALTER"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "FAHRZEUG", TableKind.Table), new TableSummary(Owner, "HALTER", TableKind.Table));
        EntityExport OfHierarchy(string name, string? baseType, params PropertyExport[] own) =>
            Entity(name, "FAHRZEUG", [Prop("Id", "ID"), Prop("HalterId", "HALTER_ID"), .. own])
                with { BaseType = baseType, PrimaryKey = ["Id"], ForeignKeys = [Fk("Shop.Halter", ["HalterId"], ["Id"], "Halter")] };

        var mapping = await ClrModelMapping.BuildAsync(Model(
            OfHierarchy("Shop.Auto", "Shop.Fahrzeug"), OfHierarchy("Shop.Fahrzeug", null), Entity("Shop.Halter", "HALTER", Prop("Id", "ID")) with { PrimaryKey = ["Id"] },
            OfHierarchy("Shop.Lkw", "Shop.Fahrzeug", Prop("Ladung", "LADUNG"))), schema, Ct);

        var table = new TableRef(Owner, "FAHRZEUG");
        Assert.Equal("Shop.Fahrzeug", mapping.EntityOf(table)!.Entity.Name);
        Assert.Equal(["Shop.Fahrzeug", "Shop.Auto", "Shop.Lkw"], mapping.EntitiesOf(table).Select(e => e.Entity.Name));
        Assert.Equal("Ladung", mapping.PropertyOf(table, "LADUNG")!.Name);
        Assert.Equal("Fahrzeug.Halter", Assert.Single(mapping.ForeignKeys).Name);
        Assert.Empty(mapping.Issues);
    }

    /// <summary>The same with other entities beside the one that has the rows (MD1): a split table, a keyless type, an owned one.</summary>
    [Theory]
    [InlineData("split")]
    [InlineData("keyless")]
    [InlineData("owned")]
    public async Task The_entity_that_has_the_rows_stands_for_its_table(string other)
    {
        _columns["KUNDEN"] = ["ID", "NOTIZ"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        var beside = Entity("Shop.Akte", "KUNDEN", Prop("AkteId", "ID"), Prop("Notiz", "NOTIZ")) with
        {
            IsOwned = other == "owned",
            PrimaryKey = other == "keyless" ? [] : ["AkteId"],
            ForeignKeys = other == "keyless" ? [] : [Fk("Shop.Kunde", ["AkteId"], ["Id"], null)],
        };

        var mapping = await ClrModelMapping.BuildAsync(Model(beside, Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")) with { PrimaryKey = ["Id"] }), schema, Ct);

        var table = new TableRef(Owner, "KUNDEN");
        Assert.Equal("Shop.Kunde", mapping.EntityOf(table)!.Entity.Name);
        Assert.Equal("Id", mapping.PropertyOf(table, "ID")!.Name); // the column both have: generated code sets only the entity's own
        Assert.Equal("Notiz", mapping.PropertyOf(table, "NOTIZ")!.Name);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD10: the column of a complex type counted as one no property maps – with "an insert fails" for a
    /// NOT NULL one – and a table an entity is split over as one without entity.
    /// </summary>
    [Fact]
    public async Task Columns_mapped_without_a_property_of_the_entity_are_mapped()
    {
        _columns["KUNDEN"] = ["ID", "ADRESSE_STRASSE", "Extra", "FREI"];
        _columns["V_KUNDEN"] = ["ID", "STRASSE"];
        _columns["KUNDEN_TEXT"] = ["KUNDE_ID", "NOTIZ"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "V_KUNDEN", TableKind.View), new TableSummary(Owner, "KUNDEN_TEXT", TableKind.Table),
            new TableSummary("STAMM", "KUNDEN_BILD", TableKind.Table, new SynonymInfo(Owner, "KUNDEN_BILD_SYN")));
        var kunde = Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")) with
        {
            View = "V_KUNDEN", SplitTables = [new("KUNDEN_TEXT", null), new("KUNDEN_BILD", "STAMM")],
            OtherColumns = [new("Adresse.Strasse", "ADRESSE_STRASSE", "STRASSE"), new("Extra", "EXTRA", "ID"), new("Adresse.Ort", "ADRESSE_ORT", "ID")],
        };

        var mapping = await ClrModelMapping.BuildAsync(Model(kunde), schema, Ct);

        var table = new TableRef(Owner, "KUNDEN");
        Assert.Equal(
            [
                (MappingIssueKind.CaseMismatch, "Extra", "Extra"), (MappingIssueKind.PropertyWithoutColumn, "Adresse.Ort", "ADRESSE_ORT"),
                (MappingIssueKind.ColumnWithoutProperty, null, "FREI"),
            ],
            mapping.Issues.Select(i => (i.Kind, i.Property, i.Column)));
        Assert.Equal("Adresse.Strasse", mapping.OtherPathOf(table, "ADRESSE_STRASSE"));
        Assert.Equal("Adresse.Strasse", mapping.OtherPathOf(new TableRef(Owner, "V_KUNDEN"), "STRASSE"));
        Assert.Null(mapping.PropertyOf(table, "ADRESSE_STRASSE"));
        Assert.Null(mapping.OtherPathOf(table, "FREI"));
        Assert.Empty(ModelReport.Build(mapping, schema, ReportExceptions.Empty).Tables); // KUNDEN_TEXT needs no entity of its own
        Assert.True(mapping.IsSplitTable(new TableRef("STAMM", "KUNDEN_BILD")));
    }

    [Fact]
    public async Task A_default_schema_or_an_explicit_one_is_looked_up_there_and_views_count_too()
    {
        _columns["V_UMSATZ"] = ["SUMME"];
        var schema = await SchemaAsync(
            new TableSummary(Owner, "V_UMSATZ", TableKind.View), new TableSummary("STAMM", "V_UMSATZ", TableKind.View, new SynonymInfo(Owner, "STAMM_UMSATZ")));
        var view = Entity("Shop.Umsatz", null, Prop("Summe", "SUMME")) with { View = "V_UMSATZ" };
        var ofSchema = Entity("Shop.StammUmsatz", null, Prop("Summe", "SUMME")) with { View = "V_UMSATZ", ViewSchema = "STAMM" };
        var elsewhere = Entity("Shop.Fremd", "FREMD", Prop("Id", "ID")) with { Schema = "ANDERS" };

        var mapping = await ClrModelMapping.BuildAsync(Model(view, ofSchema, elsewhere), schema, Ct);

        Assert.Equal("Shop.Umsatz", mapping.EntityOf(new TableRef(Owner, "V_UMSATZ"))!.Entity.ClrType);
        Assert.Equal("Shop.StammUmsatz", mapping.EntityOf(new TableRef("STAMM", "V_UMSATZ"))!.Entity.ClrType);
        Assert.Equal("Fremd: Tabelle ANDERS.FREMD gibt es nicht.", Assert.Single(mapping.Issues).Message);
    }

    [Fact]
    public async Task An_entity_on_a_view_is_matched_to_the_view_even_if_a_convention_gave_it_a_table_name()
    {
        // As in a real project: ToView("ARTIKEL_BESTAND_V") plus a naming convention that sets a table name for every
        // entity. EF queries the view; the table (which does not exist) would only serve SaveChanges.
        _columns["ARTIKEL_BESTAND_V"] = ["ART_NR", "BESTAND"];
        var schema = await SchemaAsync(new TableSummary(Owner, "ARTIKEL_BESTAND_V", TableKind.View));
        var entity = Entity("Shop.ArtikelBestand", "ARTIKELBESTAND",
                Prop("ArtNr", "ARTNR") with { ViewColumn = "ART_NR" }, Prop("Bestand", "BESTAND") with { ViewColumn = "BESTAND" })
            with { View = "ARTIKEL_BESTAND_V" };

        var mapping = await ClrModelMapping.BuildAsync(Model(entity), schema, Ct);

        var view = new TableRef(Owner, "ARTIKEL_BESTAND_V");
        Assert.Equal("Shop.ArtikelBestand", mapping.EntityOf(view)!.Entity.ClrType);
        Assert.Equal("ArtNr", mapping.PropertyOf(view, "ART_NR")!.Name); // the view's column name, not the table's
        Assert.Empty(mapping.Issues);
        Assert.Equal(1, mapping.MappedEntityCount);
    }

    [Fact]
    public async Task An_entity_on_a_table_and_a_view_maps_to_both_and_counts_once_a_missing_view_is_reported()
    {
        _columns["KUNDEN"] = ["ID"];
        _columns["V_KUNDEN"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "V_KUNDEN", TableKind.View));
        var both = Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")) with { View = "V_KUNDEN" };
        var neither = Entity("Shop.Alt", "ALT", Prop("Id", "ID")) with { View = "V_ALT" };

        var mapping = await ClrModelMapping.BuildAsync(Model(both, neither), schema, Ct);

        Assert.NotNull(mapping.EntityOf(new TableRef(Owner, "KUNDEN")));
        Assert.NotNull(mapping.EntityOf(new TableRef(Owner, "V_KUNDEN")));
        Assert.Equal(1, mapping.MappedEntityCount);
        Assert.Equal("Alt: View V_ALT gibt es nicht.", Assert.Single(mapping.Issues).Message);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD8: EF reads through the view, so each query of the entity fails – the table beside it hid that.
    /// </summary>
    [Theory]
    [InlineData(null, MappingIssueKind.EntityWithoutTable, "Kunde: View V_KUNDEN gibt es nicht.")]
    [InlineData("v_kunden", MappingIssueKind.CaseMismatch, "„V_KUNDEN“, in der Datenbank „v_kunden“")]
    public async Task A_missing_view_is_reported_although_the_table_beside_it_is_there(string? view, MappingIssueKind kind, string message)
    {
        _columns["KUNDEN"] = ["ID"];
        _columns["v_kunden"] = ["ID"];
        var schema = await SchemaAsync([new TableSummary(Owner, "KUNDEN", TableKind.Table), .. view is null ? Array.Empty<TableSummary>() : [new TableSummary(Owner, view, TableKind.View)]]);

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")) with { View = "V_KUNDEN" }), schema, Ct);

        var issue = Assert.Single(mapping.Issues);
        Assert.Equal(kind, issue.Kind);
        Assert.Contains(message, issue.Message);
        Assert.NotNull(mapping.EntityOf(new TableRef(Owner, "KUNDEN")));
        Assert.Equal(view is not null, mapping.EntityOf(new TableRef(Owner, "v_kunden")) is not null);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD12: the first synonym of the name in the order of the list won, whatever Oracle resolves it to.
    /// </summary>
    [Theory]
    [InlineData(null, "STAMM")]
    [InlineData("ALT", "ALT")]
    [InlineData("NEU", null)] // EF writes "NEU"."KUNDE": the synonyms of the login do not count
    public async Task A_private_synonym_goes_before_a_public_one_and_neither_counts_for_another_schema(string? defaultSchema, string? expected)
    {
        _columns["KUNDE"] = ["ID"];
        var schema = await SchemaAsync(
            new TableSummary("ALT", "KUNDE", TableKind.Table, new SynonymInfo("PUBLIC", "KUNDE")), new TableSummary("STAMM", "KUNDE", TableKind.Table, new SynonymInfo(Owner, "KUNDE")));

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDE", Prop("Id", "ID"))) with { DefaultSchema = defaultSchema }, schema, Ct);

        Assert.Equal(expected, mapping.Entities.SingleOrDefault()?.Table.Owner);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD9: a table the login may read without a synonym "did not exist". One question for all names the
    /// list does not have, none if it has them all.
    /// </summary>
    [Fact]
    public async Task What_exists_but_is_not_listed_is_not_reported_as_missing()
    {
        _columns["KUNDE"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary("STAMM", "KUNDE", TableKind.Table, new SynonymInfo(Owner, "KUNDE")));
        _reader.GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>()).Returns(
            [new(new("STAMM", "LAND"), null), new(new("PUBLIC", "FERN"), null), new(new("PUBLIC", "KUNDE2"), new("STAMM", "KUNDE"))]);
        var kunde = Entity("Shop.Kunde", "KUNDE", Prop("Id", "ID"));

        await ClrModelMapping.BuildAsync(Model(kunde), schema, Ct);
        await _reader.DidNotReceive().GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>());

        var mapping = await ClrModelMapping.BuildAsync(Model(
            kunde, Entity("Shop.Land", "LAND") with { Schema = "STAMM" }, Entity("Shop.Fern", "FERN"), Entity("Shop.Zweitname", "KUNDE2", Prop("Id", "ID")), Entity("Shop.Weg", "WEG")), schema, Ct);

        Assert.Equal(
            [(MappingIssueKind.EntityNotListed, "Shop.Land"), (MappingIssueKind.EntityNotListed, "Shop.Fern"), (MappingIssueKind.EntityWithoutTable, "Shop.Weg")],
            mapping.Issues.Select(i => (i.Kind, i.Entity)));
        Assert.Contains("STAMM.LAND gibt es", mapping.Issues[0].Message);
        Assert.Equal(["Shop.Kunde", "Shop.Zweitname"], mapping.EntitiesOf(new TableRef("STAMM", "KUNDE")).Select(e => e.Entity.Name)); // another synonym of a listed table
        await _reader.Received(1).GetExistingAsync(Arg.Is<IReadOnlyCollection<TableRef>>(n => n.Count == 4), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Code review of R21, 10: a further table of a split entity that is not there breaks each of its queries (ORA-00942), and
    /// nothing said so.
    /// </summary>
    [Fact]
    public async Task A_missing_table_of_a_split_entity_is_reported_like_its_first()
    {
        _columns["ARTIKEL"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "ARTIKEL", TableKind.Table), new TableSummary(Owner, "Artikel_Bild", TableKind.Table));
        _reader.GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>()).Returns([new(new("STAMM", "ARTIKEL_PREIS"), null)]);
        var artikel = Entity("Shop.Artikel", "ARTIKEL", Prop("Id", "ID")) with
        {
            SplitTables = [new("ARTIKEL_TEXT", null), new("ARTIKEL_PREIS", "STAMM"), new("ARTIKEL_BILD", null), new("V_ARTIKEL", null, IsView: true)],
        };

        var mapping = await ClrModelMapping.BuildAsync(Model(artikel), schema, Ct);

        Assert.Equal(
            [
                (MappingIssueKind.EntityWithoutTable, "Shop.Artikel", "ARTIKEL_TEXT"), (MappingIssueKind.EntityNotListed, "Shop.Artikel", "ARTIKEL_PREIS"),
                (MappingIssueKind.CaseMismatch, "Shop.Artikel", "Artikel_Bild"), (MappingIssueKind.EntityWithoutTable, "Shop.Artikel", "V_ARTIKEL"),
            ],
            mapping.Issues.Select(i => (i.Kind, i.Entity, i.Table?.Name)));
        Assert.Equal("Artikel: View V_ARTIKEL gibt es nicht.", mapping.Issues[^1].Message);
        Assert.True(mapping.IsSplitTable(new TableRef(Owner, "Artikel_Bild")));
    }

    /// <summary>
    /// Code review of R21, 4: the question only words an issue more exactly, but its failure (a time limit, an error of the
    /// dictionary) left the connection without a model. A lost connection still ends the load.
    /// </summary>
    [Fact]
    public async Task A_model_is_matched_without_the_answer_whether_a_missing_table_exists_elsewhere()
    {
        _columns["KUNDEN"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        var model = Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")), Entity("Shop.Weg", "WEG"));
        var question = _reader.GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>());

        question.ThrowsAsync(new DatabaseException("no answer"));
        var mapping = await ClrModelMapping.BuildAsync(model, schema, Ct);
        Assert.NotNull(mapping.EntityOf(new TableRef(Owner, "KUNDEN")));
        Assert.Equal((MappingIssueKind.EntityWithoutTable, "Shop.Weg"), Assert.Single(mapping.Issues.Select(i => (i.Kind, i.Entity))));

        _reader.GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("gone", "ORA-03113"));
        await Assert.ThrowsAsync<DatabaseException>(() => ClrModelMapping.BuildAsync(model, schema, Ct));
    }

    /// <summary>Deep review 3.84.0 clr-model, MD14: the message named the same name twice where only the schema differs.</summary>
    [Fact]
    public async Task A_schema_in_another_letter_case_is_named()
    {
        _columns["KUNDEN"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));

        var mapping = await ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"))) with { DefaultSchema = "app" }, schema, Ct);

        Assert.Contains("„app.KUNDEN“, in der Datenbank „APP.KUNDEN“", Assert.Single(mapping.Issues).Message);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-7: a model file may hold very many entities; a newer load or a disconnect did not stop the
    /// matching, which searched all tables for each.
    /// </summary>
    [Fact]
    public async Task A_cancelled_load_stops_before_the_columns_are_read()
    {
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClrModelMapping.BuildAsync(Model(Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"))), schema, cancelled.Token));

        await _reader.DidNotReceive().GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Shop.Entities.Kunde", "Kunde")]
    [InlineData("Shop.Outer+Inner", "Inner")]
    [InlineData("System.Collections.Generic.Dictionary`2", "Dictionary")]
    [InlineData("Shop.Audit`1+Line", "Line")]
    [InlineData("Shop.Entry`1[[System.Int32, System.Private.CoreLib, Version=8.0.0.0]]", "Entry")]
    public void Short_names_drop_the_namespace(string clrType, string expected) => Assert.Equal(expected, ClrModelMapping.ShortName(clrType));

    private static ForeignKeyExport Fk(string principal, string[] properties, string[] principalProperties, string? navigation) =>
        new(properties, principal, principalProperties, navigation, null, false);

    [Fact]
    public async Task Model_foreign_keys_become_relationships_between_the_mapped_tables()
    {
        _columns["AUFTRAG"] = ["AUFTRAG_ID", "BEARBEITER_ID"];
        _columns["MITARBEITER"] = ["ID"];
        _columns["V_AUFTRAG"] = ["AUFTRAG_ID", "BEARBEITER_ID"];
        var schema = await SchemaAsync(
            new TableSummary(Owner, "AUFTRAG", TableKind.Table), new TableSummary(Owner, "MITARBEITER", TableKind.Table),
            new TableSummary(Owner, "V_MITARBEITER", TableKind.View), new TableSummary(Owner, "V_AUFTRAG", TableKind.View));
        _columns["V_MITARBEITER"] = ["ID"];
        var auftrag = Entity("Shop.Auftrag", "AUFTRAG", Prop("AuftragId", "AUFTRAG_ID"), Prop("BearbeiterId", "BEARBEITER_ID"))
            with { View = "V_AUFTRAG", ForeignKeys = [Fk("Shop.Mitarbeiter", ["BearbeiterId"], ["Id"], "Bearbeiter"), Fk("Shop.Mitarbeiter", ["AuftragId"], ["Id"], null)] };
        // The principal is on a table and a view: relationships lead to its table.
        var mitarbeiter = Entity("Shop.Mitarbeiter", "MITARBEITER", Prop("Id", "ID")) with { View = "V_MITARBEITER" };

        var mapping = await ClrModelMapping.BuildAsync(Model(auftrag, mitarbeiter), schema, Ct);

        Assert.Equal(
            [
                ("Auftrag.Bearbeiter", "APP.V_AUFTRAG", "BEARBEITER_ID", "APP.MITARBEITER", "ID"),
                ("Auftrag.AuftragId", "APP.V_AUFTRAG", "AUFTRAG_ID", "APP.MITARBEITER", "ID"), // without navigation: named by its properties
                ("Auftrag.Bearbeiter", "APP.AUFTRAG", "BEARBEITER_ID", "APP.MITARBEITER", "ID"),
                ("Auftrag.AuftragId", "APP.AUFTRAG", "AUFTRAG_ID", "APP.MITARBEITER", "ID"),
            ],
            mapping.ForeignKeys.Select(f => (f.Name, f.From.ToString(), string.Join(",", f.FromColumns), f.To.ToString(), string.Join(",", f.ToColumns))));
        Assert.All(mapping.ForeignKeys, f => Assert.Equal(FkSource.ClrModel, f.Source));
    }

    [Fact]
    public async Task Columns_that_do_not_fit_their_property_are_listed_most_severe_first()
    {
        _typedColumns["KUNDEN"] =
        [
            Column("KUNDE_ID", "NUMBER", precision: 10, scale: 0, position: 1),
            Column("NAME", "VARCHAR2", 50, charSemantics: true, nullable: true, position: 2),
            Column("GESPERRT", "CHAR", 1, position: 3),
        ];
        _typedColumns["V_KUNDEN"] = [Column("NAME", "VARCHAR2", 50, charSemantics: true, nullable: true)];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "V_KUNDEN", TableKind.View));
        var kunde = Entity("Shop.Kunde", "KUNDEN",
            Prop("KundeId", "KUNDE_ID"),
            Prop("Name", "NAME", "string") with { MaxLength = 100 },
            Prop("Gesperrt", "GESPERRT", "bool"));
        var view = Entity("Shop.KundeView", null, Prop("Name", "NAME", "string") with { MaxLength = 100 }) with { View = "V_KUNDEN" };

        var mapping = await ClrModelMapping.BuildAsync(Model(kunde, view), schema, Ct);

        Assert.Equal(
            [
                ("Kunde", "GESPERRT", ColumnMismatchKind.Type, MismatchSeverity.Error),
                ("Kunde", "NAME", ColumnMismatchKind.Nullability, MismatchSeverity.Warning),
                ("Kunde", "NAME", ColumnMismatchKind.Length, MismatchSeverity.Warning),
                // The view is only read: no length, and its NULL is a hint.
                ("KundeView", "NAME", ColumnMismatchKind.Nullability, MismatchSeverity.Hint),
            ],
            mapping.ColumnMismatches.Select(m => (ClrModelMapping.ShortName(m.Entity.ClrType), m.Column.Name, m.Kind, m.Severity)));
        Assert.Equal(2, mapping.MismatchesOf(new TableRef(Owner, "KUNDEN"), "NAME").Count());
        Assert.Empty(mapping.MismatchesOf(new TableRef(Owner, "KUNDEN"), "KUNDE_ID"));
        Assert.Empty(mapping.Issues);
    }

    /// <summary>
    /// The export lists an inherited property with every derived type: each difference was in the report and its counts once per type.
    /// On a table of its own (one table per type) the derived type's column is another one.
    /// </summary>
    [Fact]
    public async Task A_difference_of_an_inherited_property_is_listed_once_per_table()
    {
        _typedColumns["FAHRZEUG"] = [Column("ID", "NUMBER", precision: 10, scale: 0), Column("NAME", "DATE", position: 2), Column("Farbe", "NUMBER", precision: 10, scale: 0, position: 3), Column("LADUNG", "DATE", position: 4)];
        _typedColumns["BOOT"] = [Column("NAME", "DATE")];
        var schema = await SchemaAsync(new TableSummary(Owner, "FAHRZEUG", TableKind.Table), new TableSummary(Owner, "BOOT", TableKind.Table));
        EntityExport Of(string name, string? baseType, params PropertyExport[] own) =>
            Entity(name, name == "Shop.Boot" ? "BOOT" : "FAHRZEUG", [Prop("Name", "NAME"), .. name == "Shop.Boot" ? Array.Empty<PropertyExport>() : [Prop("Farbe", "FARBE"), Prop("Baujahr", "BAUJAHR")], .. own])
                with { BaseType = baseType, PrimaryKey = ["Name"], OtherColumns = name == "Shop.Boot" ? null : [new("Masse.Breite", "BREITE")] };

        var mapping = await ClrModelMapping.BuildAsync(Model(
            Of("Shop.Auto", "Shop.Fahrzeug"), Of("Shop.Boot", "Shop.Fahrzeug"), Of("Shop.Fahrzeug", null), Of("Shop.Lkw", "Shop.Fahrzeug", Prop("Ladung", "LADUNG")),
            Of("Shop.Tankwagen", "Shop.Lkw", Prop("Ladung", "LADUNG"))), schema, Ct);

        Assert.Equal([("Shop.Boot", "Name"), ("Shop.Fahrzeug", "Name"), ("Shop.Lkw", "Ladung")], mapping.ColumnMismatches.Select(m => (m.Entity.Name, m.Property.Name)));
        Assert.Equal([("Shop.Fahrzeug", "Farbe"), ("Shop.Fahrzeug", "Baujahr"), ("Shop.Fahrzeug", "Masse.Breite")],
            mapping.Issues.Where(i => i.Kind != MappingIssueKind.ColumnWithoutProperty).Select(i => (i.Entity, i.Property)));
        Assert.Equal(["Shop.Fahrzeug", "Shop.Auto", "Shop.Lkw", "Shop.Tankwagen"],
            mapping.EntitiesOf(new TableRef(Owner, "FAHRZEUG")).Where(e => e.Properties.ContainsKey("NAME")).Select(e => e.Entity.Name)); // still mapped there
    }

    [Fact]
    public async Task Owned_links_and_relationships_over_unmapped_properties_are_left_out()
    {
        _columns["KUNDEN"] = ["ID", "STRASSE", "ADRESSE_ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table));
        var owned = Entity("Shop.Adresse", "KUNDEN", Prop("KundeId", "ID"), Prop("Strasse", "STRASSE", "string"))
            with { IsOwned = true, ForeignKeys = [Fk("Shop.Kunde", ["KundeId"], ["Id"], null)] };
        var kunde = Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID"), Prop("Email", "EMAIL", "string"))
            with { ForeignKeys = [Fk("Shop.Gone", ["Id"], ["Id"], "Gone"), Fk("Shop.Kunde", ["Email"], ["Id"], "Self")] };

        var mapping = await ClrModelMapping.BuildAsync(Model(owned, kunde), schema, Ct);

        Assert.Empty(mapping.ForeignKeys);
    }

    /// <summary>
    /// Deep review 3.84.0 relations, A2: an owned type used twice brought two relationships of one name – the record diagram threw, and the
    /// query designer joined the delivery address over the column of the billing one.
    /// </summary>
    [Fact]
    public async Task Relationships_of_an_owned_type_used_twice_have_names_of_their_own()
    {
        _columns["KUNDEN"] = ["ID", "LIEFER_LAND_ID", "RE_LAND_ID"];
        _columns["LAND"] = ["ID"];
        var schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "LAND", TableKind.Table));
        EntityExport Address(string column) => Entity("Shop.Adresse", "KUNDEN", Prop("LandId", column))
            with { IsOwned = true, ForeignKeys = [Fk("Shop.Land", ["LandId"], ["Id"], "Land")] };

        var mapping = await ClrModelMapping.BuildAsync(Model(
            Address("LIEFER_LAND_ID"), Address("RE_LAND_ID"), Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")), Entity("Shop.Land", "LAND", Prop("Id", "ID"))), schema, Ct);

        Assert.Equal(["Adresse.Land (LIEFER_LAND_ID)", "Adresse.Land (RE_LAND_ID)"], mapping.ForeignKeys.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, mapping.ForeignKeys.Select(FerretSharp.Core.Relations.RelationGraph.KeyOf).Distinct().Count());

        // The same column to two tables: the target tells them apart (code review of R30).
        _columns["REGION"] = ["ID"];
        schema = await SchemaAsync(new TableSummary(Owner, "KUNDEN", TableKind.Table), new TableSummary(Owner, "LAND", TableKind.Table), new TableSummary(Owner, "REGION", TableKind.Table));
        mapping = await ClrModelMapping.BuildAsync(Model(
            Address("LIEFER_LAND_ID"), Address("LIEFER_LAND_ID") with { ForeignKeys = [Fk("Shop.Region", ["LandId"], ["Id"], "Land")] }, Entity("Shop.Kunde", "KUNDEN", Prop("Id", "ID")),
            Entity("Shop.Land", "LAND", Prop("Id", "ID")), Entity("Shop.Region", "REGION", Prop("Id", "ID"))), schema, Ct);
        Assert.Equal(["Adresse.Land (LIEFER_LAND_ID) (LAND)", "Adresse.Land (LIEFER_LAND_ID) (REGION)"], mapping.ForeignKeys.Select(f => f.Name).Order(StringComparer.Ordinal));
    }
}
