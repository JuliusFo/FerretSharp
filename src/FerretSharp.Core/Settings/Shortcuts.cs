using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Settings;

/// <summary>What a changeable shortcut does (WP-25). The names are the keys in <c>settings.json</c> – do not rename.</summary>
public enum ShortcutAction
{
    ConnectionSwitcher,
    PreviousConnection,

    /// <summary>The shown connection moves to a new window (WP-112); no default key. Stored by name: the place is free.</summary>
    OpenInNewWindow,
    Back,
    Forward,
    CloseTab,
    CloseOtherTabs,
    CloseAllTabs,
    PinTab,

    /// <summary>A second tab of the active table tab's table with its filters (WP-70); no default key. Stored by name: the place is free.</summary>
    DuplicateTab,

    /// <summary>The active tab in a window of its own (WP-115); no default key. Stored by name: the place is free.</summary>
    TabInOwnWindow,

    /// <summary>The last tab closed in the active workspace, with its state (WP-90); no default key. Stored by name: the place is free.</summary>
    ReopenClosedTab,

    /// <summary>The active tab's table or PL/SQL unit in the explorer list (WP-70); no default key.</summary>
    RevealInExplorer,

    /// <summary>The tab with the schema's private synonyms (WP-68); no default key.</summary>
    SchemaSynonyms,

    /// <summary>The tab with the object privileges of the schema (WP-71); no default key.</summary>
    SchemaGrants,

    /// <summary>Reads the schema of the shown connection again, as the ↻ of the explorer; no default key.</summary>
    ReloadSchema,

    /// <summary>What changed in the schema of the shown connection (WP-120); no default key.</summary>
    SchemaHistory,

    QuickOpen,
    CommandPalette,
    ApplyFilters,
    Refresh,
    FindColumn,
    ToggleForm,
    FormPrevious,
    FormNext,
    Flush,
    Commit,
    UndoEdit,
    RedoEdit,
    ToggleChanges,
    NewSql,
    NewLinq,
    RunScript,

    /// <summary>Saves the SQL tab into its script file, or as a new script (WP-77); no default key (Ctrl+S writes the changes).</summary>
    SaveScript,

    /// <summary>The work clone of the shown connection's group (WP-40); no default key.</summary>
    SwitchWorkClone,

    /// <summary>The values of the focused cell's column from the selected rows (WP-57); no default key.</summary>
    CopyColumnValues,

    /// <summary>
    /// "Copy as table" (WP-107): the marked cells, else the selected rows – or the focused cell's row –, with HTML beside the
    /// text for Teams and Outlook; no default key (decision of the user, 2026-12-17).
    /// </summary>
    CopyAsTable,

    /// <summary>The active table tab's table as it was at a chosen time, in a tab of its own (WP-78); no default key.</summary>
    TimeTravel,

    /// <summary>The history of the focused row of the active table tab (WP-124); no default key.</summary>
    RowHistory,

    /// <summary>The active table tab between its filter bar and a SQL condition (WP-79); no default key.</summary>
    ToggleCondition,

    /// <summary>Keeps the result shown in the active SQL tab, or lets it go (WP-81); no default key.</summary>
    KeepResult,

    /// <summary>The help on SQL scripts in the dock on the right (WP-89, since WP-92 in the dock); no default key.</summary>
    ScriptHelp,

    /// <summary>The column inspector in the dock on the right (WP-92); no default key.</summary>
    ToggleInspector,

    /// <summary>The workspace overview in the dock on the right (WP-39); no default key.</summary>
    ToggleWorkspaces,

    /// <summary>What agents asked over MCP, in the dock on the right (WP-99); no default key.</summary>
    ToggleAgents,

    /// <summary>
    /// The first to ninth open workspace of the shown connection, in bar order (WP-39). Ctrl+1 … 9 by default – the exception the
    /// user decided to the rule for new actions; the defaults yield (<see cref="ShortcutDefinition.Yields"/>).
    /// </summary>
    SwitchWorkspace1,
    SwitchWorkspace2,
    SwitchWorkspace3,
    SwitchWorkspace4,
    SwitchWorkspace5,
    SwitchWorkspace6,
    SwitchWorkspace7,
    SwitchWorkspace8,
    SwitchWorkspace9,
}

/// <summary>Where a shortcut is caught.</summary>
public enum ShortcutScope
{
    /// <summary>Everywhere, before the grid and the editors (<c>shortcuts.js</c>, capture phase).</summary>
    Global,

    /// <summary>In the grid only (<c>grid.js</c>).</summary>
    Grid,

    /// <summary>In the grid and the form beside it.</summary>
    GridAndForm,

    /// <summary>In the form only.</summary>
    Form,
}

