using FerretSharp.Core.Audit;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>What a designer change finds on another connection (WP-105).</summary>
public enum RolloutState
{
    /// <summary>Statements to run there.</summary>
    ToDo,

    /// <summary>There already: nothing to run.</summary>
    Same,

    /// <summary>The change cannot be laid onto the table there (<see cref="RolloutCheck.Conflicts"/>): nothing runs.</summary>
    Conflict,

    /// <summary>The table the change altered is not there.</summary>
    TableMissing,

    /// <summary>A new table of the change is there with other columns: the schema comparison aligns it.</summary>
    Different,
}

/// <summary>What was read on the other connection for a change: its table and what the designer's plan needs to know.</summary>
/// <param name="Table">The table there; null if it has none of that name.</param>
/// <param name="Taken">Names of the objects of the schema there (a new table or audit table cannot take one).</param>
public sealed record RolloutRead(
    TableRef Target,
    TableDetails? Table,
    IReadOnlyList<ConstraintInfo> Constraints,
    IReadOnlyList<IndexInfo> Indexes,
    IReadOnlyList<ForeignKeyInfo> Incoming,
    SchemaNames Elsewhere,
    Tablespaces Tablespaces,
    IReadOnlyDictionary<TableRef, TableDetails> Referenced,
    IReadOnlyList<string> Taken)
{
    /// <summary>The audit template of the connection there (WP-51) and its audit objects; null if the change has no audit part.</summary>
    public RolloutAudit? Audit { get; init; }
}

/// <summary>The audit side of a change on another connection: that connection's template and what its schema has.</summary>
/// <param name="Template">The template; null if it is broken (<paramref name="Errors"/>) or there is none.</param>
public sealed record RolloutAudit(AuditTemplate? Template, IReadOnlyList<string> Errors, AuditState State);

/// <summary>A designer change checked against another connection: the DDL to run there and what speaks against it.</summary>
/// <param name="Differences">How the table there differs from where the change started (shown, no reason to stop).</param>
/// <param name="Reach">What the change does there – a column the change adds may be there already with another type.</param>
public sealed record RolloutCheck(
    RolloutState State,
    IReadOnlyList<DdlStep> Steps,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Differences,
    ChangeReach Reach)
{
    /// <summary>Statements to run and nothing against them.</summary>
    public bool CanRun => State == RolloutState.ToDo && DesignPlan.Runnable(Steps, Problems);
}

/// <summary>
/// Plans a designer change for another connection (WP-105) from what was read there – the change laid onto its table
/// (<see cref="TableRollout"/>), the designer's plan against that table and its data, its own tablespaces and its own
/// audit template. Pure: reading and counting are the caller's (<see cref="RolloutService"/>).
/// </summary>
public static class RolloutPlanner
{
    /// <summary>
    /// The table on the other connection: a table of the schema the change's connection shows is the one of the schema the
    /// other connection shows (DEV.PROJEKT → TEST.PROJEKT); one of another owner keeps it.
    /// </summary>
    public static TableRef TargetOf(TableChange change, string sourceSchema, string targetSchema)
    {
        ArgumentNullException.ThrowIfNull(change);
        var table = change.Table;
        return table.Owner == sourceSchema ? table with { Owner = targetSchema } : table;
    }

