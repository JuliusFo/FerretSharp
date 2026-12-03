using System.Text.Json;
using FerretSharp.Core.Agent;

namespace FerretSharp.Mcp;

/// <summary>One tool as the agent sees it: name, description, the JSON schema of its arguments, what it runs.</summary>
/// <param name="Subject">What the call is about for the log (an object, a search text); never a value of a row.</param>
internal sealed record AgentTool(
    string Name, string Description, string Schema, Func<ToolArgs, CancellationToken, Task<object>> Run, Func<ToolArgs, string?> Subject);

/// <summary>
/// The tools of milestone 1 (WP-99, ADR 0058): schema, C# model and code use, nothing that reads rows. The descriptions are
/// for the agent and stay English like the protocol; the window shows only the tool names.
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
    ];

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