/// <summary>
/// A changeable shortcut: its default and how the settings page shows it. <see cref="Default"/> is null for an action
/// without a key until the user gives it one.
/// </summary>
public sealed record ShortcutDefinition(ShortcutAction Action, string Group, string Label, string? Default, ShortcutScope Scope, string? Hint = null)
{
    /// <summary>
    /// The default yields (WP-39): while the user has not set this action's key, it gets its default only if no other action
    /// and no connection has that key – a default added after 3.20 must not take a key the user gave elsewhere.
    /// </summary>
    public bool Yields { get; init; }

    public KeyChord? DefaultChord => Default is null ? null : KeyChord.Parse(Default)!;
}

/// <summary>A shortcut that cannot be changed – listed so the settings page is the one overview of all keys.</summary>
public sealed record FixedShortcut(string Group, string Label, string Keys, string? Hint = null);

/// <summary>Why a key combination cannot be used for an action or a connection, or what it would take from somewhere else.</summary>
/// <param name="Error">Not usable at all (taken by Windows, would block typing).</param>
/// <param name="Conflict">Another action has it; taking it over leaves that one without a shortcut.</param>
/// <param name="Warning">Usable, but something else loses the key (the editors' or the grid's own keys).</param>
/// <param name="ConflictConnection">A connection has it (WP-66); taking it over leaves that one without a shortcut.</param>
public sealed record ShortcutCheck(string? Error, ShortcutAction? Conflict, string? Warning, Guid? ConflictConnection = null)
{
    public bool IsFine => Error is null && Conflict is null && Warning is null && ConflictConnection is null;
}

