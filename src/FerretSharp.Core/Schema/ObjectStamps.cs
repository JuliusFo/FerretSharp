namespace FerretSharp.Core.Schema;

/// <summary>
/// An object of a schema with what tells that it was touched (WP-120): one row of <c>ALL_OBJECTS</c>. A package and its body
/// are two, a materialized view and its container table as well.
/// </summary>
/// <param name="Type"><c>OBJECT_TYPE</c>, e.g. <c>TABLE</c> or <c>PACKAGE BODY</c>.</param>
/// <param name="Changed">
/// <c>LAST_DDL_TIME</c>: the server's clock, in seconds. Compared only with an earlier answer, never with the clock here. Null if it is the
/// second of the query itself: another DDL may still come in it, so the next check counts the object as moved.
/// </param>
public sealed record ObjectStamp(string Name, string Type, string Status, DateTime? Changed);

/// <summary>What moved between two lists of <see cref="ObjectStamp"/>.</summary>
/// <param name="Known">Both lists say something; without it nothing is known, not "nothing moved".</param>
/// <param name="Structure">A table, index, view or materialized view: only reading the structure tells what.</param>
/// <param name="Units">A PL/SQL unit is new, gone, became invalid or valid again; the list of units tells which.</param>
public readonly record struct StampMove(bool Known, bool Structure, bool Units);

/// <summary>
/// The cheap question before the expensive one (WP-120, ADR 0078): did anything move in the schema since it was read? Measured
/// against Oracle 23: every DDL that changes what <see cref="Compare.SchemaDiff"/> compares moves <c>LAST_DDL_TIME</c> of the
/// table or view – also for its constraints and comments –, or of an index. So do grants, <c>TRUNCATE</c>, <c>MOVE</c> and compiling, which
/// change nothing: the structure is read then and found the same.
/// </summary>
public static class ObjectStamps
{
    /// <param name="before">The list of the check before; null if there is none.</param>
    /// <param name="now">The list of now; null if it could not be read.</param>
    /// <remarks>
    /// An empty list says nothing: a schema whose objects the user reads through <c>ALL_OBJECTS</c> has some, and an empty one
    /// costs nothing to read.
    /// </remarks>
    public static StampMove Compare(IReadOnlyList<ObjectStamp>? before, IReadOnlyList<ObjectStamp>? now)
    {
        if (before is not { Count: > 0 } || now is not { Count: > 0 })
        {
            return default;
        }

        var then = new Dictionary<(string, string), ObjectStamp>();
        foreach (var stamp in before)
        {
            then[(stamp.Name, stamp.Type)] = stamp;
        }

        var (structure, units) = (false, false);
        foreach (var stamp in now)
        {
            var isUnit = PlSqlKinds.Of(stamp.Type) is not null;
            var moved = !then.Remove((stamp.Name, stamp.Type), out var old) || (isUnit ? old.Status != stamp.Status : Touched(old, stamp));
            structure |= moved && !isUnit;
            units |= moved && isUnit;
        }

        foreach (var gone in then.Values)
        {
            var isUnit = PlSqlKinds.Of(gone.Type) is not null;
            structure |= !isUnit;
            units |= isUnit;
        }

        return new StampMove(true, structure, units);
    }

    /// <summary>
    /// A view becomes invalid without DDL of its own when its table changes; valid again, it was compiled, which moves its time. A
    /// materialized view becomes invalid with any DML on its table (R29), and the comparison leaves its status out.
    /// </summary>
    private static bool Touched(ObjectStamp before, ObjectStamp now) =>
        before.Changed is null || before.Changed != now.Changed || (now.Type == "VIEW" && now.Status != before.Status);

    /// <summary>
    /// Whether a list of units is the one the stamps speak of: read at another moment, it may lack a unit the stamps have – and no later
    /// check would miss it (review WP-120, K1). Grants and compiling move the time of a unit, too, and its source is not compared: only the status counts.
    /// </summary>
    /// <param name="units">The schema's own units.</param>
    public static bool Agree(IReadOnlyList<ObjectStamp> stamps, IReadOnlyList<PlSqlObjectSummary> units)
    {
        var listed = new HashSet<(string, string, string)>();
        foreach (var unit in units.Where(u => !u.StatusHidden)) // a trigger only ALL_TRIGGERS shows has no stamp
        {
            listed.Add((unit.Name, unit.ObjectType(), unit.Status));
            if (unit.BodyStatus is { } body)
            {
                listed.Add((unit.Name, unit.ObjectType(PlSqlPart.Body), body));
            }
        }

        return listed.SetEquals(stamps.Where(s => PlSqlKinds.Of(s.Type) is not null).Select(s => (s.Name, s.Type, s.Status)));
    }
}
