using System.Text.Json;
using FerretSharp.Core.Agent;

namespace FerretSharp.Mcp;

/// <summary>One tool as the agent sees it: name, description, the JSON schema of its arguments, what it runs.</summary>
/// <param name="Subject">What the call is about for the log (an object, a search text); never a value of a row.</param>
/// <param name="ActsInWindow">The tool changes what the window shows (WP-99 M3): not read-only for the agent's client.</param>
internal sealed record AgentTool(
    string Name, string Description, string Schema, Func<ToolArgs, CancellationToken, Task<object>> Run, Func<ToolArgs, string?> Subject,
    bool ActsInWindow = false);

/// <summary>
/// The tools (WP-99, ADR 0058): schema, C# model and code use (milestone 1) and, where a connection is released for them,
/// rows (milestone 2: query_table, count, run_select, explain_plan), the user's SQL scripts and – where a connection lets agents act
/// in the window – a tab, SQL in the editor and proposed changes (milestone 3); the server's load, lock waits and the statements of
/// the attached app (milestone 4). The descriptions are for the agent and stay
/// English like the protocol; the window shows only the tool names.
/// </summary>
internal static class AgentTools
{
    private const string Connection = "\"connection\": { \"type\": \"string\", \"description\": \"The connection's name or id from list_connections.\" }";

    private const string Table = "\"table\": { \"type\": \"string\", \"description\": \"Table or view: NAME, OWNER.NAME or the C# entity name.\" }";