/// <summary>
/// The shortcuts in effect: the defaults plus the user's changes from <see cref="AppSettings.Shortcuts"/> (WP-25). Only
/// differences are stored, keyed by the action's name; an empty value means "no shortcut". Entries this version does
/// not know (from a newer one) or cannot parse stay in the dictionary untouched and are otherwise ignored. The keys of
/// connections (<see cref="AppSettings.ConnectionShortcuts"/>, WP-66) are caught everywhere like global actions and
/// share their rules; an action with the same key wins.
/// </summary>
public sealed class ShortcutMap
{
    /// <summary>
    /// The changeable shortcuts; a property, not a field: labels and groups follow the UI language. Actions added after
    /// 3.20 get no default key (null): a stored shortcut of another action may already use it, and with duplicates the
    /// first definition wins – the new default would silently take the key away.
    /// </summary>
    public static IReadOnlyList<ShortcutDefinition> Definitions =>
    [
        new(ShortcutAction.ConnectionSwitcher, SettingsText.GroupNavigation, SettingsText.ActionConnectionSwitcher, "ctrl+shift+o", ShortcutScope.Global),
        new(ShortcutAction.PreviousConnection, SettingsText.GroupNavigation, SettingsText.ActionPreviousConnection, "alt+o", ShortcutScope.Global, SettingsText.HintPreviousConnection),
        new(ShortcutAction.OpenInNewWindow, SettingsText.GroupNavigation, SettingsText.ActionOpenInNewWindow, null, ShortcutScope.Global, SettingsText.HintOpenInNewWindow),
        new(ShortcutAction.Back, SettingsText.GroupNavigation, SettingsText.ActionBack, "alt+arrowleft", ShortcutScope.Global),
        new(ShortcutAction.Forward, SettingsText.GroupNavigation, SettingsText.ActionForward, "alt+arrowright", ShortcutScope.Global),
        new(ShortcutAction.CloseTab, SettingsText.GroupNavigation, SettingsText.ActionCloseTab, null, ShortcutScope.Global, SettingsText.HintCloseTab),
        new(ShortcutAction.CloseOtherTabs, SettingsText.GroupNavigation, SettingsText.ActionCloseOtherTabs, null, ShortcutScope.Global, SettingsText.HintCloseTabs),
        new(ShortcutAction.CloseAllTabs, SettingsText.GroupNavigation, SettingsText.ActionCloseAllTabs, null, ShortcutScope.Global, SettingsText.HintCloseTabs),
        new(ShortcutAction.PinTab, SettingsText.GroupNavigation, SettingsText.ActionPinTab, null, ShortcutScope.Global, SettingsText.HintPinTab),
        new(ShortcutAction.DuplicateTab, SettingsText.GroupNavigation, SettingsText.ActionDuplicateTab, null, ShortcutScope.Global, SettingsText.HintDuplicateTab),
        new(ShortcutAction.TabInOwnWindow, SettingsText.GroupNavigation, SettingsText.ActionTabInOwnWindow, null, ShortcutScope.Global, SettingsText.HintTabInOwnWindow),
        new(ShortcutAction.ReopenClosedTab, SettingsText.GroupNavigation, SettingsText.ActionReopenClosedTab, null, ShortcutScope.Global, SettingsText.HintReopenClosedTab),
        new(ShortcutAction.RevealInExplorer, SettingsText.GroupNavigation, SettingsText.ActionRevealInExplorer, null, ShortcutScope.Global, SettingsText.HintRevealInExplorer),
        new(ShortcutAction.SchemaSynonyms, SettingsText.GroupNavigation, SettingsText.ActionSchemaSynonyms, null, ShortcutScope.Global, SettingsText.HintSchemaSynonyms),
        new(ShortcutAction.SchemaGrants, SettingsText.GroupNavigation, SettingsText.ActionSchemaGrants, null, ShortcutScope.Global, SettingsText.HintSchemaGrants),
        new(ShortcutAction.ReloadSchema, SettingsText.GroupNavigation, SettingsText.ActionReloadSchema, null, ShortcutScope.Global, SettingsText.HintReloadSchema),
        new(ShortcutAction.SchemaHistory, SettingsText.GroupNavigation, SettingsText.ActionSchemaHistory, null, ShortcutScope.Global, SettingsText.HintSchemaHistory),
        new(ShortcutAction.QuickOpen, SettingsText.GroupNavigation, SettingsText.ActionQuickOpen, null, ShortcutScope.Global, SettingsText.HintQuickOpen),
        new(ShortcutAction.CommandPalette, SettingsText.GroupNavigation, SettingsText.ActionCommandPalette, null, ShortcutScope.Global, SettingsText.HintCommandPalette),
        new(ShortcutAction.ApplyFilters, SettingsText.GroupData, SettingsText.ActionApplyFilters, "ctrl+enter", ShortcutScope.Global, SettingsText.HintRunInEditors),
        new(ShortcutAction.Refresh, SettingsText.GroupData, SettingsText.ActionRefresh, "f5", ShortcutScope.Global, SettingsText.HintRunInEditors),
        new(ShortcutAction.FindColumn, SettingsText.GroupData, SettingsText.ActionFindColumn, "ctrl+f", ShortcutScope.Global, SettingsText.HintFindColumn),
        new(ShortcutAction.ToggleForm, SettingsText.GroupData, SettingsText.ActionToggleForm, "alt+enter", ShortcutScope.GridAndForm, SettingsText.HintToggleForm),
        new(ShortcutAction.FormPrevious, SettingsText.GroupData, SettingsText.ActionFormPrevious, "alt+arrowup", ShortcutScope.Form),
        new(ShortcutAction.FormNext, SettingsText.GroupData, SettingsText.ActionFormNext, "alt+arrowdown", ShortcutScope.Form),
        new(ShortcutAction.Flush, SettingsText.GroupEditing, SettingsText.ActionFlush, "ctrl+s", ShortcutScope.Global, SettingsText.HintFlush),
        new(ShortcutAction.Commit, SettingsText.GroupEditing, SettingsText.ActionCommit, "ctrl+shift+enter", ShortcutScope.Global, SettingsText.HintCommit),
        new(ShortcutAction.UndoEdit, SettingsText.GroupEditing, SettingsText.ActionUndoEdit, "ctrl+z", ShortcutScope.Grid, SettingsText.HintEditHistory),
        new(ShortcutAction.RedoEdit, SettingsText.GroupEditing, SettingsText.ActionRedoEdit, "ctrl+y", ShortcutScope.Grid, SettingsText.HintEditHistory),
        new(ShortcutAction.ToggleChanges, SettingsText.GroupEditing, SettingsText.ActionToggleChanges, "ctrl+shift+u", ShortcutScope.Global),
        new(ShortcutAction.NewSql, SettingsText.GroupSqlAndLinq, SettingsText.ActionNewSql, "ctrl+shift+q", ShortcutScope.Global),
        new(ShortcutAction.NewLinq, SettingsText.GroupSqlAndLinq, SettingsText.ActionNewLinq, "ctrl+shift+l", ShortcutScope.Global, SettingsText.HintNewLinq),
        new(ShortcutAction.RunScript, SettingsText.GroupSqlAndLinq, SettingsText.ActionRunScript, "alt+x", ShortcutScope.Global, SettingsText.HintRunScript),
        new(ShortcutAction.SaveScript, SettingsText.GroupSqlAndLinq, SettingsText.ActionSaveScript, null, ShortcutScope.Global, SettingsText.HintSaveScript),
        new(ShortcutAction.SwitchWorkClone, SettingsText.GroupSqlAndLinq, SettingsText.ActionSwitchWorkClone, null, ShortcutScope.Global, SettingsText.HintSwitchWorkClone),
        new(ShortcutAction.CopyColumnValues, SettingsText.GroupData, SettingsText.ActionCopyColumnValues, null, ShortcutScope.Grid, SettingsText.HintCopyColumnValues),
        new(ShortcutAction.CopyAsTable, SettingsText.GroupData, SettingsText.ActionCopyAsTable, null, ShortcutScope.Grid, SettingsText.HintCopyAsTable),
        new(ShortcutAction.TimeTravel, SettingsText.GroupData, SettingsText.ActionTimeTravel, null, ShortcutScope.Global, SettingsText.HintTimeTravel),
        new(ShortcutAction.RowHistory, SettingsText.GroupData, SettingsText.ActionRowHistory, null, ShortcutScope.Global, SettingsText.HintRowHistory),
        new(ShortcutAction.ToggleCondition, SettingsText.GroupData, SettingsText.ActionToggleCondition, null, ShortcutScope.Global, SettingsText.HintToggleCondition),
        new(ShortcutAction.KeepResult, SettingsText.GroupSqlAndLinq, SettingsText.ActionKeepResult, null, ShortcutScope.Global, SettingsText.HintKeepResult),
        new(ShortcutAction.ScriptHelp, SettingsText.GroupSqlAndLinq, SettingsText.ActionScriptHelp, null, ShortcutScope.Global, SettingsText.HintScriptHelp),
        new(ShortcutAction.ToggleInspector, SettingsText.GroupData, SettingsText.ActionToggleInspector, null, ShortcutScope.Global, SettingsText.HintToggleInspector),
        new(ShortcutAction.ToggleWorkspaces, SettingsText.GroupNavigation, SettingsText.ActionToggleWorkspaces, null, ShortcutScope.Global, SettingsText.HintToggleWorkspaces),
        new(ShortcutAction.ToggleAgents, SettingsText.GroupNavigation, SettingsText.ActionToggleAgents, null, ShortcutScope.Global, SettingsText.HintToggleAgents),
        .. Enumerable.Range(1, WorkspaceKeys).Select(n => new ShortcutDefinition(SwitchWorkspace(n)!.Value, SettingsText.GroupNavigation,
            TextFormat.Format(SettingsText.ActionSwitchWorkspace, n), $"ctrl+{n}", ShortcutScope.Global, SettingsText.HintSwitchWorkspace) { Yields = true }),
    ];

