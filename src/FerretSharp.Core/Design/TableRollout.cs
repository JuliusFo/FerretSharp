using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Design;

/// <summary>
/// What a change does to a table that is in use (WP-105, decision of the user 2026-12-06): an extending change goes to
/// every system at once, one that changes what is there comes with the release.
/// </summary>
public enum ChangeReach
{
    /// <summary>A new table, a column with NULL or a default, a comment, a longer column.</summary>
    Extending,

    /// <summary>Anything an application using the table may notice: a column dropped, renamed, of another type, NOT NULL, a default, a constraint.</summary>
    Changing,
}

/// <summary>
/// A change of the table designer as it ran on one connection (WP-105): the table before it and the draft – what is to be
/// laid onto the same table of other connections. For a new table, <see cref="Created"/> is set and <see cref="Before"/>
/// has no columns.
/// </summary>
/// <param name="Constraints">The table's constraints before the change.</param>
/// <param name="Audit">The designer synced or created the audit table (WP-26).</param>
/// <param name="AuditCreated">The audit table did not exist before: the run created it.</param>
public sealed record TableChange(TableDetails Before, IReadOnlyList<ConstraintInfo> Constraints, TableDraft Draft, NewTable? Created = null,
    bool Audit = false, bool AuditCreated = false)
{
    public TableRef Table => Created?.Ref ?? Before.Table.Ref;

    /// <summary>The change itself, on the connection it ran on.</summary>
    public ChangeReach Reach => Created is not null ? ChangeReach.Extending : TableRollout.Reach(Before, Constraints, Draft);
}

/// <summary>A change laid onto the table of another connection.</summary>
/// <param name="Draft">The draft for that table; null for a new table that exists there already.</param>
/// <param name="Conflicts">Why the change cannot be laid on (a column it changes is missing) – nothing runs there.</param>
/// <param name="Differences">How the table there differs from where the change started (a column the change adds is there with another type).</param>
public sealed record RolloutDraft(TableDraft? Draft, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Differences);

