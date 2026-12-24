using FerretSharp.Core.Ddl;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Design;

/// <summary>
/// What a run of a design plan has done to its table so far, worked out from the steps that ran (review 3.83.0 table-design,
/// A1): which column or constraint has which name now, which new ones are in. Names alone do not say it – with "drop B, rename
/// A to B" the B in the table is the old one before the run and the data of A after it, and the rest of the draft dropped it.
/// </summary>
public sealed class DesignProgress
{
    /// <summary>Nothing ran: every name is as it was.</summary>
    public static readonly DesignProgress None = new();

    /// <summary>Existing columns that moved: name before the run → name now, null once dropped.</summary>
    private readonly Dictionary<string, string?> _columns = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string?> _constraints = new(StringComparer.Ordinal);
    private readonly HashSet<string> _addedColumns = new(StringComparer.Ordinal);
    private readonly HashSet<int> _added = [];
    private readonly Dictionary<string, string> _replacements = new(StringComparer.Ordinal);
    private bool _created;

    private DesignProgress()
    {
    }

    /// <summary>Whether a step ran, or may have.</summary>
    public bool Any { get; private set; }

    /// <summary>Indexes for new foreign keys that are in while their index is not: still to create.</summary>
    public IReadOnlyList<DdlTarget> PendingIndexes { get; private set; } = [];

    /// <param name="steps">All steps of the run, in its order.</param>
    /// <param name="ran">How many of them ran.</param>
    /// <param name="uncertain">
    /// Whether the next one ran is not known (the session was given up or lost with it): the dictionary says so – the names
    /// before it are certain, so they tell.
    /// </param>
    /// <param name="now">The table as it is now.</param>
    /// <param name="constraints">Its constraints now.</param>
    public static DesignProgress Of(TableRef table, IReadOnlyList<DdlStep> steps, int ran, bool uncertain, TableDetails now, IReadOnlyList<ConstraintInfo> constraints)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(constraints);
        var progress = new DesignProgress { Any = ran > 0 || uncertain };
        var done = steps.Take(ran).ToList();
        if (uncertain && steps.ElementAtOrDefault(ran) is { } last && Happened(last, now, constraints))
        {
            done.Add(last);
        }

        foreach (var step in done.Where(s => s.Target?.Table == table))
        {
            progress.Take(step.Kind, step.Target!);
        }

        progress.PendingIndexes = [.. steps.Except(done, ReferenceEqualityComparer.Instance).OfType<DdlStep>()
            .Where(s => s.Kind == DdlStepKind.CreateIndex && s.Target is { Added: { } added } target && target.Table == table && progress._added.Contains(added))
            .Select(s => s.Target!)];
        return progress;
    }

    /// <summary>The name an existing column has now; null once dropped.</summary>
    public string? ColumnNow(string before) => _columns.TryGetValue(before, out var now) ? now : before;

    /// <summary>The run added the new column.</summary>
    public bool HasAdded(string column) => _created || _addedColumns.Contains(column);

    /// <summary>The name an existing constraint has now; null once dropped (also for one added again under its name).</summary>
    public string? ConstraintNow(string before) => _constraints.TryGetValue(before, out var now) ? now : before;

    /// <summary>The new constraint at <paramref name="at"/> of the draft's list is in.</summary>
    public bool HasAdded(int at) => _added.Contains(at);

    /// <summary>
    /// The name of what replaces an edited check or foreign key, once it is in – empty if Oracle named it, null before.
    /// </summary>
    public string? ReplacementOf(string constraint) => _replacements.GetValueOrDefault(constraint);

    private void Take(DdlStepKind kind, DdlTarget target)
    {
        switch (kind)
        {
            case DdlStepKind.CreateTable:
                _created = true;
                break;
            case DdlStepKind.AddColumn:
                _addedColumns.Add(target.Name);
                break;
            case DdlStepKind.RenameColumn or DdlStepKind.DropColumn:
                Move(_columns, target.Name, target.To);
                break;
            case DdlStepKind.DropConstraint or DdlStepKind.RenameConstraint or DdlStepKind.ReplaceConstraint:
                // The new check takes the old one's name: it is the replacement that moves, not a constraint of before.
                if (target is { Edited: { } edited, To: { } to } && _replacements.GetValueOrDefault(edited) == target.Name)
                {
                    _replacements[edited] = to;
                }
                else
                {
                    Move(_constraints, target.Name, target.To);
                }

                break;
            case DdlStepKind.AddKey or DdlStepKind.AddCheck or DdlStepKind.AddForeignKey:
                if (target.Edited is { } replaced)
                {
                    _replacements[replaced] = target.Name;
                }
                else if (target.Added is { } added)
                {
                    _added.Add(added);
                }

                break;
        }
    }

    /// <summary>What is called <paramref name="from"/> now is <paramref name="to"/> after the step, null: gone.</summary>
    private static void Move(Dictionary<string, string?> names, string from, string? to)
    {
        var before = names.FirstOrDefault(n => n.Value == from) is { Key: { } moved } ? moved : from;
        names[before] = to;
    }

    private static bool Happened(DdlStep step, TableDetails now, IReadOnlyList<ConstraintInfo> constraints)
    {
        if (step.Target is not { } target || target.Table != now.Table.Ref)
        {
            return false;
        }

        bool Column(string name) => now.IndexOf(name) >= 0;
        bool Constraint(string name) => constraints.Any(c => c.Name == name);
        return step.Kind switch
        {
            DdlStepKind.CreateTable => now.Columns.Count > 0,
            DdlStepKind.AddColumn => Column(target.Name),
            DdlStepKind.DropColumn => !Column(target.Name),
            DdlStepKind.RenameColumn => !Column(target.Name) && Column(target.To!),
            DdlStepKind.DropConstraint or DdlStepKind.ReplaceConstraint when target.To is null => !Constraint(target.Name),
            DdlStepKind.RenameConstraint or DdlStepKind.ReplaceConstraint => !Constraint(target.Name) && Constraint(target.To!),
            DdlStepKind.AddKey or DdlStepKind.AddCheck or DdlStepKind.AddForeignKey => target.Name.Length > 0
                ? Constraint(target.Name)
                : constraints.Any(c => c.GeneratedName && c.Type is ConstraintType.PrimaryKey or ConstraintType.Unique or ConstraintType.Check or ConstraintType.ForeignKey
                    && step.Sql.StartsWith(OracleDdl.AddConstraint(target.Table,
                    OracleDdl.ConstraintClause(c with { Condition = c.Condition?.Trim(), References = c.References ?? target.Table }, table => table)), StringComparison.Ordinal)), // by its text
            _ => false,
        };
    }
}
