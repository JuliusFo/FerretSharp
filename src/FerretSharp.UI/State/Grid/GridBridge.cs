using System.Globalization;
using System.Text.Json.Serialization;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Display;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.JSInterop;

namespace FerretSharp.UI.State;

/// <summary>
/// What grid.js needs to know about a column: header (name, other name and C# type, Oracle type, badges), sorting,
/// pinning, editing and the member list. Ids are <c>c</c> + schema index (Oracle names may contain dots).
/// </summary>
/// <param name="Type">The header's last line: Oracle type and <c>NOT NULL</c> as the settings show them (<see cref="ColumnHeaderLines"/>).</param>
/// <param name="Nullable">The member list offers NULL.</param>
public sealed record GridColumn(string Id, string Name, string Label, string Type, string Category, bool Nullable)
{
    /// <summary>The table has the type line at all (<see cref="ColumnHeaderLines.TypeLine"/>).</summary>
    public bool TypeLine { get; init; }

    /// <summary>Type and NOT NULL for the header's tooltip when the line hides part of them (<see cref="ColumnHeaderLines.HintOf"/>).</summary>
    public string? TypeHint { get; init; }

    /// <summary>The other name (C# property or column) and the C# type, on the header's middle line (WP-12).</summary>
    public string? Alternate { get; init; }

    public string? ClrType { get; init; }

    /// <summary>The table has the middle line at all.</summary>
    public bool ClrLine { get; init; }

    public bool Pk { get; init; }

    /// <summary>
    /// A declared FK; <see cref="FkModel"/>: a relationship of the C# model without a constraint; <see cref="FkInferred"/>:
    /// one inferred from the column name (WP-87). The header shows the most certain one.
    /// </summary>
    public bool Fk { get; init; }

    public bool FkModel { get; init; }

    public bool FkInferred { get; init; }

    /// <summary>
    /// Badge of one of the table's display columns (WP-31; <see cref="DisplayBadgeOf"/>): their values stand beside foreign
    /// keys to the table. Null for other columns.
    /// </summary>
    public string? DisplayBadge { get; init; }

    /// <summary>
    /// The badge of a column among the display columns of its table: <c>Name</c> for the only one, <c>Name 1</c>,
    /// <c>Name 2</c> … in the order the name joins them (WP-65); null for any other column and for views.
    /// </summary>
    public static string? DisplayBadgeOf(TableDetails details, DisplayColumns columns, int column)
    {
        // The columns the name is made of: one the database lacks or that does not read as text gets no badge.
        IReadOnlyList<int> indexes = details.Table.Kind == TableKind.View ? [] : columns.PartsIn(details);
        var position = indexes.ToList().IndexOf(column);
        return position < 0 ? null
            : indexes.Count == 1 ? GridText.Grid_DisplayBadge
            : TextFormat.Format(GridText.Grid_DisplayBadgePart, position + 1);
    }

    /// <summary>A foreign key column with names beside its values (WP-31): left-aligned and wider, like text.</summary>
    public bool Named { get; init; }

    /// <summary>Right-aligned with grouped digits (numbers shown as numbers, not as enum members).</summary>
    public bool Numeric { get; init; }

    public bool Sortable { get; init; }

    /// <summary>Why the header does not sort, if not its type (<see cref="GridTexts.NotSortable"/>): a query result's.</summary>
    public string? SortHint { get; init; }

    public bool Pinned { get; init; }

    /// <summary>An <c>INVISIBLE</c> column (WP-119): the header has a badge.</summary>
    public bool Invisible { get; init; }

    /// <summary>The tab does not show the column (WP-119): grid.js has it with its values, but hides it.</summary>
    public bool Hidden { get; init; }

    public string? Comment { get; init; }

    /// <summary>Whether the cell can be edited at all; whether the workspace may write is switched in grid.js (setEditable).</summary>
    public bool Editable { get; init; }

    /// <summary>Opens the LOB editor instead (also to read the whole value on a locked workspace).</summary>
    public bool Lob { get; init; }

    /// <summary>Long texts (and their line breaks) are edited in a larger box.</summary>
    public bool Multiline { get; init; }

    /// <summary>Enum and converted bool columns: the members to pick from, and why a value without a member is marked.</summary>
    public IReadOnlyList<ValueOption>? Options { get; init; }

    /// <summary>A flags enum stored as its number: edited by ticking flags (the editor comes from FerretGrid.GetFlagsEdit).</summary>
    public bool Flags { get; init; }

