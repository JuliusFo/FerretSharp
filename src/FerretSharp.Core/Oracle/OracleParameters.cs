using System.Data;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// FerretSharp's bind parameters as ODP.NET parameters: <see cref="QueryBuilder"/> and the other builders know nothing of
/// the driver (CLAUDE.md section 4), the mapping happens here, for <see cref="OracleSession"/>.
/// </summary>
internal static class OracleParameters
{
    /// <summary>Size of an output parameter (<c>RETURNING ROWID INTO</c>): a VARCHAR2 the length of the largest one.</summary>
    private const int OutputSize = 4000;

    public static OracleParameter From(QueryParameter parameter)
    {
        if (parameter.Output)
        {
            return new OracleParameter(parameter.Name, OracleDbType.Varchar2, OutputSize) { Direction = ParameterDirection.Output };
        }

        var result = new OracleParameter(parameter.Name, ValueOf(parameter));
        if (DbTypeOf(parameter.Type) is { } type)
        {
            result.OracleDbType = type;
        }

        return result;
    }

    /// <summary>
    /// A bind variable of an array-bound statement (<see cref="BatchSpec"/>): the values as one array, NULL as
    /// <see cref="DBNull"/>. The type must be known – ODP.NET cannot infer it from an array.
    /// </summary>
    public static OracleParameter FromArray(BatchParameter parameter) =>
        new(parameter.Name, DbTypeOf(parameter.Type) ?? throw new ArgumentException($"Array bind {parameter.Name} needs a type.", nameof(parameter)))
        {
            Value = parameter.Values.Select(v => ValueOf(new QueryParameter(parameter.Name, v, parameter.Type))).ToArray(),
        };

    /// <summary>The values of the output parameters by name, as text.</summary>
    public static IReadOnlyDictionary<string, object?> Outputs(OracleCommand command) =>
        command.Parameters.Cast<OracleParameter>()
            .Where(p => p.Direction == ParameterDirection.Output)
            .ToDictionary(p => p.ParameterName, p => p.Value is DBNull or null ? null : (object?)p.Value.ToString());

    /// <summary>
    /// The value for ODP.NET: a <see cref="DateTimeOffset"/> for TIMESTAMP WITH TIME ZONE becomes an
    /// <see cref="OracleTimeStampTZ"/> with its offset as the time zone (+02:00), so time and offset are stored as given; a
    /// <see cref="PreciseTimestamp"/> key an <see cref="OracleTimeStamp"/> with all nine digits (WP-85).
    /// </summary>
    private static object ValueOf(QueryParameter parameter) => (parameter.Type, parameter.Value) switch
    {
        (_, null) => DBNull.Value,
        (OracleTypeHint.TimeStampTZ, DateTimeOffset dto) => new OracleTimeStampTZ(dto.DateTime, OffsetText(dto.Offset)),
        (OracleTypeHint.TimeStampLTZ, PreciseTimestamp p) => new OracleTimeStampLTZ(
            p.Second.Year, p.Second.Month, p.Second.Day, p.Second.Hour, p.Second.Minute, p.Second.Second, p.Nanosecond),
        (_, PreciseTimestamp p) => new OracleTimeStamp(
            p.Second.Year, p.Second.Month, p.Second.Day, p.Second.Hour, p.Second.Minute, p.Second.Second, p.Nanosecond),
        (_, BigNumber big) => ToOracle(big),
        (_, var value) => value,
    };

    /// <summary>
    /// A NUMBER beyond decimal's 28 digits, read as <see cref="BigNumber"/> – bound when it is part of a row's key (update,
    /// delete, LOB, foreign key jump; review 3.31.0, A16). ODP.NET cannot convert the record itself;
    /// <see cref="OracleDecimal.Parse"/> reads the invariant notation in every culture (unit test), but fails with an
    /// <c>IndexOutOfRangeException</c> beyond 39 digits, which Oracle stores for 1/3 (ODP.NET 23.26, deep review 3.83.0 read path,
    /// A11): so the number goes in Oracle's own format – the length, the exponent, two digits a byte; a negative one inverted and
    /// ended with 102.
    /// </summary>
    internal static OracleDecimal ToOracle(BigNumber big)
    {
        if (big.Invariant.Contains('E', StringComparison.OrdinalIgnoreCase) || ExactNumber.Pairs(big.Invariant) is not var (negative, exponent, pairs) || pairs.Length == 0)
        {
            return OracleDecimal.Parse(big.Invariant);
        }

        var bytes = new byte[22];
        var length = pairs.Length + 1;
        bytes[1] = (byte)(negative ? 62 - exponent : 193 + exponent);
        for (var i = 0; i < pairs.Length; i++)
        {
            bytes[i + 2] = (byte)(negative ? 101 - pairs[i] : pairs[i] + 1);
        }

        if (negative && length < 21)
        {
            bytes[++length] = 102;
        }

        bytes[0] = (byte)length;
        return new OracleDecimal(bytes);
    }

    /// <summary><c>+02:00</c>, <c>-05:30</c>: the time zone notation Oracle takes for an offset.</summary>
    internal static string OffsetText(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Null: let ODP.NET infer the type from the value.</summary>
    private static OracleDbType? DbTypeOf(OracleTypeHint hint) => hint switch
    {
        OracleTypeHint.NVarchar2 => OracleDbType.NVarchar2,
        OracleTypeHint.NChar => OracleDbType.NChar,
        OracleTypeHint.Varchar2 => OracleDbType.Varchar2,
        OracleTypeHint.Char => OracleDbType.Char,
        OracleTypeHint.Number => OracleDbType.Decimal,
        OracleTypeHint.Date => OracleDbType.Date,
        OracleTypeHint.TimeStamp => OracleDbType.TimeStamp,
        OracleTypeHint.TimeStampTZ => OracleDbType.TimeStampTZ,
        OracleTypeHint.TimeStampLTZ => OracleDbType.TimeStampLTZ,
        OracleTypeHint.Raw => OracleDbType.Raw,
        OracleTypeHint.Clob => OracleDbType.Clob,
        OracleTypeHint.NClob => OracleDbType.NClob,
        OracleTypeHint.Blob => OracleDbType.Blob,
        _ => null,
    };
}
