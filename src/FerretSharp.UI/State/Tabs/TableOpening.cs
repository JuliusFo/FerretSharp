using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>
/// How a newly opened table tab starts when nothing asks for a view (settings "View when opening" and "Load rows"): the
/// explorer, the command palette, the diagrams. An FK jump, a link, a duplicate and a restored tab bring their own.
/// </summary>
public static class TableOpening
{
    /// <summary>
    /// The setting's view, or the view chosen last if the setting says so; one this version does not know (a number written
    /// by hand) is the data.
    /// </summary>
    public static TabMode View(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var view = settings.OpenLastView ? settings.LastView : settings.OpenView;
        return Enum.IsDefined(view) ? view : TabMode.Data;
    }

    /// <summary>
    /// The settings with <paramref name="chosen"/> as the view chosen last – the user picked it at a tab's view switch. Null
    /// if there is nothing to save: the setting does not open the last view, or it is that view already.
    /// </summary>
    public static AppSettings? Chosen(AppSettings settings, TabMode chosen)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.OpenLastView && settings.LastView != chosen ? settings with { LastView = chosen } : null;
    }

    /// <summary>The rows of a new tab wait until the user asks for them.</summary>
    public static bool DefersRows(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LoadRows == RowLoadMode.OnRequest;
    }

    /// <summary>
    /// A new tab without filter rows starts in SQL mode (setting "Filter starts with", WP-79). Never a time travel tab: it has
    /// no SQL mode (decision of the user). A value this version does not know is the filter bar.
    /// </summary>
    public static bool StartsWithCondition(AppSettings settings, bool timeTravel)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.FilterStart == FilterStart.SqlCondition && !timeTravel;
    }

    /// <summary>
    /// The view a tab opened on the setting's view shows: "Usage" needs a linked C# project (without one there is no code to
    /// search and the view switch has no such view), else the data.
    /// </summary>
    public static TabMode Shown(TabMode view, bool codeLinked) => view == TabMode.Usage && !codeLinked ? TabMode.Data : view;
}
