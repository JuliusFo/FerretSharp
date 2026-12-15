using System.Globalization;
using FerretSharp.Core.Audit;
using FerretSharp.Core.Design;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>The edit mode of a table tab: its draft, and how the last run failed (shown again after the tab was rebuilt).</summary>
public sealed record DesignerSession(TableDesignerDraft Draft, DdlRunResult? Failure = null)
{
    /// <summary>
    /// The change as the first run started it, after that run stopped halfway: what other connections get once the rest
    /// ran through (WP-118) – the draft holds only the rest. Null when nothing ran yet.
    /// </summary>
    public FirstRun? First { get; init; }
}

/// <summary>
/// The change of a first run that stopped halfway (<see cref="DesignerSession.First"/>), and the rest of the draft as the
/// designer laid it over the table afterwards: it stands for the first change only while the rest is not edited – an edited
/// rest is neither (WP-118).
/// </summary>
/// <param name="Rest">The rest right after it was laid over the table; null until then.</param>
/// <param name="Audit">The audit box of the rest as laid (<see cref="TableDesignerDraft.WithAudit"/>): not part of the draft.</param>
public sealed record FirstRun(RolloutOffer Offer, TableDraft? Rest = null, bool? Audit = null)
{
    /// <summary>The rest as laid over the table – taken once: a later rebase (the tab rebuilt) may follow an edit.</summary>
    public FirstRun Laid(TableDraft rest, bool? audit) => Rest is null ? this with { Rest = rest, Audit = audit } : this;

    /// <summary>
    /// The first run's change while <paramref name="now"/> and the audit box are the rest as it was laid; null for an edited
    /// rest – the box switched too (review WP-118) –, or before it was laid.
    /// </summary>
    public RolloutOffer? OfferFor(TableDraft now, bool? audit)
    {
        ArgumentNullException.ThrowIfNull(now);
        return Rest is { } rest && now.SameAs(rest) && audit == Audit ? Offer : null;
    }
}

/// <summary>
/// The edit mode of the "Columns" view (WP-23, stage 2): the table's columns and constraints as editable rows, and the
/// <see cref="TableDraft"/> they make. Plain state – the view renders it, <see cref="TableDesign"/> writes the DDL.
/// </summary>
public sealed class TableDesignerDraft
{
    public TableDesignerDraft(TableDetails table, IReadOnlyList<ConstraintInfo> constraints)
    {
        ArgumentNullException.ThrowIfNull(table);
        Table = table;
        TableName = table.Table.Name;
        Columns = table.Columns.Select(DesignColumn.Of).ToList();
        Existing = constraints.Where(c => !c.IsColumnNotNull).Select(c => new ExistingConstraint(c)).ToList();
    }

    /// <summary>The tab shown; kept across a <see cref="Rebase"/>.</summary>
    public DesignerSection Section { get; set; }

    public TableDetails Table { get; }

    /// <summary>The table's name for suggested constraint names; a new table's changes as it is typed (WP-23, stage 3).</summary>
    public string TableName { get; set; } = "";

    public List<DesignColumn> Columns { get; }

    /// <summary>The table's constraints, to rename, change or drop (NOT NULL checks belong to their columns).</summary>
    public IReadOnlyList<ExistingConstraint> Existing { get; }

    /// <summary>Names of existing constraints to drop (their names in the table).</summary>
    public HashSet<string> DroppedConstraints { get; } = new(StringComparer.Ordinal);

    public List<DesignConstraint> AddedConstraints { get; } = [];

    /// <summary>
    /// The tablespace of the indexes this draft creates (WP-67: new keys', new foreign keys'), dictionary form; empty for the
    /// owner's default. Kept across a <see cref="Rebase"/>.
    /// </summary>
    public string IndexTablespace { get; set; } = "";

    /// <summary>What there is to choose and suggest (WP-67), read once the designer opens; kept across a <see cref="Rebase"/>.</summary>
    public Tablespaces Tablespaces { get; set; } = Tablespaces.None;

    public bool HasChanges => ColumnsChanged || ConstraintsChanged;

    public bool ColumnsChanged => Columns.Any(c => c.IsChanged);

    public bool ConstraintsChanged => DroppedConstraints.Count > 0 || AddedConstraints.Count > 0 || Existing.Any(c => c.IsChanged);

    /// <summary>
    /// Audit table and trigger go into the plan (WP-26): created, or brought up to date with the draft. Null until the view
    /// knows whether the table has an audit table (<see cref="AuditAtStart"/>).
    /// </summary>
    public bool? WithAudit { get; set; }

