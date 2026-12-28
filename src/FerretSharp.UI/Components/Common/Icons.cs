using FerretSharp.Core.Schema;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.Components;

/// <summary>
/// Small inline SVG icons; they inherit the text color via <c>currentColor</c>. The shapes are taken unchanged from
/// Lucide (<c>lucide-static</c> 1.55.0, ISC, see <c>wwwroot/lib/lucide</c>) – the Lucide name stands in each summary.
/// A new icon comes from the same set (ADR 0035).
/// </summary>
internal static class Icons
{
    /// <summary>Lucide <c>search</c>.</summary>
    public static readonly MarkupString Search = Svg(
        """<path d="m21 21-4.34-4.34"/><circle cx="11" cy="11" r="8"/>""");

    /// <summary>Lucide <c>x</c>: closes a dialog, panel or tab, removes an entry, clears a search field.</summary>
    public static readonly MarkupString Close = Svg(
        """<path d="M18 6 6 18"/><path d="m6 6 12 12"/>""");

    /// <summary>Lucide <c>ellipsis</c>: a menu of more actions.</summary>
    public static readonly MarkupString More = Svg(
        """<circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/><circle cx="5" cy="12" r="1"/>""");

    /// <summary>Lucide <c>chevron-down</c>: opens a menu, an open group (turned by <c>.chev.closed</c> when folded); the next row of the form, the next statement in the server load dialog.</summary>
    public static readonly MarkupString ChevronDown = Svg(
        """<path d="m6 9 6 6 6-6"/>""");

    /// <summary>Lucide <c>chevron-right</c>: a folded node of a tree.</summary>
    public static readonly MarkupString ChevronRight = Svg(
        """<path d="m9 18 6-6-6-6"/>""");

    /// <summary>Lucide <c>chevrons-left</c>: expand a diagram to the left, towards the parents.</summary>
    public static readonly MarkupString ChevronsLeft = Svg(
        """<path d="m11 17-5-5 5-5"/><path d="m18 17-5-5 5-5"/>""");

    /// <summary>Lucide <c>chevrons-right</c>: expand a diagram to the right, towards the children.</summary>
    public static readonly MarkupString ChevronsRight = Svg(
        """<path d="m6 17 5-5-5-5"/><path d="m13 17 5-5-5-5"/>""");

    /// <summary>Lucide <c>arrow-up</c>: move an entry up.</summary>
    public static readonly MarkupString ArrowUp = Svg(
        """<path d="m5 12 7-7 7 7"/><path d="M12 19V5"/>""");

    /// <summary>Lucide <c>arrow-down</c>: move an entry down.</summary>
    public static readonly MarkupString ArrowDown = Svg(
        """<path d="M12 5v14"/><path d="m19 12-7 7-7-7"/>""");

    /// <summary>Lucide <c>arrow-up-narrow-wide</c>: sort a column ascending (column menus).</summary>
    public static readonly MarkupString SortAscending = Svg(
        """<path d="m3 8 4-4 4 4"/><path d="M7 4v16"/><path d="M11 12h4"/><path d="M11 16h7"/><path d="M11 20h10"/>""");

    /// <summary>Lucide <c>arrow-down-wide-narrow</c>: sort a column descending (column menus).</summary>
    public static readonly MarkupString SortDescending = Svg(
        """<path d="m3 16 4 4 4-4"/><path d="M7 20V4"/><path d="M11 4h10"/><path d="M11 8h7"/><path d="M11 12h4"/>""");

    /// <summary>Lucide <c>arrow-left</c>: back, a foreign key pointing here.</summary>
    public static readonly MarkupString ArrowLeft = Svg(
        """<path d="m12 19-7-7 7-7"/><path d="M19 12H5"/>""");

    /// <summary>Lucide <c>arrow-right</c>: forward, the target of a foreign key or synonym, a new value.</summary>
    public static readonly MarkupString ArrowRight = Svg(
        """<path d="M5 12h14"/><path d="m12 5 7 7-7 7"/>""");

    /// <summary>Lucide <c>minus</c>: remove a filter row (beside <see cref="Plus"/>).</summary>
    public static readonly MarkupString Minus = Svg(
        """<path d="M5 12h14"/>""");