    /// <summary>How many workspaces have a key of their own (Ctrl+1 … 9, WP-39).</summary>
    public const int WorkspaceKeys = 9;

    /// <summary>The action that switches to the <paramref name="position"/>-th open workspace (from 1); null outside 1 … 9.</summary>
    public static ShortcutAction? SwitchWorkspace(int position) =>
        position is >= 1 and <= WorkspaceKeys ? ShortcutAction.SwitchWorkspace1 + (position - 1) : null;

    /// <summary>The position (from 1) of the workspace a switch action goes to; null for other actions.</summary>
    public static int? WorkspacePosition(ShortcutAction action) =>
        action is >= ShortcutAction.SwitchWorkspace1 and <= ShortcutAction.SwitchWorkspace9 ? action - ShortcutAction.SwitchWorkspace1 + 1 : null;

    /// <summary>The fixed shortcuts; a property for the same reason as <see cref="Definitions"/>.</summary>
    public static IReadOnlyList<FixedShortcut> Fixed =>
    [
        new(SettingsText.GroupData, SettingsText.FixedCopyValue, "Ctrl+C", SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedPasteValue, Labels("ctrl+v"), SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedMarkForDeletion, KeyChord.Parse("delete")!.Label, SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedClearMarkedCells, KeyChord.Parse("delete")!.Label, SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedFillDown, Labels("ctrl+d"), SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedSetMarkedCells, Labels("ctrl+enter"), SettingsText.HintInCellEditor),
        new(SettingsText.GroupData, SettingsText.FixedExtendSelection, Labels("shift+arrowup", "shift+arrowdown", "shift+pageup", "shift+pagedown"), SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedSelectToEdge, Labels("shift+home", "shift+end", "ctrl+shift+arrowup", "ctrl+shift+arrowdown"),
            SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedMarkCells, Labels("shift+arrowleft", "shift+arrowright"), SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedToggleRow, Labels("space"), SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.FixedSelectAllRows, Labels("ctrl+a"), SettingsText.HintSelectAllRows),
        new(SettingsText.GroupData, SettingsText.FixedClearSelection, "Esc", SettingsText.HintInGridNotEditing),
        new(SettingsText.GroupData, SettingsText.FixedEditCell, "Enter", SettingsText.HintInGridDoubleClick),
        new(SettingsText.GroupData, SettingsText.FixedCancelInput, "Esc", SettingsText.HintInGrid),
        new(SettingsText.GroupData, SettingsText.ActionApplyFilters, "Enter", SettingsText.HintInFilterValue),
        new(SettingsText.GroupSqlAndLinq, SettingsText.FixedSuggestions, KeyChord.Parse("ctrl+space")!.Label, SettingsText.HintInEditor),
        new(SettingsText.GroupSqlAndLinq, SettingsText.FixedReplace, "Ctrl+H", SettingsText.HintInEditor),
        new(SettingsText.GroupSqlAndLinq, SettingsText.FixedUndoRedo, "Ctrl+Z, Ctrl+Y", SettingsText.HintInEditorNotWritten),
        new(SettingsText.GroupSqlAndLinq, SettingsText.FixedFormatSql, KeyChord.Parse("shift+alt+f")!.Label, SettingsText.HintInSqlEditorFormat), // WP-111
        new(SettingsText.GroupGeneral, SettingsText.FixedClose, "Esc"),
    ];

