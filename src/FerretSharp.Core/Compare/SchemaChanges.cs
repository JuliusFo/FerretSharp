using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Compare;

/// <summary>How a PL/SQL unit changed since the last visit.</summary>
public enum PlSqlChangeKind
{
    Added,
    Removed,

    /// <summary>Valid then, invalid now (specification or body), or a package whose body is gone.</summary>
    NowInvalid,
}

/// <summary>A PL/SQL unit that is new, gone or became invalid.</summary>
public sealed record PlSqlChange(PlSqlObjectSummary Unit, PlSqlChangeKind Kind);

/// <summary>
/// What changed in a schema since the user last looked (WP-47): tables, views and materialized views from the comparison
/// of two snapshots (<see cref="SchemaDiff"/>, the seen one is side 0 and the reference), PL/SQL units, and new entries of
/// the C# model report.
/// </summary>
/// <param name="Since">When the user last looked.</param>
/// <param name="Objects">Object rows with a difference, by name; their children say what (columns, constraints, indexes, definition, status).</param>
/// <param name="PlSql">New, removed and newly invalid units, by name.</param>
/// <param name="ModelIssues">Entries of the model report not there last time; empty without a model then or now.</param>
public sealed record SchemaChanges(
    DateTimeOffset Since,
    IReadOnlyList<CompareRow> Objects,
    IReadOnlyList<PlSqlChange> PlSql,
    IReadOnlyList<ModelIssue> ModelIssues)
{
    /// <summary>One per changed object, unit and model entry: the number in "N changes since …".</summary>
    public int Count => Objects.Count + PlSql.Count + ModelIssues.Count;
}