    /// <summary>Lucide <c>zoom-in</c>: zoom into a diagram.</summary>
    public static readonly MarkupString ZoomIn = Svg(
        """<circle cx="11" cy="11" r="8"/><line x1="21" x2="16.65" y1="21" y2="16.65"/><line x1="11" x2="11" y1="8" y2="14"/><line x1="8" x2="14" y1="11" y2="11"/>""");

    /// <summary>Lucide <c>zoom-out</c>: zoom out of a diagram.</summary>
    public static readonly MarkupString ZoomOut = Svg(
        """<circle cx="11" cy="11" r="8"/><line x1="21" x2="16.65" y1="21" y2="16.65"/><line x1="8" x2="14" y1="11" y2="11"/>""");

    /// <summary>Lucide <c>maximize-2</c>: a panel takes the whole view (the dock of "Build query", WP-97).</summary>
    public static readonly MarkupString Maximize = Svg(
        """<path d="M15 3h6v6"/><path d="m21 3-7 7"/><path d="m3 21 7-7"/><path d="M9 21H3v-6"/>""");

    /// <summary>Lucide <c>minimize-2</c>: a maximized panel back to its size (beside <see cref="Maximize"/>).</summary>
    public static readonly MarkupString Minimize = Svg(
        """<path d="m14 10 7-7"/><path d="M20 10h-6V4"/><path d="m3 21 7-7"/><path d="M4 14h6v6"/>""");

    /// <summary>Lucide <c>grip-vertical</c>: the handle a filter row is dragged by.</summary>
    public static readonly MarkupString Grip = Svg(
        """<circle cx="9" cy="12" r="1"/><circle cx="9" cy="5" r="1"/><circle cx="9" cy="19" r="1"/><circle cx="15" cy="12" r="1"/><circle cx="15" cy="5" r="1"/><circle cx="15" cy="19" r="1"/>""");

    /// <summary>Lucide <c>lock</c>: a connection that is imported read-only.</summary>
    public static readonly MarkupString Locked = Svg(
        """<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>""");

    /// <summary>Lucide <c>circle-question-mark</c>: the help on a topic (WP-89, SQL scripts), in the dock since WP-92.</summary>
    public static readonly MarkupString Help = Svg(
        """<circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>""");

    /// <summary>Lucide <c>info</c>: more about a view in its tooltip.</summary>
    public static readonly MarkupString Info = Svg(
        """<circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>""");

    /// <summary>Lucide <c>chevron-up</c>: the previous row of the form, the previous statement in the server load dialog.</summary>
    public static readonly MarkupString ChevronUp = Svg(
        """<path d="m18 15-6-6-6 6"/>""");

    /// <summary>Lucide <c>undo-2</c>: undo a change, take back a drop in the designer.</summary>
    public static readonly MarkupString Undo = Svg(
        """<path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5a5.5 5.5 0 0 1-5.5 5.5H11"/>""");

    /// <summary>Lucide <c>redo-2</c>: redo a change.</summary>
    public static readonly MarkupString Redo = Svg(
        """<path d="m15 14 5-5-5-5"/><path d="M20 9H9.5A5.5 5.5 0 0 0 4 14.5A5.5 5.5 0 0 0 9.5 20H13"/>""");

    /// <summary>Lucide <c>pencil</c>: rename.</summary>
    public static readonly MarkupString Rename = Svg(
        """<path d="M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497z"/><path d="m15 5 4 4"/>""");

    /// <summary>Lucide <c>circle</c>: foreign keys without a value (NULL), folded in the cell menu.</summary>
    public static readonly MarkupString Empty = Svg(
        """<circle cx="12" cy="12" r="10"/>""");

    /// <summary>Lucide <c>locate</c>: show a changed row in its tab.</summary>
    public static readonly MarkupString ShowRow = Svg(
        """<line x1="2" x2="5" y1="12" y2="12"/><line x1="19" x2="22" y1="12" y2="12"/><line x1="12" x2="12" y1="2" y2="5"/><line x1="12" x2="12" y1="19" y2="22"/><circle cx="12" cy="12" r="7"/>""");

    /// <summary>Lucide <c>play</c>: run the statement at the cursor, the LINQ query.</summary>
    public static readonly MarkupString Run = Svg(
        """<path d="M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z"/>""");

