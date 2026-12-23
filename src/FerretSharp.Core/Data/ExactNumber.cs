using System.Globalization;

namespace FerretSharp.Core.Data;

/// <summary>
/// Whether a number fits into <c>decimal</c> without losing a digit – one rule for reading (<c>OracleDataAccess</c>) and typing
/// (<c>ValueInput</c>; deep review 3.83.0 read path, B3). <c>decimal.TryParse</c> does not say: it refuses a whole part that is too
/// large, but rounds decimals beyond its 28 places and calls that a success (A11).
/// </summary>
public static class ExactNumber
{
    private const int MaxDecimalDigits = 28;

    /// <summary>Bytes of a NUMBER's mantissa, two digits each: 38 digits by definition, up to 40 as Oracle stores 1/3.</summary>
    private const int MaxPairs = 20;

    /// <summary>
    /// A number as Oracle stores it: pairs of digits (0–99) without zeros at either end, the first one worth 100 to the power of
    /// <c>Exponent</c>. Null if a NUMBER cannot hold it exactly (more digits, or beyond ±1E126).
    /// </summary>
    /// <param name="invariant">Digits with an optional sign and decimal point.</param>
    internal static (bool Negative, int Exponent, byte[] Pairs)? Pairs(string invariant)
    {
        var digits = invariant.TrimStart('-', '+');
        var dot = digits.IndexOf('.', StringComparison.Ordinal);
        var whole = dot < 0 ? digits : digits[..dot];
        var fraction = dot < 0 ? "" : digits[(dot + 1)..];
        whole = whole.PadLeft(whole.Length + whole.Length % 2, '0');
        fraction = fraction.PadRight(fraction.Length + fraction.Length % 2, '0');
        var pairs = (whole + fraction).Chunk(2).Select(p => (byte)((p[0] - '0') * 10 + p[1] - '0')).ToList();
        var first = pairs.FindIndex(p => p != 0);
        if (first < 0)
        {
            return (false, 0, []);
        }

        var exponent = whole.Length / 2 - 1 - first;
        byte[] mantissa = [.. pairs[first..(pairs.FindLastIndex(p => p != 0) + 1)]];
        return mantissa.Length <= MaxPairs && exponent is >= -65 and <= 62 ? (invariant.StartsWith('-'), exponent, mantissa) : null;
    }

    /// <summary>
    /// <paramref name="invariant"/> as <c>decimal</c> when that holds the exact value, otherwise <see cref="BigNumber"/>: NUMBER has
    /// up to 38 significant digits, and a tiny value may have more than the 28 decimal places of decimal (0.000…0001 would
    /// round to 0).
    /// </summary>
    /// <param name="invariant">Digits with an optional sign, decimal point or exponent, as the driver writes them.</param>
    public static object Of(string invariant)
    {
        ArgumentNullException.ThrowIfNull(invariant);
        var places = invariant.IndexOf('.', StringComparison.Ordinal) is >= 0 and var dot ? invariant.Length - dot - 1 : 0;
        return Digits(invariant) <= MaxDecimalDigits && places <= MaxDecimalDigits && !invariant.Contains('E', StringComparison.OrdinalIgnoreCase)
               && decimal.TryParse(invariant, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : new BigNumber(invariant);
    }

    /// <summary>Digits without leading zeros: 0.0012 has 2.</summary>
    internal static int Digits(string invariant) => invariant.SkipWhile(c => c is '0' or '-' or '+' or '.').Count(char.IsAsciiDigit);

    /// <summary>
    /// A typed number in invariant notation: "1234.5", "1234,5" and "1.234,5" – a comma switches to German notation, where dots
    /// may only stand between groups of three ("12.34,5" is none; A21). Null if the text is no number.
    /// </summary>
    internal static string? Typed(string text)
    {
        var trimmed = text.AsSpan().Trim();
        var negative = trimmed.StartsWith("-");
        if (negative || trimmed.StartsWith("+"))
        {
            trimmed = trimmed[1..];
        }
        else if (trimmed.EndsWith("-")) // as SAP writes it
        {
            negative = true;
            trimmed = trimmed[..^1];
        }

        var german = trimmed.IndexOf(',');
        var point = german >= 0 ? german : trimmed.IndexOf('.');
        var whole = (point < 0 ? trimmed : trimmed[..point]).ToString();
        var fraction = (point < 0 ? "" : trimmed[(point + 1)..]).ToString();
        if (german >= 0 && whole.Contains('.', StringComparison.Ordinal))
        {
            if (!CellFormatter.IsGrouped(whole) || whole[0] == '-')
            {
                return null;
            }

            whole = whole.Replace(".", "", StringComparison.Ordinal);
        }

        if (whole.Length + fraction.Length == 0 || !whole.All(char.IsAsciiDigit) || !fraction.All(char.IsAsciiDigit))
        {
            return null;
        }

        return (negative ? "-" : "") + (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
    }

    /// <summary>Without the zeros at the end of its decimals: they say nothing, but count as places.</summary>
    internal static string Trimmed(string invariant) =>
        invariant.Contains('.', StringComparison.Ordinal) ? invariant.TrimEnd('0').TrimEnd('.') : invariant;
}
