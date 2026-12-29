using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>What made a version of a row (WP-124).</summary>
public enum RowVersionKind
{
    /// <summary>The row as it was at the start of the period: what made it lies before.</summary>
    Existing,

    Inserted,

    Changed,

    /// <summary>Deleted – or its primary key was changed: under the old key both look alike. Holds the last values.</summary>
    Deleted,
}

/// <summary>A committed version of a row as read (<see cref="IDataAccess.ReadRowVersionsAsync"/>).</summary>
/// <param name="Scn">The SCN of the commit that made it; null for <see cref="RowVersionKind.Existing"/>.</param>
/// <param name="At">Its time on the database's clock, exact to about three seconds; null likewise.</param>
public sealed record RowVersion(RowVersionKind Kind, long? Scn, DateTimeOffset? At, RowData Row);

/// <summary>The versions read for a row, in no particular order.</summary>
/// <param name="More">There were more than <see cref="RowHistory.MaxVersions"/>.</param>
public sealed record RowVersionsRead(IReadOnlyList<RowVersion> Versions, bool More);

/// <summary>A version against the one before it.</summary>
/// <param name="Before">The version before; null if none is known (the first one, an insert).</param>
/// <param name="Changed">Columns whose values differ from <paramref name="Before"/>; empty without one.</param>
public sealed record RowHistoryEntry(RowVersion Version, RowData? Before, IReadOnlySet<int> Changed)
{
    public RowVersionKind Kind => Version.Kind;

    /// <summary>An update that left every value shown as it was, or changed only what the grid does not read (the end of a CLOB).</summary>
    public bool NothingChanged => Kind == RowVersionKind.Changed && Before is not null && Changed.Count == 0;
}

/// <summary>Why the history of a row begins where it does.</summary>
public enum RowHistoryStart
{
    /// <summary>As far back as is asked for: <see cref="RowHistory.Longest"/>, or the undo's reach where that is longer.</summary>
    Asked,

    /// <summary>The undo reaches no further.</summary>
    Undo,

    /// <summary>DDL on the table: read from behind the last one, which may be a grant or an index.</summary>
    Ddl,
}

