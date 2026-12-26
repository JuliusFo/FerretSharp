using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// The filters of a tab as a LINQ <c>Where</c> over the entity (WP-15): property names instead of columns, enum members
/// and true/false instead of database values. The expression finds the same rows as the grid (decision of the user):
/// text searches ignore case through <c>ToUpper()</c>, a date without time means the whole day, "≠" includes NULL as
/// C# and EF do. Filters without a C# form (no property, no member for the value) stay out as comments – with a filter
/// group (WP-50) the whole group, since without one of its rows it would find other rows.
/// </summary>
public static partial class LinqFilter
{
    private const string Parameter = "x";

    /// <summary>Why a tab cannot be turned into C#; null if it can.</summary>
    public static string? Unavailable(TablePresentation presentation) =>
        presentation.Entity is null ? ClrModelText.NoEntity : null;

    /// <summary>
    /// The query source for the LINQ console: <c>db.Kunden</c>, or <c>db.Set&lt;Kunde&gt;()</c> without a DbSet property.
    /// </summary>
    public static string Source(TablePresentation presentation, string context = "db") =>
        Source((presentation.Entity ?? throw new InvalidOperationException("The table has no entity.")).Entity, context);

    /// <summary>
    /// The query source of an entity (<see cref="Source(TablePresentation, string)"/>), without the table's columns (WP-70, explorer menu).
    /// A join entity without a class is asked for by name: <c>db.Set&lt;Dictionary&lt;string, object&gt;&gt;("ArtikelTag")</c>.
    /// </summary>
    public static string Source(EntityExport entity, string context = "db") =>
        entity.DbSet is { } dbSet
            ? $"{context}.{CSharpCode.Identifier(dbSet)}"
            : $"{context}.Set<{entity.SetType ?? ClrModelMapping.ShortName(entity.ClrType)}>({(entity.IsSharedType ? CSharpCode.String(entity.Name) : "")})";

