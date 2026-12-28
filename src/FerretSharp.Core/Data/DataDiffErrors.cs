using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// The errors of a data diff (WP-44) the user can act on, explained: no right to read another owner's table as of then, undo
/// that does not reach back to the start, DDL on the table since.
/// </summary>
public static class DataDiffErrors
{
    /// <summary>
    /// <c>AS OF</c> on another owner's table needs <c>FLASHBACK</c> on it: insufficient privileges (ORA-01031), in a newer Oracle 23
    /// the missing privilege by its name (ORA-41900, measured with WP-124).
    /// </summary>
    private static readonly IReadOnlySet<int> NoFlashbackRight = new HashSet<int> { OracleErrorCodes.InsufficientPrivileges, OracleErrorCodes.MissingObjectPrivilege };

    /// <summary>ORA-01466: DDL on the table since the time asked for.</summary>
    internal static readonly IReadOnlySet<int> TableChanged = new HashSet<int> { OracleErrorCodes.DefinitionChanged };

    /// <summary>
    /// The undo does not reach back: snapshot too old (ORA-01555, for a LOB's older version ORA-22924 – review 3.70.0, A19),
    /// no valid SCN (ORA-08181), no snapshot for the time (ORA-08180), and for the versions of a row a start below the undo's retention
    /// (ORA-30052, WP-124).
    /// </summary>
    internal static readonly IReadOnlySet<int> UndoTooShort = new HashSet<int> { 1555, 8180, 8181, 22924, 30052 };

    /// <summary>ORA-30051: a temporary or external table has no versions of its rows (WP-124).</summary>
    private static readonly IReadOnlySet<int> NoVersions = new HashSet<int> { 30051 };

    /// <summary>The message to show for <paramref name="error"/>; null if it is none of those, then the error's own.</summary>
    /// <param name="startedAt">When the start point was set (or the time a tab travels to), named in the message about the undo.</param>
    /// <param name="timeTravel">The error of a time travel tab or of setting rows back (WP-78), not of a comparison.</param>
    /// <param name="related">The other tables the statement read (relation filters, WP-80): the error does not say which one it means.</param>
    public static string? Explain(DatabaseException error, TableRef table, DateTimeOffset startedAt, bool timeTravel = false, IReadOnlyList<TableRef>? related = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(table);
        var tables = related is { Count: > 0 } ? string.Join(", ", related.Prepend(table).Distinct().Select(t => OracleIdentifier.Qualify(t.Owner, t.Name))) : null;
        if (error.IsAny(NoFlashbackRight))
        {
            if (tables is not null)
            {
                return TextFormat.Format(DataText.TimeTravelNoFlashbackRightAmong, tables);
            }

            return TextFormat.Format(timeTravel ? DataText.TimeTravelNoFlashbackRight : DataText.DiffNoFlashbackRight, OracleIdentifier.Qualify(table.Owner, table.Name));
        }

        if (error.IsAny(UndoTooShort))
        {
            return TextFormat.Format(timeTravel ? DataText.TimeTravelUndoTooShort : DataText.DiffUndoTooShort, startedAt.LocalDateTime);
        }

        return error.IsAny(TableChanged)
            ? tables is not null ? TextFormat.Format(DataText.TimeTravelTableChangedAmong, tables)
            : timeTravel ? DataText.TimeTravelTableChanged : DataText.DiffTableChanged
            : null;
    }

    /// <summary>
    /// The message for a time that cannot be turned into an SCN (WP-78): too far back for the database's mapping (ORA-08180);
    /// null for any other error.
    /// </summary>
    public static string? ExplainPoint(DatabaseException error, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.IsAny(UndoTooShort) ? TextFormat.Format(DataText.TimeTooFarBack, at.LocalDateTime) : null;
    }

    /// <summary>The message for the history of a row (WP-124) that could not be read for any period; null for any other error.</summary>
    public static string? ExplainHistory(DatabaseException error, TableRef table)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(table);
        return error.IsAny(NoFlashbackRight) ? TextFormat.Format(DataText.TimeTravelNoFlashbackRight, OracleIdentifier.Qualify(table.Owner, table.Name))
            : error.IsAny(UndoTooShort) ? DataText.HistoryUndoTooShort
            : error.IsAny(TableChanged) ? DataText.HistoryTableChanged
            : error.IsAny(NoVersions) ? DataText.HistoryNoVersions
            : null;
    }
}
