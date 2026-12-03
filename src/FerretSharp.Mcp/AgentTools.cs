using System.Text.Json;
using FerretSharp.Core.Agent;

namespace FerretSharp.Mcp;

/// <summary>One tool as the agent sees it: name, description, the JSON schema of its arguments, what it runs.</summary>
/// <param name="Subject">What the call is about for the log (an object, a search text); never a value of a row.</param>
internal sealed record AgentTool(
    string Name, string Description, string Schema, Func<ToolArgs, CancellationToken, Task<object>> Run, Func<ToolArgs, string?> Subject);

/// <summary>
/// The tools (WP-99, ADR 0058): schema, C# model and code use (milestone 1) and, where a connection is released for them,
/// rows (milestone 2: query_table, count, run_select, explain_plan). The descriptions are for the agent and stay English like
/// the protocol; the window shows only the tool names.
/// </summary>
internal static class AgentTools
{
    private const string Connection = "\"connection\": { \"type\": \"string\", \"description\": \"The connection's name or id from list_connections.\" }";

    private const string Table = "\"table\": { \"type\": \"string\", \"description\": \"Table or view: NAME, OWNER.NAME or the C# entity name.\" }";

    public static IReadOnlyList<AgentTool> All(AgentToolbox box) =>
    [
        new("list_connections",
            "Lists the Oracle connections that are open in FerretSharp and released for agents (each connection's dialog sets this): " +
            "name, id, environment (Dev/Test/Prod/Other), schema, whether it is connected and how many C# entities its EF Core model maps. " +
            "Call this first; every other tool takes one of these connections.",
            """{ "type": "object", "properties": {} }""",
            (_, _) => Task.FromResult<object>(box.ListConnections()),
            _ => null),
        new("find_objects",
            "Finds tables, views, materialized views and PL/SQL units (packages, procedures, functions, triggers) by part of their name; " +
            "tables also by their C# entity name. Best matches first.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "query": { "type": "string", "description": "Part of the name." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxObjects}}, "default": 20 } }, "required": ["connection", "query"] }""",
            (a, _) => Task.FromResult<object>(box.FindObjects(a.Text("connection"), a.Text("query"), a.Number("limit", 20))),
            a => a.Text("query")),
        new("describe_table",
            "Describes a table or view: columns with Oracle type, NULL, default and comment; primary and unique keys; relationships in both directions " +
            "with their source (declared constraint, manual, convention, or clrModel = an EF Core navigation without constraint); indexes; " +
            "the query of a view. With a linked EF Core model also the entity, DbSet, each column's property and CLR type, enum members with the " +
            "values stored, and where property and column do not fit (length, precision, NULL).",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}} }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.DescribeTableAsync(a.Text("connection"), a.Text("table"), ct)),
            a => a.Text("table")),
        new("paths_between",
            "Lists the ways from one table to another over relationships (declared, manual, convention and EF Core navigations), shortest first – " +
            "the joins a query between them needs. oneRowPerStart: only steps to parents, so each row of the start meets at most one row of the target.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "from": { "type": "string", "description": "Start table: NAME, OWNER.NAME or entity name." }, "to": { "type": "string", "description": "Target table." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxPaths}}, "default": 5 } }, "required": ["connection", "from", "to"] }""",
            (a, ct) => Task.Run<object>(() => box.PathsBetween(a.Text("connection"), a.Text("from"), a.Text("to"), a.Number("limit", 5), ct), ct),
            a => $"{a.Text("from")} → {a.Text("to")}"),
        new("get_ddl",
            "Returns the DDL of a table or view as FerretSharp's DDL view shows it: CREATE with constraints, indexes, comments and grants.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "table": { "type": "string", "description": "Table or view: NAME, OWNER.NAME or the C# entity name." } }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.GetDdlAsync(a.Text("connection"), a.Text("table"), ct)),
            a => a.Text("table")),
        new("plsql_source",
            "Returns the source of a package (specification, or body with body=true), procedure, function or trigger. Line n of the text is line n in Oracle.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "name": { "type": "string", "description": "NAME or OWNER.NAME." }, "kind": { "type": "string", "enum": ["package", "procedure", "function", "trigger"], "description": "Only needed when units of different kinds share the name." }, "body": { "type": "boolean", "default": false, "description": "The package body instead of the specification." } }, "required": ["connection", "name"] }""",
            (a, ct) => Boxed(box.PlSqlSourceAsync(a.Text("connection"), a.Text("name"), a.Text("kind"), a.Flag("body"), ct)),
            a => a.Text("name")),
        new("search_plsql",
            $"Finds the lines of the schema's own PL/SQL that contain a text (case ignored, at least {AgentToolbox.MinSearchText} characters): which package uses a table, column or procedure.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "text": { "type": "string" }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxSourceHits}}, "default": 50 } }, "required": ["connection", "text"] }""",
            (a, ct) => Boxed(box.SearchPlSqlAsync(a.Text("connection"), a.Text("text"), a.Number("limit", 50), ct)),
            a => a.Text("text")),
        new("model_report",
            "Compares the linked EF Core model with the database: tables without entity, columns without property, entities and properties without " +
            "counterpart, columns whose type, length, precision or NULL does not fit the property (with what will fail), relationships only in the " +
            $"model or only in the database. Each list holds at most {AgentToolbox.MaxReportItems} entries; total gives the full count.",
            $$"""{ "type": "object", "properties": { {{Connection}} }, "required": ["connection"] }""",
            (a, _) => Task.FromResult<object>(box.ModelReport(a.Text("connection"))),
            _ => null),
        new("column_usage",
            "Lists the methods of the linked .NET solution that read or write the property mapped to a column, read from the compiled code " +
            "(file and line when a PDB is there). Projects that are not built are named: their uses are missing.",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, "column": { "type": "string", "description": "The column's name in the database." } }, "required": ["connection", "table", "column"] }""",
            (a, ct) => Boxed(box.ColumnUsageAsync(a.Text("connection"), a.Text("table"), a.Text("column"), ct)),
            a => $"{a.Text("table")}.{a.Text("column")}"),
        new("query_table",
            """Reads rows of a table or view – only on connections released for "schema and data" (list_connections: access = data). """ +
            "Filters combine with AND; values are text as a user types them: numbers with a point, dates ISO (2026-01-31 or 2026-01-31T12:00:00), " +
            "enum and bool columns also by the C# member's name. Rows come ordered by sort, then the row key; values as numbers, text and ISO dates, " +
            """enum and bool columns as the window shows them ("Business (2)"), LOBs as preview and length, RAW as hex. """ +
            $"At most {AgentToolbox.MaxRows} rows, each value at most {AgentToolbox.MaxCellText} characters. Columns the user hides from agents are " +
            "left out and cannot be filtered or sorted by. Read on a session of FerretSharp's own, never in the user's transaction.",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, {{Filters}}, "sort": { "type": "array", "items": { "type": "object", "properties": { "column": { "type": "string" }, "descending": { "type": "boolean", "default": false } }, "required": ["column"] } }, "columns": { "type": "array", "items": { "type": "string" }, "description": "Only these columns (name or C# property); all visible ones if left out." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxRows}}, "default": {{AgentToolbox.DefaultRows}} }, "offset": { "type": "integer", "minimum": 0, "default": 0 } }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.QueryTableAsync(a.Text("connection"), a.Text("table"), a.Filters("filters"), a.Sorts("sort"), a.Names("columns"),
                a.Number("limit", AgentToolbox.DefaultRows), a.Number("offset", 0), ct)),
            TableAndFilters),
        new("count",
            """Counts the rows of a table or view that the filters let through (the filters of query_table) – only on connections released for "schema and data". """ +
            "A count over a large table without an index on the filter may take long.",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, {{Filters}} }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.CountAsync(a.Text("connection"), a.Text("table"), a.Filters("filters"), ct)),
            TableAndFilters),
        new("run_select",
            """Runs one plain query (SELECT or WITH, no FOR UPDATE, no second statement) and returns its first rows – only on connections released for "schema and data" """ +
            """and never on Prod or on a connection that hides columns from agents (list_connections: runSelect). Prefer query_table where it fits. """ +
            """Binds by name (:id → "id"), each name once. Values as in query_table; """ +
            $"at most {AgentToolbox.MaxRows} rows.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sql": { "type": "string", "description": "The query, without a trailing semicolon." }, "binds": { "type": "object", "additionalProperties": { "type": ["string", "number", "null"] }, "description": "Bind values by name." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxRows}}, "default": {{AgentToolbox.DefaultRows}} } }, "required": ["connection", "sql"] }""",
            (a, ct) => Boxed(box.RunSelectAsync(a.Text("connection"), a.Sql("sql"), a.Binds("binds"), a.Number("limit", AgentToolbox.DefaultRows), ct)),
            a => Sql(a.Sql("sql"))),
        new("explain_plan",
            "Returns the optimizer's estimated plan of a plain query without running it (EXPLAIN PLAN): operations, objects, cost, estimated rows, " +
            """access and filter predicates. Binds stay unbound. Only on connections released for "schema and data"; also on Prod (no row is read).""",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sql": { "type": "string", "description": "The query, without a trailing semicolon." } }, "required": ["connection", "sql"] }""",
            (a, ct) => Boxed(box.ExplainPlanAsync(a.Text("connection"), a.Sql("sql"), ct)),
            a => Sql(a.Sql("sql"))),
    ];

    private const string Filters = """
        "filters":{ "type": "array", "items": { "type": "object", "properties": { "column": { "type": "string", "description": "Column name or C# property." }, "op": { "type": "string", "enum": ["eq", "ne", "contains", "startsWith", "endsWith", "gt", "gte", "lt", "lte", "between", "in", "isNull", "isNotNull"] }, "value": { "type": ["string", "number", "boolean"] }, "values": { "type": "array", "items": { "type": ["string", "number", "boolean"] }, "description": "For between (two) and in (many)." } }, "required": ["column", "op"] } }
        """;

    /// <summary>For the call log: the table and the columns filtered – never a filter's value (it may be a value of Prod).</summary>
    private static string? TableAndFilters(ToolArgs args)
    {
        var columns = args.Filters("filters").Select(f => f.Column).Distinct().ToList();
        return columns.Count == 0 ? args.Text("table") : $"{args.Text("table")} ({string.Join(", ", columns)})";
    }

    /// <summary>For the call log: the query without its text literals (a literal is a value as much as a bind).</summary>
    private static string? Sql(string? sql) => sql is null ? null : Core.Query.SqlRedaction.WithoutLiterals(sql);

    private static async Task<object> Boxed<T>(Task<T> task) where T : notnull => await task;
}

