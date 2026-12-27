using System.Globalization;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>How a variable of the SQL editor is bound.</summary>
public enum SqlVariableType
{
    Text,

    /// <summary>Text compared with blank padding, for CHAR columns ('AB' finds 'AB ').</summary>
    Char,
    Number,
    Date,

    /// <summary>Hex digits, bound as bytes (RAW columns, GUIDs).</summary>
    Raw,
    Null,
}

/// <summary>
/// A bind variable of the SQL editor: its name (without colon), type and value as typed. Whether a text binds in the national
/// character set is no part of it: that follows the column it is compared with (<see cref="SqlBinds.FollowColumnsAsync"/>;
/// review 3.76.0 structure, A3). Files written before still hold a <c>National</c>, which is not read.
/// </summary>
public sealed record SqlVariable(string Name, SqlVariableType Type, string Value);

/// <summary>A variable whose value does not fit its type, or one that is missing.</summary>
public sealed class SqlBindException(string message) : Connections.RefusedException(message);

/// <summary>
/// Bind variables of the free SQL editor (WP-17): values as typed (German or invariant numbers, German or ISO dates, as
/// in the filter bar) become parameters – never part of the statement text.
/// </summary>
public static class SqlBinds
{
    /// <summary>The statement with a parameter for each of its binds.</summary>
    /// <exception cref="SqlBindException">A bind has no variable, or its value does not fit the type; or the driver would not find the binds.</exception>
    public static QuerySpec Bind(string sql, IReadOnlyList<string> binds, IReadOnlyList<SqlVariable> variables)
    {
        if (binds.Count > 0 && HasJsonKeyWithColon(sql))
        {
            throw new SqlBindException(QueryText.BindBesideJsonKey);
        }

        var parameters = new List<QueryParameter>(binds.Count);
        foreach (var bind in binds)
        {
            var variable = variables.FirstOrDefault(v => string.Equals(v.Name, bind, StringComparison.OrdinalIgnoreCase))
                           ?? throw new SqlBindException(TextFormat.Format(QueryText.BindValueMissing, bind));
            parameters.Add(ToParameter(bind, variable));
        }

        return new QuerySpec(sql, parameters);
    }

    /// <summary>
    /// <c>'id':name</c> or <c>name:q'[…]'</c>: Oracle reads a key and its value, but ODP.NET looks for the binds itself and takes <c>:name</c> for one, also
    /// with a space between (ORA-50028, measured with 23.26) – only when there are parameters.
    /// </summary>
    private static bool HasJsonKeyWithColon(string sql)
    {
        var tokens = SqlTokenizer.Significant(sql);
        return tokens.Skip(1).Where((t, i) => t.IsSymbol(":") && (tokens[i].Kind == SqlTokenKind.Text || (i + 2 < tokens.Count && tokens[i + 2].Kind == SqlTokenKind.Text))).Any();
    }

    private static QueryParameter ToParameter(string name, SqlVariable variable)
    {
        var text = variable.Value.Trim();
        switch (variable.Type)
        {
            case SqlVariableType.Null:
                return new QueryParameter(name, null, OracleTypeHint.Varchar2);
            case SqlVariableType.Text:
                return new QueryParameter(name, variable.Value, OracleTypeHint.Varchar2);
            case SqlVariableType.Char:
                return new QueryParameter(name, variable.Value, OracleTypeHint.Char);
            case SqlVariableType.Number when ValueInput.TryParseVariableNumber(text, out var number):
                return new QueryParameter(name, number, OracleTypeHint.Number);
            case SqlVariableType.Number:
                throw new SqlBindException(text.Length == 0 ? TextFormat.Format(QueryText.BindNumberMissing, name) : TextFormat.Format(QueryText.BindNotANumber, name, text));
            case SqlVariableType.Date when ValueInput.TryParseDateWithOffset(text, out var stamp, out _) == true:
                // With an offset (TIMESTAMP WITH TIME ZONE, e.g. from "Open in SQL editor"): the offset is kept.
                return new QueryParameter(name, stamp, OracleTypeHint.TimeStampTZ);
            case SqlVariableType.Date when ValueInput.TryParseDate(text, out var date, out _):
                return new QueryParameter(name, date, date.Ticks % TimeSpan.TicksPerSecond == 0 ? OracleTypeHint.Date : OracleTypeHint.TimeStamp);
            case SqlVariableType.Date:
                throw new SqlBindException(text.Length == 0 ? TextFormat.Format(QueryText.BindDateMissing, name) : TextFormat.Format(QueryText.BindNotADate, name, text));
            case SqlVariableType.Raw when ValueInput.TryParseHex(text, out var bytes):
                return new QueryParameter(name, bytes, OracleTypeHint.Raw);
            case SqlVariableType.Raw:
                throw new SqlBindException(TextFormat.Format(QueryText.BindNotAHexValue, name, text));
            default:
                throw new SqlBindException(TextFormat.Format(QueryText.BindUnknownType, name));
        }
    }