    private static string Labels(params string[] combos) => string.Join(", ", combos.Select(c => KeyChord.Parse(c)!.Label));

    /// <summary>Why a key combination is taken by Windows or the WebView before FerretSharp sees it; null if it is not.</summary>
    private static string? Reserved(string combo) => combo switch
    {
        "alt+f4" => SettingsText.ReservedAltF4,
        "alt+space" => SettingsText.ReservedAltSpace,
        "alt+tab" => SettingsText.ReservedAltTab,
        "ctrl+escape" => SettingsText.ReservedCtrlEsc,
        "ctrl+shift+escape" => SettingsText.ReservedCtrlShiftEsc,
        "f12" => TextFormat.Format(SettingsText.ReservedDevTools, "F12"),
        "ctrl+shift+i" => TextFormat.Format(SettingsText.ReservedDevTools, "Ctrl+Shift+I"),
        _ => null,
    };

    /// <summary>
    /// What a key does in the editors (Monaco) or the grid, which a global shortcut would take away; null if nothing. Holds at least
    /// <c>editorKeys</c> of <c>shortcuts.js</c> (a test compares them).
    /// </summary>
    private static string? TakenFromEditors(string combo) => combo switch
    {
        "ctrl+c" => SettingsText.EditorCopy,
        "ctrl+v" => SettingsText.EditorPaste,
        "ctrl+x" => SettingsText.EditorCut,
        "ctrl+a" => SettingsText.EditorSelectAll,
        "ctrl+z" => SettingsText.EditorUndo,
        "ctrl+y" or "ctrl+shift+z" => SettingsText.EditorRedo,
        "ctrl+f" => SettingsText.EditorFind,
        "f3" or "shift+f3" => SettingsText.EditorFindNext,
        "ctrl+enter" => SettingsText.EditorLineBelow,
        "ctrl+arrowleft" or "ctrl+arrowright" => SettingsText.EditorJumpByWord,
        "ctrl+backspace" or "ctrl+delete" => SettingsText.EditorDeleteWord,
        "ctrl+space" => SettingsText.EditorSuggestions,
        "ctrl+h" => SettingsText.EditorReplace,
        "ctrl+d" => SettingsText.EditorSelectNextMatch,
        "ctrl+g" => SettingsText.EditorGoToLine,
        "ctrl+shift+k" => SettingsText.EditorDeleteLine,
        "alt+arrowup" => SettingsText.EditorMoveLineUp,
        "alt+arrowdown" => SettingsText.EditorMoveLineDown,
        "shift+alt+f" => SettingsText.EditorFormatSql, // WP-111 (review)
        "delete" => SettingsText.GridDeleteRows,
        _ => null,
    };

    /// <summary>
    /// What the grid does with a key itself (<c>grid.js</c>), for an action caught in the grid: the action comes first and
    /// takes the key from it. Ctrl+C is the exception – the grid's copy comes first, an action would never get it.
    /// </summary>
    /// <remarks>
    /// Review 3.44.0, A34: also the jumps to the first or last row the selection builds on. Keys without Ctrl or Alt cannot be
    /// given to an action at all (<see cref="SettingsText.NeedsCtrlOrAlt"/>).
    /// </remarks>
    private static string? TakenFromGrid(string combo) => combo switch
    {
        "ctrl+a" => SettingsText.FixedSelectAllRows,
        "ctrl+d" => SettingsText.GridFillDown,
        "ctrl+v" => SettingsText.EditorPaste, // a value into the cells (fix-grid-paste)
        "ctrl+space" => SettingsText.FixedToggleRow,
        "ctrl+shift+arrowup" or "ctrl+shift+arrowdown" => SettingsText.FixedSelectToEdge,
        "ctrl+arrowup" or "ctrl+arrowdown" or "ctrl+home" or "ctrl+end" => SettingsText.GridJumpToEdge,
        _ => null,
    };

