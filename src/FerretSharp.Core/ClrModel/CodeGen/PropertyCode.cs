using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>C# for a column the entity has no property for yet (WP-23).</summary>
/// <param name="Declaration">The property, e.g. <c>public string? Fax { get; set; }</c>.</param>
/// <param name="Configuration">Its line for an <c>IEntityTypeConfiguration</c>, e.g. <c>builder.Property(x =&gt; x.Fax).HasMaxLength(30);</c>.</param>
/// <param name="Notes">Where name, type or converter came from, and what is left to do by hand.</param>
/// <param name="Type">The C# type without nullability: <c>string</c>.</param>
public sealed record PropertySuggestion(string Column, string Name, string Type, string Declaration, string Configuration, IReadOnlyList<string> Notes);

/// <summary>
/// A property for a column in the style of the linked project, from the model export only (decision of the user, WP-23):
/// name, type and converter of the same column elsewhere in the model; for a one-character text column the project's own
/// yes/no converter (<c>J</c>/<c>N</c>); otherwise the name in PascalCase and the type EF Core would read. The configuration
/// is written fluent; <c>HasColumnName</c> only if the project does not name its columns by a convention
/// (<c>KundenId</c> → <c>KUNDEN_ID</c>) or the column does not follow it.
/// </summary>
public static partial class PropertyCode
{
    /// <summary>Share of properties whose column follows <see cref="UpperSnake"/> above which the project counts as using it.</summary>
    private const double ConventionShare = 0.95;