    /// <summary>Counts of the table there the plan needs (NOT NULL, type changes) – none for a new table or a conflict.</summary>
    public static IReadOnlyList<DataQuestion> Questions(TableChange change, RolloutRead read)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(read);
        return change.Created is null && read.Table is { } table && Laid(change, read) is { Draft: { } draft, Conflicts.Count: 0 }
            ? TableDesign.Questions(table, draft, read.Constraints)
            : [];
    }

    /// <summary>Counts of the audit table there the audit plan needs (may a new audit column be NOT NULL?).</summary>
    public static IReadOnlyList<DataQuestion> AuditQuestions(TableChange change, RolloutRead read, bool createAudit)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(read);
        if (change.Created is not null || read.Table is null || Audit(change, read, createAudit) is not { Template: { } template } audit
            || Laid(change, read) is not { Draft: { } draft, Conflicts.Count: 0 })
        {
            return [];
        }

        var (columns, renamed) = AuditPlanner.After(draft);
        return AuditPlanner.Questions(template, read.Target, columns, audit.State, renamed);
    }

    /// <summary>The change checked against the other connection.</summary>
    /// <param name="facts">The counts of <see cref="Questions"/>; a missing one is unknown and only warned about.</param>
    /// <param name="auditFacts">The counts of <see cref="AuditQuestions"/>.</param>
    /// <param name="createAudit">Audit tables may be created (setting, WP-26).</param>
    public static RolloutCheck Check(TableChange change, RolloutRead read, DataFacts facts, DataFacts auditFacts, bool createAudit)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(auditFacts);
        if (change.Created is not null)
        {
            return CheckNew(change, read, createAudit);
        }

        if (read.Table is not { } table)
        {
            return Empty(RolloutState.TableMissing, change.Reach);
        }

        var laid = Laid(change, read);
        if (laid.Conflicts.Count > 0 || laid.Draft is not { } draft)
        {
            return Empty(RolloutState.Conflict, change.Reach) with { Conflicts = laid.Conflicts, Differences = laid.Differences };
        }

        var context = new DesignContext(table, read.Constraints, read.Indexes, read.Incoming)
        {
            Referenced = read.Referenced, Elsewhere = read.Elsewhere, Tablespaces = read.Tablespaces,
        };
        var plan = TableDesign.Plan(context, draft, facts);
        var reach = TableRollout.Reach(table, read.Constraints, draft);
        if (plan.Steps.Count == 0 && plan.Problems.Count == 0)
        {
            // Done there – an audit table out of step for other reasons is not this change's (the designer there shows it).
            return Empty(RolloutState.Same, reach) with { Differences = laid.Differences };
        }

        plan = WithAudit(change, read, draft, plan, auditFacts, createAudit, read.Tablespaces.TableTablespace);
        return new RolloutCheck(RolloutState.ToDo, plan.Steps, plan.Problems, plan.Warnings, [], laid.Differences, reach);
    }

    private static RolloutCheck CheckNew(TableChange change, RolloutRead read, bool createAudit)
    {
        if (read.Table is { } existing)
        {
            var laid = TableRollout.Onto(change, existing, read.Constraints);
            return Empty(laid.Differences.Count == 0 ? RolloutState.Same : RolloutState.Different, ChangeReach.Extending) with { Differences = laid.Differences };
        }

        var (created, draft) = TableRollout.NewOnto(change, read.Target.Owner, read.Tablespaces.ForTable()?.Name, read.Tablespaces.ForIndexes()?.Name);
        var plan = TableDesign.PlanNew(created, draft, read.Referenced, read.Taken, read.Tablespaces);
        plan = WithAudit(change, read, draft, plan, DataFacts.None, createAudit, created.Tablespace);
        return new RolloutCheck(RolloutState.ToDo, plan.Steps, plan.Problems, plan.Warnings, [], [], ChangeReach.Extending);
    }

    /// <summary>
    /// The audit part: an audit table there is kept in step like the designer does it; one is created there only if the
    /// change created one and the setting allows it. Always by the template of the connection there.
    /// </summary>
    private static DesignPlan WithAudit(TableChange change, RolloutRead read, TableDraft draft, DesignPlan plan, DataFacts auditFacts, bool createAudit,
        string? tablespace)
    {
        if (Audit(change, read, createAudit) is not { } audit)
        {
            return plan;
        }

        if (audit.Template is not { } template)
        {
            return plan with { Problems = [.. plan.Problems, SchemaViewText.Audit_TemplateBroken, .. audit.Errors] };
        }

        var (columns, renamed) = AuditPlanner.After(draft);
        var taken = change.Created is null ? read.Taken : [.. read.Taken, read.Target.Name];
        var auditPlan = AuditPlanner.Plan(template, read.Target, columns, audit.State, auditFacts, renamed, taken, tablespace: tablespace);
        return AuditPlanner.Combine(plan, auditPlan);
    }

    /// <summary>
    /// The audit side, if it takes part there: the change had one, and there is an audit table there or one may be created.
    /// A broken template there takes part (its errors stop the run, as in the designer); none at all does not.
    /// </summary>
    private static RolloutAudit? Audit(TableChange change, RolloutRead read, bool createAudit)
    {
        if (!change.Audit || read.Audit is not { } audit)
        {
            return null;
        }

        if (audit.Template is null)
        {
            return audit.Errors.Count > 0 ? audit : null;
        }

        return audit.State.AuditTable is not null || (change.AuditCreated && createAudit) ? audit : null;
    }

    /// <summary>The change laid onto the table there, with the tablespace for new indexes as suggested there.</summary>
    private static RolloutDraft Laid(TableChange change, RolloutRead read)
    {
        var laid = TableRollout.Onto(change, read.Table!, read.Constraints);
        return laid.Draft is { IndexTablespace: not null } draft
            ? laid with { Draft = draft with { IndexTablespace = read.Tablespaces.ForIndexes()?.Name } }
            : laid;
    }

    private static RolloutCheck Empty(RolloutState state, ChangeReach reach) => new(state, [], [], [], [], [], reach);
}