    public static IReadOnlyList<AgentTool> All(AgentToolbox box) =>
    [
        new("list_connections",
            "Lists the Oracle connections that are open in FerretSharp and released for agents (each connection's dialog sets this): " +
            "name, id, environment (Dev/Test/Prod/Other or a name the user gave), production (protected like Prod), schema, whether it is connected " +
            "and how many C# entities its EF Core model maps. " +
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
            "Describes a table or view: columns with Oracle type, NULL, default and comment (invisible: SELECT * leaves the column out); primary and unique keys; relationships in both directions " +
            "with their source (declared constraint, clrModel = an EF Core navigation without constraint, or convention = inferred from the column name only: " +
            "no constraint, no navigation, unverified); indexes; " +
            "the query of a view. With a linked EF Core model also the entity, DbSet, each column's property and CLR type, enum members with the " +
            "values stored, and where property and column do not fit (length, precision, NULL).",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}} }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.DescribeTableAsync(a.Text("connection"), a.Text("table"), ct)),
            a => a.Text("table")),
        new("paths_between",
            "Lists the ways from one table to another over relationships (declared, EF Core navigations and convention = inferred from the column name, unverified), shortest first – " +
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
            "(file relative to the solution and line when a PDB is there). Projects that are not built are named: their uses are missing; " +
            "a note says what else could not be seen. No uses does not mean that the column can be dropped.",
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
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, {{Filters}}, "sort": { "type": "array", "items": { "type": "object", "properties": { "column": { "type": "string" }, "descending": { "type": "boolean", "default": false } }, "required": ["column"] } }, "columns": { "type": "array", "items": { "type": "string" }, "description": "Only these columns (name or C# property). If left out: all except INVISIBLE ones that are neither part of the primary key nor mandatory – name those to read them." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxRows}}, "default": {{AgentToolbox.DefaultRows}} }, "offset": { "type": "integer", "minimum": 0, "default": 0 } }, "required": ["connection", "table"] }""",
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
            """and never on Prod, on a connection that hides columns from agents or where the database user sees a database link (list_connections: runSelect). Prefer query_table where it fits. """ +
            """Refused: a function declared in the query, packages that run SQL given as text (DBMS_…, UTL_…), external tables, and characters other than ASCII and accented letters outside comments – hand over such text as a bind. """ +
            """Binds by name (:id → "id"), each name once. Values as in query_table; """ +
            $"at most {AgentToolbox.MaxRows} rows.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sql": { "type": "string", "description": "The query, without a trailing semicolon." }, "binds": { "type": "object", "additionalProperties": { "type": ["string", "number", "null"] }, "description": "Bind values by name." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxRows}}, "default": {{AgentToolbox.DefaultRows}} } }, "required": ["connection", "sql"] }""",
            (a, ct) => Boxed(box.RunSelectAsync(a.Text("connection"), a.Sql("sql"), a.Binds("binds"), a.Number("limit", AgentToolbox.DefaultRows), ct)),
            a => Sql(a.Sql("sql"))),
        new("explain_plan",
            "Returns the optimizer's estimated plan of a plain query without running it (EXPLAIN PLAN): operations, objects, cost, estimated rows, " +
            """access and filter predicates. Binds stay unbound. Only on connections released for "schema and data" and not where columns are hidden from agents """ +
            "(the estimated rows would tell how their values are spread); also on Prod.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sql": { "type": "string", "description": "The query, without a trailing semicolon." } }, "required": ["connection", "sql"] }""",
            (a, ct) => Boxed(box.ExplainPlanAsync(a.Text("connection"), a.Sql("sql"), ct)),
            a => Sql(a.Sql("sql"))),
        new("list_scripts",
            "Lists the user's saved SQL scripts FerretSharp offers for a connection (personal, the connection group's and the general folder): " +
            """id, name, folder, description and parameters with their types. Only on connections released for "schema and data". """ +
            "A script is the user's own, tested query – prefer one that fits over writing a query yourself.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "query": { "type": "string", "description": "Part of the name, folder or description; all scripts if left out." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxScripts}}, "default": 50 } }, "required": ["connection"] }""",
            (a, _) => Task.FromResult<object>(box.ListScripts(a.Text("connection"), a.Text("query"), a.Number("limit", 50))),
            a => a.Text("query")),
        new("run_script",
            "Runs one of the user's SQL scripts (id from list_scripts) that is a single plain query, with a value for each of its parameters " +
            "(as text as a user types it: numbers with a point, dates ISO; null for NULL; an array for a list parameter), and returns its first rows. " +
            """Only on connections released for "schema and data", not where columns are hidden from agents and not where the database user sees a database link; """ +
            "also on Prod (the text is the user's). " +
            $"Values as in query_table; at most {AgentToolbox.MaxRows} rows.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "script": { "type": "string", "description": "The id from list_scripts." }, "parameters": { "type": "object", "additionalProperties": { "type": ["string", "number", "null", "array"] }, "description": "A value per parameter by name; an array for a list parameter." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxRows}}, "default": {{AgentToolbox.DefaultRows}} } }, "required": ["connection", "script"] }""",
            (a, ct) => Boxed(box.RunScriptAsync(a.Text("connection"), a.Text("script"), a.ScriptValues("parameters"), a.Number("limit", AgentToolbox.DefaultRows), ct)),
            a => a.Text("script")),
        new("open_tab",
            "Opens a table or view in a new tab of FerretSharp's window for the user, with filters (as in query_table) and sort order – only on connections " +
            "that let agents act in the window (list_connections: actInWindow). The tab opens in the connection's active workspace next to the user's tab, marked as opened " +
            "by an agent and not brought to the front (the user is told and looks when they want to); " +
            $"at most {AgentToolbox.MaxAgentTabs} such tabs may be open. You get no rows back: use it to show the user what you found.",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, {{Filters}}, "sort": { "type": "array", "items": { "type": "object", "properties": { "column": { "type": "string" }, "descending": { "type": "boolean", "default": false } }, "required": ["column"] } } }, "required": ["connection", "table"] }""",
            (a, ct) => Boxed(box.OpenTabAsync(a.Text("connection"), a.Text("table"), a.Filters("filters"), a.Sorts("sort"), ct)),
            TableAndFilters, ActsInWindow: true),
        new("put_sql_in_editor",
            "Puts SQL into a new editor tab of FerretSharp's window for the user to read, change and run – nothing runs. Only on connections that let agents " +
            "act in the window (list_connections: actInWindow). Use it to hand over a statement the user should run themselves (also one that writes).",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sql": { "type": "string", "description": "One or more statements, as the user would type them." } }, "required": ["connection", "sql"] }""",
            (a, ct) => Boxed(box.PutSqlInEditorAsync(a.Text("connection"), a.Sql("sql"), ct)),
            a => Sql(a.Sql("sql")), ActsInWindow: true),
        new("propose_changes",
            "Proposes changes of one table to the user: updates and deletes by the full primary key, inserts with their values. FerretSharp shows them in a dialog; " +
            "only if the user accepts do they become pending changes of a tab – writing and commit stay with the user, you learn nothing about the outcome. " +
            "Only on connections that let agents act in the window, never on Prod, only on tables with a primary key, no LOB columns and no change of a key. " +
            $"Values as text as a user types them (null for NULL; enum columns also by member name). At most {AgentToolbox.MaxProposedRows} changes.",
            $$"""{ "type": "object", "properties": { {{Connection}}, {{Table}}, "reason": { "type": "string", "description": "What the changes are for, shown to the user." }, "changes": { "type": "array", "items": { "type": "object", "properties": { "op": { "type": "string", "enum": ["update", "insert", "delete"] }, "key": { "type": "object", "additionalProperties": { "type": ["string", "number"] }, "description": "Primary key values by column (update, delete)." }, "values": { "type": "object", "additionalProperties": { "type": ["string", "number", "boolean", "null"] }, "description": "New values by column (update, insert)." } }, "required": ["op"] } } }, "required": ["connection", "table", "changes"] }""",
            (a, ct) => Boxed(box.ProposeChangesAsync(a.Text("connection"), a.Text("table"), a.Changes("changes"), a.Text("reason", AgentToolbox.MaxReason), ct)),
            a => $"{a.Text("table")} ({a.Count("changes")} changes)", ActsInWindow: true),
        new("server_load",
            "Returns what loads the database server: the top statements by their figures since each was loaded into the shared pool (V$SQLSTATS: executions, " +
            "elapsed and CPU time, buffer gets, disk reads, rows, waits; SQL text without its string literals) and the user sessions in a call now " +
            """(database user, program, module, SQL_ID, wait event). Only on connections released for "schema and data"; also on Prod (no row is read). """ +
            "A schema or module filter groups all of V$SQL on the server: use it sparingly and do not repeat it in a loop.",
            $$"""{ "type": "object", "properties": { {{Connection}}, "sort": { "type": "string", "enum": [{{string.Join(", ", AgentToolbox.LoadSorts.Keys.Select(k => $"\"{k}\""))}}], "default": "elapsed" }, "schema": { "type": "string", "description": "Only statements whose parsing schema contains this." }, "module": { "type": "string", "description": "Only statements whose module contains this." }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxStatements}}, "default": {{AgentToolbox.DefaultStatements}} } }, "required": ["connection"] }""",
            (a, ct) => Boxed(box.ServerLoadAsync(a.Text("connection"), a.Text("sort"), a.Text("schema"), a.Text("module"), a.Number("limit", AgentToolbox.DefaultStatements), ct)),
            a => a.Text("sort")),
        new("lock_waits",
            "Returns the sessions held up by another session's lock and the sessions holding them up – also a blocker that is not in a call (an open transaction): " +
            """database user, program, module, SQL_ID, wait event, seconds. Only on connections released for "schema and data"; also on Prod. Needs read access to V$SESSION.""",
            $$"""{ "type": "object", "properties": { {{Connection}} }, "required": ["connection"] }""",
            (a, ct) => Boxed(box.LockWaitsAsync(a.Text("connection"), ct)),
            _ => null),
        new("app_statements",
            "Returns the statements the .NET app the user attached on FerretSharp's page \"App statements\" sent through EF Core: per statement text (without string literals) " +
            "how it was sent (LINQ, lazy loading, SaveChanges …), runs, total/average/max time, rows, errors as ORA code, and whether it ran as N+1. " +
            "Only if the user turned on \"App statements for agents\" in FerretSharp's settings.",
            $$"""{ "type": "object", "properties": { "sort": { "type": "string", "enum": [{{string.Join(", ", AgentToolbox.AppSorts.Select(k => $"\"{k}\""))}}], "default": "time" }, "limit": { "type": "integer", "minimum": 1, "maximum": {{AgentToolbox.MaxStatements}}, "default": {{AgentToolbox.DefaultStatements}} } } }""",
            (a, _) => Task.FromResult<object>(box.AppStatements(a.Text("sort"), a.Number("limit", AgentToolbox.DefaultStatements))),
            a => a.Text("sort")),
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

    /// <summary>
    /// For the call log: the query without its values – string literals, numbers and comments masked (a literal is a value
    /// as much as a bind; WP-100, decision of the user 2026-12-14: never a row's value, so numbers too).
    /// </summary>
    private static string? Sql(string? sql) => sql is null ? null : Core.Query.SqlRedaction.WithoutValues(sql, numbers: true);

    private static async Task<object> Boxed<T>(Task<T> task) where T : notnull => await task;
}

