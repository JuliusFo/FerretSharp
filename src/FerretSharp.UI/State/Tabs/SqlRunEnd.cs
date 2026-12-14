using FerretSharp.Core.Query;

namespace FerretSharp.UI.State;

/// <summary>
/// What a run of the SQL editor leaves behind once it ends (WP-94, WP-100): whether something was written or the schema
/// changed, so open tabs and the schema follow (<c>StatementRunner.FinishAsync</c>).
/// </summary>
/// <param name="Wrote">DML changed rows, or a PL/SQL block ran (as far as anyone can tell it wrote) or ended the transaction before it failed.</param>
/// <param name="SchemaChanged">DDL ran: the notice says it stays, also when the script stopped after it.</param>
/// <param name="ReloadSchema">
/// The schema is reloaded: DDL ran, or a block ended the transaction – it may have done so with DDL (<c>EXECUTE IMMEDIATE</c>),
/// and open tabs would read with columns that are gone (review WP-94, 4).
/// </param>
public readonly record struct SqlRunEnd(bool Wrote, bool SchemaChanged, bool ReloadSchema)
{
    /// <param name="results">The statements that ran, in order.</param>
    /// <param name="unfinished">
    /// The statement that was running when an exception no outcome caught left the run (a bug, the editor gone – WP-100);
    /// null if the run ended normally. It has no result, so it counts as having done what its kind can do: DML or PL/SQL
    /// may have written, DDL or PL/SQL may have changed the schema.
    /// </param>
    public static SqlRunEnd Of(IReadOnlyList<SqlRun> results, SqlStatementInfo? unfinished = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        var wrote = results.Any(r => r.Changed is not null || (r.Info.IsPlSql && (r.Error is null || r.TransactionEnded)));
        var schemaChanged = results.Any(r => r.SchemaChanged);
        var reloadSchema = schemaChanged || results.Any(r => r.TransactionEnded);
        if (unfinished is { IsQuery: false } info)
        {
            wrote |= info.Writes;
            reloadSchema |= info.IsDdl || info.IsPlSql;
        }

        return new SqlRunEnd(wrote, schemaChanged, reloadSchema);
    }
}
