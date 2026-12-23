using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using NSubstitute;

namespace FerretSharp.Core.Tests.Query;

public sealed class SqlBindsTests
{
    [Fact]
    public void Variables_become_typed_parameters_for_each_bind()
    {
        var spec = SqlBinds.Bind("SELECT * FROM t WHERE a = :id AND b = :Name AND c = :von AND d = :x AND e = :k AND f = :leer", ["id", "Name", "von", "x", "k", "leer"],
        [
            new SqlVariable("ID", SqlVariableType.Number, "1.234,5"),
            new SqlVariable("name", SqlVariableType.Text, "Meier"),
            new SqlVariable("von", SqlVariableType.Date, "05.10.2026 14:02"),
            new SqlVariable("x", SqlVariableType.Raw, "0xCAFE"),
            new SqlVariable("k", SqlVariableType.Char, "AB"),
            new SqlVariable("leer", SqlVariableType.Null, "egal"),
        ]);

        Assert.Equal(
            [
                new QueryParameter("id", 1234.5m, OracleTypeHint.Number),
                new QueryParameter("Name", "Meier", OracleTypeHint.Varchar2),
                new QueryParameter("von", new DateTime(2026, 10, 5, 14, 2, 0), OracleTypeHint.Date),
                new QueryParameter("k", "AB", OracleTypeHint.Char),
                new QueryParameter("leer", null, OracleTypeHint.Varchar2),
            ],
            spec.Parameters.Where(p => p.Name != "x"));
        Assert.Equal(new byte[] { 0xCA, 0xFE }, spec.Parameters.Single(p => p.Name == "x").Value);
    }

    /// <summary>
    /// Review 3.76.0 structure, A3: national follows the column a bind is compared with (<c>SqlScriptPlanTests</c>), not the
    /// variable. A tab or history entry written before still holds <c>National</c>; it is read without it.
    /// </summary>
    [Fact]
    public void Variables_bind_as_typed_and_an_old_national_flag_is_not_read()
    {
        var spec = SqlBinds.Bind("x", ["t", "c"], [new SqlVariable("t", SqlVariableType.Text, "Łódź"), new SqlVariable("c", SqlVariableType.Char, "ŁD")]);
        var variable = new SqlVariable("t", SqlVariableType.Text, "Łódź");
        var old = System.Text.Json.JsonSerializer.SerializeToNode(variable, FerretSharp.Core.IO.JsonFiles.Options)!.AsObject();
        old["National"] = true;

        Assert.Equal([OracleTypeHint.Varchar2, OracleTypeHint.Char], spec.Parameters.Select(p => p.Type));
        Assert.Equal(variable, System.Text.Json.JsonSerializer.Deserialize<SqlVariable>(old, FerretSharp.Core.IO.JsonFiles.Options));
    }

    [Theory]
    [InlineData(SqlVariableType.Number, "abc", ":id: „abc“ ist keine Zahl.")]
    [InlineData(SqlVariableType.Number, "", ":id: Zahl fehlt (für NULL den Typ NULL wählen).")]
    [InlineData(SqlVariableType.Date, "31.02.2026", ":id: „31.02.2026“ ist kein Datum (TT.MM.JJJJ [hh:mm[:ss]] oder ISO).")]
    [InlineData(SqlVariableType.Raw, "XYZ", ":id: „XYZ“ ist kein Hex-Wert (z. B. CAFE01).")]
    public void Values_that_do_not_fit_say_so(SqlVariableType type, string value, string message) =>
        Assert.Equal(message, Assert.Throws<SqlBindException>(() => SqlBinds.Bind("x", ["id"], [new SqlVariable("id", type, value)])).Message);