    /// <param name="key">
    /// The key property a foreign key of the column references: EF Core builds no model with another type on one side (deep review
    /// 3.84.0 code-write, GD9) – its type wins if the column can hold it.
    /// </param>
    public static PropertySuggestion Suggest(ModelExport model, ColumnInfo column, (EntityExport Entity, PropertyExport Property)? key = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(column);
        var properties = model.Entities.SelectMany(e => e.Properties).Where(p => !p.IsShadow && p.Column is not null).ToList();
        var notes = new List<string>();

        string name;
        string type;
        string? converter;
        var needsInstance = false;
        string? storedAs = null;
        IReadOnlyList<ValueMapping>? values;
        // The same column elsewhere counts only if its property can read this column: AKTIV as NUMBER(1) → bool says
        // nothing about a CHAR(1) AKTIV, which needs the project's yes/no converter (E2E of WP-23).
        var anyTable = new TableSummary("", "", TableKind.Table);
        var elsewhere = model.Entities
            .SelectMany(e => e.Properties.Where(p => !p.IsShadow && p.Column == column.Name)
                .Where(p => !ColumnTypeCheck.Check(e, p, anyTable, column, readOnly: false).Any(m => m.Kind == ColumnMismatchKind.Type)))
            .GroupBy(p => (p.Name, p.ClrType, p.Converter, StoredAs: StoredAs(p, column)))
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        if (elsewhere is not null)
        {
            (name, type, converter, storedAs) = elsewhere.Key;
            values = elsewhere.First().Values;
            needsInstance = elsewhere.Any(p => p.ConverterNeedsInstance);
            notes.Add(TextFormat.Plural(elsewhere.Count(), ClrModelText.PropertyLikeElsewhereOne, ClrModelText.PropertyLikeElsewhereOther, column.Name));
        }
        else
        {
            name = PascalCase(column.Name);
            if (IsOneCharacterText(column) && YesNoConverter(properties) is { } yesNo)
            {
                (type, converter) = ("bool", yesNo.Converter);
                var like = properties.First(p => p.Converter == yesNo.Converter && p.ClrType == "bool");
                (values, needsInstance) = (like.Values, like.ConverterNeedsInstance);
                notes.Add(TextFormat.Plural(yesNo.Count, ClrModelText.PropertyYesNoOne, ClrModelText.PropertyYesNoOther, yesNo.Converter));
            }
            else
            {
                (type, converter, values) = (DefaultType(column), null, null);
            }
        }

        if (key is var (principal, references) && references.ClrType != type
            && !ColumnTypeCheck.Check(principal, references, anyTable, column, readOnly: false).Any(m => m.Kind == ColumnMismatchKind.Type))
        {
            (type, converter, values, storedAs) = (references.ClrType, references.Converter, references.Values, StoredAs(references, column));
            needsInstance = references.ConverterNeedsInstance;
            notes.Clear();
            notes.Add(TextFormat.Format(ClrModelText.PropertyLikeKey, $"{ClrModelMapping.ShortName(principal.ClrType)}.{references.Name}"));
        }

        if (converter is not null && (needsInstance || !IsTypeName(converter)))
        {
            notes.Add(TextFormat.Format(ClrModelText.PropertyConverterByHand, converter));
            converter = null;
        }

        name = CSharpCode.Identifier(name);
        var configuration = new StringBuilder($"builder.Property(x => x.{name})");
        if (!UsesConvention(properties) || UpperSnake(name) != column.Name)
        {
            configuration.Append($".HasColumnName({CSharpCode.String(column.Name)})");
        }

        if (converter is not null)
        {
            configuration.Append($".HasConversion<{converter}>()");
        }
        else if (storedAs is not null)
        {
            configuration.Append($".HasConversion<{storedAs}>()");
        }
        else if (type == "string" && OracleTypes.HasLength(column.DataType) && column.Length is { } length)
        {
            configuration.Append($".HasMaxLength({length})");
        }
        else if (type == "decimal" && column.Precision is { } precision)
        {
            configuration.Append($".HasPrecision({precision}, {column.Scale ?? 0})");
        }

        // What the database fills in itself (R4a): EF must not write a virtual column (ORA-54013) or an identity column
        // GENERATED ALWAYS (ORA-32795), and leaves a column with a default to the database only if told so.
        if (column.IsVirtual && !string.IsNullOrWhiteSpace(column.Default))
        {
            configuration.Append($".HasComputedColumnSql({CSharpCode.String(column.Default.Trim())})");
        }
        else if (column.IsIdentity)
        {
            configuration.Append(".ValueGeneratedOnAdd()");
        }
        else if (DefaultOf(column) is { } @default)
        {
            // With it EF leaves a property at its CLR default out of the INSERT: false was stored as 'J', a 0 as 5 (deep review
            // 3.84.0 code-write, GD1; measured with EF Core 8). What the database computes stays: without the line EF writes 0
            // where a sequence gives the number, also into a decimal key (code review of R22, finding 1; measured).
            var own = column.Nullable ? null : OwnDefault(type, values);
            var literal = own is null ? null : LiteralDefault(@default);
            if (own is null || literal is null)
            {
                configuration.Append($".HasDefaultValueSql({CSharpCode.String(@default)})");
                if (own is not null)
                {
                    notes.Add(TextFormat.Format(ClrModelText.PropertyDefaultComputed, @default, own.Value.Code));
                }
            }
            else if (!IsSame(literal.Value, own.Value.Stored))
            {
                notes.Add(TextFormat.Format(ClrModelText.PropertyDefaultLeftOut, @default, own.Value.Code));
            }
        }

        if (type == "string" && !column.Nullable)
        {
            configuration.Append(".IsRequired()");
        }

        configuration.Append(';');
        var declaration = (type, column.Nullable) switch
        {
            (_, true) => $"public {type}? {name} {{ get; set; }}",
            ("string", false) => $"public string {name} {{ get; set; }} = \"\";", // nullable reference types: never null
            ("byte[]", false) => $"public byte[] {name} {{ get; set; }} = [];",
            _ => $"public {type} {name} {{ get; set; }}",
        };
        return new PropertySuggestion(column.Name, name, type, declaration, configuration.ToString(), notes);
    }

    /// <summary><c>KundenId</c> → <c>KUNDEN_ID</c>, <c>PLZ</c> → <c>PLZ</c>, <c>HttpUrl2</c> → <c>HTTP_URL2</c>.</summary>
    public static string UpperSnake(string name)
    {
        var result = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            var boundary = i > 0 && char.IsUpper(c)
                           && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || i + 1 < name.Length && char.IsUpper(name[i - 1]) && char.IsLower(name[i + 1]));
            if (boundary)
            {
                result.Append('_');
            }