    public string? UnknownText { get; init; }

    public static string IdOf(int index) => "c" + index.ToString(CultureInfo.InvariantCulture);

    public static int IndexOf(string id) => int.Parse(id.AsSpan(1), CultureInfo.InvariantCulture);
}

/// <summary>
/// How grid.js builds the grid. What it reports to .NET besides rows, copying, selection and the cell menu, the flags say –
/// grid.js reads only these (review 3.76.0 structure, A1: one <c>table</c> switch steered eleven places, and a query result
/// gained a capability by an exception to it). <c>GridContractTests</c> checks that a grid answers every call its flags switch on.
/// </summary>
/// <param name="FirstRow">Rough scroll position to restore (0 = top).</param>
/// <param name="Editable">The workspace may write (v2); the columns say whether they can be edited at all.</param>
/// <param name="HeaderHeight">For the header lines shown (C# names WP-12, type and NOT NULL as set); null for the theme default (<see cref="ColumnHeaderLines.HeightWith"/>).</param>
public sealed record GridOptions(IReadOnlyList<GridSort> Sorts, int FirstRow, bool Editable, int? HeaderHeight)
{
    /// <summary>Header height with the line for C# names (WP-12) and the type line; the theme's 46 px for one of them.</summary>
    public const int ClrHeaderHeight = 62;

    /// <summary>A table tab: everything.</summary>
    public static GridOptions ForTable(IReadOnlyList<GridSort> sorts, int firstRow, bool editable, int? headerHeight) =>
        new(sorts, firstRow, editable, headerHeight)
        {
            Edit = true, ScrollReport = true, SortReport = true, Form = true, HeaderMenu = true, Pinning = true, MarkColumns = true, RetryFailed = true,
        };

    /// <summary>
    /// A query result (SQL editor, LINQ console): read-only, with a form (WP-56); a header menu and whole columns where all
    /// rows can be read again (SQL editor, WP-57, WP-58), pinning where its tab keeps the pins (WP-73).
    /// </summary>
    public static GridOptions ForResult(int? headerHeight, bool headerMenu, bool pinning) =>
        new([], 0, Editable: false, headerHeight)
        {
            SortReport = true, Form = true, HeaderMenu = headerMenu, Pinning = pinning, MarkColumns = headerMenu,
        };

    /// <summary>The texts grid.js shows itself, in the UI language at the time the grid is built (WP-29).</summary>
    public GridTexts Texts { get; init; } = new();

    /// <summary>
    /// The grid changes rows: Del, Ctrl+D, paste, Ctrl+Enter into marked cells, undo/redo and the cell editors are reported
    /// (OnDeleteKey, OnFillDown, OnPaste, OnFillValue, OnClearMarks, OnEditHistoryKey, OnCellEdit …).
    /// </summary>
    public bool Edit { get; init; }

    /// <summary>The first visible row is reported after scrolling (OnScrolled), for the tab to come back there.</summary>
    public bool ScrollReport { get; init; }

    /// <summary>A click on a header that sorts is reported (OnSortChanged): the blocks of the old order still loading are superseded.</summary>
    public bool SortReport { get; init; }

    /// <summary>The focus (OnFocused) and the form key (OnFormKey) are reported, for the form beside the grid (WP-56).</summary>
    public bool Form { get; init; }

    /// <summary>A right click on a column header is reported (OnHeaderContextMenu, WP-57).</summary>
    public bool HeaderMenu { get; init; }

    /// <summary>Pinning by dragging is reported (OnPinnedChanged, WP-73).</summary>
    public bool Pinning { get; init; }

    /// <summary>A failed block shown again is reported before it is asked for (OnFailedShown): the grid answers the others from what it holds.</summary>
    public bool RetryFailed { get; init; }

    /// <summary>Whole columns can be marked (WP-58): they mean all rows, which the grid must be able to read again.</summary>
    public bool MarkColumns { get; init; }
}

/// <summary>
/// Texts that grid.js shows itself (header tooltips, the member list's editor): JS holds no texts, they come from the
/// resources, read when the options are created – not cached in a static field, so they follow the UI language.
/// </summary>
public sealed record GridTexts
{
    /// <summary>Tooltip of the FK badge for a relationship of the C# model.</summary>
    public string FkModel { get; init; } = GridText.Grid_FkModelBadge;

    /// <summary>Tooltip of the FK badge for a relationship inferred from the column name (WP-87).</summary>
    public string FkInferred { get; init; } = GridText.Grid_FkInferredBadge;

