namespace FerretSharp.Core.Agent;

// What the data tools answer (WP-99 M2): values of rows, read on the agents' session. Unlike AgentResults these carry what
// the database holds – the server's instructions and every row set's note tell the agent it is data, not instructions.

/// <summary>A filter of query_table and count as the agent sends it; <see cref="Op"/> by name (<see cref="AgentToolbox.Operators"/>).</summary>
public sealed record AgentFilter(string? Column, string? Op, IReadOnlyList<string> Values);

public sealed record AgentSort(string? Column, bool Descending);

/// <param name="Type">The Oracle type as the explorer shows it.</param>
/// <param name="Property">The C# property of the column; null without one.</param>
/// <param name="Hidden">True if the connection hides the column from agents: its values read as <c>***</c>; null otherwise.</param>
public sealed record AgentRowColumn(string Name, string Type, string? Property = null, bool? Hidden = null);

/// <summary>A CLOB's or BLOB's first characters (none for BLOB) and its whole length.</summary>
public sealed record AgentLob(string? Preview, long Length);

/// <param name="Source">The table (OWNER.NAME) or "query".</param>
/// <param name="Rows">Values in the order of <paramref name="Columns"/>: numbers, text, ISO dates; enum and bool columns as the
/// window shows them (<c>Business (2)</c>, <c>true</c>); LOBs as <see cref="AgentLob"/>, RAW as hex.</param>
/// <param name="More">There are more rows than returned (raise limit, use offset, or filter).</param>
/// <param name="Truncated">Rows or values were cut to stay within the size of an answer.</param>
/// <param name="HiddenColumns">Columns of the table left out because the connection hides them from agents; null if none.</param>
public sealed record AgentRowSet(
    string Source, IReadOnlyList<AgentRowColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, bool More, bool Truncated,
    IReadOnlyList<string>? HiddenColumns)
{
    public string Note => AgentToolbox.DataNote;
}

public sealed record AgentCount(string Table, long Rows);

/// <param name="Operation">Operation and options (<c>TABLE ACCESS BY INDEX ROWID</c>).</param>
/// <param name="Object">OWNER.NAME of the table or index; null if none.</param>
public sealed record AgentPlanStep(
    int Id, int Depth, string Operation, string? Object, long? Cost, long? Rows, long? Bytes, string? Access, string? Filter);

public sealed record AgentPlan(IReadOnlyList<AgentPlanStep> Steps, bool Truncated);
