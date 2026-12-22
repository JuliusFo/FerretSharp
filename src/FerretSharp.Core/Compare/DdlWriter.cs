using FerretSharp.Core.Design;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Oracle;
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
internal sealed class DdlWriter(
    int referenceSide, int targetSide, string referenceOwner, string targetOwner, CompareOptions options, IReadOnlySet<string> notCreated,
    IReadOnlyDictionary<string, int> viewRanks)
{
    private readonly List<DdlStep> _steps = [];

    /// <summary>Steps written so far, hints included.</summary>
    public int Count => _steps.Count;

    public IReadOnlyList<DdlStep> Steps() =>
        DdlScript.Order(_steps, step => step.Kind is DdlStepKind.CreateView or DdlStepKind.ViewComment ? viewRanks.GetValueOrDefault(step.Object) : 0);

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

        var warnings = new List<string>();
        var entries = table.Columns.Select(ColumnDefinition).ToList();
        foreach (var column in table.Columns)
        {
            warnings.AddRange(ColumnWarnings(column));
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

        Add(table.Name, DdlStepKind.CreateTable, CreateTable(Target(table.Name), entries, table.Temporary, table.IsIndexOrganized), Join(warnings));

        if (table.Comment is not null)
        {
            Add(table.Name, DdlStepKind.Comment, CommentOnTable(Target(table.Name), table.Comment));
        }

        foreach (var column in table.Columns.Where(c => c.Comment is not null))
        {
            Add(table.Name, DdlStepKind.Comment, CommentOnColumn(Target(table.Name), column.Name, column.Comment));
        }

        foreach (var constraint in table.Constraints.Where(IsWritable))
        {
            if (!(table.IsIndexOrganized && constraint == primaryKey))
            {
                AddConstraint(table, table.Name, constraint, existingTable: false);
            }
        }

        foreach (var index in table.Indexes)
        {
            AddIndex(table, table.Name, index, created: _ => true, existing: []);
        }
    }

    private void AlignObject(CompareRow row, ObjectSnapshot reference, ObjectSnapshot target)
    {
        var name = target.Name;
        if (!string.Equals(reference.Name, target.Name, StringComparison.Ordinal))
        {
            Hint(name, RenameObject(target.Kind, Target(target.Name), reference.Name), RenameWarning(RenameSubject(target.Kind)));
        }

        var children = row.Children.Select(c => (Row: c, Reference: c.Cells[referenceSide], Target: c.Cells[targetSide])).ToList();
        var differing = children.Where(c => Differs(c.Row, c.Reference, c.Target)).ToList();

        if (reference.Kind == TableKind.View)
        {
            AlignView(reference, target, differing);
            return;
        }

        if (reference.IsIndexOrganized != target.IsIndexOrganized || reference.Temporary != target.Temporary || reference.Partitioned != target.Partitioned)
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
                AlignColumn(name, referenceColumn, targetColumn);
            }

            ColumnOrderHint(reference, target);
        }

        // Keys added in this proposal bring their index along; indexes are written with that in mind.
        var created = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, referenceConstraint, targetConstraint) in differing.Where(c => c.Row.Kind is CompareKind.PrimaryKey or CompareKind.Unique or CompareKind.ForeignKey or CompareKind.Check))
        {
            var added = AlignConstraint(reference, name, referenceConstraint, targetConstraint);
            if (added is not null)
            {
                created.Add(added.Name);
            }
        }

        foreach (var (_, referenceIndex, targetIndex) in differing.Where(c => c.Row.Kind == CompareKind.Index))
        {
            AlignIndex(reference, target, name, referenceIndex, targetIndex, created);
        }
    }

    /// <summary>
    /// The column steps without knowing the intent: a missing column is added, an extra one, another name or a change
    /// <c>MODIFY</c> cannot make is a hint. The comparison adds what only it knows: identity options, schema names in
    /// expressions.
    /// </summary>
    private void AlignColumn(string table, CompareCell referenceCell, CompareCell targetCell)
    {
        var reference = Present(referenceCell) ? referenceCell.Column : null;
        var target = Present(targetCell) ? targetCell.Column : null;
        if (reference is null && target is null)
        {
            return;
        }

        var steps = ColumnChange.Steps(Target(table), target, reference, ChangeIntent.Unknown);
        foreach (var step in steps)
        {
            _steps.Add(step.Kind switch
            {
                DdlStepKind.AddColumn => step with { Warning = Join([.. Lines(step.Warning), .. ColumnWarnings(reference!)]) },
                DdlStepKind.ModifyDefault when step.Warning is null => step with { Warning = Join(ExpressionWarnings(reference!.Default)) },
                _ => step,
            });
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

        // Only columns visible on both sides have a place in the order (WP-119).
        var common = reference.Columns.Where(c => !c.IsInvisible).Select(c => c.Name)
            .Intersect(target.Columns.Where(c => !c.IsInvisible).Select(c => c.Name), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var referenceOrder = reference.Columns.Where(c => common.Contains(c.Name)).Select(c => c.Name);
        var targetOrder = target.Columns.Where(c => common.Contains(c.Name)).Select(c => c.Name);
        if (!referenceOrder.SequenceEqual(targetOrder, StringComparer.Ordinal))
        {
            Hint(target.Name, TextFormat.Format(CompareText.ColumnOrderHint, Qualified(target.Name), string.Join(", ", referenceOrder)),
                CompareText.ColumnOrderWarning);
        }
    }

    /// <returns>The reference constraint if this step adds it.</returns>
    private ConstraintInfo? AlignConstraint(ObjectSnapshot referenceTable, string table, CompareCell referenceCell, CompareCell targetCell)
    {
        var reference = Present(referenceCell) ? referenceCell.Constraint : null;
        var target = Present(targetCell) ? targetCell.Constraint : null;
        if (reference is not null && !IsWritable(reference) || target is not null && !IsWritable(target))
        {
            return null;
        }

        if (target is null)
        {
            if (reference is not null)
            {
                AddConstraint(referenceTable, table, reference, existingTable: true);
            }

            return reference;
        }

        var drop = DropConstraint(Target(table), target.Name);
        if (reference is null)
        {
            Hint(table, drop, DropConstraintWarning(target));
            return null;
        }

        if (!reference.GeneratedName && !target.GeneratedName && !string.Equals(reference.Name, target.Name, StringComparison.Ordinal)
            && string.Equals(referenceCell.Definition, targetCell.Definition, StringComparison.Ordinal))
        {
            Hint(table, RenameConstraint(Target(table), target.Name, reference.Name), RenameWarning(CompareText.RenameSubjectConstraint));
            return null;
        }

        Add(table, DdlStepKind.DropConstraint, drop, reference.Type is ConstraintType.PrimaryKey or ConstraintType.Unique
            ? CompareText.RecreateKey
            : CompareText.RecreateConstraint);
        AddConstraint(referenceTable, table, reference, existingTable: false);
        return reference;
    }

    private void AddConstraint(ObjectSnapshot referenceTable, string table, ConstraintInfo constraint, bool existingTable)
    {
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

        // A key whose index has a name of its own in the reference gets that index right away.
        string? usingIndex = null;
        if (BackingIndex(referenceTable, constraint) is { } index && !string.Equals(index.Name, constraint.Name, StringComparison.Ordinal) && !IsGeneratedName(index.Name))
        {
            usingIndex = CreateIndex(index, index.Name, targetOwner, table);
        }

        Add(table, AddKind(constraint.Type), OracleDdl.AddConstraint(Target(table), ConstraintClause(constraint, MapTable, usingIndex)), Join(warnings),
            existingTable && constraint.Enabled && constraint.Validated ? DdlRisk.MayFailOnValues : DdlRisk.Safe);
    }

    private void AlignIndex(ObjectSnapshot referenceTable, ObjectSnapshot targetTable, string table, CompareCell referenceCell, CompareCell targetCell, HashSet<string> created)
    {
        var reference = Present(referenceCell) ? referenceCell.Index : null;
        var target = Present(targetCell) ? targetCell.Index : null;
        if (target is null)
        {
            if (reference is not null)
            {
                AddIndex(referenceTable, table, reference, c => created.Contains(c.Name), targetTable.Indexes);
            }

            return;
        }

        var drop = DropIndex(targetOwner, target.Name);
        if (reference is null)
        {
            Hint(table, drop, CompareText.DropIndex);
            return;
        }

        if (!IsGeneratedName(reference.Name) && !IsGeneratedName(target.Name) && !string.Equals(reference.Name, target.Name, StringComparison.Ordinal)
            && string.Equals(referenceCell.Definition, targetCell.Definition, StringComparison.Ordinal))
        {
            Hint(table, RenameIndex(targetOwner, target.Name, reference.Name), RenameWarning(CompareText.RenameSubjectIndex));
            return;
        }

        if (CreateIndex(reference, IndexName(referenceTable, reference), targetOwner, table) is not { } create)
        {
            Hint(table, TextFormat.Format(CompareText.IndexTypeHint, Qualified(table), Q(reference.Name), reference.IndexType), CompareText.IndexTypeNotCreated);
            return;
        }

        Add(table, DdlStepKind.DropIndex, drop, CompareText.RebuildIndex);
        Add(table, DdlStepKind.CreateIndex, create, Join(IndexWarnings(reference)));
    }

    private void AddIndex(ObjectSnapshot referenceTable, string table, IndexInfo index, Func<ConstraintInfo, bool> created, IReadOnlyList<IndexInfo> existing)
    {
        if (index.IndexType == "IOT - TOP")
        {
            return; // the primary key of an index-organized table
        }

        // An index Oracle creates for a key added in this proposal (or that the key brings along via USING INDEX).
        var backs = referenceTable.Constraints.FirstOrDefault(c => c.Type is ConstraintType.PrimaryKey or ConstraintType.Unique && created(c)
            && string.Equals(BackingIndex(referenceTable, c)?.Name, index.Name, StringComparison.Ordinal)); // payloads need not be the snapshot's instances
        if (backs is not null)
        {
            return;
        }

        if (existing.FirstOrDefault(e => SameColumns(e, index)) is { } twin)
        {
            Hint(table, RenameIndex(targetOwner, twin.Name, index.Name), TextFormat.Format(CompareText.ColumnsAlreadyIndexed, twin.Name));
            return;
        }

        if (CreateIndex(index, IndexName(referenceTable, index), targetOwner, table) is not { } create)
        {
            Hint(table, TextFormat.Format(CompareText.IndexTypeHint, Qualified(table), Q(index.Name), index.IndexType), CompareText.IndexTypeNotCreated);
            return;
        }

        Add(table, DdlStepKind.CreateIndex, create, Join(IndexWarnings(index)));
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

    private static IEnumerable<string> IndexWarnings(IndexInfo index)
    {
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
            Hint(view.Name, ViewPlaceholder(view.Kind, Target(view.Name), orReplace: false), reason);
            return;
        }

        if (view.Kind == TableKind.MaterializedView)
        {
            var options = MViewOf(view);
            var create = CreateMaterializedView(Target(view.Name), Names(view), view.Definition!, options);
            if (options.Prebuilt)
            {
                Hint(view.Name, create, CompareText.MaterializedViewPrebuilt);
                return;
            }

            Add(view.Name, DdlStepKind.CreateView, create, Join([CompareText.MaterializedViewBuildImmediate, .. MViewWarnings(view)]));
        }
        else
        {
            Add(view.Name, DdlStepKind.CreateView, OracleDdl.CreateView(Target(view.Name), view.Columns, view.Definition!, orReplace: false, view.ViewOption),
                Join(ViewWarnings(view)));
        }

        if (view.Comment is not null)
        {
            Add(view.Name, DdlStepKind.ViewComment, CommentOn(view.Kind, Target(view.Name), view.Comment));
        }

        foreach (var column in view.Columns.Where(c => c.Comment is not null))
        {
            Add(view.Name, DdlStepKind.ViewComment, CommentOnColumn(Target(view.Name), column.Name, column.Comment));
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
            .Where(c => c.Row.Kind == CompareKind.Column && (Present(c.Reference) != Present(c.Target) || c.Target.State == CellState.OtherCase
                || c.Reference.Column?.IsInvisible != c.Target.Column?.IsInvisible))
            .Select(c => c.Row.Name)
            .ToList();
        if (!definition && names.Count == 0)
        {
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
            Add(target.Name, DdlStepKind.CreateView,
                OracleDdl.CreateView(Target(target.Name), reference.Columns, reference.Definition!, orReplace: true, reference.ViewOption),
                Join([CompareText.ViewReplaceDropsTriggers, .. ViewWarnings(reference)]));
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

    /// <summary>Defaults, check conditions and virtual columns are copied as text; a schema name in them stays the reference's.</summary>
    private IEnumerable<string> ExpressionWarnings(string? expression)
    {
        if (expression is not null && !string.Equals(referenceOwner, targetOwner, StringComparison.Ordinal)
            && expression.Contains(Q(referenceOwner) + ".", StringComparison.Ordinal))
        {
            yield return TextFormat.Format(CompareText.ExpressionNamesReferenceSchema, referenceOwner);
        }
    }

    private static string DropConstraintWarning(ConstraintInfo constraint) => constraint.Type switch
    {
        ConstraintType.PrimaryKey or ConstraintType.Unique => CompareText.DropKey,
        ConstraintType.ForeignKey => CompareText.DropForeignKey,
        _ => CompareText.DropCheck,
    };

    /// <param name="what">What is renamed, as the subject of the sentence (<see cref="CompareText.RenameSubjectColumn"/> …).</param>
    private static string RenameWarning(string what) => TextFormat.Format(CompareText.RenameWarning, what);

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

    private static bool IsWritable(ConstraintInfo constraint) =>
        constraint.Type is ConstraintType.PrimaryKey or ConstraintType.Unique or ConstraintType.ForeignKey
        || constraint.Type == ConstraintType.Check && !constraint.IsColumnNotNull;

    /// <summary>
    /// The reference's index with exactly the key's columns (plain, ascending): the one Oracle uses for it. Unique, except
    /// for a deferrable key – Oracle cannot use a unique index for it (ORA-14196) and creates a non-unique one.
    /// </summary>
    private static IndexInfo? BackingIndex(ObjectSnapshot table, ConstraintInfo constraint) =>
        constraint.Type is ConstraintType.PrimaryKey or ConstraintType.Unique
            ? table.Indexes.FirstOrDefault(i => (i.Unique || constraint.Deferrable) && i.Columns.All(c => !c.IsExpression && !c.Descending)
                && i.Columns.Select(c => c.Name).SequenceEqual(constraint.Columns, StringComparer.Ordinal))
            : null;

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

        return parts.Count == 0 ? CompareText.OrganizationNormal : string.Join(", ", parts);
    }

    /// <summary>
    /// Two sides differ in a row: one lacks it, the names differ (other case) or the compared definitions do. A definition
    /// the comparison does not know (<see cref="CellState.Unknown"/>) differs in nothing – the proposal follows the matrix.
    /// </summary>
    private static bool Differs(CompareRow row, CompareCell reference, CompareCell target)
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
