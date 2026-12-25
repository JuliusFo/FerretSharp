using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Integration.Tests;

public class SynonymTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string Other = SynonymSchema.OtherOwner;

    private OracleSession? _session;
    private string _owner = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OracleSchemaReader Reader => new(_session!);

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        var connectionString = oracle.RequireConnectionString();
        await SampleSchema.EnsureCreatedAsync(connectionString, Ct); // KUNDEN must exist for the public synonym
        await SynonymSchema.EnsureCreatedAsync(connectionString, Ct);
        Assert.SkipUnless(SynonymSchema.Available, SynonymSchema.UnavailableReason ?? "Synonym schema not created.");

        _owner = profile.EffectiveSchema;
        _session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Synonym tests"), Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }
    }

    [Fact]
    public async Task Lists_accessible_synonym_targets_in_other_schemas_only()
    {
        var targets = await Reader.GetSynonymTargetsAsync(_owner, Ct);
        var bySynonym = targets.Tables.ToDictionary(t => t.DisplayName);

        Assert.Equal(new TableSummary(Other, "PRODUKT", TableKind.Table, new SynonymInfo(_owner, "S_PRODUKT")), bySynonym["S_PRODUKT"]);
        Assert.Equal(new TableSummary(Other, "KATEGORIE", TableKind.Table, new SynonymInfo("PUBLIC", "FERRET_KATEGORIE")), bySynonym["FERRET_KATEGORIE"]);
        Assert.Equal(TableKind.View, bySynonym["S_V_PRODUKT"].Kind);

        Assert.DoesNotContain("FERRET_KUNDEN", bySynonym.Keys); // points into the own schema
        Assert.DoesNotContain("FERRET_GEHEIM", bySynonym.Keys); // no SELECT grant
        Assert.DoesNotContain("DUAL", bySynonym.Keys);          // Oracle-maintained target
        Assert.All(targets.Tables, t => Assert.NotEqual(_owner, t.Owner));
    }

    [Fact]
    public async Task Schema_cache_merges_synonyms_and_loads_foreign_keys_of_other_schemas()
    {
        var cache = new SchemaCache(Reader, _owner);

        await cache.LoadAsync(Ct);

        var view = Assert.Single(cache.Tables, t => t.Ref == new TableRef(Other, "V_PRODUKT"));
        Assert.Equal("S_V_PRODUKT", view.DisplayName); // private wins over FERRET_V_PRODUKT
        Assert.Single(cache.Tables, t => t.Ref == new TableRef(_owner, "KUNDEN"));
        Assert.Equal("KUNDEN", cache.Find(new TableRef(_owner, "KUNDEN"))!.DisplayName);

        var fk = Assert.Single(cache.OutgoingOf(new TableRef(Other, "PRODUKT")));
        Assert.Equal(new TableRef(Other, "KATEGORIE"), fk.To);
    }

    [Fact]
    public async Task Synonyms_on_an_object_come_private_first_then_public()
    {
        var synonyms = await Reader.GetSynonymsAsync(new TableRef(Other, "V_PRODUKT"), Ct);

        Assert.Equal([new SynonymInfo(_owner, "S_V_PRODUKT"), new SynonymInfo("PUBLIC", "FERRET_V_PRODUKT")], synonyms);
    }

    /// <summary>WP-68, measured against Oracle 23: a dropped target leaves the synonym INVALID, one without a grant VALID.</summary>
    [Fact]
    public async Task Schema_synonyms_say_whether_their_target_is_there()
    {
        var synonyms = (await Reader.GetSchemaSynonymsAsync(_owner, Ct)).ToDictionary(s => s.Name);

        Assert.Equal(new SchemaSynonym(_owner, "S_PRODUKT", Other, "PRODUKT", null, "TABLE", SynonymTargetState.Ok), synonyms["S_PRODUKT"]);
        Assert.Equal(SynonymTargetState.Missing, synonyms["S_WEG"].State);
        Assert.Equal(SynonymTargetState.Missing, synonyms["S_NIEMAND"].State);
        Assert.Equal(SynonymTargetState.MissingOrNoAccess, synonyms["S_GEHEIM"].State);
        Assert.Equal((SynonymTargetState.DbLink, $"{Other}.PRODUKT@FERRET_LINK"), (synonyms["S_LINK"].State, synonyms["S_LINK"].Target));
        Assert.DoesNotContain("FERRET_KATEGORIE", synonyms.Keys); // public
        if (SampleSchema.HasMaterializedView)
        {
            Assert.Equal(("MATERIALIZED VIEW", SynonymTargetState.Ok), (synonyms["S_MV_UMSATZ"].TargetType, synonyms["S_MV_UMSATZ"].State));
        }
    }

    [Theory]
    [InlineData(null, "KUNDEN", "TABLE")]
    [InlineData(null, "S_PRODUKT", "SYNONYM")]
    [InlineData(null, "FS_FREIER_NAME", null)]
    [InlineData("PUBLIC", "FERRET_KATEGORIE", "SYNONYM")]
    [InlineData("PUBLIC", "KUNDEN", null)] // a public synonym may be named like a table
    public async Task A_name_is_taken_by_any_object_of_the_synonym_s_namespace(string? owner, string name, string? taken) =>
        Assert.Equal(taken, await Reader.GetNameTakenAsync(owner ?? _owner, name, Ct));

    /// <summary>What a query can read, listed or not (deep review 3.84.0 clr-model, MD9): without a grant or a target it cannot.</summary>
    [Fact]
    public async Task Existing_names_are_what_a_query_can_read()
    {
        TableRef[] own = [.. new[] { "KUNDEN", "S_PRODUKT", "FERRET_KATEGORIE", "FERRET_KUNDEN", "S_LINK", "S_GEHEIM", "S_WEG", "FS_FREIER_NAME" }.Select(n => new TableRef(_owner, n))];
        TableRef[] others = [new(Other, "PRODUKT"), new(Other, "V_PRODUKT"), new(Other, "GEHEIM"), .. Enumerable.Range(0, 1200).Select(i => new TableRef(Other, "FEHLT_" + i))];

        var existing = await Reader.GetExistingAsync([.. own, .. others], Ct);

        Assert.Equal(
            new ExistingName[]
            {
                new(new(_owner, "KUNDEN"), null), new(new(_owner, "S_PRODUKT"), new(Other, "PRODUKT")), new(new("PUBLIC", "FERRET_KATEGORIE"), new(Other, "KATEGORIE")),
                new(new("PUBLIC", "FERRET_KUNDEN"), new(_owner, "KUNDEN")), new(new(_owner, "S_LINK"), null), new(new(Other, "PRODUKT"), null), new(new(Other, "V_PRODUKT"), null),
            }.ToHashSet(),
            existing.ToHashSet());
        Assert.Equal(7, existing.Count);

        // One statement asks for several schemas (code review of R21, 4): what is there under the other's name was not asked for.
        Assert.Empty(await Reader.GetExistingAsync([new(_owner, "V_PRODUKT"), new(Other, "KUNDEN")], Ct));
    }

    [Fact]
    public async Task A_synonym_is_created_and_dropped_through_the_schema_path_and_a_missing_privilege_is_ORA_01031()
    {
        var synonym = new SynonymInfo(_owner, "S_WP68_KATEGORIE");
        var target = new TableRef(Other, "KATEGORIE");

        await _session!.ExecuteDdlAsync(Core.Ddl.SynonymDdl.Create(synonym, target).Sql, Ct);
        Assert.Contains(synonym, await Reader.GetSynonymsAsync(target, Ct));

        await _session.ExecuteDdlAsync(Core.Ddl.SynonymDdl.Drop(synonym).Sql, Ct);
        Assert.DoesNotContain(synonym, await Reader.GetSynonymsAsync(target, Ct));

        var refused = await Assert.ThrowsAsync<Core.Connections.DatabaseException>(() =>
            _session.ExecuteDdlAsync(Core.Ddl.SynonymDdl.Create(new SynonymInfo("PUBLIC", "FS_WP68"), target).Sql, Ct));
        Assert.Equal("ORA-01031", refused.ErrorCode);
    }

    [Fact]
    public async Task Details_and_data_are_read_from_the_real_object()
    {
        var produkt = new TableSummary(Other, "PRODUKT", TableKind.Table, new SynonymInfo(_owner, "S_PRODUKT"));
        var details = await Reader.GetDetailsAsync(produkt, Ct);
        Assert.Equal(["ID", "NAME", "KATEGORIE_ID"], details.Columns.Select(c => c.Name));
        Assert.Equal(["ID"], details.PrimaryKey);

        var page = await new OracleDataAccess(_session!).ReadPageAsync(details, [FilterCondition.Of("NAME", FilterOperator.Equals, "Hammer")], [], new PageSpec(0, 10), Ct);
        Assert.Equal(10m, Assert.Single(page.Rows).Values[0]);
    }
}