    /// <summary>
    /// Whether the audit objects go into the plan: the box ticked and able to take part (<see cref="AuditDesignRules.CanAudit"/>)
    /// – a box ticked before creating was switched off, kept over a rebase, creates nothing.
    /// </summary>
    public bool AuditTakesPart(bool? hasAuditTable, bool createAllowed) =>
        WithAudit == true && AuditDesignRules.CanAudit(hasAuditTable, createAllowed);

    /// <summary>The names of the columns as drafted (renamed, new), without dropped ones – for constraint columns.</summary>
    public IReadOnlyList<string> ColumnNames => Columns.Where(c => !c.Dropped && HasName(c)).Select(c => c.DictionaryName).ToList();

    /// <summary>Existing columns dropped (new name null) or renamed, by their names in the table – for code that uses them (WP-40).</summary>
    public IReadOnlyList<(string Column, string? NewName)> RenamedOrDropped() =>
        Columns.Where(c => c.Before is not null && (c.Dropped || c.DictionaryName != c.Before.Name))
            .Select(c => (c.Before!.Name, c.Dropped ? null : (string?)c.DictionaryName)).ToList();

    /// <summary>The new columns as they should be, without dropped or unnamed ones and those whose numbers are none – for property lines.</summary>
    public IReadOnlyList<ColumnInfo> NewColumns() =>
        Columns.Where(c => c.IsNew && !c.Dropped && HasName(c)).Select(c => c.ToColumn().Column).OfType<ColumnInfo>().ToList();

    private static bool HasName(DesignColumn column) => !string.IsNullOrWhiteSpace(column.DictionaryName);

    /// <summary>A new column at the end (Oracle adds columns there), with the text semantics most columns of the table use.</summary>
    public DesignColumn AddColumn()
    {
        var text = Table.Columns.Where(c => OracleTypes.HasLengthSemantics(c.DataType)).ToList();
        var column = DesignColumn.New(charSemantics: text.Count > 0 && text.Count(c => c.CharSemantics) * 2 >= text.Count);
        Columns.Add(column);
        return column;
    }

    /// <summary>A new column goes away; an existing one is marked dropped (and comes back on the second call).</summary>
    public void ToggleDrop(DesignColumn column)
    {
        if (column.IsNew)
        {
            Columns.Remove(column);
        }
        else
        {
            column.Dropped = !column.Dropped;
        }
    }

    public DesignConstraint AddConstraint(ConstraintType type)
    {
        var constraint = new DesignConstraint { Type = type };
        AddedConstraints.Add(constraint);
        SuggestName(constraint);
        return constraint;
    }

    /// <summary>
    /// A foreign key as a relationship has it (one of the C# model without constraint, "Create constraint" in the
    /// "Constraints" view): its columns, the referenced table and its columns as given – once the table is known they stay.
    /// The constraints tab shows. Not added twice: a new foreign key with the same column pairs (in any order) is returned
    /// instead, and a kept one of the table means null – Oracle refuses a second one (ORA-02275; code review of the model
    /// constraints: the order of the referenced key made a twin look new).
    /// </summary>
    public DesignConstraint? AddForeignKey(ForeignKeyInfo relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        Section = DesignerSection.Constraints;
        if (Existing.Any(e => e.Before.Type == ConstraintType.ForeignKey && !DroppedConstraints.Contains(e.Before.Name)
            && SameForeignKey(e.Before.Columns, e.Before.References, e.Before.ReferencedColumns, relation)))
        {
            return null;
        }

        if (AddedConstraints.FirstOrDefault(c => c.Type == ConstraintType.ForeignKey
            && SameForeignKey(c.Columns, c.References, c.ReferencedColumns, relation)) is { } twin)
        {
            return twin;
        }

        var constraint = new DesignConstraint { Type = ConstraintType.ForeignKey, References = relation.To, ReferenceChosen = true };
        constraint.Columns.AddRange(relation.FromColumns);
        constraint.ReferencedColumns.AddRange(relation.ToColumns);
        AddedConstraints.Add(constraint);
        SuggestName(constraint);
        return constraint;
    }

    /// <summary>Same referenced table and the same pairs of key and referenced column, in any order.</summary>
    private static bool SameForeignKey(IReadOnlyList<string> columns, TableRef? references, IReadOnlyList<string>? referencedColumns, ForeignKeyInfo relation) =>
        references == relation.To && columns.Count == relation.FromColumns.Count && referencedColumns?.Count == relation.ToColumns.Count
        && columns.Zip(referencedColumns).ToHashSet().SetEquals(relation.FromColumns.Zip(relation.ToColumns));

