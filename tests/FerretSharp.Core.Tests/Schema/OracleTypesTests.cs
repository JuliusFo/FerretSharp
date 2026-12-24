using System.Globalization;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Schema;

public sealed class OracleTypesTests
{
    private static ColumnInfo Column(string type, int? length = null, bool charSemantics = false, int? precision = null, int? scale = null) =>
        new("C", type, length, charSemantics, precision, scale, true, false, null, 1);

    /// <summary>R6b (review 3.40.0, B11): the last type decisions outside <see cref="OracleTypes"/> moved in.</summary>
    [Theory]
    [InlineData("NUMBER", true, false, false)]
    [InlineData("INTEGER", false, false, false)]
    [InlineData("FLOAT", false, true, false)]
    [InlineData("BINARY_FLOAT", false, true, false)]
    [InlineData("BINARY_DOUBLE", false, true, false)]
    [InlineData("RAW", false, false, true)]
    [InlineData("LONG RAW", false, false, false)]
    public void Number_floating_point_and_raw(string type, bool number, bool floating, bool raw)
    {
        Assert.Equal(number, OracleTypes.IsNumber(type));
        Assert.Equal(floating, OracleTypes.IsFloatingPoint(type));
        Assert.Equal(raw, OracleTypes.IsRaw(type));
    }

    /// <summary>Whose input reads "324.322" as 324322 (feedback 2026-12-10): NUMBER with scale 0 or less and INTEGER only.</summary>
    [Theory]
    [InlineData("NUMBER", 10, 0, true)]
    [InlineData("NUMBER", null, 0, true)]
    [InlineData("INTEGER", null, null, true)]
    [InlineData("NUMBER", 10, 2, false)]
    [InlineData("NUMBER", null, null, false)]
    [InlineData("NUMBER", 5, -2, true)] // hundreds, shown as "32.400" (deep review 3.83.0 read path, A21)
    [InlineData("FLOAT", 10, null, false)]
    [InlineData("BINARY_DOUBLE", null, 0, false)]
    public void Whole_numbers_are_number_without_decimals_or_integer(string type, int? precision, int? scale, bool whole) =>
        Assert.Equal(whole, OracleTypes.HoldsWholeNumbers(Column(type, precision: precision, scale: scale)));

    /// <summary>Display and DDL differ only in BYTE: shown it is the usual default, in DDL it is always stated.</summary>
    [Theory]
    [InlineData("VARCHAR2", 50, true, null, null, "VARCHAR2(50 CHAR)", "VARCHAR2(50 CHAR)")]
    [InlineData("VARCHAR2", 50, false, null, null, "VARCHAR2(50)", "VARCHAR2(50 BYTE)")]
    [InlineData("CHAR", 3, false, null, null, "CHAR(3)", "CHAR(3 BYTE)")]
    [InlineData("NVARCHAR2", 20, true, null, null, "NVARCHAR2(20)", "NVARCHAR2(20)")]
    [InlineData("RAW", 16, false, null, null, "RAW(16)", "RAW(16)")]
    [InlineData("NUMBER", null, false, 12, 2, "NUMBER(12,2)", "NUMBER(12,2)")]
    [InlineData("NUMBER", null, false, 10, 0, "NUMBER(10)", "NUMBER(10)")]
    [InlineData("NUMBER", null, false, null, 0, "INTEGER", "INTEGER")]
    [InlineData("NUMBER", null, false, null, 2, "NUMBER(*,2)", "NUMBER(*,2)")]
    [InlineData("NUMBER", null, false, null, null, "NUMBER", "NUMBER")]
    [InlineData("FLOAT", null, false, 126, null, "FLOAT(126)", "FLOAT(126)")]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", null, false, null, 6, "TIMESTAMP(6) WITH TIME ZONE", "TIMESTAMP(6) WITH TIME ZONE")]
    public void Display_and_ddl_type(string type, int? length, bool charSemantics, int? precision, int? scale, string display, string ddl)
    {
        var column = Column(type, length, charSemantics, precision, scale);

        Assert.Equal(display, OracleTypes.DisplayType(column));
        Assert.Equal(display, column.DisplayType);
        Assert.Equal(ddl, OracleTypes.DdlType(column));
    }

