using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Audit;

/// <summary>A trigger of the template's name, as the dictionary has it.</summary>
/// <param name="Table">The table it is on; null for a trigger on a schema or the database.</param>
/// <param name="Columns">The columns of its table it references (<see cref="ISchemaReader.GetTriggerColumnsAsync"/>); empty while it is invalid.</param>
public sealed record AuditTriggerState(TableRef? Table, bool Valid, bool Enabled, IReadOnlyList<string> Columns)
{
    /// <summary>
    /// The reader may see that there is a trigger, but not whether it is valid and what it reads: a user with SELECT grants alone
    /// (measured: <c>ALL_TRIGGERS</c> shows it, <c>ALL_OBJECTS</c> does not; review 3.83.0 schema-compare-audit, A30).
    /// </summary>
    public bool StateHidden { get; init; }
}

/// <summary>What the database has of a table's audit objects.</summary>
/// <param name="AuditTable">The table of the template's audit table name; null if there is none.</param>
/// <param name="Trigger">The trigger of the template's trigger name; null if there is none.</param>
/// <param name="AuditTableComment">The existing audit table's comment (<see cref="ObjectInfo.Comment"/>).</param>
public sealed record AuditState(TableDetails? AuditTable, AuditTriggerState? Trigger, string? AuditTableComment = null)
{
    public static readonly AuditState None = new(null, null);
}

/// <summary>
/// The DDL that makes a table's audit table and trigger match the template (WP-26): creates both, or brings an existing
/// audit table up to date with the table's columns and rewrites an outdated trigger. The audit table keeps everything it
/// has (decision of the user 2026-10-12): columns the table no longer has stay (made nullable – the trigger no longer
/// fills them), types only grow, renames the designer knows of are followed. Built on the designer's writer
/// (<see cref="TableDesign"/>), so the same checks apply. Pure logic; what the database has comes from the caller.
/// </summary>
public static class AuditPlanner
{
    /// <summary>The counts the plan needs about the existing audit table (rows: may a new column be NOT NULL?).</summary>
    public static IReadOnlyList<DataQuestion> Questions(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> baseColumns, AuditState state,
        IReadOnlyDictionary<string, string>? renamed = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.AuditTable is not { } audit || ProblemsOf(template, table, baseColumns).Count > 0)
        {
            return []; // as Plan, which has no steps then: a name typed twice threw here (review 3.83.0 schema-compare-audit, A1)
        }

