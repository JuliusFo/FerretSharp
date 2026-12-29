using System.Text.Json.Serialization;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Compare;

/// <summary>What happened to an object or one of its parts between two reads of a schema.</summary>
public enum VisitChange
{
    Added,
    Removed,
    Changed,
}

/// <summary>A part of a changed object: a column, constraint, index, the query or the status of a view.</summary>
/// <param name="Before">The definition then; null if it is new, and for a view's query (too long for a line).</param>
/// <param name="After">The definition now; null if it is gone, and for a view's query.</param>
public sealed record VisitChangeLine(CompareKind Kind, string Name, VisitChange Change, string? Before, string? After);

/// <summary>A table, view or materialized view that is new, gone or changed, with what changed in it.</summary>
public sealed record VisitObjectRow(string Name, CompareKind Kind, VisitChange Change, IReadOnlyList<VisitChangeLine> Lines, TableRef Table)
{
    /// <summary>DDL that ran in FerretSharp named the object since the check before (WP-120).</summary>
    public bool Own { get; init; }

    /// <summary>Lines left out beyond <see cref="SchemaHistoryEntry.MaxLines"/> (in the history).</summary>
    public int MoreLines { get; init; }

    /// <summary>What it takes in a list: itself and its lines.</summary>
    [JsonIgnore]
    public int Rows => 1 + Lines.Count;
}

/// <summary>A PL/SQL unit that is new, gone or became invalid.</summary>
public sealed record VisitUnitRow(PlSqlRef Unit, PlSqlChangeKind Change)
{
    /// <inheritdoc cref="VisitObjectRow.Own"/>
    public bool Own { get; init; }
}

/// <summary>The changes of a schema as the dialog lists them (WP-47) and the history keeps them (WP-120); pure.</summary>
public static class SinceLastVisitRows
{
    /// <param name="owner">The schema of both snapshots (the tables to open).</param>
    public static IReadOnlyList<VisitObjectRow> Of(IReadOnlyList<CompareRow> objects, string owner) =>
        objects.Select(row => new VisitObjectRow(row.Name, row.Kind, ChangeOf(row), Lines(row), new TableRef(owner, NameNow(row)))).ToList();

    public static IReadOnlyList<VisitUnitRow> Of(IReadOnlyList<PlSqlChange> units) => units.Select(u => new VisitUnitRow(u.Unit.Ref, u.Kind)).ToList();

    /// <summary>The cell of side 0 is what was seen, side 1 what there is now.</summary>
    private static VisitChange ChangeOf(CompareRow row) =>
        row.Cells[0].State == CellState.Missing ? VisitChange.Added
        : row.Cells[1].State == CellState.Missing ? VisitChange.Removed
        : VisitChange.Changed;

    /// <summary>A name only in another letter case now is still the same table to open under its new spelling.</summary>
    private static string NameNow(CompareRow row) => row.Cells[1].Name ?? row.Name;

    private static IReadOnlyList<VisitChangeLine> Lines(CompareRow row)
    {
        if (ChangeOf(row) != VisitChange.Changed)
        {
            return [];
        }

        // What differs of the object itself: partitioned, a view in place of a table, another spelling – "changed" alone told nothing (deep
        // review 3.86.0 schema-objects, A17).
        IEnumerable<VisitChangeLine> self = row.Differs ? [new VisitChangeLine(row.Kind, NameNow(row), VisitChange.Changed, Then(row), Now(row))] : [];
        return self.Concat(row.Children.Where(child => child.Differs).Select(child =>
        {
            var change = ChangeOf(child);
            if (child.Cells[1].State == CellState.OtherCase && child.Cells[0].Definition == child.Cells[1].Definition)
            {
                return new VisitChangeLine(child.Kind, child.Name, change, Then(child), Now(child));
            }

            var text = child.Kind != CompareKind.Definition;
            return new VisitChangeLine(child.Kind, child.Name, change,
                text && change != VisitChange.Added ? child.Cells[0].Definition : null,
                text && change != VisitChange.Removed ? child.Cells[1].Definition : null);
        })).ToList();

        static string? Then(CompareRow of) => of.Cells[1].State == CellState.OtherCase ? of.Cells[0].Name ?? of.Name : of.Cells[0].Definition;
        static string? Now(CompareRow of) => of.Cells[1].State == CellState.OtherCase ? NameNow(of) : of.Cells[1].Definition;
    }
}