/// <summary>The arguments of a call, checked by type; a wrong type is the agent's mistake and says so.</summary>
internal sealed class ToolArgs(IDictionary<string, JsonElement>? args)
{
    /// <summary>The longest text argument: a name or a search text, never more (review WP-99).</summary>
    public const int MaxText = 1000;

    public string? Text(string name) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } value => value.GetString() is { Length: > MaxText }
            ? throw new AgentException($"\"{name}\" is longer than {MaxText} characters.")
            : value.GetString(),
        _ => throw new AgentException($"\"{name}\" must be a string."),
    };

    /// <summary>The longest query: run_select and explain_plan take SQL, not a name.</summary>
    public const int MaxSql = 20_000;

    /// <summary>The most entries of an array argument (filters, values of an IN list, columns).</summary>
    public const int MaxItems = 1000;

    public string? Sql(string name) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } value => value.GetString() is { Length: > MaxSql }
            ? throw new AgentException($"\"{name}\" is longer than {MaxSql} characters.")
            : value.GetString(),
        _ => throw new AgentException($"\"{name}\" must be a string."),
    };

    /// <summary>A list of names (query_table's columns); null if not given.</summary>
    public IReadOnlyList<string>? Names(string name) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.Array } array => [.. Items(array, name).Select(e => Scalar(e, name))],
        _ => throw new AgentException($"\"{name}\" must be an array of strings."),
    };

    /// <summary>The filters of query_table and count: column, op and a value or values (text, number or boolean, as text).</summary>
    public IReadOnlyList<AgentFilter> Filters(string name) => [.. Objects(name).Select(o =>
    {
        IReadOnlyList<string> values = o.TryGetProperty("values", out var many) && many.ValueKind == JsonValueKind.Array
            ? [.. Items(many, "values").Select(e => Scalar(e, "values"))]
            : o.TryGetProperty("value", out var one) && one.ValueKind != JsonValueKind.Null ? [Scalar(one, "value")]
            : [];
        return new AgentFilter(Member(o, "column"), Member(o, "op"), values);
    })];

    public IReadOnlyList<AgentSort> Sorts(string name) =>
        [.. Objects(name).Select(o => new AgentSort(Member(o, "column"), o.TryGetProperty("descending", out var d) && d.ValueKind == JsonValueKind.True))];

    /// <summary>Bind values by name: text, number (as decimal) or null; a name twice in the JSON is refused (review WP-99 M2).</summary>
    public IReadOnlyDictionary<string, object?>? Binds(string name)
    {
        if (Get(name) is not { } element)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new AgentException($"\"{name}\" must be an object of bind values by name.");
        }

        var binds = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in element.EnumerateObject().Take(MaxItems + 1))
        {
            if (!binds.TryAdd(Checked(p.Name, name), p.Value.ValueKind switch
                {
                    JsonValueKind.String => Checked(p.Value.GetString()!, p.Name),
                    JsonValueKind.Number when p.Value.TryGetDecimal(out var number) => number,
                    JsonValueKind.Null => null,
                    _ => throw new AgentException($"The bind \"{p.Name}\" must be a string, a number or null."),
                }))
            {
                throw new AgentException($"The bind \"{p.Name}\" is given twice.");
            }
        }

        return binds;
    }

    private IEnumerable<JsonElement> Objects(string name) => Get(name) switch
    {
        null => [],
        { ValueKind: JsonValueKind.Array } array when Items(array, name).All(e => e.ValueKind == JsonValueKind.Object) => array.EnumerateArray(),
        _ => throw new AgentException($"\"{name}\" must be an array of objects."),
    };

    private static IEnumerable<JsonElement> Items(JsonElement array, string name) =>
        array.GetArrayLength() <= MaxItems ? array.EnumerateArray() : throw new AgentException($"\"{name}\" holds more than {MaxItems} entries.");

    private static string? Member(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? Scalar(value, name) : null;

    /// <summary>A string, number or boolean as text (a filter value is text as typed); anything else is the agent's mistake.</summary>
    private static string Scalar(JsonElement value, string name) => value.ValueKind switch
    {
        JsonValueKind.String => Checked(value.GetString()!, name),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => throw new AgentException($"\"{name}\" must hold strings, numbers or booleans."),
    };

    private static string Checked(string text, string name) =>
        text.Length > MaxText ? throw new AgentException($"\"{name}\" is longer than {MaxText} characters.") : text;

    public int Number(string name, int fallback) => Get(name) switch
    {
        null => fallback,
        { ValueKind: JsonValueKind.Number } value when value.TryGetInt32(out var n) => n,
        _ => throw new AgentException($"\"{name}\" must be an integer."),
    };

    public bool Flag(string name) => Get(name) switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => throw new AgentException($"\"{name}\" must be true or false."),
    };

    private JsonElement? Get(string name) =>
        args is not null && args.TryGetValue(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? value : null;
}
