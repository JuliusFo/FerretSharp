using System.Text;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Oracle;

/// <summary>Result of parsing an edited cell: the typed value (null = SQL NULL) or a message for the user.</summary>
public sealed record ParsedValue(object? Value, string? Error)
{
    public bool IsValid => Error is null;

    public static ParsedValue Ok(object? value) => new(value, null);

    public static ParsedValue Fail(string error) => new(null, error);
}

/// <summary>
/// Editing rules per column (v2, WP-09): which columns can be edited, text → typed value with a localized message on
/// invalid input, value → edit text, and value equality for "changed back to the original". No driver types: the
/// session maps the values to Oracle parameters (<see cref="OracleTypes.BindTypeOf"/>).
/// </summary>
public static class OracleTypeMapper
{
    /// <summary>
    /// Why a column cannot be edited; null if it can. Primary key columns can be edited in loaded rows too (the user's
    /// decision, ADR 0007 addendum): the write finds the row by its old key and goes on with the new one.
    /// </summary>
    public static string? NotEditableReason(TableDetails table, ColumnInfo column)
    {
        if (table.Table.Kind != TableKind.Table)
        {
            return OracleText.NotEditableView;
        }

        if (QueryBuilder.RowKeyOf(table) == RowKeyKind.None)
        {
            return OracleText.NotEditableNoRowKey;
        }

        if (column.IsVirtual)
        {
            return OracleText.NotEditableVirtual;
        }

        if (column.IsIdentity)
        {
            return OracleText.NotEditableIdentity;
        }

        return IsEditableType(column) || IsLob(column) ? null : TextFormat.Format(OracleText.NotEditableType, column.DisplayType);
    }

    /// <summary>VARCHAR2/NVARCHAR2/CHAR/NCHAR, NUMBER/FLOAT/INTEGER, DATE, TIMESTAMP (also WITH [LOCAL] TIME ZONE), RAW.</summary>
    public static bool IsEditableType(ColumnInfo column) => ColumnCategories.Of(column) switch
    {
        ColumnCategory.Text => OracleTypes.IsCharacter(column.DataType),
        ColumnCategory.Number => OracleTypes.IsDecimalNumber(column.DataType),
        ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone or ColumnCategory.Raw => true,
        _ => false,
    };

    /// <summary>
    /// TIMESTAMP WITH LOCAL TIME ZONE: stored in the database's time zone, read and written in the session's – a time
    /// without offset (<see cref="DateTime"/>). TIMESTAMP WITH TIME ZONE keeps its offset (<see cref="DateTimeOffset"/>).
    /// </summary>
    public static bool IsLocalTimeZone(ColumnInfo column) => OracleTypes.IsLocalTimeZone(column.DataType);

    /// <summary>CLOB, NCLOB, BLOB: edited as a whole in the LOB editor (WP-10), not in the cell.</summary>
    public static bool IsLob(ColumnInfo column) => ColumnCategories.Of(column) is ColumnCategory.Clob or ColumnCategory.Blob;

    /// <summary>
    /// Checks a whole LOB value from the LOB editor: text for CLOB/NCLOB, bytes for BLOB, null = SQL NULL. An empty
    /// text is NULL in Oracle, like for VARCHAR2.
    /// </summary>
    public static ParsedValue CheckContent(ColumnInfo column, object? value)
    {
        if (value is string { Length: 0 })
        {
            value = null;
        }

        if (value is null)
        {
            return column.Nullable ? ParsedValue.Ok(null) : ParsedValue.Fail(TextFormat.Format(OracleText.ValueRequired, column.Name));
        }

        return (ColumnCategories.Of(column), value) switch
        {
            (ColumnCategory.Clob, string) or (ColumnCategory.Blob, byte[]) => ParsedValue.Ok(value),
            _ => ParsedValue.Fail(TextFormat.Format(
                ColumnCategories.Of(column) == ColumnCategory.Blob ? OracleText.LobExpectsBytes : OracleText.LobExpectsText, column.DisplayType)),
        };
    }

    /// <summary>A value that cannot be edited even though its column can (NUMBER with more than 28 digits).</summary>
    public static bool IsEditableValue(object? value) => value is not (BigNumber or OutOfRangeTime);

    /// <summary>Why a value the grid cannot write back stays as it is (<see cref="IsEditableValue"/>).</summary>
    public static string NotEditableValueReason(object? value) =>
        value is OutOfRangeTime ? DataText.TimeOutOfRangeToEdit : DataText.NumberTooPreciseToEdit;

    /// <summary>The full value as text for the editor (no shortening, no thousands separators); empty for NULL.</summary>
    public static string EditText(ColumnInfo column, object? value) => DelimitedExport.CellText(column, value).Text;