    /// <summary>
    /// The variables for a statement's binds, in their order: existing ones keep type and value, new ones are what the
    /// compared column suggests (<paramref name="suggest"/>), else text. Variables of binds no longer used are kept at the
    /// end – the user may only have commented out a line.
    /// </summary>
    public static IReadOnlyList<SqlVariable> Reconcile(
        IReadOnlyList<string> binds, IReadOnlyList<SqlVariable> existing, Func<string, SqlVariable?> suggest)
    {
        var result = new List<SqlVariable>();
        foreach (var bind in binds)
        {
            result.Add(existing.FirstOrDefault(v => string.Equals(v.Name, bind, StringComparison.OrdinalIgnoreCase))
                       ?? suggest(bind)
                       ?? new SqlVariable(bind, SqlVariableType.Text, ""));
        }

        result.AddRange(existing.Where(v => !binds.Contains(v.Name, StringComparer.OrdinalIgnoreCase)));
        return result;
    }

    /// <summary>A new variable for comparing with the column: its type.</summary>
    public static SqlVariable For(string bind, ColumnInfo column)
    {
        var category = ColumnCategories.Of(column);
        var type = category switch
        {
            ColumnCategory.Number => SqlVariableType.Number,
            ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone => SqlVariableType.Date,
            ColumnCategory.Raw => SqlVariableType.Raw,
            ColumnCategory.Text when OracleTypes.IsFixedChar(column.DataType) => SqlVariableType.Char,
            _ => SqlVariableType.Text,
        };
        return new SqlVariable(bind, type, "");
    }

    /// <summary>
    /// A new variable for the column <paramref name="bind"/> is compared with in <paramref name="info"/>
    /// (<c>k.KUNDE_ID = :id</c>), if the schema knows it (<see cref="For"/>) – a suggestion; null if unknown or, unless
    /// <paramref name="strict"/>, the column could not be read.
    /// </summary>
    /// <exception cref="Connections.DatabaseException"><paramref name="strict"/>, and the table could not be read.</exception>
    public static async Task<SqlVariable?> SuggestAsync(
        SqlStatementInfo info, string bind, SchemaCache schema, CancellationToken cancellationToken, bool strict = false) =>
        await ColumnOfAsync(info, UsesOf(info, bind), schema, [], strict, national: false, cancellationToken) is { } column ? For(bind, column) : null;

    /// <summary><see cref="SuggestAsync"/> from the table structures already loaded; null without them. Reads nothing (review 3.83.0, A9).</summary>
    public static SqlVariable? SuggestLoaded(SqlStatementInfo info, string bind, SchemaCache schema)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(schema);
        foreach (var use in UsesOf(info, bind))
        {
            foreach (var table in Candidates(info, use).Select(t => SqlCompletion.Resolve(schema, t)).OfType<TableSummary>())
            {
                if (schema.TryGetLoadedDetails(table.Ref) is not { } details)
                {
                    return null; // it may have the column: what is read later must not say otherwise
                }

                if (details.Columns.FirstOrDefault(c => c.Name == use.Column) is { } column)
                {
                    return For(bind, column);
                }
            }
        }

