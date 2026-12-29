using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Compare;

/// <summary>What a <see cref="OwnDdl"/> is about; a trigger may be named like a table, an index like either.</summary>
public enum OwnDdlKind
{
    /// <summary>A table, view or materialized view.</summary>
    Object,

    /// <summary>A package, procedure, function or trigger.</summary>
    Unit,

    /// <summary>An index named without its table (<c>ALTER INDEX</c>, <c>DROP INDEX</c>).</summary>
    Index,
}

/// <summary>
/// The object a DDL statement that ran in FerretSharp changed (WP-120), in dictionary form: its change is told as the user's own in the
/// history and does not count as news.
/// </summary>
/// <param name="Owner">Null if the statement names none: the schema of the login.</param>
public sealed record OwnDdl(OwnDdlKind Kind, string? Owner, string Name)
{
    /// <summary>A <c>DROP</c>: what hangs on the object goes with it, known before the structure is read again.</summary>
    public bool Drops { get; init; }

    /// <summary>With the schema a statement without owner means: that of the login it ran as.</summary>
    public OwnDdl On(string login) => this with { Owner = Owner ?? login };

    /// <summary>
    /// The objects <paramref name="statement"/> changes itself: the table of <see cref="SqlAnalysis.DdlTableOf"/>, else what <c>CREATE</c>,
    /// <c>ALTER</c> or <c>DROP</c> names; two for a rename, none for what the history does not know (a sequence, GRANT). Not what it only refers to (the parent of a foreign key), nor what becomes invalid by it – that is news.
    /// </summary>
    public static IReadOnlyList<OwnDdl> Of(string statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var tokens = SqlTokenizer.Significant(statement);
        if (tokens.Count < 3)
        {
            return [];
        }

        var found = new List<OwnDdl>();
        void Take(OwnDdlKind kind, SqlTableReference? target)
        {
            if (target is not null)
            {
                found.Add(new(kind, target.Owner, target.Name) { Drops = tokens[0].IsWord("DROP") });
            }
        }

        if (SqlAnalysis.DdlTableOf(statement) is { } table)
        {
            Take(OwnDdlKind.Object, table);
            var to = tokens[0].IsWord("RENAME") ? tokens.FindIndex(t => t.IsWord("TO"))
                : tokens[0].IsWord("ALTER") || tokens[0].IsWord("FLASHBACK") ? tokens.FindIndex(t => t.IsWord("RENAME")) is var rename and > 0 && rename + 1 < tokens.Count && tokens[rename + 1].IsWord("TO") ? rename + 1 : -1
                : -1;
            if (to > 0 && SqlAnalysis.DdlName(tokens, to + 1) is { } renamed)
            {
                found.Add(new(OwnDdlKind.Object, table.Owner, renamed));
            }

            return found;
        }

        if (tokens[0].IsWord("CREATE") || tokens[0].IsWord("ALTER") || tokens[0].IsWord("DROP"))
        {
            // Behind CREATE only OR REPLACE, NO FORCE, [NON]EDITIONABLE, GLOBAL TEMPORARY … come before the type; any other word ends the search.
            for (var i = 1; i < tokens.Count - 1; i++)
            {
                var token = tokens[i];
                if (token.IsWord("VIEW") && tokens[i + 1].IsWord("LOG") && i + 2 < tokens.Count && tokens[i + 2].IsWord("ON"))
                {
                    break; // a materialized view log: not in the structure
                }

                if (token.IsWord("TABLE") || token.IsWord("VIEW"))
                {
                    Take(OwnDdlKind.Object, SqlAnalysis.DdlTargetAt(tokens, i + 1));
                    break;
                }

                if (token.IsWord("INDEX"))
                {
                    Take(OwnDdlKind.Index, SqlAnalysis.DdlTargetAt(tokens, i + 1));
                    break;
                }

                if (token.IsWord("PACKAGE") || token.IsWord("PROCEDURE") || token.IsWord("FUNCTION") || token.IsWord("TRIGGER"))
                {
                    var unit = SqlAnalysis.DdlTargetAt(tokens, tokens[i + 1].IsWord("BODY") ? i + 2 : i + 1);
                    Take(OwnDdlKind.Unit, unit);
                    if (tokens[0].IsWord("ALTER") && tokens.FindIndex(t => t.IsWord("RENAME")) is var rename and > 0 && rename + 2 < tokens.Count
                        && tokens[rename + 1].IsWord("TO") && SqlAnalysis.DdlName(tokens, rename + 2) is { } renamed)
                    {
                        found.Add(new(OwnDdlKind.Unit, unit?.Owner, renamed)); // ALTER TRIGGER … RENAME TO (deep review 3.86.0 schema-objects, A8)
                    }

                    break;
                }

                if (!Modifiers.Any(token.IsWord))
                {
                    break; // SEQUENCE, SYNONYM, TYPE, USER …
                }
            }
        }

        return found;
    }