    private readonly IReadOnlyList<ShortcutDefinition> _definitions;
    private readonly Dictionary<ShortcutAction, KeyChord?> _chords = [];
    private readonly HashSet<ShortcutAction> _yielded = [];
    private readonly Dictionary<Guid, KeyChord> _connections = [];

    public ShortcutMap(SettingsMap? overrides = null, SettingsMap? connections = null)
        : this(Definitions, overrides, connections)
    {
    }

    /// <summary>A map over other definitions than <see cref="Definitions"/> (tests).</summary>
    internal ShortcutMap(IReadOnlyList<ShortcutDefinition> definitions, SettingsMap? overrides = null, SettingsMap? connections = null)
    {
        _definitions = definitions;
        Overrides = overrides ?? SettingsMap.Empty;
        ConnectionOverrides = connections ?? SettingsMap.Empty;
        var ownDefaults = new List<ShortcutDefinition>();
        foreach (var definition in _definitions)
        {
            _chords[definition.Action] = definition.DefaultChord;
            if (!Overrides.TryGetValue(definition.Action.ToString(), out var stored))
            {
                if (definition.Yields)
                {
                    ownDefaults.Add(definition);
                }
            }
            else
            {
                if (stored.Length == 0)
                {
                    _chords[definition.Action] = null;
                }
                else if (KeyChord.Parse(stored) is { } chord && Check(definition.Action, chord, ignoreConflicts: true).Error is null)
                {
                    _chords[definition.Action] = chord;
                }
            }
        }

        // Two actions with one key (edited by hand, or stored by a version that did not know the other): only one of them ever ran, but
        // the page, tooltips and menus named the key for both (deep review 3.84.0 settings-keys, SK11). The first one keeps it.
        // A global key is caught before the grid sees it; an action of the grid and one of the form do not meet.
        var keep = new List<ShortcutDefinition>();
        foreach (var definition in _definitions.Except(ownDefaults).OrderBy(d => d.Scope == ShortcutScope.Global ? 0 : 1))
        {
            if (keep.Any(k => _chords[k.Action] == _chords[definition.Action] && Meet(k.Scope, definition.Scope)))
            {
                _chords[definition.Action] = null;
            }
            else if (_chords[definition.Action] is not null)
            {
                keep.Add(definition);
            }
        }

        // WP-39: a yielding default the user has not set stays without a key if another action or a connection has it.
        // Only keys a connection can get count – an entry this version ignores takes nothing (Review WP-39). The rule check
        // mirrors the loop over the connections below; Ctrl+digit always passes it today.
        var connectionKeys = ConnectionOverrides
            .Where(e => Guid.TryParse(e.Key, out _))
            .Select(e => KeyChord.Parse(e.Value))
            .OfType<KeyChord>()
            .Where(c => Rules(c, ShortcutScope.Global).Error is null)
            .ToHashSet();
        foreach (var definition in ownDefaults)
        {
            var chord = _chords[definition.Action];
            if (chord is not null
                && (connectionKeys.Contains(chord) || _definitions.Any(d => d.Action != definition.Action && _chords[d.Action] == chord)))
            {
                _chords[definition.Action] = null;
                _yielded.Add(definition.Action);
            }
        }

        // A key an action has, or one a connection before has (edited by hand), does nothing for the connection.
        foreach (var (id, stored) in ConnectionOverrides)
        {
            if (Guid.TryParse(id, out var profileId)
                && KeyChord.Parse(stored) is { } chord
                && Rules(chord, ShortcutScope.Global).Error is null
                && !_chords.ContainsValue(chord)
                && !_connections.ContainsValue(chord))
            {
                _connections[profileId] = chord;
            }
        }
    }

    /// <summary>The stored differences, as given (including entries this version ignores).</summary>
    public SettingsMap Overrides { get; }

    /// <summary>The stored keys of connections, as given (including entries this version ignores).</summary>
    public SettingsMap ConnectionOverrides { get; }

    public static ShortcutDefinition Definition(ShortcutAction action) => Definitions.First(d => d.Action == action);

    private ShortcutDefinition Own(ShortcutAction action) => _definitions.First(d => d.Action == action);

    /// <summary>The action's key combination; null if the user removed it.</summary>
    public KeyChord? Chord(ShortcutAction action) => _chords[action];

    /// <summary>Whether the action has its default – a yielding default that gave its key way counts as default (WP-39).</summary>
    public bool IsDefault(ShortcutAction action) => _chords[action] == Own(action).DefaultChord || _yielded.Contains(action);

    /// <summary>The action has no key because its yielding default is another action's or a connection's (WP-39).</summary>
    public bool HasYielded(ShortcutAction action) => _yielded.Contains(action);

    public bool HasChanges => _definitions.Any(d => !IsDefault(d.Action));

