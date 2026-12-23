using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;

namespace FerretSharp.Core.Tests.ClrModel;

public sealed class LinqStatementsTests
{
    private static CapturedCommand Command(string kind, string sql, params CapturedParameter[] parameters) => new(kind, sql, parameters);

    [Theory]
    [InlineData(LinqProtocol.Reader, "SELECT \"k\".\"NAME\" FROM \"KUNDEN\" \"k\"", LinqCommandKind.Query)]
    [InlineData(LinqProtocol.Scalar, "SELECT COUNT(*) FROM \"KUNDEN\" \"k\"", LinqCommandKind.Query)]
    [InlineData(LinqProtocol.Reader, "WITH x AS (SELECT 1 FROM DUAL) SELECT * FROM x", LinqCommandKind.Query)]
    [InlineData(LinqProtocol.NonQuery, "UPDATE \"AUFTRAG\" \"a\" SET \"a\".\"STATUS\" = N'STORNIERT'", LinqCommandKind.Write)]
    [InlineData(LinqProtocol.NonQuery, "DELETE FROM \"AUFTRAG\" \"a\" WHERE \"a\".\"KUNDE_ID\" = 5", LinqCommandKind.Write)]
    [InlineData(LinqProtocol.NonQuery, "BEGIN INSERT INTO \"KUNDEN\" VALUES (1); END;", LinqCommandKind.Unsupported)]
    [InlineData(LinqProtocol.Reader, "DELETE FROM \"AUFTRAG\"", LinqCommandKind.Unsupported)]
    [InlineData(LinqProtocol.Reader, "-- Offene Aufträge\n\nSELECT \"a\".\"ID\" FROM \"AUFTRAG\" \"a\"", LinqCommandKind.Query)] // TagWith()
    [InlineData(LinqProtocol.NonQuery, "-- Stornieren\nDELETE FROM \"AUFTRAG\" \"a\"", LinqCommandKind.Write)]
    [InlineData(LinqProtocol.Reader, "SELECT \"a\".\"ID\" FROM \"AUFTRAG\" \"a\" FOR UPDATE", LinqCommandKind.Unsupported)]
    [InlineData(LinqProtocol.NonQuery, "INSERT INTO \"KUNDEN\" (\"ID\") VALUES (1)", LinqCommandKind.Unsupported)]
    // Review 3.83.0 SQL run, A18: offered, the session's guard threw, and the tab could not be opened again.
    [InlineData(LinqProtocol.Reader, "SELECT k.ID FROM (\nSELECT * FROM KUNDEN;\n) k WHERE k.AKTIV = 1", LinqCommandKind.Unsupported)]
    [InlineData(LinqProtocol.NonQuery, "UPDATE t SET a = 1; DELETE FROM u", LinqCommandKind.Unsupported)]
    [InlineData(LinqProtocol.Reader, "SELECT 1 FROM DUAL;", LinqCommandKind.Query)]
    // Without the ";" they would not run either: no advice to leave it out (code review R17, 8).
    [InlineData(LinqProtocol.NonQuery, "INSERT INTO t VALUES (1); INSERT INTO t VALUES (2)", LinqCommandKind.Unsupported, false)]
    [InlineData(LinqProtocol.Reader, "WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM DUAL", LinqCommandKind.Unsupported, false)]
    public void Commands_are_queries_writes_or_unsupported(string kind, string sql, LinqCommandKind expected, bool advice = true)
    {
        var command = Command(kind, sql);

        Assert.Equal(expected, LinqStatements.KindOf(command));
        // What is offered passes the session's guard – which throws, as for a programming mistake.
        var run = LinqStatements.ToQuery(command).Sql;
        Assert.True(expected switch
        {
            LinqCommandKind.Query => Core.Oracle.OracleSession.IsReadOnlyStatement(run),
            LinqCommandKind.Write => Core.Oracle.OracleSession.IsWriteStatement(run),
            _ => true,
        });
        Assert.Equal(expected == LinqCommandKind.Unsupported && advice && sql.Contains(';') && !sql.StartsWith("BEGIN", StringComparison.Ordinal), LinqStatements.RefusalOf(command) is not null);
    }

    [Fact]
    public void Parameters_get_their_values_and_oracle_types_back()
    {
        var query = LinqStatements.ToQuery(Command(LinqProtocol.Reader, "  SELECT 1 FROM DUAL WHERE :a = 1  ",
            new("kundeId_0", "Int32", "Int32", "4711"),
            new("name_1", "NVarchar2", "String", "Müller"),
            new("von_2", "Date", "DateTime", "2026-10-05T14:30:00.0000000"),
            new("betrag_3", "Decimal", "Decimal", "1234.5"),
            new("guid_4", "Raw", "Byte[]", "AQID"),
            new("leer_5", "Varchar2", null, null),
            new("flag_6", "Boolean", "Boolean", "True"),
            new("land_7", "NChar", "String", "DE"),
            new("am_8", "TimeStampTZ", "DateTimeOffset", "2026-10-05T14:30:00.0000000+02:00")));

        Assert.Equal("SELECT 1 FROM DUAL WHERE :a = 1", query.Sql);
        Assert.Equal(
            [
                new QueryParameter("kundeId_0", 4711, OracleTypeHint.Number),
                new QueryParameter("name_1", "Müller", OracleTypeHint.NVarchar2),
                new QueryParameter("von_2", new DateTime(2026, 10, 5, 14, 30, 0), OracleTypeHint.Date),
                new QueryParameter("betrag_3", 1234.5m, OracleTypeHint.Number),
                new QueryParameter("leer_5", null, OracleTypeHint.Varchar2),
                new QueryParameter("flag_6", true, OracleTypeHint.Auto),
                new QueryParameter("land_7", "DE", OracleTypeHint.NChar), // R5b: blank-padded like EF binds it (was NVarchar2)
                new QueryParameter("am_8", new DateTimeOffset(2026, 10, 5, 14, 30, 0, TimeSpan.FromHours(2)), OracleTypeHint.TimeStampTZ),
            ],
            query.Parameters.Where(p => p.Name != "guid_4"));
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<byte[]>(query.Parameters.Single(p => p.Name == "guid_4").Value));
    }
}
