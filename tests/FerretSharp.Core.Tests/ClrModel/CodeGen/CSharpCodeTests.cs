using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel;

public sealed class CSharpCodeTests
{
    private static PropertyExport Of(string type, bool nullable = false) =>
        new("P", type, nullable, false, "C", null, null, null, false, null);

    private static readonly ColumnInfo Number = new("C", "NUMBER", null, false, null, null, true, false, null, 1);
    private static readonly ColumnInfo Text = new("C", "VARCHAR2", 100, true, null, null, true, false, null, 1);
    private static readonly ColumnInfo Date = new("C", "DATE", null, false, null, null, true, false, null, 1);
    private static readonly ColumnInfo Timestamp = new("C", "TIMESTAMP(7)", null, false, null, 7, true, false, null, 1);
    private static readonly ColumnInfo Raw = new("C", "RAW", 16, false, null, null, true, false, null, 1);

    private static string? Code(string type, ColumnInfo column, object? raw) => CSharpCode.Value(Of(type), null, column, raw).Code;

    [Fact]
    public void Numbers_take_the_property_type()
    {
        Assert.Equal("4711", Code("int", Number, 4711m));
        Assert.Equal("12345678901", Code("long", Number, 12345678901m));
        Assert.Equal("1234.50m", Code("decimal", Number, 1234.50m));
        Assert.Equal("-3m", Code("decimal", Number, -3m));
        Assert.Equal("1.5", Code("double", Number, 1.5m));
        Assert.Equal("double.NaN", Code("double", Number, double.NaN));
        Assert.Equal("0.25f", Code("float", Number, 0.25f));
        Assert.Equal("true", Code("bool", Number, 1m));
        Assert.Null(Code("int", Number, 1.5m));
        Assert.Null(Code("byte", Number, 300m));
        Assert.Equal("null", Code("int", Number, null));
    }

    [Fact]
    public void Texts_are_escaped()
    {
        Assert.Equal("\"Meier \\\"GmbH\\\"\\r\\nZeile 2\\t\\\\\"", Code("string", Text, "Meier \"GmbH\"\r\nZeile 2\t\\"));
        Assert.Equal("\"Grüße\"", Code("string", Text, "Grüße"));
        Assert.Equal("\"\\u0001\"", Code("string", Text, "\u0001"));
        Assert.Equal("'\\''", Code("char", Text, "'"));
    }