    /// <summary>Header tooltip of a column whose type cannot be sorted.</summary>
    public string NotSortable { get; init; } = GridText.Grid_NotSortable;

    /// <summary>Option of a value that is no enum member; <c>{0}</c> is the value (replaced in grid.js).</summary>
    public string NoMember { get; init; } = GridText.Grid_ValueNoMember;

    /// <summary>Summary of the flags editor when no flag is ticked.</summary>
    public string NoFlag { get; init; } = GridText.Grid_NoFlag;

    /// <summary>Tooltip of a display column's badge in its header (WP-31).</summary>
    public string DisplayBadgeTitle { get; init; } = GridText.Grid_DisplayBadgeTitle;

    /// <summary>Badge of an <c>INVISIBLE</c> column in its header, and its tooltip (WP-119).</summary>
    public string InvisibleBadge { get; init; } = GridText.Grid_InvisibleBadge;

    public string InvisibleTitle { get; init; } = GridText.Grid_InvisibleTitle;

    /// <summary>Beside a foreign key value without a row in its target.</summary>
    public string NotFound { get; init; } = GridText.Grid_DisplayNotFound;

    /// <summary>Tooltip line for <see cref="NotFound"/>.</summary>
    public string NotFoundTitle { get; init; } = GridText.Grid_DisplayNotFoundTitle;

    /// <summary>Tooltip line of an audit row's cell that differs from the version before (WP-63).</summary>
    public string AuditChangedTitle { get; init; } = GridText.Grid_AuditChangedTitle;
}

/// <summary>A sorted column as AG Grid reports it ("asc"/"desc").</summary>
public sealed record GridSort(string ColId, string Sort);

/// <param name="Failed">The block could not be read (the footer says why): grid.js fails it instead of an exception
/// crossing the interop boundary, which Blazor would leave unobserved.</param>
/// <param name="Superseded">Failed only because a new query took over: grid.js does not ask for the block again on its account.</param>
public sealed record GridPage(IReadOnlyList<Dictionary<string, object?>> Rows, int LastRow, bool Failed = false, bool Superseded = false)
{
    /// <summary>
    /// The block was held before, and from this grid index on its rows no longer stand where they did: AG Grid selects by position, so
    /// grid.js lifts selected rows and marked cells that reach there. Null if nothing moved.
    /// </summary>
    public int? MovedFrom { get; init; }

    /// <summary><see cref="RowBlocks.Moves"/> with these rows: grid.js sends it along when it names a row by its index.</summary>
    public int Moves { get; init; }

    public static readonly GridPage Failure = new([], -1, true);

    /// <summary>The answer to a block a new query superseded.</summary>
    public static readonly GridPage Dropped = new([], -1, true, true);

    /// <summary>
    /// The answer to a block before the first row (fix/robustness): AG Grid asked once for rows from −500 (E2E 2026-11-05,
    /// probably <c>getDisplayedRowAtIndex(-1)</c>); the start row went to Oracle as <c>OFFSET</c> and the footer said 0 rows.
    /// No rows, no query, the row count unknown.
    /// </summary>
    public static readonly GridPage BeforeFirstRow = new([], -1);
}

/// <summary>First and last visible row of a grid (<see cref="GridBridge.VisibleRowsAsync"/>).</summary>
public sealed record GridVisibleRows(int First, int Last);

/// <summary>Result of an edit for grid.js: the redrawn row, or the message to show in the reopened editor.</summary>
public sealed record GridEdit(Dictionary<string, object?>? Row, string? Error)
{
    /// <summary>The value was refused, not the edit as such: <see cref="Error"/> may name it (WP-110).</summary>
    [JsonIgnore]
    public bool NamesValue { get; init; }

    /// <summary>The row the value was typed for no longer stands there (said in the status bar): the editor must not open again on another.</summary>
    public bool Dropped { get; init; }
}

/// <summary>A loaded row to redraw after deleting/reverting, by row index.</summary>
public sealed record GridRowUpdate(int RowIndex, Dictionary<string, object?> Row);