    /// <summary>Lucide <c>fast-forward</c>: run the whole script.</summary>
    public static readonly MarkupString RunScript = Svg(
        """<path d="M12 6a2 2 0 0 1 3.414-1.414l6 6a2 2 0 0 1 0 2.828l-6 6A2 2 0 0 1 12 18z"/><path d="M2 6a2 2 0 0 1 3.414-1.414l6 6a2 2 0 0 1 0 2.828l-6 6A2 2 0 0 1 2 18z"/>""");

    /// <summary>Lucide <c>triangle-alert</c>: a warning before a line of text.</summary>
    public static readonly MarkupString Warning = Svg(
        """<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3"/><path d="M12 9v4"/><path d="M12 17h.01"/>""");

    /// <summary>Lucide <c>git-branch</c>: a work clone and its branch.</summary>
    public static readonly MarkupString Branch = Svg(
        """<path d="M15 6a9 9 0 0 0-9 9V3"/><circle cx="18" cy="6" r="3"/><circle cx="6" cy="18" r="3"/>""");

    /// <summary>Lucide <c>copy</c>: copy to the clipboard.</summary>
    public static readonly MarkupString Copy = Svg(
        """<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>""");

    /// <summary>Lucide <c>check</c>: done (copied).</summary>
    public static readonly MarkupString Check = Svg(
        """<path d="M20 6 9 17l-5-5"/>""");

    /// <summary>Lucide <c>table</c>.</summary>
    public static readonly MarkupString Table = Svg(
        """<path d="M12 3v18"/><rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 9h18"/><path d="M3 15h18"/>""");

    /// <summary>Lucide <c>eye</c>: a view; a watched tab (WP-109).</summary>
    public static readonly MarkupString View = Svg(
        """<path d="M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0"/><circle cx="12" cy="12" r="3"/>""");

    /// <summary>Lucide <c>layers</c>: a materialized view.</summary>
    public static readonly MarkupString MaterializedView = Svg(
        """<path d="M12.83 2.18a2 2 0 0 0-1.66 0L2.6 6.08a1 1 0 0 0 0 1.83l8.58 3.91a2 2 0 0 0 1.66 0l8.58-3.9a1 1 0 0 0 0-1.83z"/><path d="M2 12a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 12"/><path d="M2 17a1 1 0 0 0 .58.91l8.6 3.91a2 2 0 0 0 1.65 0l8.58-3.9A1 1 0 0 0 22 17"/>""");

    /// <summary>Lucide <c>refresh-cw</c>: reload (also: check a rollout target again, WP-105).</summary>
    public static readonly MarkupString Refresh = Svg(
        """<path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/><path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/><path d="M8 16H3v5"/>""");

    /// <summary>Lucide <c>plus</c>: add something (new table in the explorer).</summary>
    public static readonly MarkupString Plus = Svg(
        """<path d="M5 12h14"/><path d="M12 5v14"/>""");

    /// <summary>Lucide <c>house</c>: all connections.</summary>
    public static readonly MarkupString Home = Svg(
        """<path d="M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8"/><path d="M3 10a2 2 0 0 1 .709-1.528l7-6a2 2 0 0 1 2.582 0l7 6A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>""");

    /// <summary>Lucide <c>sliders-horizontal</c>: the settings.</summary>
    public static readonly MarkupString Settings = Svg(
        """<path d="M10 5H3"/><path d="M12 19H3"/><path d="M14 3v4"/><path d="M16 17v4"/><path d="M21 12h-9"/><path d="M21 19h-5"/><path d="M21 5h-7"/><path d="M8 10v4"/><path d="M8 12H3"/>""");

    /// <summary>Lucide <c>code</c>: the LINQ console, show the SQL.</summary>
    public static readonly MarkupString Code = Svg(
        """<path d="m16 18 6-6-6-6"/><path d="m8 6-6 6 6 6"/>""");

    /// <summary>Lucide <c>database</c>: the SQL editor (WP-17).</summary>
    public static readonly MarkupString Database = Svg(
        """<ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M3 5V19A9 3 0 0 0 21 19V5"/><path d="M3 12A9 3 0 0 0 21 12"/>""");

    /// <summary>Lucide <c>file-diff</c>: the schema comparison (WP-20), whose result is a DDL script; also the changes since the last visit (WP-47), a comparison of the schema with what was seen.</summary>
    public static readonly MarkupString SchemaCompare = Svg(
        """<path d="M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z"/><path d="M9 10h6"/><path d="M12 13V7"/><path d="M9 17h6"/>""");

