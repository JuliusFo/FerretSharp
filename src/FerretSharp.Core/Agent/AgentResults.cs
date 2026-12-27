using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

// What the agent tools answer (WP-99): plain records, serialized to JSON by FerretSharp.Mcp. Tables are named OWNER.NAME,
// columns TABLE.COLUMN or by name inside their table. No value of a row appears here – only names, types and text the
// database or the linked project define (comments, view text, DDL, PL/SQL source).

/// <param name="Id">The connection's id; the tools take it or the name.</param>
/// <param name="Environment">Its environment: <c>Dev</c>, <c>Test</c>, <c>Prod</c>, <c>Other</c> or the name the user gave one (WP-103).</param>
/// <param name="CSharpEntities">Entities of the C# model mapped onto the schema; null without a loaded model.</param>
public sealed record AgentConnectionInfo(
    Guid Id, string Name, string? Group, string Environment, string Schema, AgentAccess Access, bool Connected, string? OracleVersion,
    int? CSharpEntities)
{
    /// <summary>
    /// Whether run_select may run here (WP-99 M2): rows released, not Prod, no hidden columns, the user not already found seeing a
    /// database link (review 3.75.0, A1; true does not promise it – the first call asks the database); null below <see cref="AgentAccess.Data"/>.
    /// </summary>
    public bool? RunSelect { get; init; }

    /// <summary>
    /// Production (WP-103: the flag of its environment, also of one the user defined): everything said about Prod applies.
    /// </summary>
    public bool Production { get; init; }

    /// <summary>How many column patterns the connection hides from agents; null if none.</summary>
    public int? HiddenColumnPatterns { get; init; }

    /// <summary>True if the agent may act in the window here (WP-99 M3: open_tab, put_sql_in_editor, propose_changes); null if not.</summary>
    public bool? ActInWindow { get; init; }
}

/// <param name="Kind">table, view, materializedView, package, procedure, function, trigger.</param>
/// <param name="Synonym">The synonym the schema reaches it by (OWNER.NAME, PUBLIC.NAME); null if none.</param>
/// <param name="Entity">The C# entity of a table or view; null without one.</param>
/// <param name="Invalid">Null if the connection's user may not see the status (a trigger of another schema).</param>
public sealed record AgentObject(string Name, string Kind, string? Synonym, string? Entity, bool? Invalid);

/// <param name="Found">Hits before the limit.</param>
public sealed record AgentObjects(IReadOnlyList<AgentObject> Objects, int Found);

/// <param name="EnumValues">The members of the property's enum, or the values a converter maps; null for other types.</param>
/// <param name="ModelMismatches">Where the property and the column do not fit (the model report's check).</param>
public sealed record AgentColumn(
    string Name, string Type, bool Nullable, string? Default, bool Identity, bool Virtual, string? Comment,
    string? Property, string? ClrType, IReadOnlyList<AgentEnumValue>? EnumValues, IReadOnlyList<string>? ModelMismatches)
{
    /// <summary>True if the connection hides the column from agents (WP-99 M2): it reads no value of it; null otherwise.</summary>
    public bool? HiddenFromAgents { get; init; }

    /// <summary>
    /// True for an <c>INVISIBLE</c> column (WP-119): <c>SELECT *</c> and an INSERT without column list leave it out; null otherwise.
    /// </summary>
    public bool? Invisible { get; init; }
}

/// <param name="Database">The value as stored in the column (a converter's provider value); null if the same as <see cref="Value"/>.</param>
public sealed record AgentEnumValue(string Name, string Value, string? Database, string? Display);

/// <param name="Source">declared (constraint), clrModel (a navigation without constraint) or convention (inferred from the column name, unverified; WP-87).</param>
/// <param name="Enforced">A declared, enabled and validated constraint: every row has its parent.</param>
public sealed record AgentRelation(string Name, string From, IReadOnlyList<string> FromColumns, string To, IReadOnlyList<string> ToColumns, FkSource Source, bool Enforced);

