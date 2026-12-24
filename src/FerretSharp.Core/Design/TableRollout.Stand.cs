using System.Text.RegularExpressions;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Design;

public static partial class TableRollout
{
    /// <summary>What a column's name stands for at one point of the run: a column of before (its name then) or a new one.</summary>
    private readonly record struct Role(string? Before, string? Added);

    /// <summary>
    /// How far a target is with the columns the change drops, renames and adds (review 3.83.0 table-design, A3; code review).
    /// Names alone do not say it: with "drop B, rename A to B" the B there is the old one before and the data of A after. So
    /// the change is run through for the columns that hang together by their names – drops, renames, adds, as a run does it –,
    /// and the target stands at the one point whose names it has and whose columns are not evidently others. None or more
    /// than one: a conflict, never a guess – a wrong one drops the column with the data.
    /// </summary>
    private sealed class Stand
    {
        private readonly Dictionary<string, string> _now = new(StringComparer.Ordinal);
        private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);
        private readonly HashSet<string> _added = new(StringComparer.Ordinal);

        public List<string> Conflicts { get; } = [];

        /// <summary>A group in conflict: nothing is planned for its columns.</summary>
        public bool IsUnknown(string column) => _unknown.Contains(column);

        /// <summary>The name a column of before has there now: its own, a later one, or null if it is not there.</summary>
        public string? Now(string column) => _now.GetValueOrDefault(column);

        /// <summary>The change's new column is there.</summary>
        public bool HasAdded(string column) => _added.Contains(column);

        public static Stand Of(TableChange change, TableDetails target)
        {
            var stand = new Stand();
            var moved = new List<ColumnDraft>();
            foreach (var column in change.Draft.Columns)
            {
                if (column.IsNew ? !column.Dropped : column.Dropped || column.Original != column.Column.Name)
                {
                    moved.Add(column);
                }
                else if (!column.IsNew && target.IndexOf(column.Original!) >= 0)
                {
                    stand._now[column.Original!] = column.Original!;
                }
            }

            foreach (var group in Groups(moved))
            {
                stand.Find(change, target, group);
            }

            return stand;
        }

        /// <summary>The columns that share a name, directly or over others: A → B with B → C, or with B dropped, or with a new A.</summary>
        private static List<List<ColumnDraft>> Groups(IEnumerable<ColumnDraft> moved)
        {
            var groups = new List<List<ColumnDraft>>();
            foreach (var column in moved)
            {
                var names = Names(column).ToList();
                var linked = groups.Where(g => g.SelectMany(Names).Intersect(names, StringComparer.Ordinal).Any()).ToList();
                groups.RemoveAll(linked.Contains);
                groups.Add([.. linked.SelectMany(g => g), column]);
            }

            return groups;
        }

        private static IEnumerable<string> Names(ColumnDraft column) =>
            new[] { column.Original, column.Dropped ? null : column.Column.Name }.OfType<string>().Distinct(StringComparer.Ordinal);

        private void Find(TableChange change, TableDetails target, List<ColumnDraft> group)
        {
            var own = group.SelectMany(Names).ToHashSet(StringComparer.Ordinal);
            var swap = group.All(c => c is { IsNew: false, Dropped: false }) && group.All(c => group.Any(o => o.Column.Name == c.Original));
            var aside = target.Columns.Select(c => c.Name).FirstOrDefault(n => StepsAside().IsMatch(n) && !own.Contains(n) && change.Before.IndexOf(n) < 0);
            var points = Points(change, group, swap ? aside ?? "FS_RENAME_1" : null);
            var there = own.Where(n => target.IndexOf(n) >= 0).ToHashSet(StringComparer.Ordinal);
            if (swap && aside is not null && there.Count == own.Count - 1)
            {
                there.Add(aside); // stopped in the middle: one of them has the name in between
            }

            var named = points.Where(p => there.SetEquals(p.Keys)).ToList();
            var possible = named.Where(p => !p.Any(c => IsAnother(c.Key, c.Value))).ToList();

            // Swapped names of columns alike look the same before and after: still to do – a target that ran through is not
            // ticked again. Anything else that cannot be told apart would drop or keep the wrong column.
            if (possible.Count == 1 || (possible.Count > 0 && swap && ReferenceEquals(possible[0], points[0])))
            {
                foreach (var (name, role) in possible[0])
                {
                    if (role.Before is { } before)
                    {
                        _now[before] = name;
                    }
                    else
                    {
                        _added.Add(name);
                    }
                }

                return;
            }

            _unknown.UnionWith(group.Select(c => c.Original ?? c.Column.Name));
            Conflicts.Add(Conflict());

            // The definition says it is what another point of the run calls so – or its kind of type does, where a default or a
            // length of its own there fits neither: a NUMBER is not the new VARCHAR2 (code review).
            bool IsAnother(string name, Role role) => !IsLike(name, role) && points.Any(p => p.TryGetValue(name, out var other) && other != role
                && (IsLike(name, other) || (IsOfFamily(name, other) && !IsOfFamily(name, role))));

            ColumnInfo Added(Role role) => group.First(c => c.IsNew && c.Column.Name == role.Added).Column;

            (ColumnInfo Before, ColumnInfo After)? Kept(Role role) => TableRollout.Find(change.Before, role.Before!) is { } before
                ? (before, group.First(c => c.Original == role.Before) is { Dropped: false } kept ? kept.Column : before)
                : null;

            bool IsLike(string name, Role role) => TableRollout.Find(target, name) is { } column && (role.Added is not null
                ? SameDefinition(column, Added(role) with { Comment = column.Comment }, target)
                : Kept(role) is var (before, after) && IsBetween(column, before, after, target));

            bool IsOfFamily(string name, Role role) => TableRollout.Find(target, name) is { } column && OracleTypes.Family(column.DataType) is var family && (role.Added is not null
                ? family == OracleTypes.Family(Added(role).DataType)
                : Kept(role) is var (before, after) && (family == OracleTypes.Family(before.DataType) || family == OracleTypes.Family(after.DataType)));

            string Conflict()
            {
                var renames = group.Where(c => c is { IsNew: false, Dropped: false }).ToList();
                if (named.Count == 0)
                {
                    // The end of a chain first: with A → B and B → C it is B and C that must not both be there.
                    if (renames.OrderBy(r => renames.Any(o => o.Original == r.Column.Name)).FirstOrDefault(r => there.Contains(r.Original!) && there.Contains(r.Column.Name)) is { } both)
                    {
                        return TextFormat.Format(DesignText.RolloutColumnsBoth, both.Original, both.Column.Name);
                    }

                    if (renames.FirstOrDefault(r => !there.Contains(r.Original!)) is { } missing)
                    {
                        return TextFormat.Format(DesignText.RolloutColumnMissing, missing.Original);
                    }
                }

                var contested = own.Where(n => points.Select(p => p.TryGetValue(n, out var role) ? role : (Role?)null).OfType<Role>().Distinct().Count() > 1).ToList();
                return TextFormat.Format(DesignText.RolloutColumnReplaced, contested.FirstOrDefault(there.Contains) ?? contested.FirstOrDefault() ?? own.First());
            }
        }

