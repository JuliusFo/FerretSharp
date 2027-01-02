using FerretSharp.Core;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// WP-120, ADR 0078: the cheap query against real DDL. Whatever the comparison of two snapshots would report has to move the stamps, or
/// connecting takes an old structure for the one of now.
/// </summary>
public sealed class ObjectStampTests(OracleContainerFixture oracle)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Statement, and whether it is a change the comparison sees.</summary>
    private static readonly (string Sql, bool Changes)[] Steps =
    [
        ("ALTER TABLE OS_A ADD (Z NUMBER)", true),
        ("ALTER TABLE OS_A MODIFY (X VARCHAR2(40))", true),
        ("ALTER TABLE OS_A MODIFY (Z DEFAULT 5)", true),
        ("ALTER TABLE OS_A MODIFY (Z INVISIBLE)", true),
        ("ALTER TABLE OS_A RENAME COLUMN Z TO ZZ", true),
        ("ALTER TABLE OS_A ADD CONSTRAINT OS_CK CHECK (Y > 0)", true),
        ("ALTER TABLE OS_A DISABLE CONSTRAINT OS_CK", true),
        ("ALTER TABLE OS_B ADD CONSTRAINT OS_FK FOREIGN KEY (A_ID) REFERENCES OS_A (ID)", true),
        ("ALTER TABLE OS_B DROP CONSTRAINT OS_FK", true),
        ("CREATE INDEX OS_IX ON OS_A (Y)", true),
        ("ALTER INDEX OS_IX RENAME TO OS_IX2", false), // same content under another name is no difference
        ("ALTER INDEX OS_IX2 INVISIBLE", true),
        ("DROP INDEX OS_IX2", true),
        ("CREATE OR REPLACE VIEW OS_V AS SELECT ID FROM OS_A", true),
        ("CREATE OR REPLACE VIEW OS_V AS SELECT ID FROM OS_A WITH READ ONLY", true),
        ("GRANT SELECT ON OS_A TO SYSTEM", false),
        ("CREATE TABLE OS_C (ID NUMBER)", true),
        ("ALTER TABLE OS_C RENAME TO OS_D", true),
        ("DROP TABLE OS_D", true),
    ];

    [Fact]
    public async Task What_changes_the_structure_moves_the_stamps()
    {
        // A schema of its own: the tests of the others create and drop tables in the shared one meanwhile.
        const string password = "Stamps_1234";
        var profile = oracle.RequireProfile().Profile with { Id = Guid.NewGuid(), User = "OS_STAMPS", DefaultSchema = null };
        await using (var system = new OracleConnection(new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = "system" }.ConnectionString))
        {
            await system.OpenAsync(Ct);
            foreach (var sql in new[] { $"CREATE USER OS_STAMPS IDENTIFIED BY \"{password}\" QUOTA UNLIMITED ON users", "GRANT CREATE SESSION, CREATE TABLE, CREATE VIEW, CREATE PROCEDURE, CREATE TRIGGER TO OS_STAMPS" })
            {
                await using var command = system.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync(Ct);
            }
        }

        await using var connection = new OracleConnection(OracleConnectionStringFactory.Create(profile, password));
        await connection.OpenAsync(Ct);
        await using var session = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Stamps"), Ct);
        var reader = new OracleSchemaReader(session);
        var owner = profile.EffectiveSchema;
        async Task RunAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }

        // LAST_DDL_TIME counts seconds: not in the second of the DDL before, whose object would count as moved anyway.
        async Task<IReadOnlyList<ObjectStamp>> SettledStampsAsync()
        {
            IReadOnlyList<ObjectStamp> settled;
            while ((settled = await reader.GetObjectStampsAsync(owner, Ct)).Any(s => s.Changed is null))
            {
                await Task.Delay(100, Ct);
            }

            return settled;
        }

        foreach (var sql in new[]
        {
            "CREATE TABLE OS_A (ID NUMBER(10) PRIMARY KEY, X VARCHAR2(20), Y NUMBER)", "CREATE TABLE OS_B (ID NUMBER(10) PRIMARY KEY, A_ID NUMBER(10))",
            "CREATE VIEW OS_V AS SELECT ID, X FROM OS_A", "CREATE PROCEDURE OS_P AS N NUMBER; BEGIN SELECT MAX(Y) INTO N FROM OS_A; END;",
        })
        {
            await RunAsync(sql);
        }

        var stamps = await reader.GetObjectStampsAsync(owner, Ct);
        Assert.Equal(["OS_A TABLE", "OS_B TABLE", "OS_P PROCEDURE", "OS_V VIEW"], stamps.Where(s => s.Type != "INDEX").Select(s => $"{s.Name} {s.Type}").Order(StringComparer.Ordinal));
        var structure = await reader.ReadSnapshotAsync(owner, null, Ct);
        foreach (var (sql, changes) in Steps)
        {
            stamps = await SettledStampsAsync();

            await RunAsync(sql);

            var nextStamps = await reader.GetObjectStampsAsync(owner, Ct);
            var next = await reader.ReadSnapshotAsync(owner, null, Ct);
            var differs = SinceLastVisit.ObjectChanges(structure, next).Count > 0;
            Assert.True(changes == differs, $"{sql}: the comparison sees {(differs ? "a" : "no")} difference");
            Assert.True(ObjectStamps.Compare(stamps, nextStamps) is { Known: true, Structure: var moved } && (moved || !differs), $"{sql}: a change the stamps do not show");
            structure = next;
        }

        // A unit that breaks: its status moves, compiling it as it is does not count.
        var before = await reader.GetObjectStampsAsync(owner, Ct);
        await RunAsync("ALTER PROCEDURE OS_P COMPILE");
        Assert.Equal(new StampMove(true, false, false), ObjectStamps.Compare(before, await reader.GetObjectStampsAsync(owner, Ct)));
        await RunAsync("ALTER TABLE OS_A DROP COLUMN Y");
        Assert.Equal(new StampMove(true, true, true), ObjectStamps.Compare(before, await reader.GetObjectStampsAsync(owner, Ct)));

        // A trigger goes with its table (review, M2): the list has to know which.
        await RunAsync("CREATE TRIGGER OS_T BEFORE INSERT ON OS_B BEGIN NULL; END;");
        Assert.Equal(new TableRef(owner, "OS_B"), (await reader.GetPlSqlObjectsAsync(owner, Ct)).Single(u => u.Name == "OS_T").TriggerOn);

        // What Oracle changes in a child when the key of its parent is renamed or disabled is the user's own, too (deep review 3.86.0 schema-objects, A3).
        await RunAsync("ALTER TABLE OS_B ADD CONSTRAINT OS_FK FOREIGN KEY (A_ID) REFERENCES OS_A (ID)");
        foreach (var sql in new[] { "ALTER TABLE OS_A RENAME COLUMN ID TO NR", "ALTER TABLE OS_A DISABLE PRIMARY KEY CASCADE" })
        {
            var then = await reader.ReadSnapshotAsync(owner, null, Ct);
            await RunAsync(sql);
            var now = await reader.ReadSnapshotAsync(owner, null, Ct);
            var found = new SchemaHistoryEntry(owner, "", then.ReadAt, now.ReadAt, SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(then, now), owner), []);
            var marked = OwnChanges.Mark(found, [.. OwnDdl.Of(sql).Select(o => o.On(owner))], then, now, []);
            Assert.Equal(["OS_A", "OS_B"], marked.Objects.Where(o => o.Own).Select(o => o.Name));
        }

        // Dropping a package body leaves everything else valid: it is told by the body that is missing (deep review 3.86.0 schema-objects, A14).
        await RunAsync("CREATE PACKAGE OS_PK AS PROCEDURE P; END;");
        await RunAsync("CREATE PACKAGE BODY OS_PK AS PROCEDURE P IS BEGIN NULL; END; END;");
        await RunAsync("CREATE PROCEDURE OS_CALLS AS BEGIN OS_PK.P; END;");
        var (units, withBody) = (await reader.GetPlSqlObjectsAsync(owner, Ct), await SettledStampsAsync());
        await RunAsync("DROP PACKAGE BODY OS_PK");
        Assert.Equal(new StampMove(true, false, true), ObjectStamps.Compare(withBody, await reader.GetObjectStampsAsync(owner, Ct)));
        var lost = Assert.Single(SinceLastVisit.PlSqlChanges(units, await reader.GetPlSqlObjectsAsync(owner, Ct)));
        Assert.Equal(("OS_PK", PlSqlChangeKind.NowInvalid), (lost.Unit.Name, lost.Kind));

        // Dropped while the structure is read, a table is gone, not one that lost all of its columns (A18).
        var steps = 0;
        var dropped = await reader.ReadSnapshotAsync(owner, new SyncProgress<string>(_ =>
        {
            if (++steps == 2)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE OS_B";
                command.ExecuteNonQuery();
            }
        }), Ct);
        Assert.True(steps > 2);
        Assert.DoesNotContain(dropped.Objects, o => o.Name == "OS_B");
    }
}