        return null;
    }

    private static IEnumerable<SqlBindUse> UsesOf(SqlStatementInfo info, string bind) =>
        info.BindUses.Where(u => string.Equals(u.Bind, bind, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The last read of a table <see cref="SuggestAsync"/> would ask failed: what the editor asks by itself leaves it alone until one
    /// succeeds (<see cref="SchemaCache.DetailsFailed"/>), a run asks again.
    /// </summary>
    public static bool ReadFailed(SqlStatementInfo info, string bind, SchemaCache schema)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(schema);
        return UsesOf(info, bind).Any(use =>
            Candidates(info, use).Select(t => SqlCompletion.Resolve(schema, t)).OfType<TableSummary>().Any(t => schema.DetailsFailed(t.Ref)));
    }

    /// <summary>
    /// The tables the column may be of: those its qualifier names; without one the nearest first – of the query the bind is in, then of
    /// the ones around it, then the rest of its statement. In the order of the text a column of the same name of the outer table won
    /// (review 3.83.0 SQL run, A30).
    /// </summary>
    private static IEnumerable<SqlTableReference> Candidates(SqlStatementInfo info, SqlBindUse use) => use.Qualifier is { } qualifier
        ? info.Tables.Where(t => t.Alias == qualifier || (t.Alias is null && t.Name == qualifier))
        : info.Scopes.TablesFrom(use.Scope).Select(i => info.Tables[i]);

    /// <summary>
    /// <paramref name="query"/> with its text binds in the national character set where <paramref name="info"/> compares them
    /// with an NCHAR, NVARCHAR2 or NCLOB column the schema knows – as the filter binds; in the database character set,
    /// characters it lacks become "?" (review 3.31.0, A18). Review 3.76.0 structure, A3: this was a flag of the variable,
    /// set at four places and missing at two (B3). A bind compared with no known column stays as typed.
    /// </summary>
    public static Task<QuerySpec> FollowColumnsAsync(
        QuerySpec query, SqlStatementInfo info, SchemaCache? schema, CancellationToken cancellationToken) =>
        FollowAsync(query, info, schema, null, strict: false, cancellationToken);

    /// <summary>
    /// <see cref="FollowColumnsAsync(QuerySpec, SqlStatementInfo, SchemaCache?, CancellationToken)"/> for the editor's run: a
    /// bind compared with no known column follows the column its value was taken from, if <paramref name="valuesFrom"/> names
    /// one – a script started from a cell of an NVARCHAR2 column, whose bind sits in <c>LIKE '%' || :p || '%'</c> (R12 review,
    /// 2) –, and a table that cannot be read throws instead of leaving its binds as typed (R12 review, 10): the caller decides
    /// whether that may run.
    /// </summary>
    /// <param name="valuesFrom">The column each of these binds got its value from (any case); null for none.</param>
    /// <exception cref="Connections.DatabaseException">A table the statement compares a text bind with could not be read.</exception>
    public static Task<QuerySpec> FollowColumnsAsync(
        QuerySpec query, SqlStatementInfo info, SchemaCache? schema, IReadOnlyDictionary<string, ColumnInfo>? valuesFrom,
        CancellationToken cancellationToken) =>
        FollowAsync(query, info, schema, valuesFrom, strict: true, cancellationToken);

    private static async Task<QuerySpec> FollowAsync(
        QuerySpec query, SqlStatementInfo info, SchemaCache? schema, IReadOnlyDictionary<string, ColumnInfo>? valuesFrom, bool strict,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(info);
        if ((schema is null && valuesFrom is null) || !query.Parameters.Any(IsText))
        {
            return query;
        }

        var uses = info.BindUses.ToLookup(u => u.Bind, StringComparer.OrdinalIgnoreCase);
        var columns = new Dictionary<(string?, string, int), ColumnInfo?>();
        var parameters = new List<QueryParameter>(query.Parameters.Count);
        foreach (var parameter in query.Parameters)
        {
            if (!IsText(parameter))
            {
                parameters.Add(parameter);
                continue;
            }

            // The value of a CHAR cell comes without its padding: as text Oracle compares it with a CHAR column as it is and finds nothing;
            // bound as CHAR it is found there and in a VARCHAR2 column (deep review 3.84.0 sql-tools, A12). Here, not as the type of the
            // variable: the script would count as changed, and saving wrote that type into the file (code review of R31, 2).
            var from = ValueFrom(valuesFrom, parameter.Name);
            var fixedChar = parameter.Type == OracleTypeHint.Char || from is not null && OracleTypes.IsFixedChar(from.DataType);
            var column = (schema is null ? null : await ColumnOfAsync(info, uses[parameter.Name], schema, columns, strict, national: true, cancellationToken)) ?? from;
            var national = column is not null && OracleTypes.IsNational(column.DataType);
            parameters.Add(parameter with
            {
                Type = (fixedChar, national) switch
                {
                    (true, true) => OracleTypeHint.NChar,
                    (true, false) => OracleTypeHint.Char,
                    (false, true) => OracleTypeHint.NVarchar2,
                    _ => parameter.Type,
                },
            });
        }

        return query with { Parameters = parameters };
    }

    private static ColumnInfo? ValueFrom(IReadOnlyDictionary<string, ColumnInfo>? valuesFrom, string bind) =>
        valuesFrom?.FirstOrDefault(v => string.Equals(v.Key, bind, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool IsText(QueryParameter parameter) => parameter is { Value: string, Type: OracleTypeHint.Varchar2 or OracleTypeHint.Char };

    /// <summary>
    /// The column of the first of <paramref name="uses"/> (all of one bind) that the schema knows; null if it knows none or a table
    /// could not be read – unless <paramref name="strict"/>, which throws then. <paramref name="known"/> keeps what was looked up (a
    /// list of 1,000 binds, one column).
    /// </summary>
    /// <param name="national">A national column among them comes first: <c>vc = :p OR nvc = :p</c> loses nothing bound nationally.</param>
    private static async Task<ColumnInfo?> ColumnOfAsync(
        SqlStatementInfo info, IEnumerable<SqlBindUse> uses, SchemaCache schema, Dictionary<(string?, string, int), ColumnInfo?> known, bool strict,
        bool national, CancellationToken cancellationToken)
    {
        ColumnInfo? first = null;
        foreach (var use in uses)
        {
            var key = (use.Qualifier, use.Column, use.Scope);
            if (!known.TryGetValue(key, out var found))
            {
                known[key] = found = await LookUpAsync(info, use, schema, known, strict, cancellationToken);
            }

            first ??= found;
            if (found is not null && (!national || OracleTypes.IsNational(found.DataType)))
            {
                return found;
            }
        }

        return first;
    }

    private static async Task<ColumnInfo?> LookUpAsync(
        SqlStatementInfo info, SqlBindUse use, SchemaCache schema, Dictionary<(string?, string, int), ColumnInfo?> known, bool strict,
        CancellationToken cancellationToken)
    {
        // The rest of the statement is asked once for all its queries: a UNION of thousands of them would ask every table for each.
        var statement = use.Qualifier is null ? info.Scopes.StatementOf(use.Scope) : use.Scope;
        foreach (var reference in use.Scope == statement ? Candidates(info, use) : info.Scopes.TablesAround(use.Scope).Select(i => info.Tables[i]))
        {
            if (SqlCompletion.Resolve(schema, reference) is not { } table)
            {
                continue;
            }

            try
            {
                var details = await schema.GetDetailsAsync(table, cancellationToken);
                if (details.Columns.FirstOrDefault(c => c.Name == use.Column) is { } column)
                {
                    return column;
                }
            }
            catch (Connections.DatabaseException) when (!strict)
            {
                return null; // a suggestion, or a bind left as typed
            }
        }

        return use.Scope == statement ? null : await ColumnOfAsync(info, [use with { Scope = statement }], schema, known, strict, national: false, cancellationToken);
    }

    /// <summary>A parameter of a generated statement as editor variable ("Open in SQL editor").</summary>
    public static SqlVariable FromParameter(QueryParameter parameter) => parameter.Value switch
    {
        null => new SqlVariable(parameter.Name, SqlVariableType.Null, ""),
        decimal or int or long or short or Data.BigNumber => new SqlVariable(parameter.Name, SqlVariableType.Number,
            Convert.ToString(parameter.Value, CultureInfo.InvariantCulture)!),
        DateTime date => new SqlVariable(parameter.Name, SqlVariableType.Date,
            date.ToString(date.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture)),
        DateTimeOffset stamp => new SqlVariable(parameter.Name, SqlVariableType.Date,
            stamp.ToString(stamp.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss zzz" : "yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture)),
        byte[] bytes => new SqlVariable(parameter.Name, SqlVariableType.Raw, Convert.ToHexString(bytes)),
        string text => new SqlVariable(parameter.Name, parameter.Type is OracleTypeHint.Char or OracleTypeHint.NChar ? SqlVariableType.Char : SqlVariableType.Text, text),
        _ => new SqlVariable(parameter.Name, SqlVariableType.Text, Convert.ToString(parameter.Value, CultureInfo.InvariantCulture) ?? ""),
    };
}
