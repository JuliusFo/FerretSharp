using System.Globalization;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// Values as the user types them – in the filter bar, a grid cell, a SQL variable, the LINQ filter: numbers in German or
/// invariant notation, hex digits, dates in German or ISO form, times with an offset. R5b: these were part of
/// <see cref="FilterRules"/>, which only the filter bar is about.
/// </summary>
public static class ValueInput
{
    // German notation also with a decimal comma: the grid shows timestamps that way (14:30:05,123456), and users
    // type what they see (was rejected as "kein Zeitstempel" until 3.11.2).
    private static readonly string[] DateFormats =
    [
        "d.M.yyyy", "d.M.yyyy H:mm", "d.M.yyyy H:mm:ss", "d.M.yyyy H:mm:ss.FFFFFFF", "d.M.yyyy H:mm:ss,FFFFFFF",
        "yyyy-MM-dd", "yyyy-MM-dd H:mm", "yyyy-MM-dd H:mm:ss", "yyyy-MM-dd H:mm:ss.FFFFFFF",
        "yyyy-MM-ddTH:mm", "yyyy-MM-ddTH:mm:ss", "yyyy-MM-ddTH:mm:ss.FFFFFFF",
    ];

    /// <summary>
    /// Accepts "1234.5", "1.234,5" and "1234,5"; a comma switches to German notation. False also for a number <c>decimal</c> would
    /// only hold rounded (deep review 3.83.0 read path, A11).
    /// </summary>
    public static bool TryParseNumber(string text, out decimal value) => Fits(ExactNumber.Typed(text), out value);

    private static bool Fits(string? invariant, out decimal value)
    {
        var number = invariant is null ? null
            : ExactNumber.Of(invariant) is decimal exact ? exact
            : ExactNumber.Of(ExactNumber.Trimmed(invariant));
        value = number as decimal? ?? 0;
        return number is decimal;
    }

    /// <summary>A number, but one <c>decimal</c> does not hold exactly: a cell refuses it with a reason of its own.</summary>
    public static bool IsLongNumber(string text) => ExactNumber.Typed(text) is { } invariant && !Fits(invariant, out _);

    /// <summary>
    /// A number typed for <paramref name="column"/> – into a cell, the form, pasted: in a column of whole numbers
    /// (<see cref="OracleTypes.HoldsWholeNumbers"/>) dots between groups of three digits are thousands separators, as the
    /// grid shows them – "324.322" is 324322, not 324.322, which the column cannot hold. Everything else as
    /// <see cref="TryParseNumber"/>.
    /// </summary>
    public static bool TryParseNumberFor(ColumnInfo column, string text, out decimal value) => Fits(TypedFor(column, text), out value);

    /// <summary>
    /// A number <see cref="TryParseNumberFor"/> reads as grouped ("1.500" as 1500) – the user means it so, someone who writes
    /// numbers with a decimal point (an agent) may not.
    /// </summary>
    public static bool IsGroupedFor(ColumnInfo column, string text) =>
        OracleTypes.HoldsWholeNumbers(column) && CellFormatter.IsGrouped(text.AsSpan().Trim());

    private static string? TypedFor(ColumnInfo column, string text)
    {
        ArgumentNullException.ThrowIfNull(column);
        return ExactNumber.Typed(IsGroupedFor(column, text)
            ? text.Replace(".", "", StringComparison.Ordinal)
            : text);
    }

    /// <summary>
    /// A number of a filter on <paramref name="column"/>, read as <see cref="TryParseNumberFor"/> but with every digit a NUMBER
    /// holds (up to 40, <see cref="ExactNumber.Pairs"/>): what the grid shows finds its row again (decision of the user, deep review
    /// 3.83.0 read path, A11).
    /// </summary>
    /// <param name="value"><c>decimal</c>, or <see cref="BigNumber"/> where that would round.</param>
    public static bool TryParseFilterNumber(ColumnInfo column, string text, out object value)
    {
        return Exactly(TypedFor(column, text), out value);
    }

    /// <summary>
    /// A number of a SQL variable, with every digit a NUMBER holds like that of a filter – which "Open in SQL editor" hands over
    /// (review 3.83.0 SQL run, A35: it became a text there).
    /// </summary>
    /// <param name="value"><c>decimal</c>, or <see cref="BigNumber"/> where that would round.</param>
    public static bool TryParseVariableNumber(string text, out object value) => Exactly(ExactNumber.Typed(text), out value);

    private static bool Exactly(string? invariant, out object value)
    {
        value = invariant is null ? 0m : Fits(invariant, out var exact) ? exact : new BigNumber(ExactNumber.Trimmed(invariant));
        return invariant is not null && (value is decimal || ExactNumber.Pairs(invariant) is not null);
    }

    /// <summary>RAW values as hex digits (as the grid shows them), optionally with a 0x prefix.</summary>
    public static bool TryParseHex(string text, out byte[] value)
    {
        var hex = text.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        try
        {
            value = Convert.FromHexString(hex);
            return value.Length > 0;
        }
        catch (FormatException)
        {
            value = [];
            return false;
        }
    }