            result.Append(char.ToUpperInvariant(c));
        }

        return result.ToString();
    }

    /// <summary>
    /// <c>KUNDEN_ID</c> → <c>KundenId</c>; a name with lower case letters (<c>"Nummer"</c>) keeps them, upper-cased at the
    /// start. Always a C# identifier (R4a): other characters part words like <c>_</c> (<c>NR#</c> → <c>Nr</c>,
    /// <c>"Größe (cm)"</c> → <c>GrößeCm</c>), a leading digit gets a <c>_</c>.
    /// </summary>
    public static string PascalCase(string column)
    {
        var keepCase = column.Any(char.IsLower);
        var name = string.Concat(NonWordCharacters().Split(column).Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + (keepCase ? p[1..] : p[1..].ToLowerInvariant())));
        return name.Length == 0 || char.IsDigit(name[0]) ? "_" + name : name;
    }

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWordCharacters();

    /// <summary>Most properties of the project have the column <see cref="UpperSnake"/> makes of their name: a naming convention.</summary>
    private static bool UsesConvention(IReadOnlyList<PropertyExport> properties) =>
        properties.Count > 0 && properties.Count(p => p.Column == UpperSnake(p.Name)) >= properties.Count * ConventionShare;

    /// <summary>The model names its columns by <see cref="UpperSnake"/> (WP-104: a renamed column then needs no column name).</summary>
    internal static bool UsesConvention(ModelExport model) =>
        UsesConvention([.. model.Entities.SelectMany(e => e.Properties).Where(p => !p.IsShadow && p.Column is not null)]);

    // VARCHAR2 or CHAR; whether NCHAR(1) should count too is open (R6b protocol).
    private static bool IsOneCharacterText(ColumnInfo column) => OracleTypes.HasLengthSemantics(column.DataType) && column.Length == 1;

    /// <summary>
    /// The type in <c>HasConversion&lt;T&gt;()</c> where the project chose only that and EF the converter: an enum or Guid as text, a
    /// TimeSpan as ticks. The export names no converter then, only what is stored; without the line EF reads another type from the
    /// column (deep review 3.84.0 code-write, GD8; code review of R22, finding 3). Null where EF stores that type anyway (measured
    /// with the Oracle provider 8.23): the export does not tell the two apart. So never from one number to another: a <c>decimal</c>
    /// on <c>HasColumnType("NUMBER(10)")</c> is exported as stored as <c>int</c>, and that line at a <c>NUMBER(12,2)</c> cut off
    /// the decimals (review of the last fixes, B1). EF reads a NUMBER into every number type without it – not a <c>BINARY_DOUBLE</c> or
    /// <c>BINARY_FLOAT</c>, whose own type the conversion then names.
    /// </summary>
    private static string? StoredAs(PropertyExport property, ColumnInfo column) => property switch
    {
        { Converter: not null } or { ProviderClrType: null } => null,
        { ClrType: "string" or "char" or "Uri" or "IPAddress", ProviderClrType: "string" } => null,
        { ClrType: var type, ProviderClrType: { } stored } when IsNumber(type) && IsNumber(stored)
            && (column.DataType, stored) is not (("BINARY_DOUBLE", "double") or ("BINARY_FLOAT", "float")) => null,
        { ProviderClrType: "string", ClrType: not "byte[]" and var type } when type.EndsWith("[]", StringComparison.Ordinal) || type.Contains('<', StringComparison.Ordinal) => null, // a list, as JSON
        { ProviderClrType: not "string", ClrType: not "bool", Values: not null } => null, // an enum as a number
        _ => property.ProviderClrType,
    };

    private static bool IsNumber(string type) =>
        type is "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "decimal" or "double" or "float";

    /// <summary>
    /// The CLR default of a type where it is a value of its own (<c>false</c>, <c>0</c>) and what the database stores for it; null
    /// where it only means "not set" (<c>DateTime.MinValue</c>, an empty Guid, null).
    /// </summary>
    private static (string Code, string? Stored)? OwnDefault(string type, IReadOnlyList<ValueMapping>? values) => type switch
    {
        "bool" => ("false", values is null ? "0" : values.FirstOrDefault(v => v.ClrValue == "False")?.ProviderValue),
        "TimeSpan" => ("TimeSpan.Zero", "0"),
        _ when IsNumber(type) => ("0", "0"),
        _ when values is not null => ("0", values.FirstOrDefault(v => v.ClrValue == "0")?.ProviderValue), // an enum
        _ => null,
    };

    /// <summary>
    /// The default as the database has it, without comments before or behind it (<c>DATA_DEFAULT</c> keeps them, measured); null
    /// without one – also for <c>NULL</c>, which is how a default is taken back (second code review of R22, B and C).
    /// </summary>
    private static string? DefaultOf(ColumnInfo column)
    {
        var text = column.Default ?? "";
        var tokens = SqlTokenizer.Significant(text);
        return tokens.Count == 0 || WithoutParentheses(tokens) is [var only] && only.IsWord("NULL") ? null : text[tokens[0].Start..tokens[^1].End];
    }

    private static List<SqlToken> WithoutParentheses(List<SqlToken> tokens)
    {
        while (tokens is [var first, .., var last] && first.IsSymbol("(") && last.IsSymbol(")"))
        {
            tokens = tokens[1..^1];
        }

        return tokens;
    }

    /// <summary>
    /// The value of a default that is a literal (<c>5</c>, <c>(-1)</c>, <c>'J'</c>, <c>TRUE</c>, <c>INTERVAL '1' DAY</c>), a number as
    /// such; null for what the database computes (<c>"APP"."SEQ"."NEXTVAL"</c>, a function).
    /// </summary>
    private static (string Text, decimal? Number)? LiteralDefault(string @default)
    {
        var tokens = WithoutParentheses(SqlTokenizer.Significant(@default));
        var sign = tokens is [{ Kind: SqlTokenKind.Symbol, Value: "+" or "-" }, _] ? tokens[0].Value : "";
        return tokens is [_, _] && sign.Length > 0 ? Literal(tokens[1..]) : Literal(tokens);

        (string, decimal?)? Literal(List<SqlToken> of) => of switch
        {
            [{ Kind: SqlTokenKind.Number, Value: var number }] =>
                (number, decimal.TryParse(sign + number.TrimEnd('d', 'D', 'f', 'F'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null),
            [{ Kind: SqlTokenKind.Text, Value: var text }] when sign.Length == 0 => (SqlTokenizer.TextOf(text), null),
            [var word] when word.IsWord("TRUE") => ("TRUE", 1),
            [var word] when word.IsWord("FALSE") => ("FALSE", 0),
            [var word, { Kind: SqlTokenKind.Text, Value: var text }, .. var unit] when word.IsWord("INTERVAL") && unit.All(IsUnit) =>
                (text, SqlTokenizer.TextOf(text).All(c => c is '0' or ' ' or ':' or '.' or '+' or '-') ? 0 : null),
            _ => null,
        };

        static bool IsUnit(SqlToken token) => token.Kind is SqlTokenKind.Word or SqlTokenKind.Number || token.IsSymbol("(") || token.IsSymbol(")") || token.IsSymbol(",");
    }

    /// <summary>The literal is what the database stores for the CLR default: numbers by value (<c>0.0</c>), text without the blanks of CHAR.</summary>
    private static bool IsSame((string Text, decimal? Number) literal, string? stored) =>
        literal.Number is { } number
            ? decimal.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out var other) && number == other
            : stored is not null && literal.Text.TrimEnd() == stored.TrimEnd();

    /// <summary>The converter the project uses most for bools stored as text (<c>J</c>/<c>N</c>), and how often.</summary>
    private static (string Converter, int Count)? YesNoConverter(IEnumerable<PropertyExport> properties) =>
        properties.Where(p => p is { ClrType: "bool", Converter: not null, ProviderClrType: "string" })
            .GroupBy(p => p.Converter!)
            .OrderByDescending(g => g.Count())
            .Select(g => (g.Key, g.Count()))
            .FirstOrDefault() is { Key: not null } found ? found : null;

    /// <summary>
    /// A converter usable as <c>HasConversion&lt;T&gt;()</c>: a plain type name, not one built inline (<c>ValueConverter&lt;bool, string&gt;</c>).
    /// An older export does not say which need arguments (<see cref="PropertyExport.ConverterNeedsInstance"/>); of EF Core's own these two do.
    /// </summary>
    private static bool IsTypeName(string converter) =>
        !converter.Contains('<', StringComparison.Ordinal) && !converter.StartsWith("ValueConverter", StringComparison.Ordinal)
        && converter is not ("BoolToStringConverter" or "StringToBytesConverter");

    /// <summary>What EF Core with the Oracle provider reads from the column (.claude/rules/oracle.md, Typen).</summary>
    internal static string DefaultType(ColumnInfo column) => column.DataType switch
    {
        "NUMBER" when column.Scale is 0 && column.Precision is { } p => p <= 9 ? "int" : p <= 18 ? "long" : "decimal",
        "NUMBER" => "decimal",
        "FLOAT" or "BINARY_DOUBLE" => "double",
        "BINARY_FLOAT" => "float",
        "BOOLEAN" => "bool",
        "DATE" => "DateTime",
        "RAW" when column.Length == 16 => "Guid",
        "RAW" or "BLOB" or "LONG RAW" => "byte[]",
        _ when OracleTypes.IsTimestamp(column.DataType) => OracleTypes.HasTimeZone(column.DataType) ? "DateTimeOffset" : "DateTime",
        _ when OracleTypes.IsDayToSecond(column.DataType) => "TimeSpan",
        _ => "string",
    };
}