    /// <summary>The text forms <c>shortcuts.js</c> catches everywhere: global actions and connections.</summary>
    public IReadOnlyList<string> GlobalCombos =>
    [
        .. _definitions.Where(d => d.Scope == ShortcutScope.Global).Select(d => _chords[d.Action]?.Text).OfType<string>(),
        .. _connections.Values.Select(c => c.Text),
    ];

    /// <summary>The key of a connection (WP-66); null if it has none.</summary>
    public KeyChord? ConnectionChord(Guid profileId) => _connections.GetValueOrDefault(profileId);

    /// <summary>The connection a key combination shows; null if it is no connection's (an action's key wins).</summary>
    public Guid? ConnectionFor(KeyChord? chord) =>
        chord is null ? null : _connections.Where(c => c.Value == chord).Select(c => (Guid?)c.Key).FirstOrDefault();

    public Guid? ConnectionFor(string combo) => ConnectionFor(KeyChord.Parse(combo));

    /// <summary>The action a key combination triggers where it was caught; with stored duplicates the first one wins.</summary>
    public ShortcutAction? ActionFor(KeyChord? chord, params ShortcutScope[] scopes) =>
        chord is null
            ? null
            : _definitions.FirstOrDefault(d => scopes.Contains(d.Scope) && _chords[d.Action] == chord)?.Action;

    public ShortcutAction? ActionFor(string combo, params ShortcutScope[] scopes) => ActionFor(KeyChord.Parse(combo), scopes);

    /// <summary>Whether <paramref name="chord"/> may become the shortcut of <paramref name="action"/>.</summary>
    public ShortcutCheck Check(ShortcutAction action, KeyChord chord) => Check(action, chord, ignoreConflicts: false);

    private ShortcutCheck Check(ShortcutAction action, KeyChord chord, bool ignoreConflicts)
    {
        var rules = Rules(chord, Own(action).Scope);
        if (chord == Own(action).DefaultChord)
        {
            rules = rules with { Warning = null }; // its own key again: "Find column" on Ctrl+F opens the editor's search, too
        }

        if (rules.Error is not null || ignoreConflicts)
        {
            return rules;
        }

        var conflict = _definitions.FirstOrDefault(d => d.Action != action && _chords[d.Action] == chord)?.Action;
        return rules with { Conflict = conflict, ConflictConnection = ConnectionFor(chord) };
    }

    /// <summary>
    /// Whether <paramref name="chord"/> may become the key of a connection (WP-66): the rules of a global action, and
    /// whether an action or another connection has it.
    /// </summary>
    public ShortcutCheck CheckConnection(Guid profileId, KeyChord chord)
    {
        var rules = Rules(chord, ShortcutScope.Global);
        if (rules.Error is not null)
        {
            return rules;
        }

        var conflict = _definitions.FirstOrDefault(d => _chords[d.Action] == chord)?.Action;
        var other = ConnectionFor(chord) is { } id && id != profileId ? id : (Guid?)null;
        return rules with { Conflict = conflict, ConflictConnection = other };
    }

    /// <summary>What Windows, typing, the editors and the grid say about a key in a scope, without the conflicts.</summary>
    private static ShortcutCheck Rules(KeyChord chord, ShortcutScope scope)
    {
        if (Reserved(chord.Text) is { } reserved)
        {
            return new ShortcutCheck(reserved, null, null);
        }

        if (chord.Ctrl && chord.Alt)
        {
            return new ShortcutCheck(TextFormat.Format(SettingsText.CtrlAltIsAltGr), null, null);
        }

        if (!chord.Ctrl && !chord.Alt && !chord.IsFunctionKey)
        {
            return new ShortcutCheck(SettingsText.NeedsCtrlOrAlt, null, null);
        }

        var inGrid = scope is ShortcutScope.Grid or ShortcutScope.GridAndForm;
        if (inGrid && chord.Text == "ctrl+c")
        {
            return new ShortcutCheck(SettingsText.GridCopiesFirst, null, null);
        }

        var warning = scope == ShortcutScope.Global && (TakenFromEditors(chord.Text) ?? TakenFromGrid(chord.Text)) is { } taken
            ? TextFormat.Format(SettingsText.TakenFromEditor, chord.Label, taken)
            : inGrid && TakenFromGrid(chord.Text) is { } fromGrid
                ? TextFormat.Format(SettingsText.TakenFromEditor, chord.Label, fromGrid)
                : chord.Shift && chord.Alt && !chord.Ctrl
                    ? SettingsText.AltShiftSwitchesLanguage
                    : null;
        return new ShortcutCheck(null, null, warning);
    }