    /// <summary>Lucide <c>clipboard-check</c>: the report of how C# model and database fit (WP-72).</summary>
    public static readonly MarkupString Report = Svg(
        """<rect width="8" height="4" x="8" y="2" rx="1" ry="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><path d="m9 14 2 2 4-4"/>""");

    /// <summary>Lucide <c>history</c>: the data diff of a workspace since its start point (WP-44).</summary>
    public static readonly MarkupString DataDiff = Svg(
        """<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l4 2"/>""");

    /// <summary>Lucide <c>calendar-clock</c>: the history of one row (WP-124), its versions with their times.</summary>
    public static readonly MarkupString RowHistory = Svg(
        """<path d="M16 14v2.2l1.6 1"/><path d="M16 2v3"/><path d="M21 7.338V5a2 2 0 00-2-2H5a2 2 0 00-2 2v14a2 2 0 002 2h2.338"/><path d="M3 9h5.859"/><path d="M8 2v3"/><circle cx="16" cy="16" r="6"/>""");

    /// <summary>Lucide <c>rewind</c>: a table as it was at an earlier time (time travel, WP-78) – its tab, banner and menu entry.</summary>
    public static readonly MarkupString TimeTravel = Svg(
        """<path d="M12 6a2 2 0 0 0-3.414-1.414l-6 6a2 2 0 0 0 0 2.828l6 6A2 2 0 0 0 12 18z"/><path d="M22 6a2 2 0 0 0-3.414-1.414l-6 6a2 2 0 0 0 0 2.828l6 6A2 2 0 0 0 22 18z"/>""");

    /// <summary>
    /// Lucide <c>footprints</c>: a linked tab that follows the focused row of another tab (WP-113) – its mark in the tab bar,
    /// its bar, and "Open linked" beside an FK jump.
    /// </summary>
    public static readonly MarkupString LinkedTab = Svg(
        """<path d="M4 16v-2.38C4 11.5 2.97 10.5 3 8c.03-2.72 1.49-6 4.5-6C9.37 2 10 3.8 10 5.5c0 3.11-2 5.66-2 8.68V16a2 2 0 1 1-4 0Z"/><path d="M20 20v-2.38c0-2.12 1.03-3.12 1-5.62-.03-2.72-1.49-6-4.5-6C14.63 6 14 7.8 14 9.5c0 3.11 2 5.66 2 8.68V20a2 2 0 1 0 4 0Z"/><path d="M16 17h4"/><path d="M4 13h4"/>""");

    /// <summary>Lucide <c>git-compare</c>: compare the selected rows (WP-61).</summary>
    public static readonly MarkupString CompareRows = Svg(
        """<circle cx="18" cy="18" r="3"/><circle cx="6" cy="6" r="3"/><path d="M13 6h3a2 2 0 0 1 2 2v7"/><path d="M11 18H8a2 2 0 0 1-2-2V9"/>""");

    /// <summary>Lucide <c>activity</c>: the statements of a running app (WP-33).</summary>
    public static readonly MarkupString Pulse = Svg(
        """<path d="M22 12h-2.48a2 2 0 0 0-1.93 1.46l-2.35 8.36a.25.25 0 0 1-.48 0L9.24 2.18a.25.25 0 0 0-.48 0l-2.35 8.36A2 2 0 0 1 4.49 12H2"/>""");

    /// <summary>Lucide <c>gauge</c>: the load of the database server and its top statements (WP-75).</summary>
    public static readonly MarkupString Gauge = Svg(
        """<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>""");

    /// <summary>Lucide <c>pin</c>: a pinned tab (WP-34), a pinned column, a pinned workspace (WP-39).</summary>
    public static readonly MarkupString Pin = Svg(
        """<path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>""");

    /// <summary>Lucide <c>workflow</c>: a record diagram (WP-60).</summary>
    public static readonly MarkupString Records = Svg(
        """<rect width="8" height="8" x="3" y="3" rx="2"/><path d="M7 11v4a2 2 0 0 0 2 2h4"/><rect width="8" height="8" x="13" y="13" rx="2"/>""");

    /// <summary>Lucide <c>signpost</c>: the synonyms of the schema (WP-68).</summary>
    public static readonly MarkupString Synonyms = Svg(
        """<path d="M12 13v8"/><path d="M12 3v3"/><path d="M2.354 10.354a1.207 1.207 0 0 1 0-1.708l2.06-2.06A2 2 0 0 1 5.828 6h12.344a2 2 0 0 1 1.414.586l2.06 2.06a1.207 1.207 0 0 1 0 1.708l-2.06 2.06a2 2 0 0 1-1.414.586H5.828a2 2 0 0 1-1.414-.586z"/>""");