/// <summary>The arguments of a call, checked by type; a wrong type is the agent's mistake and says so.</summary>
internal sealed class ToolArgs(IDictionary<string, JsonElement>? args)
{
    /// <summary>The longest text argument: a name or a search text, never more (review WP-99).</summary>
    public const int MaxText = 1000;

    public string? Text(string name, int max = MaxText) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } value => value.GetString() is { } text && text.Length > max
            ? throw new AgentException($"\"{name}\" is longer than {max} characters.")
            : value.GetString(),
        _ => throw new AgentException($"\"{name}\" must be a string."),
    };

    /// <summary>How many entries an array argument holds (for the call log); 0 if not given or not an array.</summary>
    public int Count(string name) => Get(name) is { ValueKind: JsonValueKind.Array } array ? array.GetArrayLength() : 0;

    /// <summary>The changes of propose_changes: op, key and values by column, each value as text (null is NULL).</summary>
    public IReadOnlyList<AgentChangeInput> Changes(string name) => [.. Objects(name).Select(o => new AgentChangeInput(
        Member(o, "op"), NamedValues(o, "key"), NamedValues(o, "values")))];

    /// <summary>The values of run_script by parameter: one text (or null), or an array for a list parameter; a name twice is refused.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string?>>? ScriptValues(string name)
    {
        if (Get(name) is not { } element)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new AgentException($"\"{name}\" must be an object of values by parameter name.");
        }

        var values = new Dictionary<string, IReadOnlyList<string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in element.EnumerateObject().Take(MaxItems + 1))
        {
            IReadOnlyList<string?> value = p.Value.ValueKind switch
            {
                JsonValueKind.Null => [null],
                JsonValueKind.Array => [.. Items(p.Value, p.Name).Select(e => e.ValueKind == JsonValueKind.Null ? null : Scalar(e, p.Name))],
                _ => [Scalar(p.Value, p.Name)],
            };
            if (!values.TryAdd(Checked(p.Name, name).TrimStart(':'), value))
            {
                throw new AgentException($"The parameter \"{p.Name}\" is given twice.");
            }
        }

        return values;
    }

    /// <summary>An object of values by column (a change's key or values); null if not given.</summary>
    private static List<AgentNamedValue>? NamedValues(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new AgentException($"\"{name}\" must be an object of values by column.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var values = new List<AgentNamedValue>();
        foreach (var p in value.EnumerateObject().Take(MaxItems + 1))
        {
            if (!seen.Add(p.Name))
            {
                throw new AgentException($"The column \"{p.Name}\" is given twice.");
            }

            values.Add(new AgentNamedValue(Checked(p.Name, name), p.Value.ValueKind == JsonValueKind.Null ? null : Scalar(p.Value, p.Name)));
        }

        return values;
    }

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