    /// <summary>Text as typed → value of the column's type. Empty text is NULL (in Oracle '' is NULL anyway).</summary>
    /// <param name="typed">
    /// The user typed or pasted it: a whole-number column reads dots between groups of three as thousands separators, as the
    /// grid shows them (<see cref="ValueInput.TryParseNumberFor"/>). False for text read from a database – a copy converting
    /// VARCHAR2 into NUMBER must not turn "1.234" into 1234 (code review of the feedback branch, M1).
    /// </param>
    public static ParsedValue Parse(ColumnInfo column, string text, bool typed = true)
    {
        if (string.IsNullOrEmpty(text) || (ColumnCategories.Of(column) != ColumnCategory.Text && string.IsNullOrWhiteSpace(text)))
        {
            return column.Nullable ? ParsedValue.Ok(null) : ParsedValue.Fail(TextFormat.Format(OracleText.ValueRequired, column.Name));
        }

        return ColumnCategories.Of(column) switch
        {
            ColumnCategory.Text => ParseText(column, text),
            ColumnCategory.Number => ParseNumber(column, text, typed),
            ColumnCategory.Date => ValueInput.TryParseDate(text, out var date, out _)
                ? ParsedValue.Ok(date)
                : ParsedValue.Fail(TextFormat.Format(QueryText.NotADate, text)),
            ColumnCategory.Timestamp => ValueInput.TryParseDate(text, out var timestamp, out _)
                ? ParsedValue.Ok(timestamp)
                : ParsedValue.Fail(TextFormat.Format(OracleText.NotATimestamp, text)),
            ColumnCategory.TimestampWithTimeZone when IsLocalTimeZone(column) => ValueInput.TryParseDate(text, out var local, out _)
                ? ParsedValue.Ok(local)
                : ParsedValue.Fail(TextFormat.Format(OracleText.NotATimestamp, text)),
            ColumnCategory.TimestampWithTimeZone => ParseWithOffset(text),
            ColumnCategory.Raw => ParseRaw(column, text),
            _ => ParsedValue.Fail(TextFormat.Format(OracleText.NotEditableType, column.DisplayType)),
        };
    }

    /// <summary>Equality as Oracle would see it: 1.50 = 1.5, byte arrays by content, texts exactly.</summary>
    public static bool ValuesEqual(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (decimal x, decimal y) => x == y,
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        // A LOB known only as preview and length (as loaded in the grid) against a whole value.
        (LobValue lob, string text) => lob.Length == text.Length && lob.Preview is { } preview && text.StartsWith(preview, StringComparison.Ordinal),
        (string text, LobValue lob) => lob.Length == text.Length && lob.Preview is { } preview && text.StartsWith(preview, StringComparison.Ordinal),
        (LobValue { Preview: null } lob, byte[] bytes) => lob.Length == bytes.Length,
        (byte[] bytes, LobValue { Preview: null } lob) => lob.Length == bytes.Length,
        (DateTime x, DateTime y) => x == y,
        // The same instant with another offset is another value for TIMESTAMP WITH TIME ZONE (Equals compares instants).
        (DateTimeOffset x, DateTimeOffset y) => x.EqualsExact(y),
        _ => Equals(a, b),
    };

    private static ParsedValue ParseText(ColumnInfo column, string text)
    {
        if (column.Length is not { } max)
        {
            return ParsedValue.Ok(text);
        }

        // BYTE semantics count bytes of the database character set; AL32UTF8 is assumed (Oracle reports ORA-12899 otherwise).
        var byteSemantics = OracleTypes.LengthInBytes(column);
        var length = OracleTypes.LengthOf(column, text);
        return length <= max
            ? ParsedValue.Ok(text)
            : ParsedValue.Fail(TextFormat.Format(byteSemantics ? OracleText.TooLongBytes : OracleText.TooLongCharacters, length, max, column.DisplayType));
    }