    /// <summary>Lucide <c>key-round</c>: the object privileges of the schema (WP-71).</summary>
    public static readonly MarkupString Grants = Svg(
        """<path d="M2.586 17.414A2 2 0 0 0 2 18.828V21a1 1 0 0 0 1 1h3a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h1a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h.172a2 2 0 0 0 1.414-.586l.814-.814a6.5 6.5 0 1 0-4-4z"/><circle cx="16.5" cy="7.5" r=".5" fill="currentColor"/>""");

    /// <summary>Lucide <c>braces</c>: copy a value as C# (WP-61, quick bar of the cell menu).</summary>
    public static readonly MarkupString Braces = Svg(
        """<path d="M8 3H7a2 2 0 0 0-2 2v5a2 2 0 0 1-2 2 2 2 0 0 1 2 2v5c0 1.1.9 2 2 2h1"/><path d="M16 21h1a2 2 0 0 0 2-2v-5c0-1.1.9-2 2-2a2 2 0 0 1-2-2V5a2 2 0 0 0-2-2h-1"/>""");

    /// <summary>Lucide <c>file-text</c>: open the whole content of a LOB (WP-61).</summary>
    public static readonly MarkupString Document = Svg(
        """<path d="M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z"/><path d="M14 2v5a1 1 0 0 0 1 1h5"/><path d="M10 9H8"/><path d="M16 13H8"/><path d="M16 17H8"/>""");

    /// <summary>Lucide <c>notebook-text</c>: the row as a form (WP-61), its button in the dock's bar (WP-92).</summary>
    public static readonly MarkupString Form = Svg(
        """<path d="M2 6h4"/><path d="M2 10h4"/><path d="M2 14h4"/><path d="M2 18h4"/><rect width="16" height="20" x="4" y="2" rx="2"/><path d="M9.5 8h5"/><path d="M9.5 12H16"/><path d="M9.5 16H14"/>""");

    /// <summary>Lucide <c>scan-search</c>: the column inspector in the dock (WP-92).</summary>
    public static readonly MarkupString Inspector = Svg(
        """<path d="M3 7V5a2 2 0 0 1 2-2h2"/><path d="M17 3h2a2 2 0 0 1 2 2v2"/><path d="M21 17v2a2 2 0 0 1-2 2h-2"/><path d="M7 21H5a2 2 0 0 1-2-2v-2"/><circle cx="12" cy="12" r="3"/><path d="m16 16-1.9-1.9"/>""");

    /// <summary>Lucide <c>layout-list</c>: the workspace overview in the dock (WP-39).</summary>
    public static readonly MarkupString WorkspaceOverview = Svg(
        """<rect width="7" height="7" x="3" y="3" rx="1"/><rect width="7" height="7" x="3" y="14" rx="1"/><path d="M14 4h7"/><path d="M14 9h7"/><path d="M14 15h7"/><path d="M14 20h7"/>""");

    /// <summary>Lucide <c>bot</c>: agents over MCP – their calls in the dock, the chip in the status bar, their settings section (WP-99), a tab an agent opened (M3).</summary>
    public static readonly MarkupString Agents = Svg(
        """<path d="M12 8V4H8"/><rect width="16" height="12" x="4" y="8" rx="2"/><path d="M2 14h2"/><path d="M20 14h2"/><path d="M15 13v2"/><path d="M9 13v2"/>""");

    /// <summary>Lucide <c>bell</c>: the last notices of the app, in the status bar (WP-110).</summary>
    public static readonly MarkupString Notices = Svg(
        """<path d="M10.268 21a2 2 0 0 0 3.464 0"/><path d="M3.262 15.326A1 1 0 0 0 4 17h16a1 1 0 0 0 .74-1.673C19.41 13.956 18 12.499 18 8A6 6 0 0 0 6 8c0 4.499-1.411 5.956-2.738 7.326"/>""");

    /// <summary>Lucide <c>list-checks</c>: the open changes of the workspace in the dock (WP-30, WP-92).</summary>
    public static readonly MarkupString OpenChanges = Svg(
        """<path d="M13 5h8"/><path d="M13 12h8"/><path d="M13 19h8"/><path d="m3 17 2 2 4-4"/><path d="m3 7 2 2 4-4"/>""");

