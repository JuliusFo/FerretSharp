using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// Loads the structure of the tables a tab's relation filters go over (WP-80) into <see cref="TableTab.Related"/>, before a
/// statement needs it: when the tab loads its own, on "Apply" and F5, and when the user adds a step.
/// </summary>
public static class RelatedTableLoader
{
    /// <summary>
    /// The tables of the relation filters among <paramref name="filters"/>, each once; not those of a path the connection has no
    /// relationship for, where <paramref name="relations"/> says so (a link's: it comes disabled).
    /// </summary>
    public static IReadOnlyList<TableRef> TablesOf(TableRef root, IEnumerable<FilterCondition> filters, RelationLookup? relations = null) =>
        [.. filters.Select(f => f.Relation).OfType<RelationFilter>()
            .Where(r => relations is null || relations.Unknown(r, root) is null)
            .SelectMany(r => r.TablesFor(root)).Distinct()];

    /// <summary>
    /// Reads the tables through the schema's cache, one after the other (they share the explorer session). A table that cannot be
    /// read is left out: the filter then names it (<see cref="QueryBuilder.RelationProblem"/>), the tab itself still opens. A lost
    /// connection or a cancellation goes to the caller.
    /// </summary>
    /// <returns>The error of the first table that could not be read, for the log.</returns>
    public static async Task<DatabaseException?> LoadAsync(ActiveConnection active, TableTab tab, IEnumerable<TableRef> tables)
    {
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(tab);
        DatabaseException? failure = null;
        foreach (var table in tables)
        {
            if (active.Schema is not { } schema)
            {
                break;
            }

            try
            {
                tab.UseRelated(await schema.GetDetailsAsync(FkTargets.SummaryOf(active, table), CancellationToken.None));
            }
            catch (DatabaseException ex) when (!ex.IsConnectionLost)
            {
                failure ??= ex;
            }
        }

        return failure;
    }

    /// <summary>The tab shows or edits a relation filter; without one there is nothing to load.</summary>
    public static bool Needed(TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return tab.Filter.Relations.Any() || tab.AppliedFilters.Any(f => f.Relation is not null);
    }

    /// <summary>The tables of what the tab shows and of what is edited in its filter bar.</summary>
    public static Task<DatabaseException?> LoadAsync(ActiveConnection active, TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        // A link's paths are checked against this connection first; a restored tab's were known, its C# model may still be loading.
        var relations = tab.FitToStructure && active.Schema is { } schema ? RelationLookup.Of(schema) : null;
        return LoadAsync(active, tab, TablesOf(tab.Table.Ref, tab.AppliedFilters.Concat(tab.EditedFilters()), relations));
    }
}