        /// <summary>What each name of the group stands for: before the run, and after each of its drops, renames and adds.</summary>
        /// <param name="aside">
        /// Swapped names: the name in between (<c>FS_RENAME_n</c>, the n counts over the whole run). Which column takes it follows
        /// the target's column order, so each of them may have.
        /// </param>
        private static List<Dictionary<string, Role>> Points(TableChange change, List<ColumnDraft> group, string? aside)
        {
            var start = group.Where(c => !c.IsNew).ToDictionary(c => c.Original!, c => new Role(c.Original, null), StringComparer.Ordinal);
            var points = new List<Dictionary<string, Role>> { start };
            Dictionary<string, Role> Next(Action<Dictionary<string, Role>> step)
            {
                var point = new Dictionary<string, Role>(points[^1], StringComparer.Ordinal);
                step(point);
                points.Add(point);
                return point;
            }

            foreach (var dropped in group.Where(c => c is { IsNew: false, Dropped: true }))
            {
                Next(p => p.Remove(dropped.Original!));
            }

            var renames = group.Where(c => c is { IsNew: false, Dropped: false }).Select(c => (From: c.Original!, To: c.Column.Name)).ToList();
            if (aside is not null)
            {
                foreach (var first in renames)
                {
                    points.Add(start); // each way begins anew …
                    var from = points.Count;
                    Rename([first, .. renames.Where(r => r != first)]);
                    points.RemoveAt(from - 1);
                    points.RemoveAt(points.Count - 1); // … and ends the same
                }

                points.Add(renames.ToDictionary(r => r.To, r => new Role(r.From, null), StringComparer.Ordinal));
                return points;
            }

            Rename(renames);
            foreach (var added in group.Where(c => c.IsNew))
            {
                Next(p => p[added.Column.Name] = new Role(null, added.Column.Name));
            }

            return points;

            void Rename(IReadOnlyList<(string From, string To)> order)
            {
                var names = renames.SelectMany(r => new[] { r.From, r.To }).ToHashSet(StringComparer.Ordinal);
                string Name(string name) => names.Contains(name) ? name : aside!;
                foreach (var step in ColumnChange.Renames(change.Before.Table.Ref, order, names))
                {
                    Next(p =>
                    {
                        p.Remove(Name(step.Target!.Name), out var role);
                        p[Name(step.Target.To!)] = role;
                    });
                }
            }
        }
    }

    [GeneratedRegex(@"^FS_RENAME_\d+$")]
    private static partial Regex StepsAside();

    /// <summary>
    /// The column there is the one of before, as it was, as the change wants it, or changed in part (a run stopped in between).
    /// Its comment does not count: it comes last, and one of its own there is no difference.
    /// </summary>
    private static bool IsBetween(ColumnInfo there, ColumnInfo before, ColumnInfo after, TableDetails target)
    {
        var key = target.PrimaryKey.Contains(there.Name, StringComparer.Ordinal);
        var (now, was, wanted) = (OracleTypes.Stored(there, key), OracleTypes.Stored(before, key), OracleTypes.Stored(after, key));
        bool Either<T>(Func<ColumnInfo, T> part) => Equals(part(now), part(was)) || Equals(part(now), part(wanted));
        return (OracleTypes.ChangeOf(now, was) == ColumnTypeChange.Same || OracleTypes.ChangeOf(now, wanted) == ColumnTypeChange.Same)
            && Either(c => c.Nullable) && Either(c => c.Default) && Either(c => c.DefaultOnNull) && Either(c => c.IsIdentity)
            && Either(c => c.IsVirtual) && Either(c => c.IsInvisible);
    }
}