    /// <summary>Review 3.83.0 SQL run, A34: ODP.NET fails with ORA-50028 there, which names a variable nobody wrote.</summary>
    [Theory]
    [InlineData("SELECT JSON_OBJECT('id':id) FROM t WHERE x = :p", true)]
    [InlineData("SELECT JSON_OBJECT('id' /* key */ : id) FROM t WHERE x = :p", true)]
    [InlineData("SELECT JSON_OBJECT(KEY 'id' VALUE id) FROM t WHERE x = :p AND y = '''a'':b'", false)]
    [InlineData("SELECT JSON_OBJECT('id':id) FROM t", false)]
    public void A_json_key_with_a_colon_beside_a_bind_says_how_to_write_it(string sql, bool refused)
    {
        var binds = SqlScript.Analyze(sql).Binds;
        var failure = Record.Exception(() => SqlBinds.Bind(sql, binds, [new SqlVariable("p", SqlVariableType.Number, "2")]));

        Assert.Equal(refused ? "Neben Variablen hält der Oracle-Treiber den Namen hinter 'schlüssel': für eine von ihnen. Stattdessen KEY 'schlüssel' VALUE name schreiben." : null, failure?.Message);
    }

    [Fact]
    public void A_bind_without_variable_is_an_error() =>
        Assert.Equal("Für :id fehlt ein Wert.", Assert.Throws<SqlBindException>(() => SqlBinds.Bind("x", ["id"], [])).Message);

    [Fact]
    public void Reconcile_keeps_values_types_new_ones_and_unused_ones_at_the_end()
    {
        var existing = new[] { new SqlVariable("alt", SqlVariableType.Number, "1"), new SqlVariable("ID", SqlVariableType.Number, "4711") };

        var variables = SqlBinds.Reconcile(["id", "von"], existing, bind => bind == "von" ? new SqlVariable(bind, SqlVariableType.Date, "") : null);

        Assert.Equal(
            [
                new SqlVariable("ID", SqlVariableType.Number, "4711"),
                new SqlVariable("von", SqlVariableType.Date, ""),
                new SqlVariable("alt", SqlVariableType.Number, "1"),
            ],
            variables);
    }

    [Fact]
    public void Generated_parameters_become_variables_that_bind_the_same_values()
    {
        QueryParameter[] parameters =
        [
            new("p_0", 4711m, OracleTypeHint.Number),
            new("p_1", new DateTime(2026, 10, 5, 0, 0, 0), OracleTypeHint.Date),
            new("p_2", new DateTime(2026, 10, 5, 14, 2, 13, 500), OracleTypeHint.TimeStamp),
            new("p_3", "AB", OracleTypeHint.Char),
            new("p_4", new byte[] { 1, 2 }, OracleTypeHint.Raw),
            new("p_5", "%meier%", OracleTypeHint.Varchar2),
            new("p_6", new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.FromHours(2)), OracleTypeHint.TimeStampTZ),
            new("p_7", new DateTimeOffset(2026, 10, 8, 12, 0, 0, 250, TimeSpan.FromHours(-5.5)), OracleTypeHint.TimeStampTZ),
            new("p_8", "Łódź", OracleTypeHint.NVarchar2), // national again from the column at the run (R12 A3)
            new("p_9", "ŁD", OracleTypeHint.NChar),
            new("p_10", FerretSharp.Core.Data.ExactNumber.Of("1234567890123456789012345678901.5"), OracleTypeHint.Number), // review 3.83.0 SQL run, A35: became a text
        ];

        var variables = parameters.Select(SqlBinds.FromParameter).ToList();
        var bound = SqlBinds.Bind("x", parameters.Select(p => p.Name).ToList(), variables).Parameters;

        static OracleTypeHint Typed(OracleTypeHint type) => type switch
        {
            OracleTypeHint.NVarchar2 => OracleTypeHint.Varchar2,
            OracleTypeHint.NChar => OracleTypeHint.Char,
            _ => type,
        };

        Assert.Equal(parameters.Select(p => (p.Name, p.Value is byte[] b ? Convert.ToHexString(b) : p.Value, Typed(p.Type))),
            bound.Select(p => (p.Name, p.Value is byte[] b ? Convert.ToHexString(b) : p.Value, p.Type)));
    }
}