    private static readonly string[] Modifiers =
        ["OR", "REPLACE", "NO", "FORCE", "EDITIONABLE", "NONEDITIONABLE", "EDITIONING", "GLOBAL", "PRIVATE", "TEMPORARY", "SHARDED", "DUPLICATED", "IMMUTABLE", "BLOCKCHAIN", "MATERIALIZED"];
}

/// <summary>Finds the user's own changes among those of a check; pure.</summary>
public static class OwnChanges
{
    /// <param name="own">With their owner: only the connection a statement ran on knows whose schema one without it meant.</param>
    /// <param name="before">The structure of the check before and of this one: an index is known by its table there.</param>
    /// <param name="unitsBefore">The units of the check before: a trigger is known by its table there.</param>
    /// <remarks>
    /// What Oracle takes along with a dropped (or renamed) table is the user's own as well: its triggers, and the foreign keys to it; also
    /// those that go with a key (<c>DROP PRIMARY KEY CASCADE</c>). Not what becomes invalid by it, nor the INSTEAD OF triggers
    /// <c>CREATE OR REPLACE VIEW</c> drops (decisions of the user, 2026-12-28): side effects easily missed.
    /// </remarks>
    public static SchemaHistoryEntry Mark(
        SchemaHistoryEntry entry, IReadOnlyCollection<OwnDdl> own, SchemaSnapshot before, SchemaSnapshot now, IReadOnlyList<PlSqlObjectSummary> unitsBefore)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(own);
        var mine = own.Where(o => o.Owner == entry.Owner).ToList();
        if (mine.Count == 0)
        {
            return entry;
        }

        HashSet<string> Names(OwnDdlKind kind) => mine.Where(o => o.Kind == kind).Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        var objects = Names(OwnDdlKind.Object);
        var indexes = Names(OwnDdlKind.Index);
        var units = Names(OwnDdlKind.Unit);
        if (indexes.Count > 0)
        {
            objects.UnionWith(before.Objects.Concat(now.Objects).Where(o => o.Indexes.Any(i => indexes.Contains(i.Name))).Select(o => o.Name));
        }