    /// <summary>Lucide <c>arrow-right-left</c>: copy rows into another connection (WP-61).</summary>
    public static readonly MarkupString Transfer = Svg(
        """<path d="m16 3 4 4-4 4"/><path d="M20 7H4"/><path d="m8 21-4-4 4-4"/><path d="M4 17h16"/>""");

    /// <summary>Lucide <c>link</c>: copy a link to the selected rows (WP-61).</summary>
    public static readonly MarkupString Link = Svg(
        """<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>""");

    /// <summary>Lucide <c>camera</c>: a result of the SQL editor kept with its rows (WP-81), keeping one.</summary>
    public static readonly MarkupString Camera = Svg(
        """<path d="M13.997 4a2 2 0 0 1 1.76 1.05l.486.9A2 2 0 0 0 18.003 7H20a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2h1.997a2 2 0 0 0 1.759-1.048l.489-.904A2 2 0 0 1 10.004 4z"/><circle cx="12" cy="13" r="3"/>""");

    /// <summary>Lucide <c>bookmark</c>: copy a link to the view with its filters (WP-61).</summary>
    public static readonly MarkupString LinkView = Svg(
        """<path d="M17 3a2 2 0 0 1 2 2v15a1 1 0 0 1-1.496.868l-4.512-2.578a2 2 0 0 0-1.984 0l-4.512 2.578A1 1 0 0 1 5 20V5a2 2 0 0 1 2-2z"/>""");

    /// <summary>Lucide <c>download</c>: save as a file (WP-61, export matrix).</summary>
    public static readonly MarkupString Download = Svg(
        """<path d="M12 15V3"/><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m7 10 5 5 5-5"/>""");

    /// <summary>
    /// Lucide <c>columns-3</c> with its middle column filled: select the whole column (WP-61). The fill is ours; without it
    /// the icon reads as a layout switch.
    /// </summary>
    public static readonly MarkupString SelectColumn = Svg(
        """<rect width="6" height="18" x="9" y="3" fill="currentColor" stroke="none" opacity=".35"/><rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/><path d="M15 3v18"/>""");

    /// <summary>Lucide <c>star</c>: the table's display column (WP-61), the settings section of the display columns.</summary>
    public static readonly MarkupString Star = Svg(
        """<path d="M11.525 2.295a.53.53 0 0 1 .95 0l2.31 4.679a2.123 2.123 0 0 0 1.595 1.16l5.166.756a.53.53 0 0 1 .294.904l-3.736 3.638a2.123 2.123 0 0 0-.611 1.878l.882 5.14a.53.53 0 0 1-.771.56l-4.618-2.428a2.122 2.122 0 0 0-1.973 0L6.396 21.01a.53.53 0 0 1-.77-.56l.881-5.139a2.122 2.122 0 0 0-.611-1.879L2.16 9.795a.53.53 0 0 1 .294-.906l5.165-.755a2.122 2.122 0 0 0 1.597-1.16z"/>""");

    /// <summary>
    /// Lucide <c>heart</c>: a favorite of the explorer (WP-91) – outlined to mark one, filled (<c>.fav-on</c> in the
    /// stylesheet) for one that is. Not <c>bookmark</c>: that is the link to a view (<see cref="LinkView"/>).
    /// </summary>
    public static readonly MarkupString Favorite = Svg(
        """<path d="M2 9.5a5.5 5.5 0 0 1 9.591-3.676.56.56 0 0 0 .818 0A5.49 5.49 0 0 1 22 9.5c0 2.29-1.5 4-3 5.5l-5.492 5.313a2 2 0 0 1-3 .019L5 15c-1.5-1.5-3-3.2-3-5.5"/>""");

    /// <summary>Lucide <c>lock-open</c>: a workspace unlocked for writing (WP-10).</summary>
    public static readonly MarkupString Unlocked = Svg(
        """<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 9.9-1"/>""");

    public static MarkupString For(TableKind kind) => kind switch
    {
        TableKind.View => View,
        TableKind.MaterializedView => MaterializedView,
        _ => Table,
    };

    /// <summary>Lucide <c>package</c>: a PL/SQL package (WP-28).</summary>
    public static readonly MarkupString Package = Svg(
        """<path d="M11 21.73a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73z"/><path d="M12 22V12"/><polyline points="3.29 7 12 12 20.71 7"/><path d="m7.5 4.27 9 5.15"/>""");