/// <summary>The comparisons behind <see cref="SchemaChanges"/>; pure logic.</summary>
public static class SinceLastVisit
{
    /// <summary>
    /// The object rows of <paramref name="now"/> against <paramref name="seen"/> that differ. A view that became valid
    /// again does not count, like a PL/SQL unit (review WP-47): Oracle recompiles it silently on its next use, and the one
    /// that became invalid after DDL on its base table would otherwise count once more on the next visit. The status of a
    /// materialized view never counts: any DML on its table makes it invalid until the next refresh (measured in R29).
    /// </summary>
    public static IReadOnlyList<CompareRow> ObjectChanges(SchemaSnapshot seen, SchemaSnapshot now)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(now);
        return SchemaDiff.Compare([seen, now], new CompareOptions(Reference: 0)).Objects
            .Select(WithoutRecovered)
            .Where(row => row.HasDifferences)
            .ToList();
    }

    private static CompareRow WithoutRecovered(CompareRow row) =>
        row.Children.Any(c => SaysNothing(row, c)) ? row with { Children = row.Children.Where(c => !SaysNothing(row, c)).ToList() } : row;

    private static bool SaysNothing(CompareRow row, CompareRow child) =>
        child.Kind == CompareKind.Status
        && (row.Kind == CompareKind.MaterializedView || child.Cells is [{ Object.Invalid: true }, { Object.Invalid: false }]);

    /// <summary>
    /// Units only in one of the lists, and units valid in <paramref name="seen"/> and invalid in <paramref name="now"/>. A package that lost its
    /// body counts as invalid: no procedure or function in it can be called any more, but Oracle leaves specification and callers valid (one of
    /// constants and types alone needs no body and is told all the same; deep review 3.86.0
    /// schema-objects, A14; decision of the user, 2026-12-29). A kind of its own could not be read by an older version.
    /// </summary>
    /// <param name="partial">The login sees only a part of the schema: a body out of sight can be a right it lost, so it is not told.</param>
    public static IReadOnlyList<PlSqlChange> PlSqlChanges(IReadOnlyList<PlSqlObjectSummary> seen, IReadOnlyList<PlSqlObjectSummary> now, bool partial = false)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(now);
        var before = seen.GroupBy(u => u.Ref).ToDictionary(g => g.Key, g => g.First());
        var after = now.GroupBy(u => u.Ref).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<PlSqlChange>();
        foreach (var (unitRef, unit) in after)
        {
            if (!before.TryGetValue(unitRef, out var old))
            {
                changes.Add(new(unit, PlSqlChangeKind.Added));
            }
            else if (!old.IsInvalid && (unit.IsInvalid || !partial && old.BodyStatus is not null && unit.BodyStatus is null))
            {
                changes.Add(new(unit, PlSqlChangeKind.NowInvalid));
            }
        }

        changes.AddRange(before.Where(e => !after.ContainsKey(e.Key)).Select(e => new PlSqlChange(e.Value, PlSqlChangeKind.Removed)));
        return changes
            .OrderBy(c => c.Unit.Name, StringComparer.Ordinal)
            .ThenBy(c => c.Unit.Kind)
            .ToList();
    }

    /// <summary>
    /// What the user saw, with the units and views valid now that were invalid then, and the bodies that are back: becoming valid is no news, but
    /// becoming invalid once more is – against the old state it was not (review WP-120, M1). The same object if there is none.
    /// </summary>
    public static SeenState WithRecovered(SeenState seen, SchemaSnapshot now, IReadOnlyList<PlSqlObjectSummary> units)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(units);
        var valid = units.Where(u => !u.IsInvalid && !u.StatusHidden).GroupBy(u => u.Ref).ToDictionary(g => g.Key, g => g.First());
        var views = now.Objects.Where(o => o is { Kind: TableKind.View, Invalid: false }).ToDictionary(o => o.Name, StringComparer.Ordinal);
        bool Back(PlSqlObjectSummary unit) => valid.TryGetValue(unit.Ref, out var current) && (unit.IsInvalid || unit.BodyStatus is null && current.BodyStatus is not null);
        bool ViewBack(ObjectSnapshot view) => view is { Kind: TableKind.View, Invalid: true } && views.ContainsKey(view.Name);
        return !seen.PlSqlObjects.Any(Back) && !seen.Snapshot.Objects.Any(ViewBack)
            ? seen
            : seen with
            {
                PlSqlObjects = [.. seen.PlSqlObjects.Select(u => Back(u) ? u with { Status = valid[u.Ref].Status, BodyStatus = valid[u.Ref].BodyStatus } : u)],
                Snapshot = seen.Snapshot with { Objects = [.. seen.Snapshot.Objects.Select(o => ViewBack(o) ? Valid(o, views[o.Name]) : o)] },
            };
    }

    /// <summary>
    /// The columns of an invalid view can have the type UNDEFINED, which counts as unknown only while it is invalid: they take the type of now,
    /// or a view that is only valid again would show every column as changed (second pass, N1). What else differs stays a difference.
    /// </summary>
    internal static ObjectSnapshot Valid(ObjectSnapshot view, ObjectSnapshot now) => view with
    {
        Invalid = false,
        Columns = [.. view.Columns.Select(c => c.DataType == "UNDEFINED" && now.Columns.FirstOrDefault(n => n.Name == c.Name) is { } known ? known : c)],
    };

    /// <summary>
    /// <paramref name="before"/> for a comparison with <paramref name="now"/>, if the login sees all of the schema in one of them and only a part in
    /// the other: what came into sight or left it says nothing of the schema, so only the objects both have are compared
    /// (deep review 3.86.0 schema-objects, A1).
    /// </summary>
    public static (SchemaSnapshot Snapshot, IReadOnlyList<PlSqlObjectSummary> Units) InSameSight(
        SchemaSnapshot before, IReadOnlyList<PlSqlObjectSummary> unitsBefore, SchemaSnapshot now, IReadOnlyList<PlSqlObjectSummary> units)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        if (before.Partial == now.Partial)
        {
            return (before, unitsBefore);
        }

        var known = before.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var knownUnits = unitsBefore.GroupBy(u => u.Ref).ToDictionary(g => g.Key, g => g.First());
        return (before with { Partial = now.Partial, Objects = [.. now.Objects.Select(o => known.GetValueOrDefault(o.Name) ?? o)] },
            [.. units.Select(u => knownUnits.GetValueOrDefault(u.Ref) ?? u)]);
    }

    /// <summary>Entries of <paramref name="now"/> whose key <paramref name="seen"/> does not have; none if nothing was seen of a model.</summary>
    public static IReadOnlyList<ModelIssue> NewModelIssues(IReadOnlyCollection<string>? seen, IReadOnlyList<ModelIssue> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        if (seen is null)
        {
            return [];
        }

        var known = seen.ToHashSet(StringComparer.Ordinal);
        return now.Where(issue => !known.Contains(issue.Key)).ToList();
    }

    /// <summary>The schema's own units (no synonym targets): what <see cref="SeenState.PlSqlObjects"/> keeps.</summary>
    public static IReadOnlyList<PlSqlObjectSummary> OwnUnits(IEnumerable<PlSqlObjectSummary> units, string owner) =>
        units.Where(u => u.Synonym is null && string.Equals(u.Owner, owner, StringComparison.Ordinal)).ToList();
}