        var gone = entry.Objects.Where(o => o.Change == VisitChange.Removed && objects.Contains(o.Name)).Select(o => new TableRef(entry.Owner, o.Name)).ToHashSet();
        var lostKey = entry.Objects.Where(o => o.Change == VisitChange.Changed && objects.Contains(o.Name)
            && o.Lines.Any(l => l.Kind is CompareKind.PrimaryKey or CompareKind.Unique && l.Change != VisitChange.Added)).Select(o => new TableRef(entry.Owner, o.Name)).ToHashSet();
        // Right after connecting again only the units are compared, the structure later: the statement says that the table is gone.
        gone.UnionWith(mine.Where(o => o is { Kind: OwnDdlKind.Object, Drops: true }).Select(o => new TableRef(entry.Owner, o.Name)));
        var triggers = unitsBefore.Where(u => u.TriggerOn is { } table && gone.Contains(table)).Select(u => u.Ref).ToHashSet();
        return entry with
        {
            Objects = [.. entry.Objects.Select(o => objects.Contains(o.Name) || objects.Contains(o.Table.Name) || LostOnlyKeysTo(gone, lostKey, o, before, now) ? o with { Own = true } : o)],
            Units = [.. entry.Units.Select(u => units.Contains(u.Unit.Name) || (u.Change == PlSqlChangeKind.Removed && triggers.Contains(u.Unit)) ? u with { Own = true } : u)],
        };
    }

    /// <summary>
    /// Without the foreign keys that referenced one of <paramref name="gone"/>, or went with a key of one of <paramref name="lostKey"/>, the table did not change.
    /// Nor without those that only follow such a key: its column renamed, or it was disabled with <c>CASCADE</c> – each child table counted as
    /// news (deep review 3.86.0 schema-objects, A3; measured).
    /// </summary>
    private static bool LostOnlyKeysTo(HashSet<TableRef> gone, HashSet<TableRef> lostKey, VisitObjectRow row, SchemaSnapshot before, SchemaSnapshot now)
    {
        if (gone.Count + lostKey.Count == 0 || row.Change != VisitChange.Changed
            || before.Objects.FirstOrDefault(o => o.Name == row.Name) is not { } then || now.Objects.FirstOrDefault(o => o.Name == row.Table.Name) is not { } after)
        {
            return false;
        }

        var left = after.Constraints.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var keys = then.Constraints.Where(c => c.References is { } table && (gone.Contains(table) || (lostKey.Contains(table) && (!left.TryGetValue(c.Name, out var kept) || Follows(c, kept)))))
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        return keys.Count > 0 && Same(now, Without(then), Without(after));

        // Only what comes with the key: the columns it references, and whether it is enabled and validated.
        static bool Follows(ConstraintInfo then, ConstraintInfo now) =>
            then.References == now.References && then.Columns.SequenceEqual(now.Columns, StringComparer.Ordinal) && then.OnDelete == now.OnDelete
            && then.Deferrable == now.Deferrable && then.InitiallyDeferred == now.InitiallyDeferred;

        ObjectSnapshot Without(ObjectSnapshot table) => table with { Constraints = [.. table.Constraints.Where(c => !keys.Contains(c.Name))] };
    }

    /// <summary>
    /// What the user saw, with the own changes of <paramref name="entry"/> taken over: they are no news (decision of the user,
    /// 2026-12-28). An object with changes not looked at yet keeps them, all of it.
    /// </summary>
    public static SeenState TakeOver(SeenState seen, SchemaHistoryEntry entry, SchemaSnapshot before, SchemaSnapshot now, IReadOnlyList<PlSqlObjectSummary> unitsBefore, IReadOnlyList<PlSqlObjectSummary> unitsNow)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(entry);
        var objects = seen.Snapshot.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var then = before.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var after = now.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        foreach (var name in entry.Objects.Where(o => o.Own).SelectMany(o => new[] { o.Name, o.Table.Name }).Distinct(StringComparer.Ordinal))
        {
            var (known, old, current) = (objects.GetValueOrDefault(name), then.GetValueOrDefault(name), after.GetValueOrDefault(name));

            // A view that broke meanwhile and that the user repaired: valid again it is no news, only their own query is left (A9).
            if (current is { Kind: TableKind.View, Invalid: false } && known is not null && old is not null)
            {
                (known, old) = (SinceLastVisit.Valid(known, current), SinceLastVisit.Valid(old, current));
            }

            if (Same(seen.Snapshot, known, old))
            {
                Put(objects, name, current);
            }
        }

        var units = seen.PlSqlObjects.GroupBy(u => u.Ref).ToDictionary(g => g.Key, g => g.First());
        foreach (var unit in entry.Units.Where(u => u.Own).Select(u => u.Unit))
        {
            var known = units.GetValueOrDefault(unit);
            var old = unitsBefore.FirstOrDefault(u => u.Ref == unit);
            if ((known is null) == (old is null) && known?.IsInvalid == old?.IsInvalid)
            {
                Put(units, unit, unitsNow.FirstOrDefault(u => u.Ref == unit));
            }
        }

        return seen with
        {
            Snapshot = seen.Snapshot with { Objects = [.. objects.Values.OrderBy(o => o.Name, StringComparer.Ordinal)] },
            PlSqlObjects = [.. units.Values],
        };
    }

    private static bool Same(SchemaSnapshot of, ObjectSnapshot? a, ObjectSnapshot? b) =>
        a is null || b is null
            ? a is null && b is null
            : SinceLastVisit.ObjectChanges(of with { Objects = [a] }, of with { Objects = [b] }).Count == 0;

    private static void Put<TKey, TValue>(Dictionary<TKey, TValue> into, TKey key, TValue? value)
        where TKey : notnull
        where TValue : class
    {
        if (value is null)
        {
            into.Remove(key);
        }
        else
        {
            into[key] = value;
        }
    }
}
