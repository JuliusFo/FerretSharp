using FerretSharp.Core.Audit;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// Matrix → proposal → run → matrix over real tables (review 3.83.0 schema-compare-audit, C7: a hand-made comparison stood in
/// for the first step): two schemas that differ in keys, their indexes, checks, defaults and foreign keys, the proposal run
/// through the schema path, and nothing left to run. And what a user with SELECT grants alone sees.
/// </summary>
public sealed class SchemaCompareRulesTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string Reference = "CMP_REF";
    private const string Target = "CMP_TGT";
    private const string Reader = "CMP_READ";
    private const string Password = "Compare_1";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // As SYSTEM.
    private static readonly string[] Users =
    [
        .. new[] { Reference, Target }.SelectMany(user => new[]
        {
            $"CREATE USER {user} IDENTIFIED BY \"{Password}\" QUOTA UNLIMITED ON users",
            $"GRANT CREATE SESSION, CREATE TABLE, CREATE VIEW, CREATE SEQUENCE, CREATE TRIGGER, CREATE MATERIALIZED VIEW TO {user}",
        }),
        $"CREATE USER {Reader} IDENTIFIED BY \"{Password}\"",
        $"GRANT CREATE SESSION TO {Reader}",
    ];

    private static string[] Tables(bool reference)
    {
        string If(string there, string here) => reference ? there : here;
        return
        [
            "CREATE SEQUENCE SEQ_NR",
            // The key grows by a column, and with it the foreign key on it.
            $"CREATE TABLE AUFTRAG (ID NUMBER NOT NULL, NR NUMBER NOT NULL, LFD NUMBER DEFAULT SEQ_NR.NEXTVAL, CONSTRAINT PK_AUFTRAG PRIMARY KEY ({If("ID, NR", "ID")}))",
            $"CREATE TABLE POSITION (ID NUMBER NOT NULL, NR NUMBER NOT NULL, CONSTRAINT FK_POSITION FOREIGN KEY ({If("ID, NR", "ID")}) REFERENCES AUFTRAG ({If("ID, NR", "ID")}))",
            // An index of its own, made before the key; only the state of the key differs.
            "CREATE TABLE EIGEN (ID NUMBER NOT NULL)",
            "CREATE UNIQUE INDEX UX_EIGEN ON EIGEN (ID)",
            $"ALTER TABLE EIGEN ADD CONSTRAINT PK_EIGEN PRIMARY KEY (ID) {If("ENABLE NOVALIDATE", "")}",
            // A key on a plain, wider index, missing in the target.
            "CREATE TABLE BREIT (A NUMBER NOT NULL, B NUMBER)",
            .. reference ? ["CREATE INDEX IX_BREIT ON BREIT (A, B)", "ALTER TABLE BREIT ADD CONSTRAINT PK_BREIT PRIMARY KEY (A)"] : Array.Empty<string>(),
            // A check that replaces another of its name; the same check and index under other names.
            $"CREATE TABLE MENGE (N NUMBER, M NUMBER, CONSTRAINT CK_MENGE CHECK (N > {If("0", "-1")}), CONSTRAINT {If("CK_M_REF", "CK_M_TGT")} CHECK (M > 0))",
            $"CREATE INDEX {If("IX_M_REF", "IX_M_TGT")} ON MENGE (M)",
            "INSERT INTO MENGE VALUES (1, 1)",
            // Rules the column does not show; a reverse index of a key; a visibility.
            "CREATE TABLE REGEL (A NUMBER, B NUMBER NOT NULL, C NUMBER)",
            .. reference ? ["ALTER TABLE REGEL MODIFY (A NOT NULL ENABLE NOVALIDATE)"] : Array.Empty<string>(),
            $"ALTER TABLE REGEL ADD CONSTRAINT PK_REGEL PRIMARY KEY (B) {If("USING INDEX (CREATE UNIQUE INDEX PK_REGEL ON REGEL (B) INVISIBLE)", "")}",
            // The name of the key's index is another index in the target: that one first, the key with the next run (code review R19, 7).
            "CREATE TABLE NAMEN (A NUMBER NOT NULL, B NUMBER NOT NULL, C NUMBER)",
            $"CREATE {If("UNIQUE INDEX IX_NAMEN ON NAMEN (A, B)", "INDEX IX_NAMEN ON NAMEN (C)")}",
            .. reference ? ["ALTER TABLE NAMEN ADD CONSTRAINT PK_NAMEN PRIMARY KEY (A, B)"] : Array.Empty<string>(),
            // A log of a materialized view is no table to create elsewhere.
            .. reference ? ["CREATE MATERIALIZED VIEW LOG ON REGEL"] : Array.Empty<string>(),
        ];
    }

    public async ValueTask InitializeAsync()
    {
        var connectionString = oracle.RequireConnectionString();
        await Gate.WaitAsync(Ct);
        try
        {
            if (_created)
            {
                return;
            }

            await ExecuteAsync(SystemOf(connectionString), Users);
            await ExecuteAsync(As(connectionString, Reference), Tables(reference: true));
            await ExecuteAsync(As(connectionString, Target), Tables(reference: false));
            _created = true;
        }
        finally
        {
            Gate.Release();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string As(string connectionString, string user) => new OracleConnectionStringBuilder(connectionString) { UserID = user, Password = Password }.ConnectionString;

    private static string SystemOf(string connectionString) => new OracleConnectionStringBuilder(connectionString) { UserID = "system" }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, IEnumerable<string> statements)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
            }
            catch (OracleException ex)
            {
                throw new InvalidOperationException($"{ex.Message}\n{sql}", ex);
            }
        }
    }

    private async Task<OracleSession> SessionAsync(string user)
    {
        var (profile, _) = oracle.RequireProfile();
        return await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile with { User = user, DefaultSchema = null }, Password), new SessionContext("FerretSharp", "Compare tests"), Ct);
    }

    [Fact]
    public async Task Every_proposed_statement_runs_and_leaves_nothing_to_run()
    {
        await using var reference = await SessionAsync(Reference);
        await using var target = await SessionAsync(Target);
        async Task<SchemaComparison> CompareAsync() => SchemaDiff.Compare(
            [await new OracleSchemaReader(reference).ReadSnapshotAsync(Reference, null, Ct), await new OracleSchemaReader(target).ReadSnapshotAsync(Target, null, Ct)],
            new CompareOptions(Reference: 0));

        var before = await CompareAsync();
        Assert.DoesNotContain(before.Objects, o => o.Name.StartsWith("MLOG$", StringComparison.Ordinal)); // A17
        Assert.DoesNotContain(before.Objects.Single(o => o.Name == "AUFTRAG").Children, c => c.Name == "LFD" && c.Differs); // "CMP_REF"."SEQ_NR" (A11)
        Assert.DoesNotContain(before.Objects.Single(o => o.Name == "MENGE").Children, c => c.Name.StartsWith("CK_M_", StringComparison.Ordinal) && c.Differs); // A10
        Assert.All(before.Sides, s => Assert.False(s.Partial));

        async Task<SchemaComparison> RunAsync(SchemaComparison comparison)
        {
            var proposal = SchemaDdl.Align(comparison, 0, 1, comparison.Objects.Where(o => o.HasDifferences).ToList());
            foreach (var step in proposal.Steps.Where(s => s.IsExecutable))
            {
                try
                {
                    await target.ExecuteDdlAsync(step.Sql, Ct); // the schema path, as "Run" takes it
                }
                catch (DatabaseException ex)
                {
                    Assert.Fail($"{ex.Message}\n{step.Sql}\n\n{proposal.Script}");
                }
            }

            return await CompareAsync();
        }

        var once = await RunAsync(before);
        Assert.Equal(["NAMEN"], once.Objects.Where(o => o.HasDifferences).Select(o => o.Name)); // its index is there now, the key takes it
        var after = await RunAsync(once);
        var left = SchemaDdl.Align(after, 0, 1, after.Objects.Where(o => o.HasDifferences).ToList());
        Assert.True(left.Steps.All(s => !s.IsExecutable), left.Script);
        Assert.DoesNotContain(after.Objects, o => o.HasDifferences);

        var breit = await new OracleSchemaReader(target).GetIndexesAsync(new TableRef(Target, "BREIT"), Ct);
        Assert.Equal("IX_BREIT", Assert.Single(breit).Name); // the key brought its index along and made none of its own (A6)
    }

    /// <summary>A13, A12, A30: what the reader of a production schema may not see is said, not taken for missing.</summary>
    [Fact]
    public async Task A_user_with_select_grants_alone_sees_part_of_it_and_the_trigger_only_half()
    {
        var connectionString = oracle.RequireConnectionString();
        await ExecuteAsync(As(connectionString, Reference),
        [
            "CREATE TABLE LESEN (ID NUMBER PRIMARY KEY, NR NUMBER)",
            "CREATE TABLE VERBORGEN (ID NUMBER PRIMARY KEY)",
            "ALTER TABLE LESEN ADD CONSTRAINT FK_LESEN FOREIGN KEY (NR) REFERENCES VERBORGEN (ID)",
        ]);
        var profile = oracle.RequireProfile().Profile with { User = Reference, DefaultSchema = null };
        await using (var owner = await new OracleDatabaseConnector().OpenAsync(profile, Password, "Compare tests", Ct))
        {
            var schema = new SchemaCache(owner.Schema, Reference);
            await schema.LoadAsync(Ct);
            var table = schema.Find(new TableRef(Reference, "LESEN"))!;
            var plan = AuditPlanner.Plan(AuditTemplates.Default, table.Ref, (await schema.GetDetailsAsync(table, Ct)).Columns, AuditState.None, Core.Design.DataFacts.None);
            foreach (var step in plan.Steps)
            {
                await owner.Editor.ExecuteDdlAsync(step.Sql, Ct);
            }
        }

        await ExecuteAsync(As(connectionString, Reference), [$"GRANT SELECT ON LESEN TO {Reader}", $"GRANT SELECT ON AUDIT_LESEN TO {Reader}"]);

        await using var reader = await new OracleDatabaseConnector().OpenAsync(profile with { User = Reader, DefaultSchema = Reference }, Password, "Compare tests", Ct);
        var snapshot = await reader.Schema.ReadSnapshotAsync(Reference, null, Ct);
        Assert.True(snapshot.Partial);
        Assert.DoesNotContain(snapshot.Objects, o => o.Name == "VERBORGEN");
        var foreignKey = snapshot.Objects.Single(o => o.Name == "LESEN").Constraints.Single(c => c.Type == ConstraintType.ForeignKey);
        Assert.True(foreignKey.IsUnresolved);

        var seen = new SchemaCache(reader.Schema, Reference);
        await seen.LoadAsync(Ct);
        var lesen = seen.Find(new TableRef(Reference, "LESEN"))!;
        var state = await AuditLoader.LoadAsync(seen, AuditTemplates.Default.NamesFor(lesen.Ref), Ct);
        Assert.True(state.Trigger is { StateHidden: true, Enabled: true });
        Assert.Equal(AuditHealth.Unknown, AuditStatus.Of(AuditTemplates.Default, lesen.Ref, (await seen.GetDetailsAsync(lesen, Ct)).Columns, state).Health);
    }

    /// <summary>C10: a query beyond what a LONG is read to is known to be cut.</summary>
    [Fact]
    public async Task A_very_long_view_is_marked_as_cut()
    {
        var text = "SELECT 1 A" + string.Concat(Enumerable.Range(0, 900).Select(i => $", '{new string('x', 40)}' C{i}")) + " FROM DUAL";
        Assert.True(text.Length > 32767);
        await ExecuteAsync(As(oracle.RequireConnectionString(), Reference), ["CREATE VIEW V_SEHR_LANG AS " + text]);
        await using var session = await SessionAsync(Reference);

        var view = (await new OracleSchemaReader(session).ReadSnapshotAsync(Reference, null, Ct)).Objects.Single(o => o.Name == "V_SEHR_LANG");

        Assert.True(view.DefinitionTruncated);
        await ExecuteAsync(As(oracle.RequireConnectionString(), Reference), ["DROP VIEW V_SEHR_LANG"]);
    }
}