    /// <summary>Lucide <c>scroll-text</c>: a SQL script of the library (WP-77: explorer, panel beside the SQL editor, the section of the settings).</summary>
    public static readonly MarkupString Script = Svg(
        """<path d="M15 12h-5"/><path d="M15 8h-5"/><path d="M19 17V5a2 2 0 0 0-2-2H4"/><path d="M8 21h12a2 2 0 0 0 2-2v-1a1 1 0 0 0-1-1H11a1 1 0 0 0-1 1v1a2 2 0 1 1-4 0V5a2 2 0 1 0-4 0v2a1 1 0 0 0 1 1h3"/>""");

    /// <summary>Lucide <c>folder</c>: a folder of scripts (WP-77).</summary>
    public static readonly MarkupString Folder = Svg(
        """<path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>""");

    /// <summary>Lucide <c>save</c>: save the SQL tab into its script file (WP-77).</summary>
    public static readonly MarkupString Save = Svg(
        """<path d="M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><path d="M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7"/><path d="M7 3v4a1 1 0 0 0 1 1h7"/>""");

    /// <summary>Lucide <c>square-play</c>: a stored procedure (beside <c>square-function</c>; <c>play</c> is Run).</summary>
    public static readonly MarkupString Procedure = Svg(
        """<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M9 9.003a1 1 0 0 1 1.517-.859l4.997 2.997a1 1 0 0 1 0 1.718l-4.997 2.997A1 1 0 0 1 9 14.996z"/>""");

    /// <summary>Lucide <c>square-function</c>: a stored function.</summary>
    public static readonly MarkupString Function = Svg(
        """<rect width="18" height="18" x="3" y="3" rx="2" ry="2"/><path d="M9 17c2 0 2.8-1 2.8-2.8V10c0-2 1-3.3 3.2-3"/><path d="M9 11.2h5.7"/>""");

    /// <summary>Lucide <c>zap</c>: a trigger.</summary>
    public static readonly MarkupString Trigger = Svg(
        """<path d="M15.914 4a1.5 1.5 0 00-2.474-1.561l-9 9A1.5 1.5 0 005.5 14h4.002a.5.5 0 01.471.666L8.086 20a1.5 1.5 0 002.475 1.56l9-9A1.5 1.5 0 0018.5 10h-3.997a.5.5 0 01-.472-.667z"/>""");

    /// <summary>Lucide <c>plug</c>: connect to a database (WP-66, connection menu).</summary>
    public static readonly MarkupString Connect = Svg(
        """<path d="M12 22v-5"/><path d="M15 8V2"/><path d="M17 8a1 1 0 0 1 1 1v4a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V9a1 1 0 0 1 1-1z"/><path d="M9 8V2"/>""");

    /// <summary>Lucide <c>unplug</c>: disconnect an open connection (WP-66).</summary>
    public static readonly MarkupString Disconnect = Svg(
        """<path d="m19 5 3-3"/><path d="m2 22 3-3"/><path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m12 6 6 6 2.3-2.3a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/>""");

    /// <summary>Lucide <c>square-pen</c>: edit something in its dialog (WP-66, a connection).</summary>
    public static readonly MarkupString Edit = Svg(
        """<path d="M12 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"/><path d="M18.375 2.625a1 1 0 0 1 3 3l-9.013 9.014a2 2 0 0 1-.853.505l-2.873.84a.5.5 0 0 1-.62-.62l.84-2.873a2 2 0 0 1 .506-.852z"/>""");

    /// <summary>Lucide <c>copy-plus</c>: duplicate (WP-66, a connection).</summary>
    public static readonly MarkupString Duplicate = Svg(
        """<line x1="15" x2="15" y1="12" y2="18"/><line x1="12" x2="18" y1="15" y2="15"/><rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>""");

    /// <summary>Lucide <c>palette</c>: the section "appearance" of the settings.</summary>
    public static readonly MarkupString Appearance = Svg(
        """<path d="M12 22a1 1 0 0 1 0-20 10 9 0 0 1 10 9 5 5 0 0 1-5 5h-2.25a1.75 1.75 0 0 0-1.4 2.8l.3.4a1.75 1.75 0 0 1-1.4 2.8z"/><circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/>""");