/// <summary>
/// The history of one row without an audit table (WP-124, ADR 0079): its committed versions since <see cref="From"/>, the newest first.
/// </summary>
/// <param name="From">The start of the period on the database's clock, like the versions' times; what was before is not known, and never claimed.</param>
/// <param name="Truncated">Only <see cref="MaxVersions"/> versions were read, there are more.</param>
public sealed record RowHistory(
    TableDetails Table, RowKey.PrimaryKey Key, IReadOnlyList<RowHistoryEntry> Entries, DateTimeOffset From, RowHistoryStart Start, bool Truncated)
{
    /// <summary>Versions of a row at most; also the net under a query that returns a row without end (<c>BuildRowVersions</c>).</summary>
    public const int MaxVersions = 500;

    /// <summary>How far back is asked for, unless the undo is known to reach further.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    /// <summary>
    /// The periods asked for one after the other. Oracle refuses a start before the undo's current retention at once
    /// (ORA-30052; measured: 900 s of <c>TUNED_UNDORETENTION</c> are read, 1000 s are not – unlike <c>AS OF</c>, which reads what undo is left),
    /// and without SELECT on <c>V$UNDOSTAT</c> nobody knows where that is: halving finds at least half of it. 15 minutes are the
    /// default of <c>UNDO_RETENTION</c>; the last two are for an instance just started, which reads back to its start.
    /// </summary>
    internal static readonly IReadOnlyList<TimeSpan> Periods =
    [
        Longest, TimeSpan.FromHours(12), TimeSpan.FromHours(6), TimeSpan.FromHours(3), TimeSpan.FromMinutes(90), TimeSpan.FromMinutes(45),
        TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1),
    ];

    /// <summary>
    /// Kept from the DDL: its time counts whole seconds, a time maps to an SCN some seconds before it, and a point right after the DDL is refused
    /// as well (<c>.claude/rules/flashback.md</c>). Measured in Oracle 23.26: readable from 1 to 6 s after it, depending on where the DDL falls
    /// between two entries of that mapping; with 5 s the history began with an ORA-01466 now and then (CI of R37).
    /// </summary>
    internal static readonly TimeSpan AfterDdl = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Whether <paramref name="entry"/> is an update without a version before it: the row had another primary key until then, its earlier
    /// versions stand under that one. Also in the middle, where the row took the key of a deleted one (review of WP-124, 6).
    /// </summary>
    public bool TookTheKey(RowHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry is { Kind: RowVersionKind.Changed, Before: null } && !(Truncated && ReferenceEquals(entry, Entries[^1]));
    }

    /// <summary>Whether anything happened to the row in the period.</summary>
    public bool HasChanges => Entries.Any(e => e.Kind != RowVersionKind.Existing);

    /// <summary>
    /// Whether rows of <paramref name="table"/> have a history to read: a table that addresses them by its primary key (enabled and
    /// validated). A ROWID may belong to another row after a delete, a view has no versions.
    /// </summary>
    public static bool Offered(TableDetails table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.Table.Kind != TableKind.View && QueryBuilder.RowKeyOf(table) == RowKeyKind.PrimaryKey;
    }

    /// <summary>
    /// Reads the history as far back as the database allows, up to <see cref="Longest"/> or the undo's reach where that is known and
    /// longer: each refusal takes the next shorter one of <see cref="Periods"/> (the undo) or the time since the table's last DDL.
    /// </summary>
    /// <exception cref="DatabaseException">Even the shortest period was refused, or the right is missing (<see cref="DataDiffErrors.ExplainHistory"/>).</exception>
    public static async Task<RowHistory> ReadAsync(IDataAccess data, TableDetails table, RowKey.PrimaryKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        var periods = await data.UndoReachAsync(cancellationToken) is { } reach && reach > TimeSpan.Zero
            ? [reach, .. Periods.Where(p => p < reach)]
            : Periods.ToList();
        TimeSpan? sinceDdl = null;
        var (askedForDdl, stoppedByDdl) = (false, false);
        for (var i = 0; ;)
        {
            var back = sinceDdl is { } ddl && ddl < periods[i] ? ddl : periods[i];
            try
            {
                var point = await data.PointBackAsync(back, cancellationToken);
                var read = await data.ReadRowVersionsAsync(table, key, point.Scn, cancellationToken);
                var start = stoppedByDdl ? RowHistoryStart.Ddl : back < Longest ? RowHistoryStart.Undo : RowHistoryStart.Asked;
                var from = point.At ?? throw new InvalidOperationException("A point back in time comes with its time.");
                return new RowHistory(table, key, Compare(read), from, start, read.More);
            }
            catch (DatabaseException ex) when (ex.IsAny(DataDiffErrors.TableChanged) || ex.IsAny(DataDiffErrors.UndoTooShort))
            {
                stoppedByDdl = ex.IsAny(DataDiffErrors.TableChanged);
                if (stoppedByDdl && !askedForDdl)
                {
                    askedForDdl = true;
                    if (await data.SinceDdlAsync(table.Table.Ref, cancellationToken) - AfterDdl is { } since && since > TimeSpan.Zero && since < back)
                    {
                        sinceDdl = since;
                        continue;
                    }
                }

                // Shorter, also after DDL whose time was no help: the clock changed since (review of WP-124, 5), or it ran a moment ago.
                i = periods.FindIndex(p => p < back);
                if (i < 0)
                {
                    throw;
                }
            }
        }
    }

    /// <summary>The versions with the newest first, each compared with the one before.</summary>
    internal static IReadOnlyList<RowHistoryEntry> Compare(RowVersionsRead read)
    {
        ArgumentNullException.ThrowIfNull(read);

        // One transaction leaves one version per row, but a row deleted and inserted again has two of one commit: the insert came later
        // (the other way round nothing is left of it).
        var versions = read.Versions
            .OrderByDescending(v => v.Scn is not null)
            .ThenByDescending(v => v.Scn)
            .ThenBy(v => v.Kind == RowVersionKind.Deleted)
            .ToList();
        return [.. versions.Select((version, i) =>
        {
            var older = i + 1 < versions.Count ? versions[i + 1] : null;
            var before = version.Kind switch
            {
                RowVersionKind.Changed when older is { Kind: not RowVersionKind.Deleted } => older.Row,
                // Replaced within a transaction (also a row moved to another partition): what it was before is worth showing.
                RowVersionKind.Inserted when older is { Kind: RowVersionKind.Deleted } && older.Scn == version.Scn => older.Row,
                _ => null,
            };
            IReadOnlySet<int> changed = before is null
                ? new HashSet<int>()
                : Enumerable.Range(0, version.Row.Values.Count).Where(c => !OracleTypeMapper.ValuesEqual(before.Values[c], version.Row.Values[c])).ToHashSet();
            return new RowHistoryEntry(version, before, changed);
        })];
    }
}