    [Fact]
    public void Dates_use_constructors_only_as_precise_as_needed()
    {
        Assert.Equal("new DateTime(2026, 10, 5)", Code("DateTime", Date, new DateTime(2026, 10, 5)));
        Assert.Equal("new DateTime(2026, 10, 5, 14, 2, 13)", Code("DateTime", Date, new DateTime(2026, 10, 5, 14, 2, 13)));
        Assert.Equal("new DateTime(2026, 10, 5, 14, 2, 13, 120)", Code("DateTime", Timestamp, new DateTime(2026, 10, 5, 14, 2, 13, 120)));
        Assert.Equal("new DateTime(2026, 10, 5, 0, 0, 0, 0, 5)", Code("DateTime", Timestamp, new DateTime(2026, 10, 5).AddTicks(50)));
        Assert.Equal("new DateTime(2026, 10, 5, 0, 0, 0, 0, 5).AddTicks(3)", Code("DateTime", Timestamp, new DateTime(2026, 10, 5).AddTicks(53)));
        Assert.Equal("new DateOnly(2026, 10, 5)", Code("DateOnly", Date, new DateTime(2026, 10, 5)));
        Assert.Equal("new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.FromHours(2))",
            Code("DateTimeOffset", Timestamp, new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.FromHours(2))));
        Assert.Equal("new DateTimeOffset(2026, 10, 5, 14, 0, 0, new TimeSpan(5, 30, 0))",
            Code("DateTimeOffset", Timestamp, new DateTimeOffset(2026, 10, 5, 14, 0, 0, new TimeSpan(5, 30, 0))));
        Assert.Equal("new TimeSpan(1, 2, 3, 4, 500)", Code("TimeSpan", Text, "+000000001 02:03:04.500000000"));
        Assert.Equal("new TimeSpan(-1, -2, -3, -4, -500)", Code("TimeSpan", Text, "-000000001 02:03:04.500000000"));
        Assert.Equal("new TimeSpan(2, 0, 0)", Code("TimeSpan", Text, "+00 02:00:00.000000"));
    }

    /// <summary>R15 review: the first and the last day in the client's zone may lie outside what .NET holds – no code then, it threw.</summary>
    [Fact]
    public void A_time_without_zone_at_the_edge_of_what_dotnet_holds_has_no_code()
    {
        var last = DateTime.MaxValue.AddSeconds(-1);

        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(DateTime.MinValue) > TimeSpan.Zero, Code("DateTimeOffset", Timestamp, DateTime.MinValue) is null);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(last) < TimeSpan.Zero, Code("DateTimeOffset", Timestamp, last) is null);
    }

    [Fact]
    public void Guids_read_raw_16_in_dotnet_byte_order()
    {
        var guid = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        Assert.Equal("new Guid(\"0f8fad5b-d9cb-469f-a165-70867728950e\")", Code("Guid", Raw, guid.ToByteArray()));
        Assert.Equal("new Guid(\"0f8fad5b-d9cb-469f-a165-70867728950e\")", Code("Guid", Text, "0F8FAD5B-D9CB-469F-A165-70867728950E"));
        Assert.Equal("Convert.FromHexString(\"CAFE01\")", Code("byte[]", Raw, new byte[] { 0xCA, 0xFE, 0x01 }));
    }

    [Fact]
    public void Enums_by_member_flags_combined_numbers_without_member_cast()
    {
        var kundenart = new PropertyExport("Kundenart", "Kundenart", false, false, "C", null, null, "int", false,
            [new("Privat", "1", "1"), new("Gewerbe", "2", "2")]);
        var values = ValueTable.For(kundenart, Number);
        Assert.Equal("Kundenart.Gewerbe", CSharpCode.Value(kundenart, values, Number, 2m).Code);
        Assert.Equal("(Kundenart)7", CSharpCode.Value(kundenart, values, Number, 7m).Code);
        Assert.Equal("(Kundenart)(-1)", CSharpCode.Value(kundenart, values, Number, -1m).Code);

        var rechte = new PropertyExport("Rechte", "Rechte", false, false, "C", null, null, "int", true,
            [new("Keine", "0", "0"), new("Lesen", "1", "1"), new("Schreiben", "2", "2")]);
        Assert.Equal("Rechte.Lesen | Rechte.Schreiben", CSharpCode.Value(rechte, ValueTable.For(rechte, Number), Number, 3m).Code);

        var status = new PropertyExport("Status", "KundeStatus", false, false, "C", null, "UpperCaseEnumConverter", "string",
            false, [new("Aktiv", "0", "AKTIV")]);
        var unknown = CSharpCode.Value(status, ValueTable.For(status, Text), Text, "WEG");
        Assert.Null(unknown.Code);
        Assert.Equal("'WEG' ist kein Wert von KundeStatus", unknown.Problem);
    }

    [Fact]
    public void Other_converters_and_partly_loaded_lobs_have_no_literal()
    {
        var converted = Of("string") with { Converter = "TrimConverter" };
        Assert.Equal("eigener Converter TrimConverter, DB-Wert 'x'", CSharpCode.Value(converted, null, Text, "x").Problem);

        var clob = new ColumnInfo("C", "CLOB", null, false, null, null, true, false, null, 1);
        Assert.Equal("\"kurz\"", Code("string", clob, new LobValue("kurz", 4)));
        Assert.Equal("CLOB nur als Vorschau geladen (5.000 Zeichen)", CSharpCode.Value(Of("string"), null, clob, new LobValue("…", 5000)).Problem);
    }

    [Fact]
    public void Names_avoid_keywords() => Assert.Equal(["@class", "kunde", "@event"],
        [CSharpCode.Identifier("class"), CSharpCode.LocalName("Kunde"), CSharpCode.LocalName("Event")]);

    /// <summary>
    /// Deep review 3.84.0 code-write, GD12: a NUMBER with more digits than decimal holds was rounded without a word – <c>1/3</c> lost
    /// ten digits, 4.99…9 became the <c>int</c> 5. A double rounds by nature.
    /// </summary>
    [Fact]
    public void A_number_decimal_cannot_hold_has_no_decimal_literal()
    {
        var third = new BigNumber("0.33333333333333333333333333333333333333");
        var almostFive = new BigNumber("4.99999999999999999999999999999999");

        Assert.Null(Code("decimal", Number, third));
        Assert.Null(Code("int", Number, almostFive));
        Assert.Null(Code("bool", Number, new BigNumber("0.99999999999999999999999999999999")));
        Assert.Contains("0.33333333333333333333333333333333333333", CSharpCode.Value(Of("decimal"), null, Number, third).Problem, StringComparison.Ordinal);
        Assert.Equal("0.3333333333333333", Code("double", Number, third));
        Assert.Equal("1.2345678901234568E+37", Code("double", Number, new BigNumber("12345678901234567890123456789012345678")));
        Assert.Equal("0.5m", Code("decimal", Number, new BigNumber("0.5")));
    }

    /// <summary>Deep review 3.84.0 code-write, GD15: a DateOnly dropped the time of day without a word – "&gt; 1.10. 14:00" became "&gt; 1.10.".</summary>
    [Fact]
    public void A_time_of_day_does_not_fit_a_date_only()
    {
        var value = CSharpCode.Value(Of("DateOnly"), null, Date, new DateTime(2026, 10, 5, 14, 0, 0));

        Assert.Null(value.Code);
        Assert.Contains("DateOnly", value.Problem, StringComparison.Ordinal);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GG2 and GD21: characters that turn the writing direction, have no width or are half of a pair
    /// stand as escapes – the preview showed another text than was written, U+2028 in a char did not compile. The value
    /// stays the same; an emoji with a joiner is left readable.
    /// </summary>
    [Theory]
    [InlineData("a\u202Eb", "\"a\\u202Eb\"")]
    [InlineData("a\u2066b\u200B\uFEFF", "\"a\\u2066b\\u200B\\uFEFF\"")]
    [InlineData("a\u00ADb\u180E", "\"a\\u00ADb\\u180E\"")] // soft hyphen, vowel separator (code review of R22, finding 8)
    [InlineData("a\U000E0041", "\"a\\uDB40\\uDC41\"")] // a tag character: an A nobody sees
    [InlineData("\u0645\u06CC\u200C\u062E", "\"\u0645\u06CC\u200C\u062E\"")]
    [InlineData("\uD83D\uDC69\u200D\uD83D\uDCBB", "\"\uD83D\uDC69\u200D\uD83D\uDCBB\"")]
    public void Characters_that_hide_are_escapes_in_a_text(string value, string expected)
    {
        var literal = CSharpCode.String(value);

        Assert.Equal(expected, literal);
        Assert.Equal(value, ((Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax)Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(literal)).Token.ValueText);
    }

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u202E")]
    public void Characters_that_hide_are_escapes_in_a_char(string value) =>
        Assert.Equal($"'\\u{(int)value[0]:X4}'", Code("char", Text, value));

    /// <summary>GG2: half of a surrogate pair became U+FFFD in the file – not as theory data, an attribute cannot hold it either.</summary>
    [Fact]
    public void Half_of_a_pair_is_an_escape()
    {
        Assert.Equal("\"\\uD83D!\"", CSharpCode.String("\uD83D!"));
        Assert.Equal("\"!\\uDE00\"", CSharpCode.String("!\uDE00"));
        Assert.Equal("'\\uD83D'", Code("char", Text, "\uD83D"));
    }

    /// <summary>GG2: a comment shows them as a dot – there is nothing to escape in it.</summary>
    [Fact]
    public void Characters_that_hide_are_visible_in_a_comment() =>
        Assert.Equal("// a·b c·", CSharpCode.Comment("a\u202Eb\nc\uD83D"));
}