    /// <summary>R5b (review 3.31.0, B8): the type decisions that stood as string comparisons all over the code.</summary>
    [Theory]
    [InlineData("CHAR", "fixed", "semantics")]
    [InlineData("NCHAR", "fixed", "national")]
    [InlineData("VARCHAR2", "semantics")]
    [InlineData("NVARCHAR2", "national")]
    [InlineData("NCLOB", "national")]
    [InlineData("CLOB")]
    [InlineData("NUMBER", "decimal")]
    [InlineData("FLOAT", "decimal")]
    [InlineData("INTEGER", "decimal")]
    [InlineData("BINARY_DOUBLE")]
    [InlineData("DATE")]
    [InlineData("TIMESTAMP(6)", "timestamp")]
    [InlineData("TIMESTAMP(3) WITH TIME ZONE", "timestamp", "zone")]
    [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "timestamp", "local")]
    [InlineData("INTERVAL YEAR(2) TO MONTH", "interval", "year")]
    [InlineData("INTERVAL DAY(2) TO SECOND(6)", "interval", "day")]
    public void Type_kinds(string type, params string[] kinds)
    {
        Assert.Equal(kinds.Contains("fixed"), OracleTypes.IsFixedChar(type));
        Assert.Equal(kinds.Contains("national"), OracleTypes.IsNational(type));
        Assert.Equal(kinds.Contains("semantics"), OracleTypes.HasLengthSemantics(type));
        Assert.Equal(kinds.Contains("decimal"), OracleTypes.IsDecimalNumber(type));
        Assert.Equal(kinds.Contains("timestamp"), OracleTypes.IsTimestamp(type));
        Assert.Equal(kinds.Contains("zone"), OracleTypes.HasTimeZone(type));
        Assert.Equal(kinds.Contains("local"), OracleTypes.IsLocalTimeZone(type));
        Assert.Equal(kinds.Contains("interval"), OracleTypes.IsInterval(type));
        Assert.Equal(kinds.Contains("year"), OracleTypes.IsYearToMonth(type));
        Assert.Equal(kinds.Contains("day"), OracleTypes.IsDayToSecond(type));
    }

    [Theory]
    [InlineData("VARCHAR2", false, true)]
    [InlineData("VARCHAR2", true, false)]
    [InlineData("CHAR", false, true)]
    [InlineData("NVARCHAR2", false, false)] // national types always count characters
    [InlineData("RAW", false, true)]
    public void Length_in_bytes(string type, bool charSemantics, bool bytes) =>
        Assert.Equal(bytes, OracleTypes.LengthInBytes(Column(type, 10, charSemantics)));

    [Theory]
    [InlineData("VARCHAR2", "NCHAR", true)]
    [InlineData("NUMBER", "FLOAT", true)]
    [InlineData("DATE", "TIMESTAMP(6)", true)]
    [InlineData("VARCHAR2", "CLOB", false)]
    [InlineData("NUMBER", "VARCHAR2", false)]
    public void Families_that_modify_can_convert_between(string from, string to, bool same) =>
        Assert.Equal(same, OracleTypes.Family(from) == OracleTypes.Family(to));

    /// <summary>
    /// Each row is a case of the WP-23 experiment against Oracle 23 with a value in the column (empty columns take every
    /// change of the same kind except to or from a LOB).
    /// </summary>
    [Theory]
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(20 BYTE)", ColumnTypeChange.Same)]
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(50 BYTE)", ColumnTypeChange.Free)]
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(20 CHAR)", ColumnTypeChange.Free)]
    [InlineData("VARCHAR2(20 BYTE)", "NVARCHAR2(20)", ColumnTypeChange.Free)]
    [InlineData("VARCHAR2(20 BYTE)", "CHAR(20 BYTE)", ColumnTypeChange.ChangesValues)] // padded with blanks (review 3.40.0, A9)
    [InlineData("CHAR(1 BYTE)", "VARCHAR2(1 BYTE)", ColumnTypeChange.Free)]
    [InlineData("CHAR(3 BYTE)", "VARCHAR2(3 BYTE)", ColumnTypeChange.ChangesValues)] // keeps the padding (review 3.44.0, A7)
    [InlineData("VARCHAR2(1 BYTE)", "CHAR(1 BYTE)", ColumnTypeChange.Free)] // nothing to pad
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(10 BYTE)", ColumnTypeChange.MayFailOnValues)] // ORA-01441 only if a value is longer
    [InlineData("VARCHAR2(20 CHAR)", "VARCHAR2(20 BYTE)", ColumnTypeChange.MayFailOnValues)]
    [InlineData("RAW(16)", "RAW(8)", ColumnTypeChange.MayFailOnValues)]
    [InlineData("NVARCHAR2(20)", "VARCHAR2(20 BYTE)", ColumnTypeChange.NeedsEmptyColumn)] // ORA-01439
    [InlineData("VARCHAR2(20 BYTE)", "NUMBER(10)", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("NUMBER(10)", "VARCHAR2(20 BYTE)", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("VARCHAR2(20 BYTE)", "CLOB", ColumnTypeChange.NotPossible)] // ORA-22858, also when empty
    [InlineData("CLOB", "VARCHAR2(4000 BYTE)", ColumnTypeChange.NotPossible)]
    [InlineData("NUMBER(10)", "NUMBER(12)", ColumnTypeChange.Free)]
    [InlineData("NUMBER(10)", "NUMBER(12,2)", ColumnTypeChange.Free)]
    [InlineData("NUMBER(12,2)", "NUMBER(14,4)", ColumnTypeChange.Free)]
    [InlineData("NUMBER(10)", "NUMBER", ColumnTypeChange.Free)]
    [InlineData("NUMBER(10)", "FLOAT", ColumnTypeChange.Free)]
    [InlineData("NUMBER(10)", "NUMBER(6)", ColumnTypeChange.NeedsEmptyColumn)] // ORA-01440
    [InlineData("NUMBER(10)", "NUMBER(10,2)", ColumnTypeChange.NeedsEmptyColumn)] // fewer integer digits
    [InlineData("NUMBER(12,2)", "NUMBER(12,3)", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("NUMBER(12,2)", "NUMBER(12)", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("NUMBER(12,2)", "INTEGER", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("FLOAT", "NUMBER(10,2)", ColumnTypeChange.NeedsEmptyColumn)]
    [InlineData("DATE", "TIMESTAMP(6)", ColumnTypeChange.Free)]
    [InlineData("DATE", "TIMESTAMP(3)", ColumnTypeChange.Free)]
    [InlineData("TIMESTAMP(6)", "DATE", ColumnTypeChange.ChangesValues)] // the fractional seconds go (review 3.40.0, A9)
    [InlineData("TIMESTAMP(0)", "DATE", ColumnTypeChange.Free)]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP(6)", ColumnTypeChange.Free)]
    [InlineData("TIMESTAMP(6)", "TIMESTAMP(3)", ColumnTypeChange.NeedsEmptyColumn)] // ORA-30082
    [InlineData("TIMESTAMP(6)", "TIMESTAMP(6) WITH TIME ZONE", ColumnTypeChange.NeedsEmptyColumn)] // ORA-01439
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", "TIMESTAMP(6)", ColumnTypeChange.NeedsEmptyColumn)]
    public void Type_changes_as_oracle_takes_them_with_data(string from, string to, ColumnTypeChange change) =>
        Assert.Equal(change, OracleTypes.ChangeOf(Parse(from), Parse(to)));

    /// <summary>How a change alters the values that stay; padding also where the change may fail on long values (review 3.44.0, A7, A13).</summary>
    [Theory]
    [InlineData("TIMESTAMP(6)", "DATE", ValueChange.CutsFractions)]
    [InlineData("VARCHAR2(20 BYTE)", "CHAR(20 BYTE)", ValueChange.PadsWithBlanks)]
    [InlineData("VARCHAR2(20 BYTE)", "CHAR(10 BYTE)", ValueChange.PadsWithBlanks)] // may fail on long values, pads the rest
    [InlineData("CHAR(3 BYTE)", "VARCHAR2(3 BYTE)", ValueChange.KeepsBlanks)]
    [InlineData("NCHAR(3)", "NVARCHAR2(10)", ValueChange.KeepsBlanks)]
    [InlineData("CHAR(1 BYTE)", "VARCHAR2(1 BYTE)", ValueChange.None)]
    [InlineData("CHAR(3 BYTE)", "NCHAR(3)", ValueChange.None)]
    [InlineData("DATE", "TIMESTAMP(6)", ValueChange.None)]
    public void What_a_change_does_to_the_values(string from, string to, ValueChange change) =>
        Assert.Equal(change, OracleTypes.ValueChangeOf(Parse(from), Parse(to)));

    /// <summary>
    /// WP-51: an INSERT is not a MODIFY – date and time types take each other's values always (Oracle converts), whole if the
    /// column has the fractional digits and the time zone; other types keep every value only where MODIFY works with data.
    /// </summary>
    [Theory]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", "DATE", ValueFit.Full)] // the audit template case: MODIFY would need an empty column
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", "TIMESTAMP(6) WITH LOCAL TIME ZONE", ValueFit.Full)]
    [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "TIMESTAMP(6)", ValueFit.Full)]
    [InlineData("TIMESTAMP(6)", "DATE", ValueFit.Full)]
    [InlineData("TIMESTAMP(9)", "TIMESTAMP(6)", ValueFit.Full)]
    [InlineData("DATE", "TIMESTAMP(0)", ValueFit.Full)]
    [InlineData("DATE", "TIMESTAMP(6)", ValueFit.Lossy)] // fractions cut off
    [InlineData("DATE", "TIMESTAMP(6) WITH TIME ZONE", ValueFit.Lossy)]
    [InlineData("TIMESTAMP(6)", "TIMESTAMP(6) WITH TIME ZONE", ValueFit.Lossy)] // the offset is lost
    [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "TIMESTAMP(6) WITH TIME ZONE", ValueFit.Lossy)]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP(6)", ValueFit.Lossy)]
    [InlineData("VARCHAR2(50 BYTE)", "VARCHAR2(20 BYTE)", ValueFit.Full)]
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(50 BYTE)", ValueFit.Partial)] // short values go in, long ones fail
    [InlineData("VARCHAR2(40 BYTE)", "VARCHAR2(10 CHAR)", ValueFit.Full)] // 4 bytes per character: AL32UTF8 at most
    [InlineData("CHAR(8 BYTE)", "CHAR(2 CHAR)", ValueFit.Full)]
    [InlineData("VARCHAR2(39 BYTE)", "VARCHAR2(10 CHAR)", ValueFit.Partial)]
    [InlineData("VARCHAR2(30 CHAR)", "VARCHAR2(40 BYTE)", ValueFit.Partial)] // 40 single-byte characters are too many
    [InlineData("VARCHAR2(40 BYTE)", "NVARCHAR2(10)", ValueFit.None)] // national into database characters: ? for what is missing
    [InlineData("RAW(8)", "RAW(16)", ValueFit.Partial)]
    [InlineData("NUMBER(12)", "NUMBER(10)", ValueFit.Full)]
    [InlineData("NUMBER(10)", "NUMBER(12,2)", ValueFit.Lossy)] // rounded (measured; review 3.83.0 schema-compare-audit, A48)
    [InlineData("NUMBER(8)", "NUMBER(12,2)", ValueFit.Partial)] // ten digits before the point do not fit (ORA-01438)
    [InlineData("NUMBER(10)", "NUMBER", ValueFit.Partial)]
    [InlineData("VARCHAR2(30 BYTE)", "NUMBER(10)", ValueFit.None)]
    [InlineData("DATE", "VARCHAR2(30 BYTE)", ValueFit.None)]
    public void Values_fit_a_column_as_an_insert_stores_them(string column, string value, ValueFit fit) =>
        Assert.Equal(fit, OracleTypes.FitOf(Parse(column), Parse(value)));

    /// <summary>Text taken only partly grows to a type that keeps its values and takes the others whole, by MODIFY with data.</summary>
    [Theory]
    [InlineData("NUMBER(10)", "NUMBER(10,2)", "NUMBER(12,2)")]
    [InlineData("NUMBER(8)", "NUMBER(12,2)", "NUMBER(12,2)")]
    [InlineData("NUMBER(38)", "NUMBER(10,2)", "NUMBER")]
    [InlineData("NUMBER(10)", "NUMBER", "NUMBER")]
    [InlineData("VARCHAR2(30 BYTE)", "VARCHAR2(10 CHAR)", "VARCHAR2(30 CHAR)")]
    [InlineData("VARCHAR2(30 CHAR)", "VARCHAR2(40 BYTE)", "VARCHAR2(40 CHAR)")]
    [InlineData("VARCHAR2(20 BYTE)", "VARCHAR2(50 BYTE)", "VARCHAR2(50 BYTE)")]
    [InlineData("CHAR(5 BYTE)", "VARCHAR2(10 BYTE)", "CHAR(10 BYTE)")]
    [InlineData("RAW(8)", "RAW(16)", "RAW(16)")]
    [InlineData("CHAR(10 BYTE)", "VARCHAR2(3000 CHAR)", null)] // CHAR ends at 2000
    [InlineData("VARCHAR2(40 BYTE)", "VARCHAR2(10 CHAR)", null)] // takes them whole already
    [InlineData("VARCHAR2(30 BYTE)", "NUMBER(10)", null)]
    public void Text_taken_only_partly_grows_to_hold_both(string column, string value, string? widened) =>
        Assert.Equal(widened, OracleTypes.Widened(Parse(column), Parse(value)) is { } type ? OracleTypes.DdlType(type) : null);

    /// <summary>A type as written in DDL reads into the facets the dictionary shows after CREATE TABLE; DDL writes it back.</summary>
    [Theory]
    [InlineData("NUMBER(12)", "NUMBER", null, false, 12, 0, "NUMBER(12)")]
    [InlineData("number ( 12 , 2 )", "NUMBER", null, false, 12, 2, "NUMBER(12,2)")]
    [InlineData("NUMBER", "NUMBER", null, false, null, null, "NUMBER")]
    [InlineData("NUMBER(*)", "NUMBER", null, false, null, null, "NUMBER")]
    [InlineData("NUMBER(*,2)", "NUMBER", null, false, null, 2, "NUMBER(*,2)")]
    [InlineData("NUMBER(5,-2)", "NUMBER", null, false, 5, -2, "NUMBER(5,-2)")]
    [InlineData("INTEGER", "NUMBER", null, false, null, 0, "INTEGER")]
    [InlineData("INT", "NUMBER", null, false, null, 0, "INTEGER")]
    [InlineData("FLOAT", "FLOAT", null, false, 126, null, "FLOAT(126)")]
    [InlineData("FLOAT(63)", "FLOAT", null, false, 63, null, "FLOAT(63)")]
    [InlineData("VARCHAR2(30)", "VARCHAR2", 30, false, null, null, "VARCHAR2(30 BYTE)")]
    [InlineData("varchar2(30 char)", "VARCHAR2", 30, true, null, null, "VARCHAR2(30 CHAR)")]
    [InlineData("VARCHAR(10)", "VARCHAR2", 10, false, null, null, "VARCHAR2(10 BYTE)")]
    [InlineData("CHAR(1)", "CHAR", 1, false, null, null, "CHAR(1 BYTE)")]
    [InlineData("CHAR", "CHAR", 1, false, null, null, "CHAR(1 BYTE)")]
    [InlineData("NVARCHAR2(50)", "NVARCHAR2", 50, true, null, null, "NVARCHAR2(50)")]
    [InlineData("NCHAR", "NCHAR", 1, true, null, null, "NCHAR(1)")]
    [InlineData("RAW(16)", "RAW", 16, false, null, null, "RAW(16)")]
    [InlineData("DATE", "DATE", null, false, null, null, "DATE")]
    [InlineData("TIMESTAMP", "TIMESTAMP(6)", null, false, null, 6, "TIMESTAMP(6)")]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP(3)", null, false, null, 3, "TIMESTAMP(3)")]
    [InlineData("TIMESTAMP WITH TIME ZONE", "TIMESTAMP(6) WITH TIME ZONE", null, false, null, 6, "TIMESTAMP(6) WITH TIME ZONE")]
    [InlineData("timestamp(0)  with local   time zone", "TIMESTAMP(0) WITH LOCAL TIME ZONE", null, false, null, 0, "TIMESTAMP(0) WITH LOCAL TIME ZONE")]
    [InlineData("INTERVAL YEAR TO MONTH", "INTERVAL YEAR(2) TO MONTH", null, false, 2, 0, "INTERVAL YEAR(2) TO MONTH")]
    [InlineData("INTERVAL DAY(3) TO SECOND", "INTERVAL DAY(3) TO SECOND(6)", null, false, 3, 6, "INTERVAL DAY(3) TO SECOND(6)")]
    [InlineData("CLOB", "CLOB", null, false, null, null, "CLOB")]
    [InlineData("LONG RAW", "LONG RAW", null, false, null, null, "LONG RAW")]
    [InlineData("BINARY_DOUBLE", "BINARY_DOUBLE", null, false, null, null, "BINARY_DOUBLE")]
    [InlineData("SYS.XMLTYPE", "XMLTYPE", null, false, null, null, "XMLTYPE")]
    public void Parses_ddl_types(string text, string dataType, int? length, bool charSemantics, int? precision, int? scale, string ddl)
    {
        Assert.True(OracleTypes.TryParse(text, out var type));

        Assert.Equal(new ColumnInfo("", dataType, length, charSemantics, precision, scale, true, false, null, 0), type);
        Assert.Equal(ddl, OracleTypes.DdlType(type));
    }

    [Theory]
    [InlineData("")]
    [InlineData("VARCHAR2")]
    [InlineData("VARCHAR2(0)")]
    [InlineData("VARCHAR2(32768)")]
    [InlineData("CHAR(2001)")]
    [InlineData("NVARCHAR2(10 CHAR)")]
    [InlineData("RAW(16 BYTE)")]
    [InlineData("NUMBER(39)")]
    [InlineData("NUMBER(0)")]
    [InlineData("NUMBER(10,128)")]
    [InlineData("FLOAT(127)")]
    [InlineData("TIMESTAMP(10)")]
    [InlineData("INTERVAL YEAR TO SECOND")]
    [InlineData("ADDRESS_T")]
    [InlineData("NUMBER(10) NOT NULL")]
    public void Refuses_what_is_no_type(string text) => Assert.False(OracleTypes.TryParse(text, out _));

    [Theory]
    [InlineData("VARCHAR2", true)]
    [InlineData("NCHAR", true)]
    [InlineData("NUMBER", true)]
    [InlineData("BINARY_DOUBLE", true)]
    [InlineData("DATE", true)]
    [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", true)]
    [InlineData("INTERVAL YEAR(2) TO MONTH", true)]
    [InlineData("RAW", true)]
    [InlineData("ROWID", true)]
    [InlineData("BOOLEAN", true)]
    [InlineData("CLOB", false)]
    [InlineData("NCLOB", false)]
    [InlineData("BLOB", false)]
    [InlineData("BFILE", false)]
    [InlineData("LONG", false)]
    [InlineData("LONG RAW", false)]
    [InlineData("XMLTYPE", false)]
    [InlineData("JSON", false)]
    [InlineData("VECTOR", false)]
    [InlineData("ADDRESS_T", false)]
    public void Comparable_with_not_equal(string type, bool comparable)
    {
        Assert.Equal(comparable, OracleTypes.IsComparable(type));
        Assert.Equal(type is "LONG" or "LONG RAW", OracleTypes.IsLong(type));
    }

    /// <summary><c>VARCHAR2(20 BYTE)</c>, <c>NUMBER(12,2)</c>, <c>INTEGER</c>, <c>FLOAT</c>, <c>TIMESTAMP(6) WITH TIME ZONE</c> as the dictionary reports them.</summary>
    private static ColumnInfo Parse(string type)
    {
        if (type.StartsWith("TIMESTAMP", StringComparison.Ordinal) || type is "DATE" or "CLOB")
        {
            return Column(type);
        }

        switch (type)
        {
            case "INTEGER":
                return Column("NUMBER", scale: 0);
            case "FLOAT":
                return Column("FLOAT", precision: 126);
            case "NUMBER":
                return Column("NUMBER");
        }

        var open = type.IndexOf('(', StringComparison.Ordinal);
        var name = type[..open];
        var facets = type[(open + 1)..^1];
        if (name == "NUMBER")
        {
            var parts = facets.Split(',');
            return Column(name, precision: int.Parse(parts[0], CultureInfo.InvariantCulture), scale: parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0);
        }

        var words = facets.Split(' ');
        return Column(name, int.Parse(words[0], CultureInfo.InvariantCulture), charSemantics: name is "NVARCHAR2" or "NCHAR" || words.Length > 1 && words[1] == "CHAR");
    }
}