    /// <summary>
    /// The tables new foreign keys reference whose structure is not known yet (<see cref="Referenced"/>): the view loads
    /// them and calls <see cref="Learn"/>. This table's own columns are the draft's.
    /// </summary>
    public IReadOnlyList<TableRef> UnknownReferences() =>
        AddedConstraints.Where(c => c.Type == ConstraintType.ForeignKey).Select(c => c.References).OfType<TableRef>()
            .Where(r => r != Table.Table.Ref && !Referenced.ContainsKey(r)).Distinct().ToList();

    /// <summary>The suggested name for its type and columns, unless the user typed one.</summary>
    public void SuggestName(DesignConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        var taken = Existing.Select(c => c.Before.Name).Concat(Existing.Select(c => OracleIdentifier.Normalize(c.Name)))
            .Concat(AddedConstraints.Where(c => c != constraint).Select(c => OracleIdentifier.Normalize(c.Name)));
        constraint.Suggest(TableDesign.SuggestConstraintName(TableName, constraint.Type, constraint.Columns, constraint.References?.Name, taken));
    }

    /// <summary>An existing constraint is dropped – or, the second time, kept again.</summary>
    public void ToggleDropConstraint(string name)
    {
        if (!DroppedConstraints.Remove(name))
        {
            DroppedConstraints.Add(name);
        }
    }

