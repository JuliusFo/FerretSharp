using System.Globalization;
using System.Text;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// Display text for grid cells (German notation). Returns null for SQL NULL, which the UI renders explicitly,
/// so an empty string and NULL never look the same.
/// </summary>
public static class CellFormatter
{
    public const int MaxTextLength = 1000;
    public const int MaxRawBytes = 32;

    private static readonly CultureInfo German = ValueCulture.German;
    private static readonly System.Buffers.SearchValues<char> Digits = System.Buffers.SearchValues.Create("0123456789");

    public static string? Format(ColumnInfo column, object? value) => FormatValue(column,
        ColumnCategories.Of(column) is ColumnCategory.Clob or ColumnCategory.Blob ? LobValue.FromContent(value) : value);

    private static string? FormatValue(ColumnInfo column, object? value) => value switch
    {
        null or DBNull => null,
        decimal d => FormatNumber(d.ToString(CultureInfo.InvariantCulture), column.Scale),
        BigNumber big => FormatNumber(big.Invariant, column.Scale),
        int or long or short => FormatNumber(Convert.ToString(value, CultureInfo.InvariantCulture)!, 0),
        double d => d.ToString("G17", German),
        float f => f.ToString("G9", German),
        DateTimeOffset dto => FormatDateTime(column, dto.DateTime) + " " + dto.ToString("zzz", CultureInfo.InvariantCulture),
        DateTime dt => FormatDateTime(column, dt),
        PreciseTimestamp precise => FormatPrecise(column, precise),
        bool b => b ? "TRUE" : "FALSE",
        byte[] bytes => FormatRaw(bytes),
        LobValue { Preview: null } blob => $"‹BLOB {FormatSize(blob.Length)}›",
        LobValue { Length: 0 } => DataText.LobEmpty,
        LobValue clob => SingleLine(clob.Preview!) + (clob.Length > clob.Preview!.Length ? " …" : ""),
        NotNullMarker marker => $"‹{marker.DataType}›",
        string s when WithoutPadding(column, s) is var shown => SingleLine(shown.Length > MaxTextLength ? shown[..MaxTextLength] + " …" : shown),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Formats an invariant number string without going through double/decimal (no precision loss):
    /// "1234567.5" with scale 2 → "1.234.567,50".
    /// </summary>
    public static string FormatNumber(string invariant, int? scale)
    {
        if (invariant.Contains('E', StringComparison.OrdinalIgnoreCase))
        {
            return invariant; // scientific notation from BINARY_DOUBLE-like values: leave as is
        }

        var negative = invariant.StartsWith('-');
        var unsigned = negative ? invariant[1..] : invariant;
        var dot = unsigned.IndexOf('.', StringComparison.Ordinal);
        var integer = dot < 0 ? unsigned : unsigned[..dot];
        var fraction = dot < 0 ? "" : unsigned[(dot + 1)..];

        if (scale is > 0 && fraction.Length < scale)
        {
            fraction = fraction.PadRight(scale.Value, '0');
        }

        var grouped = new StringBuilder();
        for (var i = 0; i < integer.Length; i++)
        {
            if (i > 0 && (integer.Length - i) % 3 == 0)
            {
                grouped.Append('.');
            }

            grouped.Append(integer[i]);
        }

        return (negative ? "-" : "") + grouped + (fraction.Length > 0 ? "," + fraction : "");
    }

    /// <summary>
    /// Text marked in a cell of a number column, as the clipboard gets it: a number as <see cref="FormatNumber"/> shows it
    /// without its thousands separators ("324.322" → "324322", "-1.234,5" → "-1234,5"), so it can be pasted into a filter
    /// or another program as a number. Anything else – part of a group, text beside the number – stays as marked.
    /// </summary>
    public static string WithoutGrouping(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.AsSpan().Trim();
        var comma = trimmed.IndexOf(',');
        var integer = comma < 0 ? trimmed : trimmed[..comma];
        if (comma >= 0 && (comma == trimmed.Length - 1 || trimmed[(comma + 1)..].ContainsAnyExcept(Digits)))
        {
            return text;
        }

        return IsGrouped(integer) ? trimmed.ToString().Replace(".", "", StringComparison.Ordinal) : text;
    }

    /// <summary>
    /// A whole number grouped as <see cref="FormatNumber"/> writes it: one to three digits, then groups of three, joined by
    /// dots, a minus sign in front allowed ("-1.234.567"). Without a dot it is no grouping.
    /// </summary>
    internal static bool IsGrouped(ReadOnlySpan<char> text)
    {
        if (text.StartsWith("-"))
        {
            text = text[1..];
        }

        var first = text.IndexOf('.');
        if (first is < 1 or > 3 || text[..first].ContainsAnyExcept(Digits))
        {
            return false;
        }

        for (var rest = text[(first + 1)..]; ; rest = rest[4..])
        {
            if (rest.Length < 3 || rest[..3].ContainsAnyExcept(Digits))
            {
                return false;
            }

            if (rest.Length == 3)
            {
                return true;
            }

            if (rest[3] != '.')
            {
                return false;
            }
        }
    }

    private static string FormatDateTime(ColumnInfo column, DateTime value)
    {
        var text = value.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        var category = ColumnCategories.Of(column);
        if (category is ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone)
        {
            var digits = Math.Clamp(ColumnCategories.FractionalDigits(column), 0, 7);
            if (digits > 0)
            {
                text += "," + value.ToString(new string('f', digits), CultureInfo.InvariantCulture);
            }
        }

        return text;
    }

    /// <summary>A TIMESTAMP(8/9) key (change overview, write problem): every digit of the column, unlike a read value.</summary>
    private static string FormatPrecise(ColumnInfo column, PreciseTimestamp value)
    {
        var text = value.Second.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        var digits = Math.Clamp(ColumnCategories.FractionalDigits(column), 0, 9);
        return digits > 0 ? text + "," + value.Nanosecond.ToString("D9", CultureInfo.InvariantCulture)[..digits] : text;
    }

    private static string FormatRaw(byte[] bytes) =>
        Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, MaxRawBytes)) + (bytes.Length > MaxRawBytes ? " …" : "");

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", German) + " KB",
        _ => (bytes / (1024.0 * 1024)).ToString("0.#", German) + " MB",
    };

    /// <summary>
    /// One line with nothing hidden: a line break as ⏎, a tab as →, other control characters by their symbols (NUL as ␀) – a value
    /// typed from the grid did not find its row, and nothing said why (deep review 3.83.0 read path, A15).
    /// </summary>
    private static string SingleLine(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\0', '\u001f') && !text.Contains('\u007f', StringComparison.Ordinal))
        {
            return text;
        }

        var line = new StringBuilder(text.Length + 8);
        foreach (var c in text.Replace("\r\n", " ⏎ ", StringComparison.Ordinal))
        {
            line.Append(c switch
            {
                '\n' or '\r' => '⏎',
                '\t' => '→',
                < ' ' => (char)('\u2400' + c),
                '\u007f' => '\u2421',
                _ => c,
            });
        }

        return line.ToString();
    }

    /// <summary>A CHAR value without the padding every one of them has; one of blanks only keeps a single one, it is not empty.</summary>
    private static string WithoutPadding(ColumnInfo column, string text) =>
        !OracleTypes.IsFixedChar(column.DataType) || text.Length == 0 ? text
        : text.TrimEnd(' ') is { Length: > 0 } trimmed ? trimmed
        : " ";
}