/// <summary>
/// The JS side of a grid (grid.js, AG Grid) for <c>FerretGrid</c> and <c>SqlResultGrid</c> (R2: was in both): loads the
/// module, creates and destroys the grid, and calls it only while the component lives – a call after
/// <see cref="DisposeAsync"/> (a handler that waited while the tab closed) does nothing. It holds the blocks being loaded:
/// a new query (<see cref="ReloadAsync"/>, <see cref="RefreshAsync"/>, <see cref="SetSortsAsync"/>) and closing supersede
/// them (review 3.76.0 structure, A1 – each grid did it by hand, the result grid not at all, B2).
/// </summary>
public sealed class GridBridge(IJSRuntime js, string elementId, IDisposable selfReference) : IAsyncDisposable
{
    /// <summary>Calls only this class makes: each starts a new query or ends the grid, and supersedes the running load first.</summary>
    private static readonly HashSet<string> s_ownCalls = ["create", "destroy", "reload", "refresh", "setSorts"];

    private readonly JsModule _module = new(js, "./_content/FerretSharp.UI/js/grid.js");
    private readonly DomModule _dom = new(js);

    /// <summary>The block being loaded (<c>GetRows</c> starts and ends it), shown with "Cancel" once it takes a while.</summary>
    public PageLoads Loads { get; } = new();

    /// <summary>The grid was created and the component still lives.</summary>
    public bool IsCreated { get; private set; }

    /// <summary>Loads grid.js; false if the component was disposed meanwhile (then there is nothing to show).</summary>
    public async Task<bool> LoadAsync() => await _module.LoadAsync();

    /// <summary>Builds the grid (again); grid.js calls back the component through its reference.</summary>
    public async Task CreateAsync(IReadOnlyList<GridColumn> columns, GridOptions options)
    {
        if (await LoadAsync() && await InvokeAsync("create", selfReference, columns, options))
        {
            IsCreated = true;
        }
    }

    /// <summary>Fetches the loaded rows again where they are; false if the grid is gone.</summary>
    public Task<bool> ReloadAsync()
    {
        Loads.Supersede();
        return InvokeAsync("reload");
    }

    /// <summary>First and last visible row (a watched tab, WP-109); null while none show, the page is hidden or the grid is gone.</summary>
    public async Task<GridVisibleRows?> VisibleRowsAsync() =>
        _module.IsLoaded ? await _module.InvokeAsync<GridVisibleRows?>("visibleRows", elementId) : null;

    /// <summary>
    /// Ends an open cell editor and hands its value over, before its column may go (WP-119); false if the value was refused and
    /// the editor stays open with the reason.
    /// </summary>
    public async Task<bool> FinishEditAsync() =>
        !_module.IsLoaded || await _module.InvokeAsync<bool?>("finishEdit", elementId) is not false;

    /// <summary>A cell editor is open in the grid.</summary>
    public async Task<bool> IsEditingAsync() => _module.IsLoaded && await _module.InvokeAsync<bool>("isEditing", elementId);

    /// <summary>Reloads from the first row (grid.js asks for one block at a time: the new query would wait for the old one).</summary>
    public Task RefreshAsync()
    {
        Loads.Supersede();
        return InvokeAsync("refresh");
    }

    /// <summary>Reloads from the first row in another order: the grid takes it and asks for the first rows itself.</summary>
    public Task SetSortsAsync(List<GridSort> sorts)
    {
        Loads.Supersede();
        return InvokeAsync("setSorts", sorts);
    }

    /// <summary>
    /// Calls an export of grid.js for this grid (the element id goes first); false if not loaded or disposed (also while
    /// the call ran). Pass a list, not an array, as a single argument: an array of a reference type would become the
    /// params array itself (array covariance), and grid.js got one row instead of the list (LOB editor since 3.6.1,
    /// found in WP-21). A new query and the grid's end go through their own methods, which supersede the running load.
    /// </summary>
    public Task<bool> CallAsync(string identifier, params object?[] args) => s_ownCalls.Contains(identifier)
        ? throw new ArgumentException($"grid.js '{identifier}' goes through its own method of {nameof(GridBridge)}.", nameof(identifier))
        : InvokeAsync(identifier, args);

    private async Task<bool> InvokeAsync(string identifier, params object?[] args) =>
        _module.IsLoaded && await _module.InvokeVoidAsync(identifier, [elementId, .. args]); // false: disposed meanwhile (closing the tab, disconnecting)

    /// <summary>Copies text to the clipboard; false (with a note) if the clipboard is not available.</summary>
    public Task<bool> CopyTextAsync(ShellState shell, string text) => _dom.CopyTextAsync(shell, text);

    public async ValueTask DisposeAsync()
    {
        IsCreated = false;
        Loads.Supersede(); // the grid closed: its query need not hold the workspace's session any longer
        await _module.DisposeAsync("destroy", elementId);
        await _dom.DisposeAsync();
        selfReference.Dispose();
    }
}