    /// <summary>Lucide <c>table-properties</c>: the section "data view" of the settings.</summary>
    public static readonly MarkupString DataView = Svg(
        """<path d="M15 3v18"/><rect width="18" height="18" x="3" y="3" rx="2"/><path d="M21 9H3"/><path d="M21 15H3"/>""");

    /// <summary>Lucide <c>file-code</c>: the section "C# model" of the settings.</summary>
    public static readonly MarkupString ClrModel = Svg(
        """<path d="M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z"/><path d="M14 2v5a1 1 0 0 0 1 1h5"/><path d="M10 12.5 8 15l2 2.5"/><path d="m14 12.5 2 2.5-2 2.5"/>""");

    /// <summary>Lucide <c>server</c>: the section "connection" of the settings.</summary>
    public static readonly MarkupString Connection = Svg(
        """<rect width="20" height="8" x="2" y="2" rx="2" ry="2"/><rect width="20" height="8" x="2" y="14" rx="2" ry="2"/><line x1="6" x2="6.01" y1="6" y2="6"/><line x1="6" x2="6.01" y1="18" y2="18"/>""");

    /// <summary>Lucide <c>file-clock</c>: the section "audit tables" of the settings.</summary>
    public static readonly MarkupString Audit = Svg(
        """<path d="M16 22h2a2 2 0 0 0 2-2V8a2.4 2.4 0 0 0-.706-1.706l-3.588-3.588A2.4 2.4 0 0 0 14 2H6a2 2 0 0 0-2 2v2.85"/><path d="M14 2v5a1 1 0 0 0 1 1h5"/><path d="M8 14v2.2l1.6 1"/><circle cx="8" cy="16" r="6"/>""");

    /// <summary>Lucide <c>circle-arrow-up</c>: the section "updates" of the settings.</summary>
    public static readonly MarkupString Updates = Svg(
        """<circle cx="12" cy="12" r="10"/><path d="m16 12-4-4-4 4"/><path d="M12 16V8"/>""");

    /// <summary>Lucide <c>stethoscope</c>: the section "diagnostics" of the settings.</summary>
    public static readonly MarkupString Diagnostics = Svg(
        """<path d="M11 2v2"/><path d="M5 2v2"/><path d="M5 3H4a2 2 0 0 0-2 2v4a6 6 0 0 0 12 0V5a2 2 0 0 0-2-2h-1"/><path d="M8 15a6 6 0 0 0 12 0v-3"/><circle cx="20" cy="10" r="2"/>""");

    /// <summary>Lucide <c>keyboard</c>: the section "shortcuts" of the settings.</summary>
    public static readonly MarkupString Shortcuts = Svg(
        """<path d="M10 8h.01"/><path d="M12 12h.01"/><path d="M14 8h.01"/><path d="M16 12h.01"/><path d="M18 8h.01"/><path d="M6 8h.01"/><path d="M7 16h10"/><path d="M8 12h.01"/><rect width="20" height="16" x="2" y="4" rx="2"/>""");

    /// <summary>
    /// The icon of a section in the list of the settings page. Display columns take <see cref="Star"/>, their icon in the
    /// column menu. Every section is named: a new one without an icon fails <c>IconsTests</c> instead of showing another's.
    /// </summary>
    public static MarkupString For(SettingsPart part) => part switch
    {
        SettingsPart.Appearance => Appearance,
        SettingsPart.DataView => DataView,
        SettingsPart.ClrModel => ClrModel,
        SettingsPart.Connection => Connection,
        SettingsPart.Audit => Audit,
        SettingsPart.DisplayColumns => Star,
        SettingsPart.Scripts => Script,
        SettingsPart.Agents => Agents,
        SettingsPart.Updates => Updates,
        SettingsPart.Diagnostics => Diagnostics,
        SettingsPart.Shortcuts => Shortcuts,
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, null),
    };

    public static MarkupString For(PlSqlKind kind) => kind switch
    {
        PlSqlKind.Package => Package,
        PlSqlKind.Procedure => Procedure,
        PlSqlKind.Function => Function,
        _ => Trigger,
    };

    // Lucide's own frame: 24 units, stroke 2 – drawn at 14 px a line is 1.17 px, as thick as the earlier hand-drawn icons.
    private static MarkupString Svg(string paths) =>
        new($"""<svg class="icon" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">{paths}</svg>""");
}
