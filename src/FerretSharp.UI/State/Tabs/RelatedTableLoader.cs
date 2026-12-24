using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What <see cref="RelatedTableLoader.ReadAsync"/> read, to be handed to the tab on the UI thread.</summary>
/// <param name="Failures">The tables that could not be read, with the error; null for one the database does not have or show.</param>
public sealed record RelatedRead(IReadOnlyList<TableDetails> Tables, IReadOnlyList<(TableRef Table, DatabaseException? Error)> Failures)
{
    public static readonly RelatedRead Nothing = new([], []);
}

/// <summary>
/// Loads the structure of the tables a tab's relation filters go over (WP-80) into <see cref="TableTab.Related"/>, before a
/// statement needs it: when the tab loads its own, on "Apply" and F5, and when the user adds a step. The tab's state is only
/// touched on the UI thread: the reads run on the pool, and two filters load at the same time (code review WP-80, 3).
/// </summary>
public static class RelatedTableLoader
{
    /// <summary>
    /// The tables of the relation filters among <paramref name="filters"/> that filter, each once; not those of a path the
    /// connection has no relationship for, where <paramref name="relations"/> says so (a link's: it comes disabled).
    /// </summary>
    public static IReadOnlyList<TableRef> TablesOf(TableRef root, IReadOnlyList<FilterCondition> filters, RelationLookup? relations = null) =>
        [.. FilterGroups.Active(filters).Select(f => f.Relation).OfType<RelationFilter>()
            .Where(r => relations is null || relations.Unknown(r, root) is null)
            .SelectMany(r => r.TablesFor(root)).Distinct()];

    /// <summary>
    /// The tables of what the tab shows and of what is edited in its filter bar that it does not hold as the schema has them now:
    /// never loaded, or the schema was read again since. None while a SQL condition filters the grid, which needs no structure –
    /// except with <paramref name="filterRows"/>, on the way back to the filter bar.
    /// </summary>
    public static IReadOnlyList<TableRef> Outdated(ActiveConnection active, TableTab tab, bool filterRows = false)
    {
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(tab);
        if (active.Schema is not { } schema || !filterRows && tab.SqlCondition?.Applied is not null)
        {
            return [];
        }

        // A link's paths are checked against this connection first; a restored tab's were known, its C# model may still be loading.
        var relations = tab.FitToStructure ? RelationLookup.Of(schema) : null;
        return [.. TablesOf(tab.Table.Ref, tab.AppliedFilters, relations).Union(TablesOf(tab.Table.Ref, tab.EditedFilters(), relations))
            .Where(t => tab.Related.DetailsOf(t) is not { } held || !ReferenceEquals(schema.TryGetLoadedDetails(t), held))];
    }

    /// <summary>
    /// Reads the tables through the schema's cache, one after the other (they share the explorer session). A table that cannot be
    /// read is among the failures and does not keep the others out. A lost connection or a cancellation goes to the caller.
    /// </summary>
    public static async Task<RelatedRead> ReadAsync(ActiveConnection active, IReadOnlyList<TableRef> tables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(tables);
        var read = new List<TableDetails>();
        var failures = new List<(TableRef, DatabaseException?)>();
        foreach (var table in tables)
        {
            if (active.Schema is not { } schema)
            {
                break;
            }

            try
            {
                var summary = FkTargets.SummaryOf(active, table);
                var held = schema.TryGetLoadedDetails(table) is not null;
                var details = await schema.GetDetailsAsync(summary, cancellationToken);
                if (held && details.Columns.Count == 0)
                {
                    details = await schema.RereadDetailsAsync(summary, cancellationToken); // the right may have been granted since (N6)
                }

                if (details.Columns.Count > 0)
                {
                    read.Add(details);
                }
                else
                {
                    failures.Add((table, null)); // the dictionary answers for a table that is gone or not visible with no column
                }
            }
            catch (DatabaseException ex) when (!ex.IsConnectionLost)
            {
                failures.Add((table, ex));
            }
        }

        return new(read, failures);
    }

    /// <summary>Hands what was read to the tab (UI thread). A table that is gone is forgotten: the filter over it names it.</summary>
    public static void Use(TableTab tab, RelatedRead read)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(read);
        foreach (var details in read.Tables)
        {
            tab.UseRelated(details);
        }

        foreach (var (table, _) in read.Failures.Where(f => f.Error is null))
        {
            tab.ForgetRelated(table);
        }
    }

    /// <summary>
    /// Loads what is outdated before the tab reads (UI thread); at once done if nothing is, as nearly always. False if the wait was
    /// cancelled or the connection was lost: there is nothing to read then.
    /// </summary>
    public static Task<bool> EnsureAsync(ShellState shell, ILogger logger, ActiveConnection active, TableTab tab, CancellationToken cancellationToken) =>
        EnsureAsync(shell, logger, active, tab, Outdated(active, tab), cancellationToken);

    /// <inheritdoc cref="EnsureAsync(ShellState, ILogger, ActiveConnection, TableTab, CancellationToken)"/>
    public static async Task<bool> EnsureAsync(
        ShellState shell, ILogger logger, ActiveConnection active, TableTab tab, IReadOnlyList<TableRef> tables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (tables.Count == 0)
        {
            return true;
        }

        var result = await shell.RunDbAsync(logger, active, () => ReadAsync(active, tables, cancellationToken), cancellationToken);
        if (result.Value is not { } read)
        {
            shell.ShowFailure(result); // a cancel says nothing
            return false;
        }

        Use(tab, read);
        Log(logger, tab, read);
        return true;
    }

    /// <summary>Which tables could not be read, for the log: names and codes only.</summary>
    public static void Log(ILogger logger, TableTab tab, RelatedRead read)
    {
        foreach (var (table, error) in read.Failures)
        {
            logger.LogWarning("Structure of {Related} for a relation filter of {Table} could not be read: {Error}", table, tab.Table.Ref, error?.ErrorCode ?? "no columns");
        }
    }

    /// <summary>Why a table could not be read, as the filter shows it.</summary>
    public static string Text(ActiveConnection active, (TableRef Table, DatabaseException? Error) failure) => failure.Error is { } error
        ? TextFormat.Format(GridText.Relation_LoadFailed, FkTargets.Label(active, failure.Table), error.Display)
        : TextFormat.Format(GridText.Relation_NotReadable, FkTargets.Label(active, failure.Table));
}