    /// <summary>Another kind of constraint: the name follows, unless typed.</summary>
    public void SetType(DesignConstraint constraint, ConstraintType type)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        constraint.Type = type;
        FollowColumns(constraint);
        SuggestName(constraint);
    }

    /// <summary>
    /// The targets the schema suggests for key columns (<see cref="ForeignKeyTargets"/> over the schema cache, no round trip);
    /// set by the view, kept across a <see cref="Rebase"/>. Null: no suggestions (no schema).
    /// </summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<ForeignKeyTarget>>? TargetsFor { get; set; }

    /// <summary>The tables suggested for a foreign key's columns, most certain first; none for other constraints or without columns.</summary>
    public IReadOnlyList<ForeignKeyTarget> Suggestions(DesignConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        return constraint.Type == ConstraintType.ForeignKey && constraint.Columns.Count > 0 && TargetsFor is { } targets ? targets(constraint.Columns) : [];
    }

    /// <summary>
    /// A foreign key whose table was not chosen follows its columns: the one clear suggestion (<see cref="ForeignKeyTargets.Clear"/>)
    /// becomes its table, with that table's key as referenced columns; without columns it has no table. Without a clear
    /// suggestion a table suggested before stays (a second key column rarely names a table of its own).
    /// </summary>
    private void FollowColumns(DesignConstraint constraint)
    {
        if (constraint.Type != ConstraintType.ForeignKey || constraint.ReferenceChosen)
        {
            return;
        }

        if (constraint.Columns.Count == 0)
        {
            constraint.References = null;
            constraint.ReferencedColumns.Clear();
            return;
        }

        if (ForeignKeyTargets.Clear(Suggestions(constraint)) is not { } target || target.Table == constraint.References)
        {
            return;
        }

        constraint.References = target.Table;
        constraint.ReferencedColumns.Clear();
        constraint.ReferencedColumns.AddRange(target.Key);
    }

    /// <summary>
    /// A column for the constraint, at the end. A foreign key's referenced column is the referenced table's first primary
    /// key column not referenced yet, once the table is known (this table at once, another one in <see cref="Referenced"/>).
    /// </summary>
    public void AddColumn(DesignConstraint constraint, string? column)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        if (string.IsNullOrEmpty(column) || constraint.Columns.Contains(column))
        {
            return;
        }

        constraint.Columns.Add(column);
        FollowColumns(constraint);
        FillReferenced(constraint);
        SuggestName(constraint);
    }

    /// <summary>Takes the column at <paramref name="at"/> out of the constraint, with its referenced column.</summary>
    public void RemoveColumn(DesignConstraint constraint, int at)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        constraint.Columns.RemoveAt(at);
        if (at < constraint.ReferencedColumns.Count)
        {
            constraint.ReferencedColumns.RemoveAt(at);
        }

        FollowColumns(constraint);
        SuggestName(constraint);
    }

    /// <summary>
    /// The user chose <paramref name="table"/> as the table the foreign key references (null: none – it follows its columns
    /// again). A suggested table brings its key (a relationship's own columns, in the order of the key columns – code review:
    /// picking the suggestion of a relationship to a unique key referenced the primary key); otherwise the referenced columns
    /// are the table's primary key, in key order, as soon as the table's structure is known – this table's at once; another
    /// one the view loads if <see cref="Referenced"/> lacks it, then calls <see cref="Learn"/>.
    /// </summary>
    public void Reference(DesignConstraint constraint, TableRef? table)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        var suggested = table is null ? null : Suggestions(constraint).FirstOrDefault(s => s.Table == table);
        constraint.ReferencedColumns.Clear();
        constraint.References = table;
        constraint.ReferenceChosen = table is not null;
        if (suggested is not null)
        {
            constraint.ReferencedColumns.AddRange(suggested.Key);
        }

        SuggestName(constraint);
        FillReferenced(constraint);
    }

    /// <summary>
    /// The structures of the tables new foreign keys reference, as loaded (their keys and column types); kept across a
    /// <see cref="Rebase"/>.
    /// </summary>
    public Dictionary<TableRef, TableDetails> Referenced { get; } = [];

    /// <summary>
    /// A referenced table's structure arrived: foreign keys on it get its key for the columns that have no referenced column
    /// yet – all of a new one, those added while the table was still loading to a prefilled one.
    /// </summary>
    public void Learn(TableDetails table)
    {
        ArgumentNullException.ThrowIfNull(table);
        Referenced[table.Table.Ref] = table;
        foreach (var constraint in AddedConstraints.Where(c => c.References == table.Table.Ref))
        {
            FillReferenced(constraint);
        }
    }

    /// <summary>The columns another table offers to reference; this table's as drafted; null while not loaded.</summary>
    public IReadOnlyList<string>? ColumnsOf(TableRef table) =>
        table == Table.Table.Ref ? ColumnNames : Referenced.TryGetValue(table, out var details) ? details.Columns.Select(c => c.Name).ToList() : null;

    /// <summary>
    /// A referenced column for each key column past the referenced columns there are, once the referenced table is known –
    /// before, only a foreign key without any got them, and a column added while the table loaded stayed without one (code
    /// review of the model constraints).
    /// </summary>
    private void FillReferenced(DesignConstraint constraint)
    {
        if (TargetOf(constraint) is { } target)
        {
            while (constraint.ReferencedColumns.Count < constraint.Columns.Count)
            {
                constraint.ReferencedColumns.Add(NextKeyColumn(target, constraint.ReferencedColumns));
            }
        }
    }

    /// <summary>
    /// The structure a foreign key's referenced columns come from: this table's own – never loaded as a referenced table
    /// (code review: a foreign key on the own table got none) –, another one's once known; null while not.
    /// </summary>
    private TableDetails? TargetOf(DesignConstraint constraint) =>
        constraint.References is not { } references ? null
        : references == Table.Table.Ref ? Table
        : Referenced.GetValueOrDefault(references);

    /// <summary>
    /// The primary key's first column not referenced yet, in key order (code review: by position, a key column given
    /// out of order came twice); then the first column; empty for a table without columns – one dropped since the schema
    /// was read, which the plan then reports (code review: it crashed the tab).
    /// </summary>
    private static string NextKeyColumn(TableDetails table, IReadOnlyCollection<string> used) =>
        table.PrimaryKey.FirstOrDefault(k => !used.Contains(k)) ?? table.Columns.FirstOrDefault()?.Name ?? "";

    /// <summary>
    /// The same draft laid over the table as it is now – after DDL that stopped halfway (WP-23): the draft says how the table
    /// should be, so what already ran drops out by itself. A column is found by the name it should have (renamed, added),
    /// otherwise by its old name (not renamed yet); a dropped column that is gone and a constraint already added or dropped
    /// are done. An existing constraint is found the same way; one replaced halfway goes on from where the run stopped
    /// (<see cref="TakeOverReplacements"/>).
    /// </summary>
    public TableDesignerDraft Rebase(TableDetails table, IReadOnlyList<ConstraintInfo> constraints)
    {
        var next = new TableDesignerDraft(table, constraints);
        var added = new List<DesignColumn>();
        foreach (var row in Columns)
        {
            var target = next.Columns.FirstOrDefault(c => c.Before!.Name == row.DictionaryName && !row.Dropped)
                         ?? (row.Before is { } before ? next.Columns.FirstOrDefault(c => c.Before!.Name == before.Name) : null);
            if (target is not null)
            {
                target.CopyFrom(row);
            }
            else if (!row.Dropped)
            {
                added.Add(row.AsNew());
            }
        }

        next.Columns.AddRange(added);
        foreach (var row in Existing)
        {
            var target = next.Existing.FirstOrDefault(c => c.Before.Name == OracleIdentifier.Normalize(row.Name))
                         ?? next.Existing.FirstOrDefault(c => c.Before.Name == row.Before.Name);
            target?.CopyFrom(row);
        }

        TakeOverReplacements(next);
        var existing = next.Existing.Select(c => c.Before.Name).ToHashSet(StringComparer.Ordinal);
        next.DroppedConstraints.UnionWith(DroppedConstraints.Where(existing.Contains));
        next.AddedConstraints.AddRange(AddedConstraints.Where(c => c.Name.Length == 0 || !existing.Contains(OracleIdentifier.Normalize(c.Name))));
        foreach (var (reference, details) in Referenced)
        {
            next.Referenced[reference] = details;
        }

        (next.WithAudit, next.Section, next.IndexTablespace, next.Tablespaces, next.TargetsFor) = (WithAudit, Section, IndexTablespace, Tablespaces, TargetsFor);
        return next;
    }

    /// <summary>
    /// Changed constraints whose replacement stopped halfway (a lock, a lost session), so the rest of it is still to do:
    /// <list type="bullet">
    /// <item>A check whose new one is in already (a check the table did not have, with the new condition – under
    /// <see cref="TableDesign.ReplacementPrefix"/>, its new name or one Oracle gave): the old one, if still there, is dropped
    /// and the new one gets the name it should have.</item>
    /// <item>A foreign key that was dropped but not added again: it is added as a new constraint, with its new rule, on the
    /// columns' drafted names; its index is there already.</item>
    /// </list>
    /// </summary>
    private void TakeOverReplacements(TableDesignerDraft next)
    {
        var had = Existing.Select(c => c.Before.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in Existing.Where(r => !DroppedConstraints.Contains(r.Before.Name) && TableDesign.Rechecks(r.Before, r.ToEdit())))
        {
            var old = next.Existing.FirstOrDefault(c => c.Before.Name == row.Before.Name);
            if (row.Before.Type == ConstraintType.Check)
            {
                if (next.Existing.FirstOrDefault(c => c.Before.Type == ConstraintType.Check && !had.Contains(c.Before.Name)
                        && (c.Before.Condition ?? "").Trim() == row.Condition.Trim()) is not { } replacement)
                {
                    continue;
                }

                // An Oracle-generated name stays the one Oracle gave the new check, unless the user typed one.
                replacement.Name = row.Before.GeneratedName && !row.IsRenamed ? OracleIdentifier.AsTyped(replacement.Before.Name) : row.Name;
                if (old is not null)
                {
                    old.CopyFrom(new ExistingConstraint(old.Before));
                    next.DroppedConstraints.Add(old.Before.Name);
                }
            }
            else if (old is null && next.Existing.All(c => c.Before.Name != OracleIdentifier.Normalize(row.Name)))
            {
                string Drafted(string column) => Columns.FirstOrDefault(c => c.Before?.Name == column)?.DictionaryName ?? column;
                var foreignKey = new DesignConstraint
                {
                    Type = ConstraintType.ForeignKey,
                    Name = row.Name,
                    References = row.Before.References,
                    ReferenceChosen = true, // the table's own foreign key: never replaced by a suggestion (code review)
                    DeleteRule = row.DeleteRule,
                    WithIndex = false,
                };
                foreignKey.Columns.AddRange(row.Before.Columns.Select(Drafted));
                foreignKey.ReferencedColumns.AddRange(row.Before.References == Table.Table.Ref ? row.Before.ReferencedColumns.Select(Drafted) : row.Before.ReferencedColumns);
                next.AddedConstraints.Add(foreignKey);
            }
        }
    }

    /// <summary>The draft, and what is wrong with the fields before the designer can check it (numbers that are none).</summary>
    public (TableDraft Draft, IReadOnlyList<string> Problems) ToDraft()
    {
        var problems = new List<string>();
        var columns = new List<ColumnDraft>();
        foreach (var row in Columns)
        {
            var (column, problem) = row.ToColumn();
            if (problem is not null)
            {
                problems.Add(problem);
            }

            // A column whose numbers are none stays as it is, so the rest can still be checked.
            columns.Add(new ColumnDraft(row.Before?.Name, column ?? row.Before ?? new ColumnInfo(row.DictionaryName, row.Type, null, false, null, null, true, false, null, 0), row.Dropped));
        }

        var draft = new TableDraft(columns)
        {
            DroppedConstraints = [.. DroppedConstraints],
            AddedConstraints = AddedConstraints.Select(c => c.ToDraft()).ToList(),
            ChangedConstraints = Existing.Where(c => c.IsChanged && !DroppedConstraints.Contains(c.Before.Name)).Select(c => c.ToEdit()).ToList(),
            IndexTablespace = IndexTablespace.Length > 0 ? IndexTablespace : null,
        };
        return (draft, problems);
    }
}