    /// <summary>
    /// A time with an explicit offset at the end – <c>+02:00</c>, <c>-0530</c>, <c>+2</c> or <c>Z</c>, with or without a
    /// blank before it (ISO <c>2026-10-08T12:00:00+02:00</c>), the time as <see cref="TryParseDate"/> takes it. Region names
    /// (<c>Europe/Berlin</c>) are not taken. Shared by editing TIMESTAMP WITH TIME ZONE and the SQL editor's variables.
    /// </summary>
    /// <param name="offsetText">The offset as typed, for the message when it is out of range.</param>
    /// <returns>True: parsed. False: the offset is none (out of range). Null: no offset at the end – the text may still be a
    /// plain date (<c>2026-10-08</c>, whose "-08" only looks like one).</returns>
    public static bool? TryParseDateWithOffset(string text, out DateTimeOffset value, out string offsetText) =>
        TryParseDateWithOffset(text, out value, out offsetText, out _);

    /// <summary>
    /// A date of a filter on <paramref name="column"/>: with an offset at the end for TIMESTAMP WITH TIME ZONE (WP-85,
    /// review 3.31.0 A33 – the filter took none), as <see cref="TryParseDate"/> otherwise.
    /// </summary>
    public static bool TryParseFilterDate(ColumnInfo column, string text, out FilterDate value)
    {
        if (OracleTypes.HasTimeZone(column.DataType) && TryParseDateWithOffset(text, out var stamp, out _, out var dayOnly) is { } parsed)
        {
            value = new FilterDate(stamp.DateTime, dayOnly, stamp.Offset);
            return parsed;
        }

        var ok = TryParseDate(text, out var plain, out var dateOnly);
        value = new FilterDate(plain, dateOnly, null);
        return ok;
    }

    private static bool? TryParseDateWithOffset(string text, out DateTimeOffset value, out string offsetText, out bool dateOnly)
    {
        value = default;
        offsetText = "";
        dateOnly = false;

        // A date with time and offset fits easily; the expression backtracks quadratically over long texts (a value from a
        // link or a filter preset of 32 000 blanks took half a second per check, review of WP-85).
        if (text.Trim().Length > MaxDateLength) // blanks around a pasted value do not count
        {
            return null;
        }

        if (OffsetSuffix.Match(text.Trim()) is not { Success: true } match || !TryParseDate(match.Groups["time"].Value, out var time, out dateOnly))
        {
            return null;
        }

        offsetText = match.Groups["offset"].Value;
        if (!TryOffset(offsetText, out var offset))
        {
            return false;
        }

        return TryWithOffset(time, offset, out value);
    }

    /// <summary>False if .NET cannot hold it: the UTC time lies before the year 1 or after 9999 (<c>01.01.0001 +01:00</c>; review 3.83.0, A3).</summary>
    internal static bool TryWithOffset(DateTime time, TimeSpan offset, out DateTimeOffset value)
    {
        var utc = time.Ticks - offset.Ticks;
        var fits = utc >= DateTime.MinValue.Ticks && utc <= DateTime.MaxValue.Ticks;
        value = fits ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), offset) : default;
        return fits;
    }

    /// <summary>Longer texts are no date: <c>2026-10-08T12:00:00.1234567 +02:00</c> has 35 characters.</summary>
    private const int MaxDateLength = 64;

    /// <remarks>[0-9], not \d: that takes the digits of every script, <c>int.Parse</c> does not – it threw (deep review 3.83.0 read path, A10).</remarks>
    private static readonly System.Text.RegularExpressions.Regex OffsetSuffix = new(
        @"^(?<time>.+?)\s*(?<offset>Z|[+-][0-9]{1,2}(?::?[0-9]{2})?)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool TryOffset(string text, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        if (text is "Z" or "z")
        {
            return true;
        }

        var digits = text[1..].Replace(":", "", StringComparison.Ordinal);
        var hours = int.Parse(digits.Length > 2 ? digits[..^2] : digits, CultureInfo.InvariantCulture);
        var minutes = digits.Length > 2 ? int.Parse(digits[^2..], CultureInfo.InvariantCulture) : 0;
        offset = new TimeSpan(hours, minutes, 0) * (text[0] == '-' ? -1 : 1);
        return minutes < 60 && offset >= TimeSpan.FromHours(-12) && offset <= TimeSpan.FromHours(14);
    }

    /// <param name="dateOnly">True if no time was given (equality then means "the whole day").</param>
    public static bool TryParseDate(string text, out DateTime value, out bool dateOnly)
    {
        var trimmed = text.Trim();
        var ok = DateTime.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        dateOnly = ok && !trimmed.Contains(':', StringComparison.Ordinal);
        return ok;
    }
}

/// <summary>A date typed into a filter (<see cref="ValueInput.TryParseFilterDate"/>).</summary>
/// <param name="DateOnly">No time was given: equality means the whole day.</param>
/// <param name="Offset">The offset typed after it (TIMESTAMP WITH TIME ZONE only); null: the session's time zone applies.</param>
public readonly record struct FilterDate(DateTime Value, bool DateOnly, TimeSpan? Offset)
{
    /// <summary>31.12.9999, "without end" in many tables: the day after it does not exist in .NET (review 3.83.0, A3).</summary>
    public bool IsLastDay => Value.Date == DateTime.MaxValue.Date;

    /// <summary>The same time a day later (the end of a whole day); not for the <see cref="IsLastDay"/>.</summary>
    public FilterDate NextDay => this with { Value = Value.AddDays(1) };

    /// <summary>As bound and written in C#: a <see cref="DateTimeOffset"/> with an offset, a <see cref="DateTime"/> otherwise.</summary>
    public object Bound => Offset is { } offset ? new DateTimeOffset(Value, offset) : (object)Value; // not converted to DateTimeOffset
}