    /// <summary>
    /// The stored differences after giving <paramref name="action"/> the chord (null: no shortcut). If another action had
    /// it, that one loses it. Unknown entries stay.
    /// </summary>
    public SettingsMap With(ShortcutAction action, KeyChord? chord)
    {
        var result = Overrides.ToDictionary();
        Release(result, chord, except: action);
        Store(result, action, chord);
        return SettingsMap.From(result);
    }

    /// <summary>
    /// Takes the chord from every action that has it stored or as its default – also from one that does not get it because another has it, too:
    /// left with its entry, it would have the key as soon as the other lost it (code review of R33, 1).
    /// </summary>
    private void Release(Dictionary<string, string> overrides, KeyChord? chord, ShortcutAction? except)
    {
        foreach (var other in _definitions.Where(d => chord is not null && d.Action != except && Given(d) == chord && !YieldsByItself(d)))
        {
            Store(overrides, other.Action, null);
        }
    }

    /// <summary>The key an action has by its entry or its default, whether it gets it or not.</summary>
    private KeyChord? Given(ShortcutDefinition definition) =>
        Overrides.TryGetValue(definition.Action.ToString(), out var stored) && (stored.Length == 0 || KeyChord.Parse(stored) is not null)
            ? KeyChord.Parse(stored)
            : definition.DefaultChord;

    /// <summary>One key press can reach both.</summary>
    private static bool Meet(ShortcutScope a, ShortcutScope b) =>
        a == ShortcutScope.Global || b == ShortcutScope.Global || a == b || a == ShortcutScope.GridAndForm || b == ShortcutScope.GridAndForm;

    /// <summary>
    /// The stored differences after <paramref name="action"/> lost its key to a connection (WP-66). A yielding default the user
    /// has not set keeps no entry: it gives way by itself and gets its key back once the connection lets it go (Review WP-39).
    /// </summary>
    public SettingsMap Losing(ShortcutAction action)
    {
        var result = Overrides.ToDictionary();
        Release(result, _chords[action], except: null);
        return SettingsMap.From(result);
    }

    /// <summary>A yielding default without the user's own key: storing "no key" for it would keep it from coming back.</summary>
    private bool YieldsByItself(ShortcutDefinition definition) =>
        definition.Yields && !Overrides.ContainsKey(definition.Action.ToString());

    /// <summary>
    /// The stored differences without the one of <paramref name="action"/> (back to its default). Like <see cref="With"/>, an
    /// action that has the default chord meanwhile loses it (R4a: both had it, and one of them silently did nothing).
    /// </summary>
    public SettingsMap Without(ShortcutAction action) => With(action, Own(action).DefaultChord);

    /// <summary>All defaults again; unknown entries (of a newer version) stay.</summary>
    public SettingsMap Reset() =>
        SettingsMap.From(Overrides.Where(e => !Enum.GetNames<ShortcutAction>().Contains(e.Key)));

    /// <summary>
    /// The stored keys of connections after giving <paramref name="profileId"/> the chord (null: none, also when the
    /// connection was deleted). Another connection with it loses it; an action with it is the caller's (<see cref="With"/>).
    /// Unknown entries stay.
    /// </summary>
    public SettingsMap WithConnection(Guid profileId, KeyChord? chord)
    {
        var result = ConnectionsWithout([chord])
            .Where(e => !(Guid.TryParse(e.Key, out var id) && id == profileId))
            .ToDictionary();
        if (chord is not null)
        {
            result[profileId.ToString()] = chord.Text;
        }

        return SettingsMap.From(result);
    }

    /// <summary>
    /// The stored keys of connections without those that have one of <paramref name="chords"/>, for an action taking them
    /// (<see cref="With"/>, <see cref="Without"/>, <see cref="Reset"/>): with the same key the action wins, and the
    /// connection's key silently did nothing (as R4a for two actions).
    /// </summary>
    public SettingsMap ConnectionsWithout(IEnumerable<KeyChord?> chords)
    {
        var taken = chords.OfType<KeyChord>().ToHashSet();
        return SettingsMap.From(ConnectionOverrides.Where(e =>
            !(Guid.TryParse(e.Key, out var id) && ConnectionChord(id) is { } chord && taken.Contains(chord))));
    }

    /// <summary>
    /// The default keys of all actions: the connections that lose theirs on <see cref="Reset"/>. Yielding defaults are left out –
    /// they give way to a connection's key after the reset too (WP-39).
    /// </summary>
    public IEnumerable<KeyChord?> Defaults => _definitions.Where(d => !d.Yields).Select(d => d.DefaultChord);

    private void Store(Dictionary<string, string> overrides, ShortcutAction action, KeyChord? chord)
    {
        if (chord == Own(action).DefaultChord)
        {
            overrides.Remove(action.ToString());
        }
        else
        {
            overrides[action.ToString()] = chord?.Text ?? "";
        }
    }
}
