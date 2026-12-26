using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// Relation filters (WP-80) against Oracle: "has" and "has none" split the table without loss – over a NULL foreign key, a missing
/// parent, a composite key –, and the LINQ of the sample project (EF Core 8 with the Oracle provider) finds the grid's rows.
/// The tables are the sample model's under names of our own (<c>RL_…</c>), with an orphan the model does not expect.
/// </summary>
public sealed class LinqRelationFilterTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private const string Prefix = "RL_";

    private static readonly string[] Setup =
    [
        "CREATE TABLE RL_KUNDEN (KUNDE_ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(100 CHAR) NOT NULL, UMSATZ NUMBER(12,2))",
        "CREATE TABLE RL_MITARBEITER (ID NUMBER(10) PRIMARY KEY, BEZEICHNUNG VARCHAR2(100 CHAR) NOT NULL, ERSTELLT_AM DATE, AKTIV NUMBER(1))",
        // KUNDE_ID and BEARBEITER_ID without a constraint: both hold an orphan (99).
        "CREATE TABLE RL_AUFTRAG (AUFTRAG_ID NUMBER(10) PRIMARY KEY, KUNDE_ID NUMBER(10) NOT NULL, STATUS VARCHAR2(20) NOT NULL, BEARBEITER_ID NUMBER(10))",
        "CREATE TABLE RL_AUFTRAG_POSITION (AUFTRAG_ID NUMBER(10) NOT NULL REFERENCES RL_AUFTRAG, POS_NR NUMBER(4) NOT NULL, MENGE NUMBER, PRIMARY KEY (AUFTRAG_ID, POS_NR))",
        "CREATE TABLE RL_LIEFERUNG (ID NUMBER(10) PRIMARY KEY, AUFTRAG_ID NUMBER(10), POS_NR NUMBER(4), FOREIGN KEY (AUFTRAG_ID, POS_NR) REFERENCES RL_AUFTRAG_POSITION)",
        "INSERT INTO RL_KUNDEN VALUES (1, 'Meier', 1000)",
        "INSERT INTO RL_KUNDEN VALUES (2, 'Schulz', NULL)",
        "INSERT INTO RL_KUNDEN VALUES (3, 'Ohne', 9000)",
        "INSERT INTO RL_MITARBEITER VALUES (1, 'Anna', DATE '2026-01-01', 1)",
        "INSERT INTO RL_MITARBEITER VALUES (2, 'Bert', NULL, NULL)",
        "INSERT INTO RL_AUFTRAG VALUES (1, 1, 'OFFEN', 1)",
        "INSERT INTO RL_AUFTRAG VALUES (2, 1, 'VERSANDT', NULL)",
        "INSERT INTO RL_AUFTRAG VALUES (3, 2, 'OFFEN', 2)",
        "INSERT INTO RL_AUFTRAG VALUES (4, 2, 'STORNIERT', 99)",
        "INSERT INTO RL_AUFTRAG VALUES (5, 99, 'OFFEN', 1)",
        "INSERT INTO RL_AUFTRAG_POSITION VALUES (1, 1, 5)",
        "INSERT INTO RL_AUFTRAG_POSITION VALUES (1, 2, NULL)",
        "INSERT INTO RL_AUFTRAG_POSITION VALUES (3, 1, 50)",
        "INSERT INTO RL_AUFTRAG_POSITION VALUES (5, 1, 1)",
        "INSERT INTO RL_LIEFERUNG VALUES (1, 1, 2)",
        "INSERT INTO RL_LIEFERUNG VALUES (2, 3, NULL)", // a composite key with one NULL references nothing
        "COMMIT",
    ];

    private readonly Dictionary<string, TableDetails> _tables = [];
    private OracleSession? _session;
    private OracleDataAccess _data = null!;
    private string _owner = "";
    private ILinqConsole? _console;
    private ClrModelMapping? _mapping;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        _owner = profile.EffectiveSchema;
        await Gate.WaitAsync(Ct);
        try
        {
            if (!_created)
            {
                await using var connection = new OracleConnection(oracle.RequireConnectionString());
                await connection.OpenAsync(Ct);
                foreach (var statement in Setup)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = statement;
                    await command.ExecuteNonQueryAsync(Ct);
                }

                _created = true;
            }
        }
        finally
        {
            Gate.Release();
        }

        _session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Relation filters"), Ct);
        _data = new OracleDataAccess(_session);
        var reader = new OracleSchemaReader(_session);
        foreach (var name in new[] { "KUNDEN", "MITARBEITER", "AUFTRAG", "AUFTRAG_POSITION", "LIEFERUNG" })
        {
            _tables[name] = await reader.GetDetailsAsync(new TableSummary(_owner, Prefix + name, TableKind.Table), Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_console is not null)
        {
            await _console.DisposeAsync();
        }

        if (_session is not null)
        {
            await _session.DisposeAsync();
        }
    }

    /// <summary>The relationships by a short name; <paramref name="prefix"/> as the grid's tables are named, without as the model's.</summary>
    private ForeignKeyInfo Relation(string name, string prefix)
    {
        ForeignKeyInfo Fk(string from, string[] fromColumns, string to, string[] toColumns, bool enforced) =>
            new(name, new(_owner, prefix + from), fromColumns, new(_owner, prefix + to), toColumns, enforced ? FkSource.Declared : FkSource.ClrModel) { Enforced = enforced };
        return name switch
        {
            "customer" => Fk("AUFTRAG", ["KUNDE_ID"], "KUNDEN", ["KUNDE_ID"], enforced: false),
            "clerk" => Fk("AUFTRAG", ["BEARBEITER_ID"], "MITARBEITER", ["ID"], enforced: false),
            "order" => Fk("AUFTRAG_POSITION", ["AUFTRAG_ID"], "AUFTRAG", ["AUFTRAG_ID"], enforced: true),
            _ => Fk("LIEFERUNG", ["AUFTRAG_ID", "POS_NR"], "AUFTRAG_POSITION", ["AUFTRAG_ID", "POS_NR"], enforced: true),
        };
    }

    /// <summary>A path as text: <c>customer</c> to the parent, <c>*order</c> to the children.</summary>
    private FilterCondition Filter(string root, RelationMatch match, string path, FilterCondition[] conditions, string prefix) =>
        FilterCondition.Over(new(match, [.. path.Split('/').Select(s =>
            RelationFilterStep.Of(Relation(s.TrimStart('*'), prefix), s.StartsWith('*'), new(_owner, prefix + root)))], conditions));

    private async Task<int[]> GridAsync(string root, FilterCondition filter)
    {
        var related = new RelatedTables(_tables.Values.ToDictionary(t => t.Table.Ref).GetValueOrDefault);
        var page = await _data.ReadPageAsync(_tables[root], RowFilter.Of([filter]).With(related), [], new PageSpec(0, 100), Ct);
        return [.. page.Rows.Select(r => Convert.ToInt32(r.Values[0]))];
    }

    private static FilterCondition Of(string column, FilterOperator op, params string[] values) => FilterCondition.Of(column, op, values);

    private static FilterCondition Not(string column, FilterOperator op, params string[] values) => Of(column, op, values) with { Group = new(1, FilterGroupKind.None) };

    /// <summary>Root, path, conditions, the first column of the rows that have a match.</summary>
    public static TheoryData<string, string, FilterCondition[], int[]> Paths => new()
    {
        { "KUNDEN", "*customer", [], [1, 2] },
        { "KUNDEN", "*customer", [Of("STATUS", FilterOperator.Equals, "VERSANDT")], [1] },
        { "KUNDEN", "*customer/*order", [Of("MENGE", FilterOperator.Gte, "5")], [1, 2] },
        { "KUNDEN", "*customer/*order", [Of("MENGE", FilterOperator.Gte, "5"), Of("MENGE", FilterOperator.Lt, "10")], [1] },
        { "KUNDEN", "*customer/clerk", [Of("BEZEICHNUNG", FilterOperator.Equals, "Bert")], [2] },
        { "KUNDEN", "*customer/*order/*delivery", [], [1] },
        { "AUFTRAG", "customer", [], [1, 2, 3, 4] }, // not the orphan
        { "AUFTRAG", "customer", [Of("UMSATZ", FilterOperator.IsNull)], [3, 4] },
        { "AUFTRAG", "clerk", [], [1, 3, 5] }, // neither NULL nor the orphan
        { "AUFTRAG", "clerk", [Of("ERSTELLT_AM", FilterOperator.IsNull)], [3] },
        { "AUFTRAG", "clerk", [Of("ERSTELLT_AM", FilterOperator.Lt, "2026-06-01")], [1, 5] },
        { "AUFTRAG", "clerk", [Not("ERSTELLT_AM", FilterOperator.Lt, "2026-06-01")], [3] },
        { "AUFTRAG", "clerk", [Of("AKTIV", FilterOperator.Equals, "1")], [1, 5] }, // NULL in the column, the model's bool is not nullable
        { "AUFTRAG", "clerk", [Not("AKTIV", FilterOperator.Equals, "1")], [3] },
        { "AUFTRAG", "clerk", [Of("AKTIV", FilterOperator.NotEquals, "1")], [3] },
        { "AUFTRAG", "*order", [Of("MENGE", FilterOperator.IsNull)], [1] },
        { "AUFTRAG_POSITION", "order", [Of("STATUS", FilterOperator.NotEquals, "OFFEN")], [] },
        { "AUFTRAG_POSITION", "order/clerk", [Of("ERSTELLT_AM", FilterOperator.IsNull)], [3] },
    };

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Has_and_has_none_split_the_table(string root, string path, FilterCondition[] conditions, int[] expected)
    {
        var all = (await _data.ReadPageAsync(_tables[root], RowFilter.None, [], new PageSpec(0, 100), Ct)).Rows.Select(r => Convert.ToInt32(r.Values[0])).ToArray();

        var has = await GridAsync(root, Filter(root, RelationMatch.Has, path, conditions, Prefix));
        var none = await GridAsync(root, Filter(root, RelationMatch.HasNone, path, conditions, Prefix));

        Assert.Equal(expected, has.Distinct().Order());
        Assert.Equal(all.Order(), has.Concat(none).Order());
    }

    /// <summary>
    /// "customer" is required in the model without a constraint: its negation stays out as a comment (the orphan would be missing),
    /// everything else has to find what the grid finds. LIEFERUNG has no entity.
    /// </summary>
    [Fact]
    public async Task Linq_finds_the_rows_the_grid_finds()
    {
        await StartConsoleAsync(); // one for all paths: each start costs seconds
        var details = _tables.ToDictionary(t => new TableRef(_owner, t.Key), t => Renamed(t.Key, t.Value));
        var graph = new RelationGraph(new[] { "customer", "clerk", "order", "delivery" }.Select(r => Relation(r, "")));
        var relations = new LinqRelations(_mapping!, new(details.GetValueOrDefault), new(graph.ParentsOf, graph.ChildrenOf));
        var findings = new List<string>();
        foreach (var (root, path, conditions, _) in Paths.Select(p => p.Data))
        {
            foreach (var match in new[] { RelationMatch.Has, RelationMatch.HasNone })
            {
                var presentation = TablePresentation.Create(details[new(_owner, root)], _mapping, ClrNameDisplay.Beside);
                var linq = LinqFilter.Build(presentation, [Filter(root, match, path, conditions, "")], LinqFilter.Source(presentation), relations);
                var staysOut = path.Contains("delivery", StringComparison.Ordinal)
                               || match == RelationMatch.HasNone && path.StartsWith("customer", StringComparison.Ordinal);
                if (staysOut != linq.Warnings.Count > 0)
                {
                    findings.Add($"{root} {match} {path}: {linq.Text}");
                }

                if (staysOut)
                {
                    continue;
                }

                var result = await _console!.RunAsync($"return await {linq.Text}.Select(e => e.{(root == "KUNDEN" ? "KundeId" : "AuftragId")}).ToListAsync(ct);", "", Ct);
                if (result.HasErrors || result.Exception is not null || result.Commands.Count != 1)
                {
                    findings.Add($"{linq.Text}\n{string.Join("\n", result.Diagnostics)}\n{result.Exception}");
                    continue;
                }

                var query = LinqStatements.ToQuery(result.Commands[0]);
                var sql = _tables.Keys.Aggregate(query.Sql, (text, name) => text.Replace($"\"{name}\"", $"\"{Prefix}{name}\"", StringComparison.Ordinal));
                var ef = (await _data.ReadSqlAsync(query with { Sql = sql }, 0, 100, Ct)).Rows.Select(r => Convert.ToInt32(r[0])).Order().ToList();
                var grid = (await GridAsync(root, Filter(root, match, path, conditions, Prefix))).Order().ToList();
                if (!grid.SequenceEqual(ef))
                {
                    findings.Add($"{linq.Text}\n{sql}\ngrid: {string.Join(", ", grid)}\nEF: {string.Join(", ", ef)}");
                }
            }
        }

        Findings.AssertNone(findings);
    }

    private static TableDetails Renamed(string name, TableDetails details) => details with { Table = details.Table with { Name = name } };

    /// <summary>The sample project's console and its model, mapped onto the tables of this test under the model's names.</summary>
    private async Task StartConsoleAsync()
    {
        var link = ModelHostTests.SampleLink(); // skips without the .NET 8 runtime
        var model = (await ModelHostTests.Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct)).Model!;
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(_owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[.. _tables.Select(t => Renamed(t.Key, t.Value).Table)]);
        reader.GetSynonymTargetsAsync(_owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetColumnsAsync(_owner, Arg.Any<CancellationToken>())
            .Returns((IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)_tables.ToDictionary(t => t.Key, t => t.Value.Columns));
        var schema = new SchemaCache(reader, _owner);
        await schema.LoadAsync(Ct);
        _mapping = await ClrModelMapping.BuildAsync(model, schema, Ct);
        _console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);
    }
}