/// <summary>
/// Lays a <see cref="TableChange"/> onto the same table of another connection (WP-105): the intent, not the script – the
/// draft there is worked out against that table, so what is done already drops out, and the designer's plan
/// (<see cref="TableDesign.Plan"/>) checks it against that table and its data like on the first connection. Only what the
/// change touched is carried over: a column whose comment changed keeps its own type there. Pure logic.
/// </summary>
public static class TableRollout
{
    /// <summary>
    /// What the draft does to <paramref name="table"/>: extending if every column is new with NULL or a default (or an
    /// identity or virtual one), gets only longer or another comment; anything else changes it (decision of the user) – also
    /// its visibility (WP-119): <c>SELECT *</c> and an INSERT without column list of the application then mean other columns.
    /// A constraint added, dropped or changed on an existing table changes it – a new table's are part of the new table.
    /// </summary>
    public static ChangeReach Reach(TableDetails table, IReadOnlyList<ConstraintInfo> constraints, TableDraft draft)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(constraints);
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.DroppedConstraints.Count > 0 || draft.AddedConstraints.Count > 0
            || draft.ChangedConstraints.Any(e => constraints.FirstOrDefault(c => c.Name == e.Original) is not { } before || Changes(before, e)))
        {
            return ChangeReach.Changing;
        }

        foreach (var column in draft.Columns)
        {
            if (column.IsNew)
            {
                if (!column.Dropped && !column.Column.Nullable && Default(column.Column) is null && !column.Column.IsIdentity && !column.Column.IsVirtual)
                {
                    return ChangeReach.Changing; // a mandatory column: every INSERT of the application must fill it
                }

                continue;
            }

            if (column.Dropped)
            {
                return ChangeReach.Changing;
            }

            if (Find(table, column.Original!) is not { } before)
            {
                continue;
            }

            var after = column.Column;
            if (after.Name != before.Name || before.IsInvisible != after.IsInvisible || before.Nullable != after.Nullable || before.DefaultOnNull != after.DefaultOnNull
                || Default(before) != Default(after)
                || (OracleTypes.ChangeOf(before, after) != ColumnTypeChange.Same && !OracleTypes.IsWidening(before, after)))
            {
                return ChangeReach.Changing;
            }
        }

        return ChangeReach.Extending;
    }

    /// <summary>The edit does something to <paramref name="before"/>: a new name, another condition or delete rule.</summary>
    public static bool Changes(ConstraintInfo before, ConstraintEdit edit) =>
        edit.Name != before.Name || TableDesign.Rechecks(before, edit);

    /// <summary>
    /// The change laid onto <paramref name="target"/>, the same table on another connection (another owner, possibly).
    /// A column is found by its name; one the change renamed by its new name too (renamed there already). A constraint
    /// is found by its name – one Oracle named (<c>SYS_C…</c>) by what it checks, its name differs on every database.
    /// </summary>
    public static RolloutDraft Onto(TableChange change, TableDetails target, IReadOnlyList<ConstraintInfo> targetConstraints)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(targetConstraints);
        if (change.Created is not null)
        {
            return OntoExisting(change, target);
        }

        var conflicts = new List<string>();
        var differences = new List<string>();
        var columns = target.Columns.Select(c => new ColumnDraft(c.Name, c)).ToList();
        int At(string name) => columns.FindIndex(c => c.Column.Name == name && !c.Dropped);
        int AtOriginal(string name) => columns.FindIndex(c => c.Original == name);

        foreach (var source in change.Draft.Columns)
        {
            if (source.IsNew)
            {
                if (!source.Dropped)
                {
                    AddColumn(source.Column);
                }

                continue;
            }

            if (Find(change.Before, source.Original!) is not { } before)
            {
                continue;
            }

            if (source.Dropped)
            {
                if (AtOriginal(before.Name) is var gone and >= 0)
                {
                    columns[gone] = columns[gone] with { Dropped = true };
                }

                continue; // gone there already
            }

            ChangeColumn(before, source.Column);
        }

        var draft = new TableDraft(columns)
        {
            IndexTablespace = change.Draft.IndexTablespace,
        };
        var (dropped, added, changed) = Constraints(change, target, targetConstraints, conflicts, differences);
        draft = draft with { DroppedConstraints = dropped, AddedConstraints = added, ChangedConstraints = changed };
        return new RolloutDraft(draft, conflicts, differences);

        void AddColumn(ColumnInfo added)
        {
            var at = At(added.Name);
            if (at < 0)
            {
                columns.Add(new ColumnDraft(null, added));
                return;
            }

            var there = columns[at].Column;
            // A comment there stays unless the change gave the column one (review WP-105: it was dropped silently).
            var comment = Comment(added) is not null;
            if (!SameDefinition(there, comment ? added : added with { Comment = there.Comment }))
            {
                // There with another definition: made like the column the change added – what that does there decides the reach.
                differences.Add(TextFormat.Format(DesignText.RolloutColumnDiffers, added.Name, Describe(there, comment), Describe(added, comment)));
                columns[at] = columns[at] with { Column = Take(there, added, type: true, nulls: true, defaults: true, visibility: true, comment) };
            }
        }

        void ChangeColumn(ColumnInfo before, ColumnInfo after)
        {
            var at = AtOriginal(before.Name);
            if (after.Name != before.Name && AtOriginal(after.Name) is var renamed and >= 0)
            {
                if (at >= 0)
                {
                    conflicts.Add(TextFormat.Format(DesignText.RolloutColumnsBoth, before.Name, after.Name));
                    return;
                }

                at = renamed; // renamed there already
            }

            var type = OracleTypes.ChangeOf(before, after) != ColumnTypeChange.Same;
            var nulls = before.Nullable != after.Nullable;
            var defaults = before.DefaultOnNull != after.DefaultOnNull || Default(before) != Default(after);
            var visibility = before.IsInvisible != after.IsInvisible;
            var comment = Comment(before) != Comment(after);
            if (at < 0)
            {
                if (after.Name != before.Name || type || nulls || defaults || visibility || comment)
                {
                    conflicts.Add(TextFormat.Format(DesignText.RolloutColumnMissing, before.Name));
                }

                return;
            }

            var there = columns[at].Column;
            if (type && OracleTypes.ChangeOf(there, before) != ColumnTypeChange.Same && OracleTypes.ChangeOf(there, after) != ColumnTypeChange.Same)
            {
                differences.Add(TextFormat.Format(DesignText.RolloutColumnDiffers, before.Name, there.DisplayType, before.DisplayType));
            }

            columns[at] = columns[at] with { Column = Take(there, after, type, nulls, defaults, visibility, comment) with { Name = after.Name } };
        }
    }

    /// <summary>
    /// The new table of the change for a connection that does not have it yet, in <paramref name="owner"/>: its tablespace
    /// is the one suggested there (<paramref name="tablespace"/>) if the change chose one, never the name from the first
    /// connection; a foreign key to a table of the change's owner refers to <paramref name="owner"/>.
    /// </summary>
    public static (NewTable Table, TableDraft Draft) NewOnto(TableChange change, string owner, string? tablespace, string? indexTablespace)
    {
        ArgumentNullException.ThrowIfNull(change);
        var created = change.Created ?? throw new ArgumentException("The change creates no table.", nameof(change));
        var draft = change.Draft with
        {
            AddedConstraints = [.. change.Draft.AddedConstraints.Select(c => OntoOwner(c, created.Owner, owner))],
            IndexTablespace = change.Draft.IndexTablespace is null ? null : indexTablespace,
        };
        return (created with { Owner = owner, Tablespace = created.Tablespace is null ? null : tablespace }, draft);
    }

    private static ConstraintDraft OntoOwner(ConstraintDraft constraint, string from, string to) =>
        constraint.References is { } references && references.Owner == from ? constraint with { References = references with { Owner = to } } : constraint;

    /// <summary>A new table that exists on the target already: done if it has the columns the change creates, otherwise different.</summary>
    private static RolloutDraft OntoExisting(TableChange change, TableDetails target)
    {
        var wanted = change.Draft.Columns.Where(c => !c.Dropped).Select(c => c.Column).ToList();
        var same = wanted.Count == target.Columns.Count
                   && wanted.All(w => Find(target, w.Name) is { } there && SameDefinition(there, w));
        return new RolloutDraft(null, [], same ? [] : [DesignText.RolloutTableDiffers]);
    }

    /// <summary>
    /// The constraint changes for the target, each against what it has: drops of constraints it has, edits of those it has
    /// unless they are as wanted already, new ones it does not have yet. A foreign key to a table of the change's owner
    /// refers to the target's owner there.
    /// </summary>
    private static (IReadOnlyList<string> Dropped, IReadOnlyList<ConstraintDraft> Added, IReadOnlyList<ConstraintEdit> Changed) Constraints(
        TableChange change, TableDetails target, IReadOnlyList<ConstraintInfo> targetConstraints, List<string> conflicts, List<string> differences)
    {
        var source = change.Before.Table.Ref;
        var dropped = new List<string>();
        foreach (var name in change.Draft.DroppedConstraints)
        {
            if (change.Constraints.FirstOrDefault(c => c.Name == name) is not { } before)
            {
                continue;
            }

            if (Match(before, targetConstraints) is { } there)
            {
                dropped.Add(there.Name);
            }
            else if (before.GeneratedName && targetConstraints.FirstOrDefault(c => c.Type == before.Type
                         && c.Columns.SequenceEqual(before.Columns, StringComparer.Ordinal)) is { } alike)
            {
                // Oracle named it and its text differs there (spaces, case): gone or not, the user decides (review WP-105:
                // "done there" while it stood).
                differences.Add(TextFormat.Format(DesignText.RolloutConstraintNotFound, before.Name, alike.Name));
            }
        }

        var changed = new List<ConstraintEdit>();
        foreach (var edit in change.Draft.ChangedConstraints)
        {
            if (change.Constraints.FirstOrDefault(c => c.Name == edit.Original) is not { } before)
            {
                continue;
            }

            var renamed = edit.Name != edit.Original;
            var there = Match(before, targetConstraints)
                        ?? (renamed ? targetConstraints.FirstOrDefault(c => c.Name == edit.Name && c.Type == before.Type) : null);
            if (there is null)
            {
                conflicts.Add(TextFormat.Format(DesignText.RolloutConstraintMissing, before.Name));
                continue;
            }

            var onto = edit with { Original = there.Name, Name = renamed ? edit.Name : there.Name };
            if (Changes(there, onto))
            {
                changed.Add(onto);
            }
        }

        var added = new List<ConstraintDraft>();
        foreach (var constraint in change.Draft.AddedConstraints)
        {
            var onto = OntoOwner(constraint, source.Owner, target.Table.Owner);
            var name = OracleIdentifier.Normalize(onto.Name);
            if (name.Length > 0 && targetConstraints.FirstOrDefault(c => c.Name == name) is { } named)
            {
                if (!SameContent(named, onto, target.Table.Ref))
                {
                    conflicts.Add(TextFormat.Format(DesignText.RolloutConstraintDiffers, name));
                }

                continue;
            }

            if (name.Length == 0 && targetConstraints.Any(c => SameContent(c, onto, target.Table.Ref)))
            {
                continue;
            }

            added.Add(onto);
        }

        return (dropped, added, changed);
    }

    /// <summary>The target's constraint that is <paramref name="before"/>: by name, one Oracle named by what it checks.</summary>
    private static ConstraintInfo? Match(ConstraintInfo before, IReadOnlyList<ConstraintInfo> there) =>
        before.GeneratedName
            ? there.FirstOrDefault(c => c.Type == before.Type && c.Columns.SequenceEqual(before.Columns, StringComparer.Ordinal)
                                        && (c.Condition ?? "").Trim() == (before.Condition ?? "").Trim()
                                        && c.References?.Name == before.References?.Name
                                        && c.ReferencedColumns.SequenceEqual(before.ReferencedColumns, StringComparer.Ordinal))
            : there.FirstOrDefault(c => c.Name == before.Name);

    /// <summary>The target's constraint checks what the drafted one would.</summary>
    private static bool SameContent(ConstraintInfo there, ConstraintDraft draft, TableRef table) =>
        there.Type == draft.Type && there.Columns.SequenceEqual(draft.Columns, StringComparer.Ordinal)
        && (draft.Type != ConstraintType.Check || (there.Condition ?? "").Trim() == (draft.Condition ?? "").Trim())
        && (draft.Type != ConstraintType.ForeignKey
            || ((there.References ?? table) == (draft.References ?? table)
                && there.ReferencedColumns.SequenceEqual(draft.ReferencedColumns ?? [], StringComparer.Ordinal)
                && there.OnDelete == ConstraintInfo.RuleOf(draft.DeleteRule)));

    /// <summary>The column there, with what the change touched taken from the column as the change wants it.</summary>
    private static ColumnInfo Take(ColumnInfo there, ColumnInfo wanted, bool type, bool nulls, bool defaults, bool visibility, bool comment)
    {
        var column = there;
        if (type)
        {
            column = column with
            {
                DataType = wanted.DataType, Length = wanted.Length, CharSemantics = wanted.CharSemantics, Precision = wanted.Precision, Scale = wanted.Scale,
            };
        }

        if (nulls)
        {
            column = column with { Nullable = wanted.Nullable };
        }

        if (defaults)
        {
            column = column with { Default = wanted.Default, DefaultOnNull = wanted.DefaultOnNull };
        }

        if (visibility)
        {
            column = column with { IsInvisible = wanted.IsInvisible };
        }

        return comment ? column with { Comment = wanted.Comment } : column;
    }

    /// <summary>Type, NULL, default, visibility and comment as DDL writes them.</summary>
    private static bool SameDefinition(ColumnInfo a, ColumnInfo b) =>
        OracleTypes.ChangeOf(a, b) == ColumnTypeChange.Same && a.Nullable == b.Nullable && a.DefaultOnNull == b.DefaultOnNull
        && Default(a) == Default(b) && Comment(a) == Comment(b) && a.IsIdentity == b.IsIdentity && a.IsVirtual == b.IsVirtual
        && a.IsInvisible == b.IsInvisible;

    /// <summary>
    /// A column for a difference, with all <see cref="SameDefinition"/> compares: <c>NUMBER(10) NOT NULL DEFAULT 0</c>,
    /// <c>NUMBER(10) GENERATED AS IDENTITY</c>, <c>VARCHAR2(30) COMMENT 'Fax'</c> – the comment only if the change gives one
    /// (otherwise the one there stays and is no difference).
    /// </summary>
    private static string Describe(ColumnInfo column, bool comment) =>
        column.DisplayType + (column.IsInvisible ? " INVISIBLE" : "") + (column.IsIdentity ? " GENERATED AS IDENTITY" : "") + (column.IsVirtual ? " VIRTUAL" : "") + (column.Nullable ? "" : " NOT NULL")
        + (column.DefaultOnNull ? " DEFAULT ON NULL" : Default(column) is not null ? " DEFAULT" : "") + (Default(column) is { } value ? " " + value : "")
        + (comment && Comment(column) is { } text ? " COMMENT '" + text + "'" : "");

    private static ColumnInfo? Find(TableDetails table, string name) => table.IndexOf(name) is var i and >= 0 ? table.Columns[i] : null;

    private static string? Default(ColumnInfo column) => string.IsNullOrWhiteSpace(column.Default) ? null : column.Default.Trim();

    private static string? Comment(ColumnInfo column) => string.IsNullOrEmpty(column.Comment) ? null : column.Comment;
}