public sealed record AgentIndex(string Name, bool Unique, string Type, IReadOnlyList<string> Columns);

/// <param name="Definition">The query of a view or materialized view; null for a table.</param>
/// <param name="DefinitionTruncated">The query is longer than Oracle hands out as a LONG (32 767 characters): cut off.</param>
public sealed record AgentTable(
    string Name, string Kind, string? Synonym, string? Comment, string? Entity, string? DbSet,
    IReadOnlyList<string> PrimaryKey, IReadOnlyList<IReadOnlyList<string>> UniqueKeys, IReadOnlyList<AgentColumn> Columns,
    IReadOnlyList<AgentRelation> References, IReadOnlyList<AgentRelation> ReferencedBy, IReadOnlyList<AgentIndex> Indexes,
    string? Definition, bool DefinitionTruncated);

/// <param name="Text">A step as "FROM_TABLE.COLUMN → TO_TABLE.COLUMN".</param>
/// <param name="ToChild">The step goes to rows that reference the table (1:n), else to the referenced one (n:1).</param>
public sealed record AgentPathStep(string Text, string Relation, FkSource Source, bool ToChild);

/// <param name="OneRowPerStart">Only steps to parents: each row of the start meets at most one row of the target.</param>
public sealed record AgentPath(int Length, bool OneRowPerStart, IReadOnlyList<AgentPathStep> Steps);

/// <param name="Complete">False if more paths may exist than the limit or the time let through.</param>
public sealed record AgentPaths(string From, string To, IReadOnlyList<AgentPath> Paths, bool Complete);

/// <param name="Truncated">The text was cut at <see cref="AgentToolbox.MaxText"/> characters.</param>
public sealed record AgentText(string Name, string Text, bool Truncated, string? Note = null);

public sealed record AgentSourceHit(string Object, string Kind, string Part, int Line, string Text);

/// <param name="Found">Hits returned; the search stops at the limit.</param>
public sealed record AgentSourceHits(IReadOnlyList<AgentSourceHit> Hits, int Found);

/// <param name="Total">Entries in the report; the list holds at most <see cref="AgentToolbox.MaxReportItems"/>.</param>
public sealed record AgentReportList<T>(int Total, IReadOnlyList<T> Items);

public sealed record AgentColumnMismatch(string Column, string Entity, string Property, ClrModel.MismatchSeverity Severity, string Message);

public sealed record AgentReportRelation(string Name, string From, IReadOnlyList<string> FromColumns, string To, IReadOnlyList<string> ToColumns, string Note);

/// <param name="TablesInScope">Tables of the looked-at schemas that count (mapped or missing).</param>
public sealed record AgentModelReport(
    IReadOnlyList<string> Schemas, int TablesInScope, int TablesMapped,
    AgentReportList<string> TablesWithoutEntity,
    AgentReportList<string> ColumnsWithoutProperty,
    AgentReportList<string> ModelWithoutMatch,
    AgentReportList<AgentColumnMismatch> Mismatches,
    AgentReportList<AgentReportRelation> RelationsOnlyInModel,
    AgentReportList<AgentReportRelation> RelationsOnlyInDatabase);

/// <param name="Method">Type.Method of the code that uses the property.</param>
/// <param name="Kind">read, write, expression and the other kinds of the IL scan.</param>
/// <param name="File">Source file, relative to the solution's folder (<see cref="AgentToolbox.SourcePath"/>); null without a PDB.</param>
public sealed record AgentCodeUse(string Method, string Kind, string? File, int? Line, bool Test, string? Via);

/// <param name="ProjectsNotBuilt">Projects of the solution without build output: their uses are missing.</param>
public sealed record AgentColumnUsage(string Column, string Entity, string Property, AgentReportList<AgentCodeUse> Uses, IReadOnlyList<string> ProjectsNotBuilt)
{
    /// <summary>Why the list may be incomplete beyond <see cref="ProjectsNotBuilt"/>, or what it does not show; null if nothing is known.</summary>
    public string? Note { get; init; }
}