        var draft = Draft(template, table, baseColumns, audit, DataFacts.None, renamed, [], [], [], []);
        return [new DataQuestion(DataQuestionKind.Rows), .. TableDesign.Questions(audit, draft)];
    }

    /// <summary>What keeps the template from fitting the table at all: names, columns, the trigger.</summary>
    private static List<string> ProblemsOf(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> baseColumns) =>
        [.. template.TableFor(table, baseColumns).Problems, .. template.TriggerFor(table, baseColumns).Problems];

    /// <summary>The DDL for the audit table and trigger of <paramref name="table"/>, and what speaks against it.</summary>
    /// <param name="baseColumns">The table's columns – in the designer the ones it will have after the draft ran.</param>
    /// <param name="facts">Counts about the existing audit table (<see cref="Questions"/>); <see cref="DataFacts.None"/> if there is none.</param>
    /// <param name="renamed">Columns of the table the designer renames (old name → new name).</param>
    /// <param name="taken">Names of the schema's objects: a new audit table cannot take one (ORA-00955).</param>
    /// <param name="rewriteTrigger">Write the trigger even if it looks up to date (the template changed).</param>
    /// <param name="tablespace">The table's tablespace: a new audit table goes there too (WP-67, decision of the user); null for the default.</param>
    public static DesignPlan Plan(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> baseColumns, AuditState state, DataFacts facts,
        IReadOnlyDictionary<string, string>? renamed = null, IEnumerable<string>? taken = null, bool rewriteTrigger = false, string? tablespace = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(baseColumns);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(facts);
        var names = template.NamesFor(table);
        var shape = template.TableFor(table, baseColumns);
        var trigger = template.TriggerFor(table, baseColumns);
        List<string> problems = [.. names.Problems, .. shape.Problems, .. trigger.Problems];
        List<string> warnings = [.. shape.Warnings, .. trigger.Warnings];
        if (problems.Count > 0)
        {
            return new DesignPlan([], problems.Distinct().ToList(), warnings.Distinct().ToList());
        }

        var tablePlan = state.AuditTable is { } audit
            ? TableDesign.Plan(DesignContext.Of(audit), Draft(template, table, baseColumns, audit, facts, renamed, warnings, problems, [], []), facts)
            : TableDesign.PlanNew(new NewTable(shape.Table.Owner, shape.Table.Name, shape.Comment, tablespace), new TableDraft(shape.Columns.Select(c => new ColumnDraft(null, c)).ToList()),
                new Dictionary<TableRef, TableDetails>(), taken ?? []);
        problems.AddRange(tablePlan.Problems);
        warnings.AddRange(tablePlan.Warnings);

        var steps = tablePlan.Steps.ToList();
        if (state.AuditTable is { } existing && shape.Comment is { Length: > 0 } comment && state.AuditTableComment != comment)
        {
            steps.Add(new DdlStep(existing.Table.Name, DdlStepKind.Comment, OracleDdl.CommentOnTable(existing.Table.Ref, comment)));
        }

        // New or renamed audit columns: the trigger must fill them, also when only the template's own columns changed.
        var columnsChanged = steps.Any(s => s.Kind is DdlStepKind.CreateTable or DdlStepKind.AddColumn or DdlStepKind.RenameColumn);
        if (TriggerStep(state.Trigger, table, trigger, rewriteTrigger || columnsChanged, warnings, problems) is { } step)
        {
            steps.Add(step);
        }

        return new DesignPlan(problems.Count == 0 ? DdlScript.Order(steps) : [], problems.Distinct().ToList(), warnings.Distinct().ToList());
    }

    /// <summary>
    /// The base table's plan of the designer together with its audit plan: one script, ordered by <see cref="DdlScript.Order"/>.
    /// Where a column changes or is added, the audit table goes first: a run that stops in between left a table taking values its
    /// trigger could not write – every such DML failed, for tables whose name sorts before <c>AUDIT_</c> (review 3.83.0
    /// schema-compare-audit, A27). The trigger comes last.
    /// </summary>
    public static DesignPlan Combine(DesignPlan table, DesignPlan audit)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(audit);
        var first = audit.Steps.Where(s => s.Kind is DdlStepKind.ModifyType or DdlStepKind.ModifyDefault or DdlStepKind.ModifyNull or DdlStepKind.AddColumn)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        return new DesignPlan(DdlScript.Order([.. table.Steps, .. audit.Steps], s => first.Contains(s) ? 0 : 1), [.. table.Problems, .. audit.Problems.Except(table.Problems)],
            [.. table.Warnings, .. audit.Warnings.Except(table.Warnings)]);
    }

    /// <summary>
    /// The table's columns after the designer's draft ran – kept, renamed and new ones in the draft's order, positions
    /// numbered again (the template's loops follow them) – and the renames (old name → new name).
    /// </summary>
    public static (IReadOnlyList<ColumnInfo> Columns, IReadOnlyDictionary<string, string> Renamed) After(TableDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var kept = draft.Columns.Where(c => !c.Dropped && c.Column.Name.Trim().Length > 0).ToList();
        var columns = kept.Select((c, i) => c.Column with { Name = c.Column.Name.Trim(), Position = i + 1 }).ToList();
        var renamed = kept.Where(c => c.Original is { } original && original != c.Column.Name.Trim())
            .ToDictionary(c => c.Original!, c => c.Column.Name.Trim(), StringComparer.Ordinal);

        // A rename the table has already, from a run that stopped before the audit table's (review 3.83.0 table-design, A30):
        // forgotten, the audit table got a second column and the history was split between them.
        var final = kept.Where(c => c.Original is not null).ToDictionary(c => c.Original!, c => c.Column.Name.Trim(), StringComparer.Ordinal);
        foreach (var (before, now) in draft.EarlierRenames)
        {
            if (final.GetValueOrDefault(now) is { } name && name != before && !renamed.ContainsKey(before))
            {
                renamed[before] = name;
            }
        }

        return (columns, renamed);
    }

    /// <summary>
    /// The existing audit columns that do not take every value whole, and what bringing the audit table up to date changes
    /// without touching its values (types that grow, NOT NULL taken away, comments), in the audit table's order – the same
    /// draft as <see cref="Plan"/>, whose problems and warnings say the issues as sentences. None without an audit table.
    /// </summary>
    public static AuditReview Review(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> baseColumns, AuditState state)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(state);
        if (state.AuditTable is not { } audit || ProblemsOf(template, table, baseColumns).Count > 0)
        {
            return AuditReview.None;
        }

        var issues = new List<AuditColumnIssue>();
        var changes = new List<AuditChange>();
        Draft(template, table, baseColumns, audit, DataFacts.None, null, [], [], issues, changes);
        if (template.TableFor(table, baseColumns).Comment is { Length: > 0 } comment && state.AuditTableComment != comment)
        {
            changes.Add(new AuditChange(audit.Table.Name, AuditChangeKind.TableComment, state.AuditTableComment, comment)); // as Plan has it
        }

        return new AuditReview(issues, changes);
    }

    /// <summary>The audit table as it should be: its columns kept or widened, the template's and the table's new columns added.</summary>
    private static TableDraft Draft(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> baseColumns, TableDetails audit, DataFacts facts,
        IReadOnlyDictionary<string, string>? renamed, List<string> warnings, List<string> problems, List<AuditColumnIssue> issues, List<AuditChange> changes)
    {
        var shape = template.TableFor(table, baseColumns);
        var wanted = shape.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var own = template.ColumnsBefore.Concat(template.ColumnsAfter).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var has = audit.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var trigger = template.TriggerFor(table, baseColumns).Sql;
        var drafts = new List<ColumnDraft>();
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in audit.Columns)
        {
            // A column the designer renames in the table is renamed here too – unless the audit table has the new name
            // already (a swap, an old column of that name): then its history and the renamed column's would mix (R5 review).
            var name = existing.Name;
            // Never a column of the template's own: AUDIT_USER went along with a column of the table of that name, and who had made
            // the changes so far stood under the new name (review 3.83.0 schema-compare-audit, A25).
            if (!own.Contains(existing.Name) && renamed?.GetValueOrDefault(existing.Name) is { } to && wanted.ContainsKey(to))
            {
                if (has.Contains(to))
                {
                    warnings.Add(TextFormat.Format(AuditText.PlanRenameSkipped, existing.Name, to, audit.Table.Name));
                }
                else
                {
                    name = to;
                }
            }

            if (!wanted.TryGetValue(name, out var target))
            {
                if (!existing.Nullable && !existing.IsIdentity)
                {
                    warnings.Add(TextFormat.Format(AuditText.PlanColumnGoneNullable, existing.Name, audit.Table.Name));
                }

                var gone = existing.IsIdentity ? existing : existing with { Nullable = true };
                Changed(existing, gone, changes);
                drafts.Add(new ColumnDraft(existing.Name, gone));
                continue;
            }

            matched.Add(name);
            if (template.KeepsComment(name, existing.Comment))
            {
                target = target with { Comment = existing.Comment };
            }

            // NOT NULL stays on a key of the audit table: taking it away is refused (ORA-01451), and nothing else could be brought up
            // to date any more (review 3.83.0 schema-compare-audit, A48). On any other column the template decides: a trigger that
            // leaves it out for a delete made every DELETE fail (ORA-01400, code review of R19, 3).
            var ofTemplate = own.Contains(name);
            var kept = Kept(existing, audit.PrimaryKey.Contains(existing.Name, StringComparer.Ordinal) ? target with { Nullable = existing.Nullable } : target, ofTemplate,
                TriggerDdl.Names(trigger, name), audit.Table.Name, warnings, problems, issues);
            Changed(existing, kept, changes);
            drafts.Add(new ColumnDraft(existing.Name, kept with { Name = name }));
        }

        // New columns go to the end (ALTER TABLE … ADD appends); the trigger names its columns, the order does not matter.
        var rows = facts.Of(new DataQuestion(DataQuestionKind.Rows));
        foreach (var column in shape.Columns.Where(c => !matched.Contains(c.Name)))
        {
            var mandatory = !column.Nullable && !column.IsIdentity && string.IsNullOrWhiteSpace(column.Default);
            if (mandatory && rows is not 0)
            {
                warnings.Add(TextFormat.Format(AuditText.PlanNewColumnNullable, column.Name, audit.Table.Name));
            }

            drafts.Add(new ColumnDraft(null, mandatory && rows is not 0 ? column with { Nullable = true } : column));
        }

        return new TableDraft(drafts);
    }

    /// <summary>What the draft changes in an existing audit column, as the designer's writer turns it into steps.</summary>
    private static void Changed(ColumnInfo before, ColumnInfo after, List<AuditChange> changes)
    {
        if (OracleTypes.DdlType(before) != OracleTypes.DdlType(after))
        {
            changes.Add(new AuditChange(before.Name, AuditChangeKind.TypeGrows, OracleTypes.DisplayType(before), OracleTypes.DisplayType(after)));
        }

        if (!before.Nullable && after.Nullable)
        {
            changes.Add(new AuditChange(before.Name, AuditChangeKind.BecomesNullable, null, null));
        }

        if (!string.Equals(before.Default, after.Default, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(before.Name, AuditChangeKind.Default, before.Default, after.Default));
        }

        if (!string.Equals(before.Comment, after.Comment, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(before.Name, AuditChangeKind.Comment, before.Comment, after.Comment));
        }
    }

    /// <summary>
    /// An existing audit column against what the template wants: the comment follows, NOT NULL is only ever taken away
    /// (older rows may lack the value), the type only grows – to the wanted type if that holds every value the audit
    /// column has (DATE → TIMESTAMP, longer, more digits). What the trigger writes is an INSERT, not a MODIFY
    /// (<see cref="OracleTypes.FitOf"/>, WP-51): an audit column that takes the values only with a loss (TIMESTAMP into
    /// DATE) stays with a warning, one that cannot take them (another type family) is a problem – the trigger would make
    /// every DML on the table fail (R5 review). Text shorter than the values can be grows to a length that holds both
    /// (<see cref="OracleTypes.Widened"/>, decision of the user 2026-10-26: <c>VARCHAR2(30)</c> for <c>VARCHAR2(10 CHAR)</c>
    /// → <c>VARCHAR2(30 CHAR)</c>); only where it cannot is it a problem, a longer value would fail. A BYTE column of four
    /// bytes per character takes a CHAR column's values whole and stays. A column of the template's own that
    /// is wider than the template's (TIMESTAMP WITH TIME ZONE against DATE) stays with a warning: the audit table probably
    /// comes from another template. Each case is an <see cref="AuditColumnIssue"/>; its message says whether the type is
    /// the template's or the table's. Identity and virtual columns stay as they are.
    /// </summary>
    /// <param name="ofTemplate">The column is one of the template's own, not a copy of a column of the table.</param>
    /// <param name="written">The trigger of the template names the column, so it writes it.</param>
    private static ColumnInfo Kept(ColumnInfo existing, ColumnInfo target, bool ofTemplate, bool written, string auditTable, List<string> warnings, List<string> problems,
        List<AuditColumnIssue> issues)
    {
        var kept = existing with { Comment = string.IsNullOrEmpty(target.Comment) ? existing.Comment : target.Comment };
        if (existing.IsIdentity || existing.IsVirtual)
        {
            if (written && (existing.IsVirtual || existing.IdentityAlways))
            {
                Report(AuditColumnFit.NotWritable); // the trigger compiles, and every DML fails (measured, A31)
            }

            return kept;
        }

        // The template leaves the column to an identity or a default, and the existing one has neither: with the trigger of this
        // template every DML failed on it, while the line said "up to date" (measured; A2).
        if (ofTemplate && !written && !existing.Nullable && !target.Nullable && OracleTypes.StoredDefault(existing) is null)
        {
            if (target.IsIdentity || OracleTypes.StoredDefault(target) is null)
            {
                Report(AuditColumnFit.NotFilled);
                return kept;
            }

            kept = kept with { Default = target.Default };
        }

        if (!existing.Nullable && target.Nullable)
        {
            kept = kept with { Nullable = true };
        }

        var change = OracleTypes.ChangeOf(existing, target);
        if (change == ColumnTypeChange.Same)
        {
            return kept;
        }

        var fit = OracleTypes.FitOf(existing, target);
        if (fit == ValueFit.Full)
        {
            if (ofTemplate)
            {
                Report(AuditColumnFit.WiderThanTemplate);
            }

            return kept;
        }

        if (change == ColumnTypeChange.Free && OracleTypes.FitOf(target, existing) == ValueFit.Full)
        {
            return kept with
            {
                DataType = target.DataType, Length = target.Length, CharSemantics = target.CharSemantics, Precision = target.Precision, Scale = target.Scale,
            };
        }

        if (OracleTypes.Widened(existing, target) is { } widened)
        {
            return kept with { Length = widened.Length, CharSemantics = widened.CharSemantics, Precision = widened.Precision, Scale = widened.Scale };
        }

        Report(fit switch
        {
            ValueFit.Lossy => AuditColumnFit.Lossy,
            ValueFit.Partial => AuditColumnFit.TooShort,
            _ => AuditColumnFit.Incompatible,
        });
        return kept;

        void Report(AuditColumnFit how)
        {
            var issue = new AuditColumnIssue(existing.Name, how, ofTemplate, Describe(existing), Describe(target));
            issues.Add(issue);
            (issue.IsProblem ? problems : warnings).Add(issue.Message(auditTable));
        }
    }

    /// <summary>The type, with what makes the column fill itself or refuse a value.</summary>
    private static string Describe(ColumnInfo column) =>
        OracleTypes.DisplayType(column) + (column.IsVirtual ? " VIRTUAL" : column.IsIdentity ? column.IdentityAlways ? " GENERATED ALWAYS" : " IDENTITY" : "");

    /// <summary>
    /// The trigger, if it is missing, invalid or outdated: it references other columns than the template's (columns of the
    /// table added, dropped or renamed – an invalid trigger's columns are unknown, ADR 0021) or the audit table got new
    /// columns. A trigger of that name on another table is a problem, not replaced.
    /// </summary>
    private static DdlStep? TriggerStep(AuditTriggerState? state, TableRef table, AuditTrigger trigger, bool rewrite, List<string> warnings, List<string> problems)
    {
        if (state is { Table: var on } && on != table)
        {
            problems.Add(TextFormat.Format(AuditText.PlanTriggerOnOtherTable, trigger.Name, on is null ? "–" : $"{on.Owner}.{on.Name}"));
            return null;
        }

        var outdated = state is null || rewrite
                       || !state.StateHidden && (!state.Valid || !state.Columns.ToHashSet(StringComparer.Ordinal).SetEquals(trigger.Columns));
        if (!outdated)
        {
            if (!state!.Enabled)
            {
                warnings.Add(TextFormat.Format(AuditText.PlanTriggerDisabled, trigger.Name));
            }

            return null;
        }

        if (state is { Enabled: false })
        {
            warnings.Add(TextFormat.Format(AuditText.PlanTriggerEnabled, trigger.Name));
        }

        return new DdlStep(table.Name, DdlStepKind.PlSqlObject, trigger.Sql);
    }
}
