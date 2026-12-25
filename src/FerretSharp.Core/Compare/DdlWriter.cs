using FerretSharp.Core.Design;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using static FerretSharp.Core.Ddl.OracleDdl;

namespace FerretSharp.Core.Compare;

/// <summary>
/// Collects the steps of one <see cref="SchemaDdl.Align"/> call: per object row the statements that make the target
/// side look like the reference side; <see cref="DdlScript.Order"/> sorts them at the end. The SQL is text for the user
/// (WP-20), never run here. Column changes come from <see cref="ColumnChange"/> with an unknown intent (R4b).
/// </summary>
/// <param name="notCreated">
/// Reference names of tables the target lacks that this proposal does not create (left out of the user's choice): a
/// foreign key to one of them gets a warning.
/// </param>
/// <param name="viewRanks">
/// Per view or materialized view of the reference: how deep it stands on others of the schema (0 = on none). Views of
/// the script run in this order, so one exists before a view that selects from it (WP-82).
/// </param>
/// <param name="targetObjects">What the target has, also what the choice leaves out: foreign keys that point to a key, names taken.</param>
internal sealed class DdlWriter(
    int referenceSide, int targetSide, string referenceOwner, string targetOwner, CompareOptions options, IReadOnlySet<string> notCreated,
    IReadOnlyDictionary<string, int> viewRanks, IReadOnlyList<ObjectSnapshot> targetObjects)
{
    private readonly List<DdlStep> _steps = [];

    /// <summary>
    /// Steps that only make sense together – what replaces something and the drop of it –, as positions in <see cref="_steps"/>.
    /// One of them that cannot run turns all into hints: a check whose new text the schema path refuses was dropped all the same,
    /// and nothing came in its place (code review of R19, 1).
    /// </summary>
    private sealed class StepGroup(string table, ConstraintInfo? old = null, ConstraintInfo? wanted = null)
    {
        public string Table => table;

        /// <summary>The target's constraint the steps drop.</summary>
        public ConstraintInfo? Old => old;

        /// <summary>The constraint they add.</summary>
        public ConstraintInfo? New => wanted;

        public List<int> Steps { get; } = [];

        /// <summary>Columns of the table the steps name.</summary>
        public IReadOnlyList<string> Columns { get; init; } = wanted?.Columns ?? [];

        public bool Listed { get; set; }

        /// <summary>The index the steps make; null for none, or one Oracle names.</summary>
        public string? NewIndex { get; set; }

        /// <summary>The target's indexes the steps drop.</summary>
        public HashSet<string> OldIndexes { get; } = new(StringComparer.Ordinal);

        /// <summary>Objects of the reference a view selects from.</summary>
        public IReadOnlyList<string> Reads { get; init; } = [];
    }

    private readonly List<StepGroup> _groups = [];

    /// <summary>The groups that drop or add a constraint, by table: looked up for each other group (code review of R19, third pass, 3).</summary>
    private readonly Dictionary<string, List<StepGroup>> _constraintGroups = new(StringComparer.Ordinal);

    private readonly Dictionary<string, ObjectSnapshot> _there = targetObjects.GroupBy(o => o.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>The target's constraints and the tables of its indexes, by name.</summary>
    private readonly ILookup<string, (string Table, ConstraintInfo Constraint)> _constraintNames =
        targetObjects.SelectMany(o => o.Constraints.Select(c => (Table: o.Name, Constraint: c))).ToLookup(c => c.Constraint.Name, StringComparer.Ordinal);

    private readonly ILookup<string, string> _indexNames = targetObjects.SelectMany(o => o.Indexes.Select(i => (i.Name, Table: o.Name))).ToLookup(i => i.Name, i => i.Table, StringComparer.Ordinal);

    /// <summary>The target's names in any letter case: <c>p</c> is there and is not <c>P</c>.</summary>
    private readonly HashSet<string> _thereInAnyCase = targetObjects.Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The step that creates an object the target lacks, by name – also where that is only a hint from the start; what belongs to the
    /// object, reads it or points to it runs only if it does.
    /// </summary>
    private readonly Dictionary<string, int> _creates = new(StringComparer.Ordinal);

    /// <summary>The steps that add a column, by table and name.</summary>
    private readonly Dictionary<(string Table, string Column), int> _columns = [];

    private HashSet<string>? _takenConstraints;

    /// <summary>Steps written so far, hints included.</summary>
    public int Count => _steps.Count;

    public IReadOnlyList<DdlStep> Steps()
    {
        var steps = _steps.Select(Checked).ToList();
        bool changed;
        do
        {
            changed = false;
            foreach (var group in _groups.Where(g => g.Steps.Any(i => steps[i].IsExecutable)))
            {
                if (WhyNot(group, steps) is not { } why)
                {
                    continue;
                }

                foreach (var i in group.Steps.Where(i => steps[i].IsExecutable))
                {
                    steps[i] = steps[i] with { Risk = DdlRisk.NotExecutable, Warning = why };
                }

                changed = true; // a key and the foreign keys to it wait for each other
            }
        }
        while (changed);

        return DdlScript.Order(steps, step => step.Kind is DdlStepKind.CreateView or DdlStepKind.ViewComment ? viewRanks.GetValueOrDefault(step.Object) : 0);
    }

    /// <summary>
    /// Why the steps of a group must not run; null if they may. A drop never runs alone, and nothing runs that is refused for sure
    /// because what it needs is only a hint: a run stops at the first refusal, and everything after it is missing (second code review
    /// of R19, 1 and 2).
    /// </summary>
    private string? WhyNot(StepGroup group, List<DdlStep> steps)
    {
        if (group.Steps.Any(i => !steps[i].IsExecutable) || !Created(group.Table, steps) || group.Reads.Any(name => !Created(name, steps)))
        {
            return CompareText.BelongsToHint;
        }

        var there = _there.GetValueOrDefault(group.Table);
        if (there is not null && group.Columns.FirstOrDefault(c => there.Columns.All(t => t.Name != c)
            && !(_columns.TryGetValue((group.Table, c), out var added) && steps[added].IsExecutable)) is { } missing)
        {
            return TextFormat.Format(CompareText.ColumnNotThere, missing);
        }

        // Constraints the target keeps: none of a running group replaces them.
        bool Stays(string table, ConstraintInfo constraint) => !GroupsOf(table).Any(g => g.Old == constraint && g.Steps.All(i => steps[i].IsExecutable));
        if (group.Old is { Type: ConstraintType.PrimaryKey or ConstraintType.Unique } key)
        {
            // Oracle drops no key a foreign key points to (ORA-02273).
            var staying = targetObjects.SelectMany(o => o.Constraints.Select(c => (Table: o.Name, Constraint: c)))
                .Where(c => PointsTo(c.Constraint, targetOwner, group.Table, key) && Stays(c.Table, c.Constraint))
                .Select(c => $"{c.Table}.{c.Constraint.Name}").ToList();
            if (staying.Count > 0)
            {
                return TextFormat.Format(CompareText.KeyReferenced, string.Join(", ", staying));
            }
        }

        // Names are the schema's, and one another table has is refused – after the old constraint or index was dropped (ORA-02264,
        // ORA-00955, measured; code review of R19, fourth pass).
        if (group.New is { GeneratedName: false } named && _constraintNames[named.Name].FirstOrDefault(c => c.Constraint != group.Old
            && (c.Constraint.Type == ConstraintType.Check || Stays(c.Table, c.Constraint))) is { Constraint: not null } holder) // a check goes only after the adds
        {
            return TextFormat.Format(CompareText.NameTaken, named.Name, holder.Table);
        }

        if (group.NewIndex is { } index && !group.OldIndexes.Contains(index) && (_indexNames[index].FirstOrDefault() ?? (_there.ContainsKey(index) ? index : null)) is { } other)
        {
            return TextFormat.Format(CompareText.NameTaken, index, other);
        }

        if (group.New is not { } wanted)
        {
            return null;
        }

        if (there?.Constraints.FirstOrDefault(c => c != group.Old && SameContent(wanted, c) && Stays(group.Table, c)) is { } twin)
        {
            return TextFormat.Format(CompareText.ContentUnderOtherName, twin.Name); // ORA-02261, ORA-02275
        }

        return wanted is { Type: ConstraintType.ForeignKey, References: { } parent } && parent.Owner == referenceOwner ? WhyNoParent(group, wanted, parent.Name, steps) : null;

        // A foreign key needs a key on the columns it points to (ORA-02270, measured), in whatever order, and an enabled one an
        // enabled key.
        string? WhyNoParent(StepGroup child, ConstraintInfo foreignKey, string table, List<DdlStep> all)
        {
            if (notCreated.Contains(table))
            {
                return child.Old is null ? null : TextFormat.Format(CompareText.ReferencedTableNotChosen, table); // a new one only warns
            }

            var has = _there.GetValueOrDefault(table);
            if (has is null && !_creates.ContainsKey(table) && !_thereInAnyCase.Contains(table))
            {
                return null; // neither side shows it: unknown
            }

            var comes = GroupsOf(table).Any(g => g.New is { } k && Holds(k) && PointsTo(foreignKey, referenceOwner, table, k) && g.Steps.All(i => all[i].IsExecutable));
            var stays = has?.Constraints.Any(k => Holds(k) && PointsTo(foreignKey, referenceOwner, table, k) && Stays(table, k)) == true;
            return comes || stays ? null : TextFormat.Format(CompareText.ParentKeyMissing, table, Columns(foreignKey.ReferencedColumns));

            bool Holds(ConstraintInfo k) => k.Enabled || !foreignKey.Enabled;
        }
    }

    private List<StepGroup> GroupsOf(string table) => _constraintGroups.GetValueOrDefault(table) ?? [];

    /// <summary>The object is there, or a running step creates it; one neither side shows may be there.</summary>
    private bool Created(string name, List<DdlStep> steps) =>
        _creates.TryGetValue(name, out var create) ? steps[create].IsExecutable : _there.ContainsKey(name) || !_thereInAnyCase.Contains(name);

    /// <summary>The foreign key points to exactly the key's columns; their order does not matter (measured).</summary>
    private static bool PointsTo(ConstraintInfo foreignKey, string owner, string table, ConstraintInfo key) =>
        foreignKey is { Type: ConstraintType.ForeignKey, References: { } to } && to.Name == table && to.Owner == owner
        && key.Type is ConstraintType.PrimaryKey or ConstraintType.Unique
        && foreignKey.ReferencedColumns.Count == key.Columns.Count && foreignKey.ReferencedColumns.All(c => key.Columns.Contains(c, StringComparer.Ordinal));

    /// <summary>A step of an object that needs nothing but the object.</summary>
    private void Alone(string table, DdlStepKind kind, string sql, string? warning = null, DdlRisk risk = DdlRisk.Safe) =>
        Together(new StepGroup(table), () => Add(table, kind, sql, warning, risk));

    /// <summary>What <paramref name="write"/> adds belongs together.</summary>
    private void Together(StepGroup group, Action write) => Together(group, write, _steps.Count);

    private void Together(StepGroup group, Action write, int from)
    {
        if (!group.Listed)
        {
            group.Listed = true;
            _groups.Add(group);
            if (group.Old is not null || group.New is not null)
            {
                (_constraintGroups.TryGetValue(group.Table, out var others) ? others : _constraintGroups[group.Table] = []).Add(group);
            }
        }

        write();
        group.Steps.AddRange(Enumerable.Range(from, _steps.Count - from));
    }

    /// <summary>
    /// A statement holding text of the reference's dictionary runs only if the schema path takes it as the one statement it is
    /// meant to be – one refused stopped every other object chosen with it (a view with a function, A19) –, and if no editor
    /// reads more in it than Oracle does (A18; review 3.83.0 schema-compare-audit).
    /// </summary>
    private static DdlStep Checked(DdlStep step)
    {
        if (!step.IsExecutable)
        {
            return step;
        }

        var why = ViewText.HasOddLineEnd(step.Sql) ? CompareText.OddLineEnd
            : SqlScript.DdlRejection(step.Sql) is { } refused ? TextFormat.Format(CompareText.StatementRefused, refused)
            : ViewText.HasSlashLine(step.Sql) ? CompareText.ViewSlashLine
            : null;
        return why is null ? step : step with { Risk = DdlRisk.NotExecutable, Warning = Join([why, .. Lines(step.Warning)]) };
    }

    /// <summary>An object that differs without a step of its own.</summary>
    public void NotAligned(string name) => Hint(name, TextFormat.Format(CompareText.ObjectNotAligned, Qualified(name)), CompareText.NoProposal);

    /// <summary>A chosen object of which something is unknown on one of the two sides.</summary>
    public void NotCompared(string name) => Hint(name, TextFormat.Format(CompareText.ObjectNotCompared, Qualified(name)), CompareText.NotCompared);

    public void Object(CompareRow row)
    {
        var referenceCell = row.Cells[referenceSide];
        var targetCell = row.Cells[targetSide];
        var reference = Present(referenceCell) ? referenceCell.Object : null;
        var target = Present(targetCell) ? targetCell.Object : null;
        if (reference is null && target is null)
        {
            return;
        }

        if (target is null)
        {
            CreateObject(reference!);
        }
        else if (reference is null)
        {
            Hint(target.Name, DropObject(target.Kind, Target(target.Name)), target.Kind switch
            {
                TableKind.View => CompareText.DropView,
                TableKind.MaterializedView => CompareText.DropMaterializedView,
                _ => CompareText.DropTable,
            });
        }
        else if (reference.Kind != target.Kind)
        {
            Hint(target.Name, TextFormat.Format(CompareText.KindDiffersHint, Qualified(target.Name), ObjectWord(reference.Kind), ObjectWord(target.Kind)),
                CompareText.KindDiffersWarning);
        }
        else
        {
            AlignObject(row, reference, target);
        }
    }

    private void CreateObject(ObjectSnapshot table)
    {
        if (table.Kind != TableKind.Table)
        {
            CreateView(table);
            return;
        }

        if (table.External)
        {
            _creates[table.Name] = _steps.Count;
            Hint(table.Name, TextFormat.Format(CompareText.ObjectNotAligned, Qualified(table.Name)), CompareText.ExternalTable);
            return;
        }

        if (table.Columns.FirstOrDefault(c => c.IsVirtual && CompareDefinitions.IsUnknown(c)) is { } unread)
        {
            _creates[table.Name] = _steps.Count;
            Hint(table.Name, TextFormat.Format(CompareText.ObjectNotAligned, Qualified(table.Name)), TextFormat.Format(CompareText.ExpressionNotRead, unread.Name));
            return;
        }

        var warnings = new List<string>();
        var entries = table.Columns.Select(c => ColumnDefinition(Local(CompareDefinitions.IsUnknown(c) ? c with { Default = null, DefaultOnNull = false } : c))).ToList();
        foreach (var column in table.Columns)
        {
            warnings.AddRange(CompareDefinitions.IsUnknown(column) ? [TextFormat.Format(CompareText.DefaultNotRead, column.Name)] : ColumnWarnings(column));
        }

        // An index-organized table needs its primary key in the CREATE TABLE itself.
        var primaryKey = table.Constraints.FirstOrDefault(c => c.Type == ConstraintType.PrimaryKey);
        if (table.IsIndexOrganized && primaryKey is not null)
        {
            entries.Add(ConstraintClause(primaryKey, MapTable));
        }

        if (table.Temporary)
        {
            warnings.Add(CompareText.TemporaryTableOnCommit);
        }

        if (table.Partitioned)
        {
            warnings.Add(CompareText.PartitioningNotCopied);
        }

        _creates[table.Name] = _steps.Count;
        Together(new StepGroup(table.Name, wanted: table.IsIndexOrganized ? primaryKey : null),
            () => Add(table.Name, DdlStepKind.CreateTable, CreateTable(Target(table.Name), entries, table.Temporary, table.IsIndexOrganized), Join(warnings)));

        if (table.Comment is not null)
        {
            Alone(table.Name, DdlStepKind.Comment, CommentOnTable(Target(table.Name), table.Comment));
        }

        foreach (var column in table.Columns.Where(c => c.Comment is not null))
        {
            Alone(table.Name, DdlStepKind.Comment, CommentOnColumn(Target(table.Name), column.Name, column.Comment));
        }

        var indexes = new IndexesOf([]);
        foreach (var constraint in table.Constraints.Where(c => IsWritable(table, c)))
        {
            if (!(table.IsIndexOrganized && constraint == primaryKey))
            {
                AddConstraint(table, table.Name, constraint, existingTable: false, indexes);
            }
        }

        foreach (var index in table.Indexes)
        {
            AddIndex(table, table.Name, index, indexes);
        }
    }

    private void AlignObject(CompareRow row, ObjectSnapshot reference, ObjectSnapshot target)
    {
        var name = target.Name;
        if (!string.Equals(reference.Name, target.Name, StringComparison.Ordinal))
        {
            Hint(name, RenameObject(target.Kind, Target(target.Name), reference.Name), RenameWarning(RenameSubject(target.Kind), target.Name, reference.Name));
        }

        var children = row.Children.Select(c => (Row: c, Reference: c.Cells[referenceSide], Target: c.Cells[targetSide])).ToList();
        var differing = children.Where(c => Differs(c.Row, c.Reference, c.Target)).ToList();

        if (reference.Kind == TableKind.View)
        {
            AlignView(reference, target, differing);
            return;
        }

        if (reference.IsIndexOrganized != target.IsIndexOrganized || reference.Temporary != target.Temporary || reference.Partitioned != target.Partitioned
            || reference.External != target.External)
        {
            Hint(name, TextFormat.Format(CompareText.OrganizationDiffersHint, Qualified(name), Organization(reference), Organization(target)),
                CompareText.OrganizationWarning);
        }

        var columns = differing.Where(c => c.Row.Kind == CompareKind.Column).ToList();
        if (reference.Kind == TableKind.MaterializedView)
        {
            AlignView(reference, target, differing);
        }
        else
        {
            foreach (var (_, referenceColumn, targetColumn) in ColumnChange.InAddOrder(columns, c => Present(c.Target) ? null : c.Reference.Column))
            {
                AlignColumn(reference, target, referenceColumn, targetColumn);
            }

            ColumnOrderHint(reference, target);
        }

        // Constraints first: a key takes, makes or drops the index that enforces it, and the indexes are written with that in mind.
        var indexes = new IndexesOf(target.Indexes);
        foreach (var (_, referenceConstraint, targetConstraint) in differing.Where(c => c.Row.Kind is CompareKind.PrimaryKey or CompareKind.Unique or CompareKind.ForeignKey or CompareKind.Check))
        {
            AlignConstraint(reference, target, children, referenceConstraint, targetConstraint, indexes);
        }

        // Those on both sides first: one rebuilt on other columns makes room for an index the target lacks.
        foreach (var (_, referenceIndex, targetIndex) in differing.Where(c => c.Row.Kind == CompareKind.Index).OrderBy(c => Present(c.Reference) && Present(c.Target) ? 0 : 1))
        {
            AlignIndex(reference, target, referenceIndex, targetIndex, indexes);
        }
    }

    /// <summary>The indexes of a table while its constraints are written.</summary>
    private sealed class IndexesOf(IEnumerable<IndexInfo> there)
    {
        /// <summary>The target's indexes that are there when a key is added.</summary>
        public List<IndexInfo> There { get; } = there.ToList();

        /// <summary>The target's indexes that go with their key, with the steps of the key.</summary>
        public Dictionary<string, StepGroup> Gone { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The target's indexes the proposal drops, with the steps that do: an index on the same columns runs only with them –
        /// alone, Oracle refuses it (ORA-01408).
        /// </summary>
        public List<(IndexInfo Index, StepGroup Steps)> Dropped { get; } = [];

        /// <summary>The reference's indexes that come with a key added in this proposal.</summary>
        public HashSet<string> WithKey { get; } = new(StringComparer.Ordinal);

        /// <summary>The target's indexes a key added in this proposal takes, with its name.</summary>
        public Dictionary<string, string> Taken { get; } = new(StringComparer.Ordinal);

        /// <summary>The target's keys dropped in this proposal.</summary>
        public HashSet<string> DroppedKeys { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The column steps without knowing the intent: a missing column is added, an extra one, another name or a change
    /// <c>MODIFY</c> cannot make is a hint. The comparison adds what only it knows: identity options, schema names in
    /// expressions.
    /// </summary>
    private void AlignColumn(ObjectSnapshot referenceTable, ObjectSnapshot targetTable, CompareCell referenceCell, CompareCell targetCell)
    {
        var table = targetTable.Name;
        var reference = Present(referenceCell) ? referenceCell.Column : null;
        var target = Present(targetCell) ? targetCell.Column : null;
        if (reference is null && target is null)
        {
            return;
        }

        if (CompareDefinitions.IsUnknown(reference) || CompareDefinitions.IsUnknown(target))
        {
            Hint(table, TextFormat.Format(CompareText.ColumnDiffersHint, $"{Qualified(table)}.{Q((target ?? reference)!.Name)}", referenceCell.Definition, targetCell.Definition),
                CompareText.NotCompared);
            return;
        }

        var after = reference is null ? null : Local(reference);
        if (after is not null && target is not null
            && CompareDefinitions.Default(after.Default, targetOwner) == CompareDefinitions.Default(target.Default, targetOwner))
        {
            after = after with { Default = target.Default }; // the same to the comparison: no statement for spaces and case
        }

        var inKey = target is not null && targetTable.Constraints.Any(c => c.Type == ConstraintType.PrimaryKey && c.Columns.Contains(target.Name, StringComparer.Ordinal));
        var steps = ColumnChange.Steps(Target(table), target, after, ChangeIntent.Unknown);
        var from = _steps.Count;
        foreach (var step in steps)
        {
            if (step.Kind == DdlStepKind.AddColumn)
            {
                _columns[(table, after!.Name)] = _steps.Count;
            }

            _steps.Add(step.Kind switch
            {
                DdlStepKind.AddColumn => step with { Warning = Join([.. Lines(step.Warning), .. ColumnWarnings(reference!)]) },
                DdlStepKind.ModifyDefault => step with { Warning = Join([.. Lines(step.Warning), .. ExpressionWarnings(reference!.Default)]) },
                // NOT NULL may come from the key alone (ORA-01451, measured; review 3.83.0 schema-compare-audit, A8).
                DdlStepKind.ModifyNull when inKey && after!.Nullable => step with { Risk = DdlRisk.NotExecutable, Warning = CompareText.NullOnPrimaryKey },
                _ => step,
            });
        }

        if (target is null)
        {
            var needs = after is { IsVirtual: true } ? NamesIn(after.Default, referenceTable) : [];
            Together(new StepGroup(table) { Columns = needs }, static () => { }, from); // the comment of a new column needs the column
        }

        // The comparison saw a difference this writer has no statement for; the order of columns has its own hint.
        if (steps.Count == 0 && reference is not null && target is not null && !(options.ColumnOrder && reference.Position != target.Position))
        {
            Hint(table, TextFormat.Format(CompareText.ColumnDiffersHint, $"{Qualified(table)}.{Q(target.Name)}", referenceCell.Definition, targetCell.Definition),
                CompareText.NoProposal);
        }
    }

    private void ColumnOrderHint(ObjectSnapshot reference, ObjectSnapshot target)
    {
        if (!options.ColumnOrder)
        {
            return;
        }

        // Only visible columns have a place in the order (WP-119); what this proposal adds goes to the end (review 3.83.0
        // schema-compare-audit, A41: the order differed afterwards and nothing said so).
        var wanted = reference.Columns.Where(c => !c.IsInvisible).Select(c => c.Name).ToList();
        var has = target.Columns.Where(c => !c.IsInvisible).Select(c => c.Name).ToList();
        var hidden = target.Columns.Where(c => c.IsInvisible).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        wanted.RemoveAll(hidden.Contains);
        var after = has.Where(wanted.Contains).Concat(wanted.Where(n => !has.Contains(n))).ToList();
        if (!wanted.SequenceEqual(after, StringComparer.Ordinal))
        {
            Hint(target.Name, TextFormat.Format(CompareText.ColumnOrderHint, Qualified(target.Name), string.Join(", ", wanted)),
                CompareText.ColumnOrderWarning);
        }
    }

    private void AlignConstraint(ObjectSnapshot referenceTable, ObjectSnapshot targetTable, IReadOnlyList<(CompareRow Row, CompareCell Reference, CompareCell Target)> children,
        CompareCell referenceCell, CompareCell targetCell, IndexesOf indexes)
    {
        var table = targetTable.Name;
        var reference = Present(referenceCell) ? referenceCell.Constraint : null;
        var target = Present(targetCell) ? targetCell.Constraint : null;
        if (reference is not null && !IsWritable(referenceTable, reference) || target is not null && !IsWritable(targetTable, target))
        {
            return;
        }

        if (target is null)
        {
            if (reference is not null && !UnderOtherName(table, children, reference, null))
            {
                AddConstraint(referenceTable, table, reference, existingTable: true, indexes);
            }

            return;
        }

        if (reference is null)
        {
            if (children.Any(c => Present(c.Reference) && c.Reference.Constraint is { } r && !(Present(c.Target) && c.Reference.Definition == c.Target.Definition) && SameContent(r, target)))
            {
                return; // its row says what to do with the two
            }

            Hint(table, DropConstraint(Target(table), target.Name), DropConstraintWarning(target));
            return;
        }

        if (string.Equals(referenceCell.Definition, targetCell.Definition, StringComparison.Ordinal))
        {
            if (!reference.GeneratedName && !target.GeneratedName && !string.Equals(reference.Name, target.Name, StringComparison.Ordinal))
            {
                Hint(table, RenameConstraint(Target(table), target.Name, reference.Name), RenameWarning(CompareText.RenameSubjectConstraint, target.Name, reference.Name));
            }

            return;
        }

        if (CompareDefinitions.IsUnknown(reference) || CompareDefinitions.IsUnknown(target))
        {
            Unreadable(table, CompareDefinitions.IsUnknown(reference) ? reference : target);
            return;
        }

        if (UnderOtherName(table, children, reference, target))
        {
            return;
        }

        switch (reference.Type)
        {
            case ConstraintType.Check:
                var check = new StepGroup(table, target, reference) { Columns = ColumnsOf(reference, referenceTable) };
                Together(check, () => ReplaceCheck(referenceTable, table, reference, target, indexes, check));
                break;
            case ConstraintType.ForeignKey:
                var foreignKey = new StepGroup(table, target, reference) { Columns = ColumnsOf(reference, referenceTable) };
                Together(foreignKey, () =>
                {
                    Add(table, DdlStepKind.DropForeignKey, DropConstraint(Target(table), target.Name), CompareText.RecreateConstraint);
                    AddConstraint(referenceTable, table, reference, existingTable: true, indexes, foreignKey);
                });
                break;
            case ConstraintType.PrimaryKey when targetTable.IsIndexOrganized:
                Hint(table, DropConstraint(Target(table), target.Name), CompareText.KeyOfIndexTable); // ORA-25188
                break;
            default:
                var group = new StepGroup(table, target, reference) { Columns = ColumnsOf(reference, referenceTable) };
                Together(group, () =>
                {
                    DropKey(targetTable, children, target, indexes, group);
                    AddConstraint(referenceTable, table, reference, existingTable: true, indexes, group);
                });
                break;
        }
    }

    /// <summary>
    /// The target holds what <paramref name="reference"/> says already, under a name only it has: a second one is refused
    /// (ORA-02275, ORA-02261; a check goes in twice without a word) – after <paramref name="target"/>, the other one of the
    /// reference's name, was dropped (code review of R19, 9). Which one to keep is the user's choice: hints.
    /// </summary>
    private bool UnderOtherName(string table, IReadOnlyList<(CompareRow Row, CompareCell Reference, CompareCell Target)> children, ConstraintInfo reference, ConstraintInfo? target)
    {
        var twin = children.Where(c => !Present(c.Reference) && Present(c.Target)).Select(c => c.Target.Constraint)
            .FirstOrDefault(c => c is not null && c != target && SameContent(reference, c));
        if (twin is null)
        {
            return false;
        }

        if (target is not null)
        {
            Hint(table, DropConstraint(Target(table), target.Name), TextFormat.Format(CompareText.ContentUnderOtherName, twin.Name));
        }

        var (its, wanted) = (CompareDefinitions.Constraint(twin, targetOwner), CompareDefinitions.Constraint(reference, referenceOwner));
        if (its != wanted)
        {
            // A UNIQUE renamed is no primary key (second code review of R19, 5).
            Hint(table, DropConstraint(Target(table), twin.Name), TextFormat.Format(CompareText.PlaceTaken, twin.Name, its, wanted));
            Hint(table, OracleDdl.AddConstraint(Target(table), ConstraintClause(Local(reference), MapTable, null)), null);
            return true;
        }

        Hint(table, reference.GeneratedName ? $"{Qualified(table)}: {twin.Name}" : RenameConstraint(Target(table), twin.Name, reference.Name),
            TextFormat.Format(CompareText.ContentUnderOtherName, twin.Name));
        return true;
    }

    /// <summary>Oracle takes only one of the two on a table (a key: primary or unique on the same columns).</summary>
    private bool SameContent(ConstraintInfo reference, ConstraintInfo target) =>
        reference.Type is ConstraintType.PrimaryKey or ConstraintType.Unique && target.Type is ConstraintType.PrimaryKey or ConstraintType.Unique
            ? reference.Columns.SequenceEqual(target.Columns, StringComparer.Ordinal)
            : reference.Type == target.Type && !CompareDefinitions.IsUnknown(reference) && !CompareDefinitions.IsUnknown(target)
                && CompareDefinitions.ConstraintSignature(reference, referenceOwner) == CompareDefinitions.ConstraintSignature(target, targetOwner);

    /// <summary>
    /// Drops a key to create it again, and says what becomes of its index: one the reference has too stays, the key's own goes
    /// with it. Left to Oracle, an index created before the key stayed, and the new key failed on its name (ORA-00955) – with
    /// the old one gone (review 3.83.0 schema-compare-audit, A4, A5).
    /// </summary>
    private void DropKey(ObjectSnapshot targetTable, IReadOnlyList<(CompareRow Row, CompareCell Reference, CompareCell Target)> children, ConstraintInfo key, IndexesOf indexes, StepGroup group)
    {
        bool? keep = null;
        if (BackingIndex(targetTable, key) is { } index)
        {
            var row = children.FirstOrDefault(c => c.Row.Kind == CompareKind.Index && Present(c.Target) && c.Target.Index?.Name == index.Name);
            keep = row.Row is not null && Present(row.Reference)
                ? string.Equals(row.Reference.Definition, row.Target.Definition, StringComparison.Ordinal)
                : index.Name != key.Name && !IsGeneratedName(index.Name);
            if (keep == false)
            {
                indexes.There.RemoveAll(i => i.Name == index.Name);
                indexes.Gone[index.Name] = group;
                indexes.Dropped.Add((index, group));
                group.OldIndexes.Add(index.Name);
            }
        }

        indexes.DroppedKeys.Add(key.Name);
        Add(targetTable.Name, DdlStepKind.DropConstraint, DropConstraint(Target(targetTable.Name), key.Name, keep), CompareText.RecreateKey);
    }

    /// <summary>
    /// The new check first, then the old one goes, as in the designer: dropped first, the table had no check at all once a row
    /// violated the new one (review 3.83.0 schema-compare-audit, A9). Of the same name, it is added under a free one.
    /// </summary>
    private void ReplaceCheck(ObjectSnapshot referenceTable, string table, ConstraintInfo reference, ConstraintInfo target, IndexesOf indexes, StepGroup group)
    {
        var taken = _takenConstraints ??= targetObjects.SelectMany(o => o.Constraints).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var keepsName = !reference.GeneratedName && taken.Contains(reference.Name);
        var added = keepsName
            ? reference with { Name = Enumerable.Range(1, int.MaxValue).Select(n => $"{TableDesign.ReplacementPrefix}{n}").First(taken.Add) }
            : reference;
        AddConstraint(referenceTable, table, added, existingTable: true, indexes, group);
        Add(table, DdlStepKind.ReplaceConstraint, DropConstraint(Target(table), target.Name), CompareText.ReplaceCheck);
        if (keepsName)
        {
            Add(table, DdlStepKind.ReplaceConstraint, RenameConstraint(Target(table), added.Name, reference.Name));
        }
    }

    /// <param name="group">What the constraint replaces something with; null for one the target lacks.</param>
    private void AddConstraint(ObjectSnapshot referenceTable, string table, ConstraintInfo constraint, bool existingTable, IndexesOf indexes, StepGroup? group = null)
    {
        if (group is null)
        {
            var own = new StepGroup(table, wanted: constraint) { Columns = ColumnsOf(constraint, referenceTable) };
            Together(own, () => AddConstraint(referenceTable, table, constraint, existingTable, indexes, own));
            return;
        }

        if (CompareDefinitions.IsUnknown(constraint))
        {
            Unreadable(table, constraint);
            return;
        }

        var warnings = new List<string>();
        if (existingTable && constraint.Enabled && constraint.Validated)
        {
            warnings.Add(CompareText.ChecksExistingRows);
        }

        warnings.AddRange(ExpressionWarnings(constraint.Condition));
        if (constraint.References is { } parent && string.Equals(parent.Owner, referenceOwner, StringComparison.Ordinal) && notCreated.Contains(parent.Name))
        {
            warnings.Add(TextFormat.Format(CompareText.ReferencedTableNotChosen, parent.Name));
        }

        var index = IndexFor(referenceTable, table, constraint, indexes, out var nameTaken, out var newIndex);
        group.NewIndex = newIndex;
        var sql = OracleDdl.AddConstraint(Target(table), ConstraintClause(Local(constraint), MapTable, index));
        if (nameTaken is not null)
        {
            Add(table, AddKind(constraint.Type), sql, TextFormat.Format(CompareText.KeyIndexNameTaken, nameTaken), DdlRisk.NotExecutable);
            return;
        }

        Add(table, AddKind(constraint.Type), sql, Join(warnings), existingTable && constraint.Enabled && constraint.Validated ? DdlRisk.MayFailOnValues : DdlRisk.Safe);
    }

    /// <summary>
    /// The <c>CREATE INDEX</c> a new key brings along; null if the target has an index the key takes, or Oracle makes the
    /// reference's by itself (unique, plain, called like the key).
    /// </summary>
    /// <param name="nameTaken">
    /// The index's name if the target has another index of that name. The key waits for it to be replaced: added before, with an
    /// index of its own, it made Oracle refuse the reference's (ORA-01408, measured) – with the old one gone (code review of R19, 7).
    /// </param>
    private string? IndexFor(ObjectSnapshot referenceTable, string table, ConstraintInfo key, IndexesOf indexes, out string? nameTaken, out string? newIndex)
    {
        (nameTaken, newIndex) = (null, null);
        if (key.Enabled && key.Type is ConstraintType.PrimaryKey or ConstraintType.Unique && indexes.There.FirstOrDefault(i => Enforces(i, key)) is { } there)
        {
            indexes.Taken[there.Name] = key.Name;
            return null;
        }

        newIndex = key.Type is ConstraintType.PrimaryKey or ConstraintType.Unique && key.Enabled && !key.GeneratedName ? key.Name : null; // Oracle's own has the key's name
        if (BackingIndex(referenceTable, key) is not { } index)
        {
            return null;
        }

        var byItself = (index.Name == key.Name || IsGeneratedName(index.Name)) && index.Unique != key.Deferrable && index.Visible
            && index.IndexType == "NORMAL" && index.Columns.Select(c => c.Name).SequenceEqual(key.Columns, StringComparer.Ordinal);
        var name = IndexName(referenceTable, index);
        if (!byItself && indexes.There.Any(i => i.Name == name) || byItself && !key.GeneratedName && indexes.There.Any(i => i.Name == key.Name))
        {
            nameTaken = byItself ? key.Name : name;
            return null;
        }

        newIndex = byItself ? newIndex : name;
        indexes.WithKey.Add(index.Name);
        return byItself ? null : CreateIndex(Local(index), name, targetOwner, table);
    }

    private void AlignIndex(ObjectSnapshot referenceTable, ObjectSnapshot targetTable, CompareCell referenceCell, CompareCell targetCell, IndexesOf indexes)
    {
        var table = targetTable.Name;
        var reference = Present(referenceCell) ? referenceCell.Index : null;
        var gone = indexes.Gone.GetValueOrDefault(targetCell.Index?.Name ?? "");
        var target = Present(targetCell) && gone is null ? targetCell.Index : null;
        if (target is null)
        {
            if (reference is not null && gone is not null)
            {
                Together(gone, () => AddIndex(referenceTable, table, reference, indexes, gone)); // its name is free only once the key is dropped
            }
            else if (reference is not null)
            {
                AddIndex(referenceTable, table, reference, indexes);
            }

            return;
        }

        var drop = DropIndex(target.Owner, target.Name);
        if (reference is null || indexes.WithKey.Contains(reference.Name))
        {
            Hint(table, drop, CompareText.DropIndex);
            return;
        }

        if (string.Equals(referenceCell.Definition, targetCell.Definition, StringComparison.Ordinal))
        {
            if (!IsGeneratedName(reference.Name) && !IsGeneratedName(target.Name) && !string.Equals(reference.Name, target.Name, StringComparison.Ordinal))
            {
                Hint(table, RenameIndex(target.Owner, target.Name, reference.Name), RenameWarning(CompareText.RenameSubjectIndex, target.Name, reference.Name));
            }

            return;
        }

        if (CompareDefinitions.IndexDescription(reference, referenceOwner) == CompareDefinitions.IndexDescription(target, targetOwner))
        {
            Add(table, DdlStepKind.CreateIndex, IndexVisibility(target.Owner, target.Name, reference.Visible));
            return;
        }

        if (CreateIndex(Local(reference), IndexName(referenceTable, reference), targetOwner, table) is not { } create)
        {
            Hint(table, TextFormat.Format(CompareText.IndexTypeHint, Qualified(table), Q(reference.Name), reference.IndexType), CompareText.IndexTypeNotCreated);
            return;
        }

        var key = indexes.Taken.GetValueOrDefault(target.Name)
            ?? targetTable.Constraints.FirstOrDefault(c => !indexes.DroppedKeys.Contains(c.Name) && BackingIndex(targetTable, c)?.Name == target.Name)?.Name;
        if (key is not null)
        {
            Hint(table, drop, TextFormat.Format(CompareText.KeyIndexStays, key));
            Hint(table, create, null);
            return;
        }

        var local = Local(reference);
        if (indexes.There.FirstOrDefault(i => i.Name != target.Name && SameColumns(i, local)) is { } twin)
        {
            Hint(table, drop, TextFormat.Format(CompareText.ColumnsAlreadyIndexed, twin.Name)); // the new one is refused, with this one gone
            Hint(table, create, null);
            return;
        }

        var fails = reference.Unique && !target.Unique;
        var rebuilt = new StepGroup(table) { Columns = ColumnsOf(reference, referenceTable), NewIndex = IndexName(referenceTable, reference) };
        rebuilt.OldIndexes.Add(target.Name);
        AfterDrop(indexes, local, () => Together(rebuilt, () =>
        {
            Add(table, DdlStepKind.DropIndex, drop, CompareText.RebuildIndex);
            Add(table, DdlStepKind.CreateIndex, create, Join([.. IndexWarnings(reference), .. fails ? [CompareText.UniqueIndexFails] : Array.Empty<string>()]),
                fails ? DdlRisk.MayFailOnValues : DdlRisk.Safe);
        }));
        indexes.There[indexes.There.FindIndex(i => i.Name == target.Name)] = local with { Owner = target.Owner, Name = IndexName(referenceTable, reference) };
        indexes.Dropped.Add((target, rebuilt));
    }

    /// <summary>What <paramref name="write"/> adds for an index belongs to the steps that drop the one on its columns, if any do.</summary>
    private void AfterDrop(IndexesOf indexes, IndexInfo index, Action write)
    {
        if (indexes.Dropped.FirstOrDefault(d => SameColumns(d.Index, index)).Steps is { } before)
        {
            Together(before, write);
        }
        else
        {
            write();
        }
    }

    private void AddIndex(ObjectSnapshot referenceTable, string table, IndexInfo index, IndexesOf indexes, StepGroup? after = null)
    {
        // The primary key of an index-organized table, or an index a key added in this proposal brings along.
        if (index.IndexType == "IOT - TOP" || indexes.WithKey.Contains(index.Name))
        {
            return;
        }

        var local = Local(index);
        if (indexes.There.FirstOrDefault(e => SameColumns(e, local)) is { } twin)
        {
            var (its, wanted) = (CompareDefinitions.Index(twin, targetOwner), CompareDefinitions.Index(index, referenceOwner));
            Hint(table, RenameIndex(twin.Owner, twin.Name, index.Name), its == wanted
                ? TextFormat.Format(CompareText.ColumnsAlreadyIndexed, twin.Name)
                : TextFormat.Format(CompareText.IndexTwinDiffers, twin.Name, its, wanted));
            return;
        }

        if (CreateIndex(local, IndexName(referenceTable, index), targetOwner, table) is not { } create)
        {
            Hint(table, TextFormat.Format(CompareText.IndexTypeHint, Qualified(table), Q(index.Name), index.IndexType), CompareText.IndexTypeNotCreated);
            return;
        }

        var made = new StepGroup(table) { Columns = ColumnsOf(index, referenceTable), NewIndex = IndexName(referenceTable, index) };
        made.OldIndexes.UnionWith(after?.OldIndexes ?? []); // went with the key
        AfterDrop(indexes, local, () => Together(made, () => Add(table, DdlStepKind.CreateIndex, create, Join(IndexWarnings(index)))));
    }

    /// <summary>The columns of the reference's table an index, a constraint or an expression names.</summary>
    private static List<string> ColumnsOf(IndexInfo index, ObjectSnapshot table) =>
        index.Columns.SelectMany(c => c.IsExpression ? NamesIn(c.Name, table) : [c.Name]).ToList();

    private static IReadOnlyList<string> ColumnsOf(ConstraintInfo constraint, ObjectSnapshot table) =>
        constraint.Type == ConstraintType.Check ? NamesIn(constraint.Condition, table) : constraint.Columns;

    private static IReadOnlyList<string> NamesIn(string? expression, ObjectSnapshot table) => ViewText.NamesIn(expression, table.Columns.Select(c => c.Name));

    /// <summary>A foreign key whose table or columns the reader may not see, or a check cut off where a LONG ends (review 3.83.0 schema-compare-audit, A12, A43).</summary>
    private void Unreadable(string table, ConstraintInfo constraint)
    {
        if (constraint.Type == ConstraintType.ForeignKey)
        {
            Hint(table, $"{Qualified(table)}: FOREIGN KEY ({Columns(constraint.Columns)})", TextFormat.Format(CompareText.AddColumnsForeignKeyUnreadable, constraint.Name));
        }
        else
        {
            Hint(table, $"{Qualified(table)}: CHECK {constraint.Name}", CompareText.NotCompared);
        }
    }

    /// <summary>
    /// Indexes need a name. An index whose name Oracle generated in the reference (<c>SYS_…</c>, e.g. left behind by a
    /// dropped key) gets a readable one instead of copying the generated name, which could clash with a later one – the
    /// designer's rule (<see cref="IndexDesign.SuggestName"/>): plain, within 128 bytes (R5b: cut at 128 characters before,
    /// ORA-00972 with umlauts), <c>_2</c> if the table has an index of that name.
    /// </summary>
    private static string IndexName(ObjectSnapshot table, IndexInfo index) =>
        IsGeneratedName(index.Name)
            ? IndexDesign.SuggestName(table.Name, index.Columns.Select(c => c.IsExpression ? "EXPR" : c.Name).ToList(), table.Indexes.Select(i => i.Name))
            : index.Name;

    private IEnumerable<string> IndexWarnings(IndexInfo index)
    {
        foreach (var warning in index.Columns.Where(c => c.IsExpression).SelectMany(c => ExpressionWarnings(c.Name)).Distinct())
        {
            yield return warning;
        }

        if (IsGeneratedName(index.Name))
        {
            yield return TextFormat.Format(CompareText.IndexNameChosen, index.Name);
        }

        if (index.Partitioned)
        {
            yield return CompareText.IndexPartitioningNotCopied;
        }
    }

    // ---- views and materialized views (WP-82) ----

    /// <summary>
    /// A view or materialized view the target lacks, from the reference's query: with the reference's column names (a
    /// <c>CREATE VIEW v (a, b)</c> gave them, the query does not have them) and its comments after it.
    /// </summary>
    private void CreateView(ObjectSnapshot view)
    {
        if (NotWritable(view) is { } reason)
        {
            _creates[view.Name] = _steps.Count;
            Hint(view.Name, ViewPlaceholder(view.Kind, Target(view.Name), orReplace: false), reason);
            return;
        }

        if (view.Kind == TableKind.MaterializedView)
        {
            var options = MViewOf(view);
            var create = CreateMaterializedView(Target(view.Name), Names(view), view.Definition!, options);
            if (options.Prebuilt)
            {
                _creates[view.Name] = _steps.Count;
                Hint(view.Name, create, CompareText.MaterializedViewPrebuilt);
                return;
            }

            Create(create, Join([CompareText.MaterializedViewBuildImmediate, .. MViewWarnings(view)]));
        }
        else
        {
            Create(OracleDdl.CreateView(Target(view.Name), view.Columns, view.Definition!, orReplace: false, view.ViewOption), Join(ViewWarnings(view)));
        }

        if (view.Comment is not null)
        {
            Alone(view.Name, DdlStepKind.ViewComment, CommentOn(view.Kind, Target(view.Name), view.Comment));
        }

        foreach (var column in view.Columns.Where(c => c.Comment is not null))
        {
            Alone(view.Name, DdlStepKind.ViewComment, CommentOnColumn(Target(view.Name), column.Name, column.Comment));
        }

        void Create(string sql, string? warning)
        {
            _creates[view.Name] = _steps.Count;
            Together(new StepGroup(view.Name) { Reads = view.DependsOn ?? [] }, () => Add(view.Name, DdlStepKind.CreateView, sql, warning));
        }
    }

    /// <summary>
    /// A view or materialized view on both sides. Another query or other column names → the reference's definition (a
    /// view replaced, a materialized view only as a commented DROP + CREATE: its rows would go, decision of the user,
    /// 2026-11-10); a materialized view with the same query and other options → ALTER, without losing rows (review
    /// WP-82). Otherwise an invalid one compiled again. Column types alone follow the tables and need no step.
    /// </summary>
    private void AlignView(ObjectSnapshot reference, ObjectSnapshot target, IReadOnlyList<(CompareRow Row, CompareCell Reference, CompareCell Target)> differing)
    {
        var definition = differing.Any(c => c.Row.Kind == CompareKind.Definition);
        var names = differing
            .Where(c => c.Row.Kind == CompareKind.Column && (Present(c.Reference) != Present(c.Target)
                || !string.Equals(c.Reference.Column?.Name, c.Target.Column?.Name, StringComparison.Ordinal) // whichever side names the row (A41)
                || c.Reference.Column?.IsInvisible != c.Target.Column?.IsInvisible))
            .Select(c => c.Row.Name)
            .ToList();
        if (!definition && names.Count == 0)
        {
            // Nothing to replace – but say why where the matrix shows a difference: the dialog called such a view alike (review
            // 3.83.0 schema-compare-audit, A15).
            if (differing.Any(c => c.Row.Kind == CompareKind.Column))
            {
                Hint(target.Name, Qualified(target.Name) + ": " + TextFormat.Format(CompareText.ViewDiffers, string.Join(", ", differing.Where(c => c.Row.Kind == CompareKind.Column).Select(c => c.Row.Name))),
                    target.Kind == TableKind.MaterializedView ? CompareText.MaterializedViewColumnTypes : CompareText.ViewFollowsTables);
            }

            if (reference.Invalid && !target.Invalid)
            {
                Hint(target.Name, TextFormat.Format(CompareText.ObjectNotAligned, Qualified(target.Name)), CompareText.InvalidInReferenceOnly);
            }

            CompileIfInvalid(reference, target);
            return;
        }

        if (NotWritable(reference) is { } reason)
        {
            IReadOnlyList<string> what = names.Count > 0 ? names : [CompareText.RowDefinition];
            Hint(target.Name, $"{ViewPlaceholder(target.Kind, Target(target.Name), orReplace: true)}  {TextFormat.Format(CompareText.ViewDiffers, string.Join(", ", what))}",
                reason);
        }
        else if (reference.Kind == TableKind.MaterializedView && names.Count == 0 && SameQuery(reference, target))
        {
            AlterMView(target.Name, MViewOf(reference), MViewOf(target));
            CompileIfInvalid(reference, target);
        }
        else if (reference.Kind == TableKind.MaterializedView)
        {
            Hint(target.Name, DropObject(target.Kind, Target(target.Name)), CompareText.MaterializedViewRecreate);
            Hint(target.Name, CreateMaterializedView(Target(target.Name), Names(reference), reference.Definition!, MViewOf(reference)), Join(MViewWarnings(reference)));
        }
        else
        {
            // CREATE OR REPLACE keeps the grants but drops the view's INSTEAD OF triggers (Oracle 23, review WP-82).
            Together(new StepGroup(target.Name) { Reads = reference.DependsOn ?? [] }, () => Add(target.Name, DdlStepKind.CreateView,
                OracleDdl.CreateView(Target(target.Name), reference.Columns, reference.Definition!, orReplace: true, reference.ViewOption),
                Join([CompareText.ViewReplaceDropsTriggers, .. ViewWarnings(reference)])));
        }
    }

    private static List<string> Names(ObjectSnapshot view) => [.. view.Columns.Select(c => c.Name)];

    private void CompileIfInvalid(ObjectSnapshot reference, ObjectSnapshot target)
    {
        if (target.Invalid && !reference.Invalid)
        {
            Add(target.Name, DdlStepKind.CreateView, Compile(target.Kind, Target(target.Name)));
        }
    }

    /// <summary>Refresh and query rewrite of a materialized view changed in place.</summary>
    private void AlterMView(string name, MViewOptions reference, MViewOptions target)
    {
        if (reference.RefreshClause != target.RefreshClause)
        {
            Add(name, DdlStepKind.CreateView, AlterMaterializedView(Target(name), reference.RefreshClause),
                reference.RefreshMethod == "FAST" ? CompareText.MaterializedViewFastRefresh : null);
        }

        if (reference.QueryRewrite != target.QueryRewrite)
        {
            Add(name, DdlStepKind.CreateView, AlterMaterializedView(Target(name), reference.QueryRewrite ? "ENABLE QUERY REWRITE" : "DISABLE QUERY REWRITE"));
        }
    }

    /// <summary>Both queries are known in full and the same as the comparison sees them.</summary>
    private bool SameQuery(ObjectSnapshot reference, ObjectSnapshot target) =>
        target.Definition is { } targetText && !target.DefinitionTruncated
        && ViewText.Normalize(reference.Definition!, referenceOwner) == ViewText.Normalize(targetText, targetOwner);

    /// <summary>
    /// Why the reference's query cannot be written as a statement: not shown by the dictionary, cut at the LONG fetch
    /// limit, or holding a line with only <c>/</c>, where the SQL editor would end the statement (review WP-82); null if it can.
    /// </summary>
    private static string? NotWritable(ObjectSnapshot view) =>
        view.Definition is not { } text || view.DefinitionTruncated
            ? (view.Kind == TableKind.MaterializedView ? CompareText.MaterializedViewDefinitionUnreadable : CompareText.ViewDefinitionUnreadable)
            : ViewText.HasSlashLine(text) ? CompareText.ViewSlashLine
            : null;

    private static MViewOptions MViewOf(ObjectSnapshot view) => view.MView ?? new MViewOptions("FORCE", "DEMAND", QueryRewrite: false, Prebuilt: false);

    /// <summary>
    /// What a query copied from the reference may bring along: the reference's schema, its invalid state, views of the
    /// schema it selects from that the target lacks and the choice leaves out (review WP-82).
    /// </summary>
    private IEnumerable<string> ViewWarnings(ObjectSnapshot view)
    {
        if (!string.Equals(referenceOwner, targetOwner, StringComparison.Ordinal) && ViewText.NamesSchema(view.Definition!, referenceOwner))
        {
            yield return TextFormat.Format(CompareText.ViewNamesReferenceSchema, referenceOwner);
        }

        if (view.Invalid)
        {
            yield return view.Kind == TableKind.MaterializedView ? CompareText.MaterializedViewInvalidInReference : CompareText.ViewInvalidInReference;
        }

        foreach (var name in (view.DependsOn ?? []).Where(notCreated.Contains))
        {
            yield return TextFormat.Format(CompareText.ReferencedTableNotChosen, name);
        }
    }

    private IEnumerable<string> MViewWarnings(ObjectSnapshot view)
    {
        if (MViewOf(view).RefreshMethod == "FAST")
        {
            yield return CompareText.MaterializedViewFastRefresh;
        }

        foreach (var warning in ViewWarnings(view))
        {
            yield return warning;
        }
    }

    /// <summary>What a column copied from the reference may not bring along: identity options, schema names in its default.</summary>
    private IEnumerable<string> ColumnWarnings(ColumnInfo column)
    {
        if (column.IsIdentity)
        {
            yield return TextFormat.Format(CompareText.IdentityOptionsUnknown, column.Name);
        }
        else
        {
            foreach (var warning in ExpressionWarnings(column.Default))
            {
                yield return warning;
            }
        }
    }

    /// <summary>Defaults, check conditions, index expressions and virtual columns are copied as text, with the target's schema for the reference's (<see cref="Local(string?)"/>).</summary>
    private IEnumerable<string> ExpressionWarnings(string? expression)
    {
        if (!string.Equals(Local(expression), expression, StringComparison.Ordinal))
        {
            yield return TextFormat.Format(CompareText.ExpressionNamesReferenceSchema, referenceOwner);
        }
    }

    /// <summary>
    /// The expression in the target's schema: Oracle keeps a sequence default as <c>"ERP"."SEQ"."NEXTVAL"</c>, and copied as it is
    /// the target took its numbers from the reference's sequence (review 3.83.0 schema-compare-audit, A11).
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(expression))]
    private string? Local(string? expression) => expression is null ? null : DdlOwner.Replace(expression, referenceOwner, targetOwner);

    private ColumnInfo Local(ColumnInfo column) => column.IsIdentity ? column : column with { Default = Local(column.Default) };

    private ConstraintInfo Local(ConstraintInfo constraint) => constraint with { Condition = Local(constraint.Condition) };

    private IndexInfo Local(IndexInfo index) => index with { Columns = index.Columns.Select(c => c.IsExpression ? c with { Name = Local(c.Name) } : c).ToList() };

    private static string DropConstraintWarning(ConstraintInfo constraint) => constraint.Type switch
    {
        ConstraintType.PrimaryKey or ConstraintType.Unique => CompareText.DropKey,
        ConstraintType.ForeignKey => CompareText.DropForeignKey,
        _ => CompareText.DropCheck,
    };

    /// <param name="what">What is renamed, as the subject of the sentence (<see cref="CompareText.RenameSubjectColumn"/> …).</param>
    private static string RenameWarning(string what, string from, string to) =>
        TextFormat.Format(string.Equals(from, to, StringComparison.OrdinalIgnoreCase) ? CompareText.RenameWarning : CompareText.RenameOtherName, what);

    /// <summary>The object kind inside a sentence of the DDL proposal ("table").</summary>
    private static string ObjectWord(TableKind kind) => kind switch
    {
        TableKind.View => CompareText.ObjectView,
        TableKind.MaterializedView => CompareText.ObjectMaterializedView,
        _ => CompareText.ObjectTable,
    };

    /// <summary>The object kind at the start of <see cref="CompareText.RenameWarning"/> ("Table").</summary>
    private static string RenameSubject(TableKind kind) => kind switch
    {
        TableKind.View => CompareText.RenameSubjectView,
        TableKind.MaterializedView => CompareText.RenameSubjectMaterializedView,
        _ => CompareText.RenameSubjectTable,
    };

    private static bool IsWritable(ObjectSnapshot table, ConstraintInfo constraint) =>
        constraint.Type is ConstraintType.PrimaryKey or ConstraintType.Unique or ConstraintType.ForeignKey
        || constraint.Type == ConstraintType.Check && !table.IsColumnNotNull(constraint);

    /// <summary>
    /// The index that enforces a key: one with exactly its columns if there is one, else any Oracle takes for it
    /// (<see cref="IndexAdvice.BacksKey"/> – also one that is not unique or has more columns; review 3.83.0 schema-compare-audit,
    /// A6). A disabled key has none.
    /// </summary>
    private static IndexInfo? BackingIndex(ObjectSnapshot table, ConstraintInfo key) =>
        key.Type is ConstraintType.PrimaryKey or ConstraintType.Unique && key.Enabled
            ? table.Indexes.Where(i => Enforces(i, key)).OrderBy(i => i.Columns.Count).ThenBy(i => i.Name == key.Name ? 0 : 1).FirstOrDefault()
            : null;

    /// <summary>Oracle takes the index for the key; a deferrable one cannot use a unique index (ORA-14196).</summary>
    private static bool Enforces(IndexInfo index, ConstraintInfo key) =>
        IndexAdvice.BacksKey(index, key.Columns) && !(key.Deferrable && index.Unique);

    private static bool SameColumns(IndexInfo a, IndexInfo b) =>
        a.Columns.Count == b.Columns.Count && a.Columns.Zip(b.Columns).All(p => p.First == p.Second);

    private static bool IsGeneratedName(string name) => IndexInfo.IsGenerated(name);

    private static string Organization(ObjectSnapshot table)
    {
        var parts = new List<string>();
        if (table.IsIndexOrganized)
        {
            parts.Add(CompareText.OrganizationIndexOrganized);
        }

        if (table.Temporary)
        {
            parts.Add(CompareText.OrganizationTemporary);
        }

        if (table.Partitioned)
        {
            parts.Add(CompareText.OrganizationPartitioned);
        }

        if (table.External)
        {
            parts.Add(CompareText.OrganizationExternal);
        }

        return parts.Count == 0 ? CompareText.OrganizationNormal : string.Join(", ", parts);
    }

    /// <summary>
    /// Two sides differ in a row: one lacks it, the names differ (other case) or the compared definitions do. A definition
    /// the comparison does not know (<see cref="CellState.Unknown"/>) differs in nothing – the proposal follows the matrix.
    /// </summary>
    internal static bool Differs(CompareRow row, CompareCell reference, CompareCell target)
    {
        if (Present(reference) != Present(target))
        {
            return true;
        }

        if (!Present(reference))
        {
            return false;
        }

        // An unknown definition is not compared; the names still are (a column of an invalid view in another letter case).
        var unknown = reference.State == CellState.Unknown || target.State == CellState.Unknown;
        var generated = reference.Constraint?.GeneratedName == true || target.Constraint?.GeneratedName == true
            || reference.Index is { } ri && IsGeneratedName(ri.Name) || target.Index is { } ti && IsGeneratedName(ti.Name);
        return !generated && !string.Equals(reference.Name ?? row.Name, target.Name ?? row.Name, StringComparison.Ordinal)
            || !unknown && !string.Equals(reference.Definition, target.Definition, StringComparison.Ordinal);
    }

    private static bool Present(CompareCell cell) => cell.State != CellState.Missing;

    private TableRef MapTable(TableRef table) =>
        string.Equals(table.Owner, referenceOwner, StringComparison.Ordinal) ? new TableRef(targetOwner, table.Name) : table;

    /// <summary>The object on the target side.</summary>
    private TableRef Target(string name) => new(targetOwner, name);

    private string Qualified(string name) => OracleIdentifier.Qualify(targetOwner, name);

    private static IEnumerable<string> Lines(string? warning) => warning is null ? [] : warning.Split('\n');

    private static string? Join(IEnumerable<string> warnings) => warnings.ToList() is { Count: > 0 } list ? string.Join("\n", list) : null;

    private void Add(string table, DdlStepKind kind, string sql, string? warning = null, DdlRisk risk = DdlRisk.Safe) =>
        _steps.Add(new DdlStep(table, kind, sql, risk, warning));

    private void Hint(string table, string text, string? warning) => _steps.Add(DdlStep.Hint(table, text, warning));
}