    /// <summary>
    /// <c>.Where(x => …)</c> for the enabled filters, or – with <paramref name="source"/> – a whole query
    /// (<c>db.Kunden.Where(…)</c>). <see cref="ExportText.Rows"/> counts the filters taken over, the warnings name the others.
    /// </summary>
    /// <param name="relations">What relation filters (WP-80) need of the C# model; without it they stay out as a comment.</param>
    public static ExportText Build(TablePresentation presentation, IEnumerable<FilterCondition> filters, string? source = null, LinqRelations? relations = null)
    {
        if (Unavailable(presentation) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var list = filters as IReadOnlyList<FilterCondition> ?? filters.ToList();
        var (conditions, skipped, taken, _, notes) = Terms(presentation, list, property => Member(Parameter, property), optionalGuard: null, parameters: null, relations: relations);

        var text = new System.Text.StringBuilder();
        foreach (var line in skipped)
        {
            text.Append(CSharpCode.Comment(TextFormat.Format(ClrModelText.FilterSkippedComment, line))).Append("\r\n");
        }

        foreach (var note in notes)
        {
            text.Append(CSharpCode.Comment(note)).Append("\r\n");
        }

        var indent = source is null ? "" : "    ";
        if (source is not null)
        {
            text.Append(source);
        }

        if (conditions.Count > 0)
        {
            if (source is not null)
            {
                text.Append("\r\n").Append(indent);
            }

            var head = $".Where({Parameter} => ";
            var continuation = "\r\n" + indent + new string(' ', head.Length - 3) + "&& ";
            text.Append(head).AppendJoin(continuation, conditions).Append(')');
        }

        return new ExportText(text.ToString().TrimEnd(), taken,
            [.. skipped.Select(s => TextFormat.Format(ClrModelText.FilterSkipped, s)), .. notes]);
    }

    /// <summary>
    /// The filters as C# conditions to join with <c>&amp;&amp;</c>, with the grid's semantics, over any member access – a
    /// path from the diagram's query (WP-69, <c>a.Kunde!.Name</c>). What has no C# form is in <see cref="LinqTerms.Skipped"/>
    /// (a group as a whole).
    /// </summary>
    /// <param name="memberOf">The access to a property of the table's entity: <c>x.Name</c>, <c>EF.Property&lt;int&gt;(x, "Id")</c>.</param>
    /// <param name="optionalGuard">
    /// The navigation the members hang on if it may be null (<c>a.Bearbeiter</c>), else null: in a NOT group it guards a
    /// condition on a property that is not nullable itself – the row without parent stays, as in the grid.
    /// </param>
    /// <param name="parameters">Per filter the name of its parameter ("als Parameter"), or null for a value in the code.</param>
    /// <param name="unique">
    /// Makes a parameter's name unique among the names of the code around it (two conditions on one column, review); the
    /// name as it is without.
    /// </param>
    /// <param name="relations">For relation filters (WP-80), which start at the entity <see cref="Parameter"/>.</param>
    /// <param name="negated">The caller negates the conditions: each is guarded against NULL like in a NOT group.</param>
    /// <param name="joinedLeft">The members hang on a navigation that may be null: EF takes every column for nullable, whatever its property says.</param>
    /// <param name="noneOf">They are asked for in a negated <c>Any</c>: a row they miss gives a row too many, not one missing.</param>
    internal static LinqTerms Terms(
        TablePresentation presentation, IReadOnlyList<FilterCondition> filters, Func<PropertyExport, string> memberOf, string? optionalGuard,
        IReadOnlyList<string?>? parameters, Func<string, string>? unique = null, LinqRelations? relations = null, bool negated = false, bool joinedLeft = false, bool noneOf = false)
    {
        var conditions = new List<string>();
        var skipped = new List<string>();
        var declared = new List<LinqParameter>();
        var notes = new List<string>();
        var taken = 0;
        foreach (var term in FilterGroups.Terms(filters))
        {
            var members = term.Indexes.Select(i => filters[i]).ToList();
            var guarded = negated || term.Group?.Kind == FilterGroupKind.None;
            var results = term.Indexes.Select(i =>
            {
                var own = new List<LinqParameter>();
                var result = filters[i].Relation is { } relation
                    ? RelationCode(presentation, relation, relations)
                    : Condition(presentation, filters[i], memberOf, optionalGuard, guarded, parameters?[i], own, unique, joinedLeft || optionalGuard is not null, noneOf);
                return (Filter: filters[i], Result: result, Parameters: own);
            }).ToList();
            if (results.All(r => r.Result.Code is not null))
            {
                notes.AddRange(results.Select(r => r.Result.Note).OfType<string>());
            }

            if (term.Group is not { } group)
            {
                var (filter, result, own) = results[0];
                if (result.Code is { } code)
                {
                    conditions.Add(code);
                    declared.AddRange(own);
                    taken++;
                }
                else
                {
                    skipped.Add($"{FilterText.Row(filter)}: {result.Problem}");
                }
            }
            else if (results.All(r => r.Result.Code is not null))
            {
                conditions.Add(GroupCode(group.Kind, results.Select(r => r.Result.Code!).ToList()));
                declared.AddRange(results.SelectMany(r => r.Parameters));
                taken += results.Count;
            }
            else
            {
                // Without one of its rows a group would find other rows than the grid: it stays out as a whole.
                var problems = results.Where(r => r.Result.Code is null).Select(r => $"{FilterText.Row(r.Filter)}: {r.Result.Problem}");
                skipped.Add(TextFormat.Format(ClrModelText.FilterGroupSkipped, FilterGroupLabels.Label(group.Kind),
                    string.Join(" | ", members.Select(f => FilterText.Row(f))), string.Join("; ", problems)));
            }
        }

        return new LinqTerms(conditions, skipped, taken, declared, notes);
    }

    /// <summary><c>x.Name</c>, or <c>EF.Property&lt;T&gt;(x, "Name")</c> for a shadow property, on <paramref name="target"/>.</summary>
    internal static string Member(string target, PropertyExport property) =>
        property.IsShadow
            ? $"EF.Property<{TablePresentation.ClrTypeText(property)}>({target}, {CSharpCode.String(property.Name)})"
            : $"{target}.{CSharpCode.Identifier(property.Name)}";


    /// <summary>
    /// A filter group (WP-50) as one condition: <c>(a || b)</c>, <c>!(a || b)</c>. C#'s <c>!</c> already keeps the rows
    /// whose comparison involves null, as the grid does.
    /// </summary>
    private static string GroupCode(FilterGroupKind kind, IReadOnlyList<string> codes)
    {
        var any = codes.Count == 1 ? codes[0] : string.Join(" || ", codes.Select(Parenthesized));
        return kind switch
        {
            FilterGroupKind.Any => codes.Count == 1 ? any : $"({any})",
            FilterGroupKind.None => $"!({any})",
            _ => throw new InvalidOperationException($"Unhandled filter group {kind}."),
        };
    }

    /// <summary>A condition joined by &amp;&amp; or || gets parentheses (unless it has them already), so it reads as one in a group.</summary>
    private static string Parenthesized(string code) =>
        (code.Contains(" && ", StringComparison.Ordinal) || code.Contains(" || ", StringComparison.Ordinal)) && !IsWrapped(code) ? $"({code})" : code;

    /// <summary>Whether one pair of parentheses encloses the whole code (string and char literals may hold parentheses too).</summary>
    private static bool IsWrapped(string code)
    {
        if (!code.StartsWith('(') || !code.EndsWith(')'))
        {
            return false;
        }

        var depth = 0;
        char? quote = null;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (quote is not null)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0 && i < code.Length - 1)
            {
                return false;
            }
        }