    private static ParsedValue ParseNumber(ColumnInfo column, string text, bool typed)
    {
        if (!(typed ? ValueInput.TryParseNumberFor(column, text, out var value) : ValueInput.TryParseNumber(text, out value)))
        {
            return ParsedValue.Fail(ValueInput.IsLongNumber(text) ? DataText.NumberTooPreciseToEdit : TextFormat.Format(OracleText.NotANumber, text));
        }

        if (column.Scale is { } declared && Math.Max(-declared, declared - (column.Precision ?? 38)) > MaxPower)
        {
            // NUMBER(5,40), NUMBER(5,-40): legal, but nothing such a column holds fits a decimal (deep review 3.84.0 write path, A28).
            return value == 0 ? ParsedValue.Ok(value) : ParsedValue.Fail(DataText.NumberTooPreciseToEdit);
        }

        var scale = OracleTypes.HoldsWholeNumbers(column) ? Math.Min(column.Scale ?? 0, 0) : column.Scale;
        if (scale is { } s and >= 0 && value.Scale > s && decimal.Round(value, s) != value)
        {
            return ParsedValue.Fail(s == 0
                ? TextFormat.Format(OracleText.WholeNumbersOnly, column.Name, column.DisplayType)
                : TextFormat.Format(OracleText.TooManyDecimals, s, column.DisplayType));
        }

        if (OracleTypes.IsNumber(column.DataType) && column.Precision is { } p && scale is { } sc)
        {
            if (sc < 0 && value % Power(-sc) != 0)
            {
                // NUMBER(p,-s) rounds to tens, hundreds … (R11 A10): said, not done silently.
                return ParsedValue.Fail(TextFormat.Format(OracleText.MultiplesOnly, Power(-sc), column.DisplayType));
            }

            if (sc > p)
            {
                // NUMBER(3,5): only values below 10^(p-s) with s-p leading zeros (R11 A10: every value was refused).
                var below = 1m / Power(sc - p);
                if (decimal.Abs(value) >= below)
                {
                    return ParsedValue.Fail(TextFormat.Format(OracleText.SmallerThan, below, column.DisplayType));
                }
            }
            else
            {
                var integerDigits = decimal.Truncate(decimal.Abs(value)).ToString(System.Globalization.CultureInfo.InvariantCulture).TrimStart('0').Length;
                if (integerDigits > p - sc)
                {
                    return ParsedValue.Fail(TextFormat.Format(OracleText.TooManyIntegerDigits, p - sc, column.DisplayType));
                }
            }
        }

        if (column.DataType == "FLOAT" && column.Precision is { } bits && SignificantDigits(value) > FloatDigits(bits))
        {
            // FLOAT(p) has a binary precision: p × 0.30103 decimal digits, rounded up (Oracle: FLOAT(5) stores 123.45 as 120).
            return ParsedValue.Fail(TextFormat.Format(OracleText.TooManySignificantDigits, FloatDigits(bits), column.DisplayType));
        }

        return ParsedValue.Ok(value);
    }

    /// <summary>The largest power of ten a decimal holds.</summary>
    private const int MaxPower = 28;

    private static decimal Power(int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10;
        }

        return result;
    }

    /// <summary>Decimal digits a FLOAT(<paramref name="bits"/>) holds.</summary>
    internal static int FloatDigits(int bits) => (int)Math.Ceiling(bits * 0.30103);

    /// <summary>Digits of <paramref name="value"/> without leading and trailing zeros: 123500 has 4, 0.0012 has 2.</summary>
    private static int SignificantDigits(decimal value) =>
        decimal.Abs(value).ToString(System.Globalization.CultureInfo.InvariantCulture).Replace(".", "", StringComparison.Ordinal).Trim('0').Length;

    /// <summary>
    /// A time with an optional offset at the end – <c>+02:00</c>, <c>-0530</c>, <c>+2</c> or <c>Z</c>, with or without a
    /// blank before it (ISO <c>2026-10-08T12:00:00+02:00</c>). Without one the time zone of this computer applies for that
    /// date, as Oracle takes the session's time zone for a time without one. Region names (<c>Europe/Berlin</c>) are not
    /// taken: the value keeps an offset.
    /// </summary>
    private static ParsedValue ParseWithOffset(string text)
    {
        switch (ValueInput.TryParseDateWithOffset(text, out var value, out var offset))
        {
            case true:
                return ParsedValue.Ok(value);
            case false:
                return ParsedValue.Fail(TextFormat.Format(OracleText.NotATimeZoneOffset, offset));
        }

        // No offset (or a date like 2026-10-08, whose "-08" only looks like one).
        return ValueInput.TryParseDate(text.Trim(), out var local, out _) && ValueInput.TryWithOffset(local, TimeZoneInfo.Local.GetUtcOffset(local), out value)
            ? ParsedValue.Ok(value)
            : ParsedValue.Fail(TextFormat.Format(OracleText.NotATimestampWithTimeZone, text));
    }

    private static ParsedValue ParseRaw(ColumnInfo column, string text)
    {
        if (!ValueInput.TryParseHex(text, out var bytes))
        {
            return ParsedValue.Fail(TextFormat.Format(QueryText.NotAHexValue, text));
        }

        return column.Length is { } max && bytes.Length > max
            ? ParsedValue.Fail(TextFormat.Format(OracleText.TooLongBytes, bytes.Length, max, column.DisplayType))
            : ParsedValue.Ok(bytes);
    }
}