        return true;
    }

    /// <param name="inNotGroup">
    /// In a NOT group (WP-50) a condition on a nullable member is guarded (<c>x.Umsatz != null &amp;&amp; x.Umsatz &lt; 5000</c>):
    /// EF Core does not add NULL handling to a negated &lt;, &gt;, range or OR (<c>NOT ("Umsatz" &lt; 5000)</c> drops the NULL
    /// rows), the grid keeps them.
    /// </param>
    /// <param name="parameter">The name of the filter's parameter ("als Parameter", WP-69); null for its value in the code.</param>
    /// <param name="declared">Receives the parameters the condition uses.</param>
    private static CSharpValue Condition(
        TablePresentation presentation, FilterCondition filter, Func<PropertyExport, string> memberOf, string? optionalGuard, bool inNotGroup,
        string? parameter, List<LinqParameter> declared, Func<string, string>? unique, bool joinedLeft, bool noneOf)
    {
        var index = presentation.Details.IndexOf(filter.Column);
        if (index < 0)
        {
            return CSharpValue.Fails(ClrModelText.ColumnGone);
        }

        if (presentation.PropertyOf(index) is not { } property)
        {
            return CSharpValue.Fails(ClrModelText.NoProperty);
        }

        if (!presentation.IsEntityProperty(index))
        {
            return CSharpValue.Fails(TextFormat.Format(ClrModelText.PropertyOfOtherEntity, property.Name));
        }

        var column = presentation.Details.Columns[index];
        var values = presentation.ValuesOf(index);

        // The column holds NULL, the model says it never does – and EF believes the model: "== null" becomes 0 = 1, "!= null" goes, "!="
        // and a NOT lose the rows with NULL (deep review 3.84.0 code-write, GD5; measured with EF Core 8).
        var hidesNull = column.Nullable && !(property.ColumnNullable ?? property.Nullable) && !joinedLeft;
        if (hidesNull && filter.Op is FilterOperator.IsNull or FilterOperator.IsNotNull)
        {
            return CSharpValue.Fails(TextFormat.Format(ClrModelText.FilterPropertyNeverNull, property.Name));
        }

        var builder = new ConditionBuilder(property, values, column, memberOf(property), optionalGuard, joinedLeft, parameter, declared, unique);
        var result = builder.Build(filter, inNotGroup);
        return hidesNull && result.Code is not null && filter.Op == FilterOperator.NotEquals != inNotGroup
            ? result with { Note = TextFormat.Format(noneOf ? ClrModelText.FilterNullRowsTooMany : ClrModelText.FilterNullRowsMissing, FilterText.Row(filter), property.Name) }
            : result;
    }

    /// <param name="optionalGuard">The optional navigation the member hangs on; it guards a property that is not nullable itself.</param>
    /// <param name="joinedLeft">The member hangs on an optional navigation, guarded or not.</param>
    /// <param name="parameter">Writes the value as this parameter instead of a literal (WP-69).</param>
    private sealed class ConditionBuilder(
        PropertyExport property, ValueTable? values, ColumnInfo column, string m, string? optionalGuard, bool joinedLeft, string? parameter = null, List<LinqParameter>? declared = null,
        Func<string, string>? unique = null)
    {
        private readonly ColumnCategory _category = ColumnCategories.Of(column);

        private bool IsString => property.ClrType == "string" && values is null && property.Converter is null;

        private bool IsBool => property.ClrType == "bool";

        /// <summary>
        /// The member may be null: its property says so, or its column does behind an optional parent, where EF asks the column itself
        /// (review since 3.84.0, B: a parent that is there with NULL in the column was missing from a NOT).
        /// </summary>
        private bool MayBeNull => property.Nullable || joinedLeft && column.Nullable;

        /// <summary>
        /// What is null where the column has no value: the member, or the optional parent a property that is not nullable hangs on – after
        /// the LEFT JOIN its column is NULL too (deep review 3.84.0 code-write, GD4). Null if there always is one.
        /// </summary>
        private string? Absent => MayBeNull ? Asked : optionalGuard;

        /// <summary>
        /// The member as it is asked for null. A value type that is not nullable goes through <c>object</c>: bare or as <c>decimal?</c> the
        /// compiler calls the question always true (CS0472, CS8073). EF Core 8, 9 and 10 ask the column with the cast (measured by the
        /// code review, second pass) – not through <c>HasValue</c>, which EF Core 9 drops.
        /// </summary>
        private string Asked => property.Nullable || IsReference(property.ClrType) ? m : $"(object){m}";

        private static bool IsReference(string type) =>
            type is "string" or "object" or "Uri" or "Version" or "IPAddress" || type.EndsWith("[]", StringComparison.Ordinal) || type.Contains('<', StringComparison.Ordinal);

        /// <summary>A date column compared as DateTime/DateTimeOffset: a date without time means the whole day.</summary>
        private bool ByDay => _category is ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone
                              && property.ClrType is "DateTime" or "DateTimeOffset";

        /// <param name="guardNull">In a NOT group; "≠" needs no guard: EF and the grid both count NULL as "not equal".</param>
        public CSharpValue Build(FilterCondition filter, bool guardNull)
        {
            var result = Build(filter);
            var nullable = MayBeNull || property.ClrType is "string" or "byte[]";
            var guard = nullable ? Asked : optionalGuard;
            return guardNull && guard is not null && result.Code is { } code && filter.Op is not (FilterOperator.IsNull or FilterOperator.IsNotNull or FilterOperator.NotEquals)
                ? new CSharpValue($"{guard} != null && {code}")
                : result;
        }

        private CSharpValue Build(FilterCondition filter)
        {
            if (FilterRules.CountProblem(filter) is { } count)
            {
                return CSharpValue.Fails(count);
            }

            try
            {
                if (parameter is not null && filter.Op is not (FilterOperator.IsNull or FilterOperator.IsNotNull))
                {
                    return ParameterCondition(filter, parameter);
                }

                return filter.Op switch
                {
                    FilterOperator.IsNull => new CSharpValue($"{Asked} == null"),
                    FilterOperator.IsNotNull => new CSharpValue($"{Asked} != null"),
                    FilterOperator.Contains => Like(filter, "Contains"),
                    FilterOperator.StartsWith => Like(filter, "StartsWith"),
                    FilterOperator.EndsWith => Like(filter, "EndsWith"),
                    FilterOperator.In => In(filter.Values),
                    _ when IsBool => BoolCondition(filter),
                    _ when ByDay => DayCondition(filter),
                    FilterOperator.Between => new CSharpValue($"{Compare(">=", filter.Values[0])} && {Compare("<=", filter.Values[1])}"),
                    _ => new CSharpValue(Compare(Symbol(filter.Op), filter.Values[0])),
                };
            }
            catch (NoLiteralException e)
            {
                return CSharpValue.Fails(e.Message);
            }
        }

        /// <summary>Case-insensitive like the grid: <c>x.Name.ToUpper().Contains("MEIER")</c>.</summary>
        private CSharpValue Like(FilterCondition filter, string method) =>
            IsString
                ? new CSharpValue($"{Padded(filter)}.ToUpper().{method}({CSharpCode.String(filter.Values[0].ToUpperInvariant())})")
                : CSharpValue.Fails(TextFormat.Format(ClrModelText.OperatorStringOnly, OperatorLabels.Label(filter.Op), TablePresentation.ClrTypeText(property)));

        /// <summary>The member, without the blank padding of a CHAR where the grid's SQL trims it too (<c>RTRIM</c>, review 3.76.0 B4).</summary>
        private string Padded(FilterCondition filter) => FilterSemantics.TrimsPadding(filter.Op, column) ? $"{m}.TrimEnd()" : m;

        private CSharpValue In(IReadOnlyList<string> texts)
        {
            if (ByDay && texts.Any(t => Date(t).DateOnly))
            {
                var parts = texts.Select(Date)
                    .Select(date => DayCode(DateRange.Of(FilterOperator.Equals, date)!.Value, bound => DateLiteral(bound.Of(date, null)), parens: true))
                    .ToList();
                return new CSharpValue(parts.Count == 1 ? parts[0] : $"({string.Join(" || ", parts)})");
            }

            return new CSharpValue(
                $"new {TablePresentation.ClrTypeText(property)}[] {{ {string.Join(", ", texts.Select(Literal))} }}.Contains({m})");
        }

        /// <summary>
        /// <c>x.Gesperrt</c>, <c>!x.Gesperrt</c>; where the value may be missing with == / != (NULL counts as "not equal"): EF
        /// translates a bare <c>!</c> with NULL for a converted bool, without it for a plain one (GD4, measured).
        /// </summary>
        private CSharpValue BoolCondition(FilterCondition filter)
        {
            if (filter.Op is not (FilterOperator.Equals or FilterOperator.NotEquals))
            {
                return CSharpValue.Fails(TextFormat.Format(ClrModelText.OperatorNotForBool, OperatorLabels.Label(filter.Op)));
            }

            var value = Literal(filter.Values[0]);
            if (Absent is not null)
            {
                return new CSharpValue($"{m} {Symbol(filter.Op)} {value}");
            }

            var positive = value == "true" == (filter.Op == FilterOperator.Equals);
            return new CSharpValue(positive ? m : $"!{m}");
        }

        /// <summary>The same ranges as <see cref="QueryBuilder"/> (<see cref="DateRange"/>): "= 1.10." covers 00:00 to before 2.10.</summary>
        private CSharpValue DayCondition(FilterCondition filter)
        {
            var first = Date(filter.Values[0]);
            var second = filter.Op == FilterOperator.Between ? Date(filter.Values[1]) : (FilterDate?)null;
            var range = DateRange.Of(filter.Op, first, second) ?? throw NotForDates(filter.Op);
            return new CSharpValue(DayCode(range, bound => DateLiteral(bound.Of(first, second)), parens: false));
        }

        /// <summary>
        /// The C# of a date range, as <see cref="QueryBuilder"/> writes its SQL; <paramref name="bound"/> writes a bound (a
        /// literal, or a parameter's expression). <paramref name="parens"/> around a range of one day (inside an OR).
        /// </summary>
        private string DayCode(DateRange range, Func<DateBound, string> bound, bool parens)
        {
            string To() => bound(range.To!.Value);
            var code = range.Comparison switch
            {
                DateComparison.Equal => CompareCode("==", bound(range.From)),
                DateComparison.NotEqual => CompareCode("!=", bound(range.From)),
                DateComparison.Greater => CompareCode(">", bound(range.From)),
                DateComparison.GreaterOrEqual => CompareCode(">=", bound(range.From)),
                DateComparison.Less => CompareCode("<", bound(range.From)),
                DateComparison.LessOrEqual => CompareCode("<=", bound(range.From)),
                DateComparison.Between => $"{m} >= {bound(range.From)} && {m} <= {To()}",
                DateComparison.Within => $"{m} >= {bound(range.From)} && {m} < {To()}",
                DateComparison.Outside => $"({m} < {bound(range.From)} || {m} >= {To()}{(Absent is { } absent ? $" || {absent} == null" : "")})",
                DateComparison.Before => Absent is { } absent ? $"({m} < {bound(range.From)} || {absent} == null)" : $"{m} < {bound(range.From)}",
                DateComparison.Any => Absent is { } absent ? $"{absent} != null" : "true",
                DateComparison.None => "false",
                _ => throw new InvalidOperationException($"Unhandled comparison {range.Comparison}."),
            };
            return parens && range.Comparison == DateComparison.Within ? $"({code})" : code;
        }

        private static NoLiteralException NotForDates(FilterOperator op) =>
            new(TextFormat.Format(ClrModelText.OperatorNotForDates, OperatorLabels.Label(op)));

        /// <summary>
        /// The condition with the value as a parameter (WP-69): <c>a.Datum &gt;= ab</c>, the same semantics as with the
        /// literal – a date without time means the whole day of the value passed in (<c>ab.Date</c>). The parameters take
        /// the filter's values, so the code runs as the grid filtered.
        /// </summary>
        private CSharpValue ParameterCondition(FilterCondition filter, string name)
        {
            var type = TablePresentation.ClrTypeText(property with { Nullable = false });
            string Declare(string parameterName, string valueType, string value)
            {
                var declaredName = unique?.Invoke(parameterName) ?? parameterName;
                declared!.Add(new LinqParameter(declaredName, valueType, value));
                return CSharpCode.Identifier(declaredName);
            }

            // A whole day goes through .Date of a DateTime; a DateTimeOffset would compare instants (review).
            if (ByDay && property.ClrType != "DateTime" && filter.Values.Any(v => Date(v).DateOnly))
            {
                return CSharpValue.Fails(ClrModelText.ParameterNotForDays);
            }

            // The range of 31.12.9999 has no end; with another value passed in it would need one.
            if (ByDay && filter.Values.Any(v => Date(v) is { DateOnly: true, IsLastDay: true }))
            {
                return CSharpValue.Fails(ClrModelText.ParameterNotForDays);
            }

            // EF binds the text as NVARCHAR2, which Oracle compares without padding the shorter side: 'AB' found no 'AB   ' of a
            // CHAR(5) (deep review 3.84.0 code-write, GD-V1; measured). The values of a list stand in the SQL as literals.
            var padded = OracleTypes.IsFixedChar(column.DataType) && column.Length != 1
                         && filter.Op is not (FilterOperator.In or FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith);
            if (padded && (IsString ? filter.Values.Any(string.IsNullOrWhiteSpace)
                    : property.Values?.Any(v => v.ProviderValue is { } stored && stored.Length < column.Length) == true))
            {
                return CSharpValue.Fails(ClrModelText.ParameterNotForPadding);
            }

            string Side(string name) => padded && IsString ? $"{name}.TrimEnd()" : name;
            var day = ByDay && Date(filter.Values[0]).DateOnly;
            switch (filter.Op)
            {
                case FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith:
                    if (!IsString)
                    {
                        return CSharpValue.Fails(TextFormat.Format(ClrModelText.OperatorStringOnly, OperatorLabels.Label(filter.Op), TablePresentation.ClrTypeText(property)));
                    }

                    var text = Declare(name, "string", CSharpCode.String(filter.Values[0]));
                    var method = filter.Op switch { FilterOperator.Contains => "Contains", FilterOperator.StartsWith => "StartsWith", _ => "EndsWith" };
                    return new CSharpValue($"{Padded(filter)}.ToUpper().{method}({text}.ToUpper())");
                case FilterOperator.In:
                    if (ByDay && filter.Values.Any(v => Date(v).DateOnly))
                    {
                        return CSharpValue.Fails(ClrModelText.ParameterNotForDays);
                    }

                    // The element type as the member's: int[] has no Contains for an int? (review, CS1929).
                    var element = TablePresentation.ClrTypeText(property);
                    var list = Declare(name, element + "[]", $"new {element}[] {{ {string.Join(", ", filter.Values.Select(Literal))} }}");
                    return new CSharpValue($"{list}.Contains({m})");
                case FilterOperator.Between:
                    var from = Declare(name + "From", type, Literal(filter.Values[0]));
                    var to = Declare(name + "To", type, Literal(filter.Values[1]));
                    return new CSharpValue(ByDay
                        ? DayCode(DateRange.Of(filter.Op, Date(filter.Values[0]), Date(filter.Values[1]))!.Value, bound => Expression(bound.Value == 0 ? from : to, bound), parens: false)
                        : $"{CompareCode(">=", Side(from), Side(m))} && {CompareCode("<=", Side(to), Side(m))}");
            }

            var value = Declare(name, type, Literal(filter.Values[0]));
            if (IsBool)
            {
                return filter.Op is FilterOperator.Equals or FilterOperator.NotEquals
                    ? new CSharpValue($"{m} {Symbol(filter.Op)} {value}")
                    : CSharpValue.Fails(TextFormat.Format(ClrModelText.OperatorNotForBool, OperatorLabels.Label(filter.Op)));
            }

            if (!day)
            {
                return new CSharpValue(CompareCode(Symbol(filter.Op), Side(value), Side(m)));
            }

            var range = DateRange.Of(filter.Op, Date(filter.Values[0])) ?? throw NotForDates(filter.Op);
            return new CSharpValue(DayCode(range, bound => Expression(value, bound), parens: false));
        }

        /// <summary>A bound as the expression of the parameter <paramref name="name"/>: the day of a value passed in is <c>p.Date</c>.</summary>
        private static string Expression(string name, DateBound bound) => bound.Kind switch
        {
            DateBoundKind.Day => $"{name}.Date",
            DateBoundKind.NextDay => $"{name}.Date.AddDays(1)",
            _ => name,
        };

        /// <summary><c>x.Wert &gt; 5</c>; strings through <c>string.Compare</c> (EF translates it to the plain comparison).</summary>
        private string Compare(string symbol, string text) => CompareCode(symbol, Operand(Literal(text)));

        /// <summary>A combination of flags in parentheses: <c>==</c> binds tighter than <c>|</c> (CS0019, deep review 3.84.0 code-write, GD2).</summary>
        private string Operand(string literal) =>
            values is not null && literal.Contains(" | ", StringComparison.Ordinal) ? $"({literal})" : literal;

        /// <param name="member">The member's side if it is not the bare member (without the padding of a CHAR).</param>
        private string CompareCode(string symbol, string value, string? member = null) =>
            IsString && symbol is not ("==" or "!=")
                ? $"string.Compare({member ?? m}, {value}) {symbol} 0"
                : $"{member ?? m} {symbol} {value}";

        private string DateLiteral(FilterDate day) => Literal(day.Bound);

        private string Literal(string text) => Literal(Raw(text));

        private string Literal(object raw) =>
            CSharpCode.Value(property, values, column, raw) is { Code: { } code } ? code
            : throw new NoLiteralException(CSharpCode.Value(property, values, column, raw).Problem!);

        /// <summary>The filter text as the grid would read it from the column: decimal, DateTime, bytes or text.</summary>
        private object Raw(string text) => _category switch
        {
            ColumnCategory.Number when ValueInput.TryParseNumberFor(column, text, out var number) => number,
            ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone => Date(text).Bound,
            ColumnCategory.Raw when ValueInput.TryParseHex(text, out var bytes) => bytes,
            _ => text,
        };

        /// <summary>A filter's date; with an offset for TIMESTAMP WITH TIME ZONE (WP-85), written as DateTimeOffset.</summary>
        private FilterDate Date(string text) =>
            ValueInput.TryParseFilterDate(column, text, out var value)
                ? value
                : throw new NoLiteralException(TextFormat.Format(ClrModelText.NotADate, text));

        private static string Symbol(FilterOperator op) => op switch
        {
            FilterOperator.Equals => "==",
            FilterOperator.NotEquals => "!=",
            FilterOperator.Gt => ">",
            FilterOperator.Gte => ">=",
            FilterOperator.Lt => "<",
            FilterOperator.Lte => "<=",
            _ => throw new NoLiteralException(TextFormat.Format(ClrModelText.OperatorNotTranslated, OperatorLabels.Label(op))),
        };
    }

    private sealed class NoLiteralException(string message) : Exception(message);
}

/// <summary>A filter value as a parameter of generated code ("als Parameter", WP-69).</summary>
/// <param name="Type">The C# type as written: <c>DateTime</c>, <c>Kundenart</c>, <c>int[]</c>.</param>
/// <param name="Value">The filter's value as a C# expression, to declare it as a variable in the LINQ console.</param>
public sealed record LinqParameter(string Name, string Type, string Value);

/// <summary>Filters as C# conditions (<see cref="LinqFilter.Terms"/>).</summary>
/// <param name="Skipped">The filters without a C# form, with the reason.</param>
/// <param name="Taken">How many filter rows the conditions hold.</param>
/// <param name="Notes">Which rows of the grid the conditions do not find, one sentence each.</param>
internal sealed record LinqTerms(
    IReadOnlyList<string> Conditions, IReadOnlyList<string> Skipped, int Taken, IReadOnlyList<LinqParameter> Parameters, IReadOnlyList<string> Notes);
