using System.Text.Json.Serialization;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Settings;

public enum ThemeMode
{
    /// <summary>Follow the Windows setting (default).</summary>
    System,
    Light,
    Dark,
}

/// <summary>
/// What the dock on the right shows (WP-92, ADR 0052): one panel at a time, for the whole window. Form and inspector show
/// the active tab's row and column; the change overview and the help belong to no tab.
/// </summary>
public enum DockPanel
{
    None,

    /// <summary>The column of the focused cell: type, keys, indexes, statistics, use in code.</summary>
    Inspector,

    /// <summary>The focused row as a form (WP-21, WP-56).</summary>
    Form,

    /// <summary>The open changes of the active workspace (WP-30).</summary>
    Changes,

    /// <summary>The help on a topic (WP-89).</summary>
    Help,

    /// <summary>The workspaces of the shown connection (WP-39): tabs, open transaction, last used, notes.</summary>
    Workspaces,

    /// <summary>What agents asked over MCP in this run (WP-99).</summary>
    Agents,
}

/// <summary>Where the C# model's entity and property names appear next to table and column names (WP-12).</summary>
public enum ClrNameDisplay
{
    /// <summary>Only database names.</summary>
    Off,

    /// <summary>Database name first, the C# name beside it in a subdued style (default).</summary>
    Beside,

    /// <summary>The C# name first, the database name beside it.</summary>
    Front,
}

/// <summary>Where a use in code opens (WP-40, ADR 0030).</summary>
public enum CodeEditor
{
    /// <summary>The Visual Studio instance with the solution open, at the line (default).</summary>
    VisualStudio,

    /// <summary>Visual Studio Code (<c>code -g file:line</c>).</summary>
    VsCode,

    /// <summary>The program Windows opens <c>.cs</c> files with (no line).</summary>
    System,
}

/// <summary>
/// When the cell menu and the form count the rows behind incoming foreign keys (WP-21). The counts run on the workspace's
/// session, one after the other: a jump or a page waits until the running one has ended.
/// </summary>
public enum FkCountMode
{
    /// <summary>All of them as soon as the menu opens or the form stays on a row (default).</summary>
    Immediately,

    /// <summary>Only the entry the mouse rests on: a jump waits for at most one count.</summary>
    OnHover,
}

/// <summary>Where "Open linked" at an FK jump of a table tab opens the relationship (WP-114).</summary>
public enum LinkTarget
{
    /// <summary>The read-only detail pane under the tab's grid (default).</summary>
    DetailPane,

    /// <summary>A linked tab beside the source (WP-113).</summary>
    Tab,
}

/// <summary>When a newly opened table tab reads its first rows.</summary>
public enum RowLoadMode
{
    /// <summary>As soon as the data view shows (default).</summary>
    Immediately,

    /// <summary>
    /// Only when asked for: "Load", F5, applying filters or sorting by a header. Filters can be set first on a big table or
    /// view, whose first page may already be a full scan with a sort.
    /// </summary>
    OnRequest,
}

/// <summary>How a new table tab without a filter filters (WP-79).</summary>
public enum FilterStart
{
    /// <summary>The filter bar with its rows (default).</summary>
    FilterBar,

    /// <summary>A condition written in SQL, as in the WHERE field of SQL Developer.</summary>
    SqlCondition,
}

/// <summary>What "SQL" in a table's filter bar shows and opens in the SQL editor.</summary>
public enum FilterSqlColumns
{
    /// <summary>The grid's own statement: ROWID, each column (LOBs as preview and length), the first page (default).</summary>
    Listed,

    /// <summary><c>SELECT t.*</c> with the filter and the sorting, without ROWID and page.</summary>
    Star,
}

/// <summary>How the tab bar shows more tabs than fit its width.</summary>
public enum TabBarLayout
{
    /// <summary>One row that scrolls sideways (default).</summary>
    SingleRow,

    /// <summary>
    /// The tabs wrap onto further rows in their order (no row moves when a tab becomes active); past
    /// three rows the bar scrolls up and down.
    /// </summary>
    MultiRow,
}

/// <summary>User preferences of the app (not per connection). Saved as <c>settings.json</c> in the data directory.</summary>
public sealed record AppSettings
{
    public static readonly AppSettings Default = new();

    public ThemeMode Theme { get; init; } = ThemeMode.System;

    /// <summary>Language of the user interface (WP-29); takes effect at the next start. <c>--lang</c> overrides it for a session.</summary>
    public UiLanguage Language { get; init; } = UiLanguage.English;

    /// <summary>
    /// A connection's group in front of its name outside the connection list (<c>Kunde A › DEV</c>): connections of
    /// different groups often share a name. On by default.
    /// </summary>
    public bool ShowConnectionGroup { get; init; } = true;

    /// <summary>
    /// The workspace bar shows every open connection of the window with its workspaces side by side, instead of only the shown
    /// one's (WP-121): for few workspaces and frequent switching between two or three connections. Off by default.
    /// </summary>
    public bool ConnectionsInBar { get; init; }

    /// <summary>
    /// The explorer lists views and materialized views in a section of their own (Tables | Views | PL/SQL) instead of with
    /// the tables. Off by default.
    /// </summary>
    public bool ViewsInOwnSection { get; init; }

    /// <summary>One row of tabs that scrolls sideways (default) or several rows.</summary>
    public TabBarLayout TabBar { get; init; } = TabBarLayout.SingleRow;

    /// <summary>
    /// Ping idle sessions regularly (<see cref="Connections.ConnectionKeepAlive"/>): a lost connection shows up at once,
    /// and firewalls do not drop idle connections. Keeps sessions alive against a database <c>IDLE_TIME</c> as well.
    /// </summary>
    public bool KeepAlive { get; init; } = true;

    /// <summary>
    /// Connect again by itself when a connection is lost and none of its workspaces had uncommitted work, restoring the
    /// workspaces where the user is; while the network is away, again with pauses (<see cref="Connections.ReconnectPolicy"/>).
    /// Off by default.
    /// </summary>
    public bool AutoReconnect { get; init; }

    /// <summary>
    /// Connecting fills the explorer from the schema read last time (WP-47, <see cref="Schema.SchemaStateStore"/>) and reads
    /// the schema again in the background; meanwhile the explorer shows when that state is from. On by default.
    /// </summary>
    public bool SchemaFromCache { get; init; } = true;

    /// <summary>
    /// After connecting, the schema's structure is read in the background and compared with what the user saw last (WP-47):
    /// "N changes since …" in the status bar, the changes in a dialog. On by default.
    /// </summary>
    public bool SinceLastVisit { get; init; } = true;

    /// <summary>
    /// The schema of each open connection is looked at again while it is open (WP-120): a cheap query, and only if something moved the
    /// structure. Without <see cref="SinceLastVisit"/> it does nothing. On by default.
    /// </summary>
    public bool WatchSchema { get; init; } = true;

    /// <summary>
    /// Seconds to wait for a row another session has locked before writing gives up with a lock conflict
    /// (<c>SELECT … FOR UPDATE WAIT n</c>, 1–60).
    /// </summary>
    public int LockWaitSeconds { get; init; } = Query.DmlBuilder.DefaultLockWaitSeconds;

    /// <summary>When incoming foreign keys are counted in the cell menu and the form.</summary>
    public FkCountMode FkCounts { get; init; } = FkCountMode.Immediately;

    /// <summary>
    /// Log when the UI thread does not respond for a noticeable time, with what caused it, and the stacks of all threads for
    /// long stalls if the <c>dotnet-stack</c> tool is installed (ADR 0016). Off by default: a tool for finding the cause of
    /// a stall, not for every day.
    /// </summary>
    public bool DiagnoseUiStalls { get; init; }

    /// <summary>
    /// Ask GitHub at start, and every <see cref="UpdateCheckHours"/> while the app runs, whether a newer version is out
    /// (WP-32, ADR 0024) – only reports it; downloading and installing wait for a click. Only an installed FerretSharp checks.
    /// </summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>
    /// With <see cref="CheckForUpdates"/> on, check again after this many hours while the app runs (since the last check);
    /// 0 or less: only at start.
    /// </summary>
    public int UpdateCheckHours { get; init; } = 4;

    /// <summary>Entity and property names of a linked C# project beside the database names (explorer, grid, column search).</summary>
    public ClrNameDisplay ClrNames { get; init; } = ClrNameDisplay.Beside;

    /// <summary>Where a use of a column in the code opens (WP-40).</summary>
    public CodeEditor CodeEditor { get; init; } = CodeEditor.VisualStudio;

    /// <summary>
    /// Shortcuts that differ from the defaults (WP-25): action name → key combination (<c>ctrl+shift+o</c>), empty for
    /// none. Read through <see cref="ShortcutMap"/>.
    /// </summary>
    public SettingsMap Shortcuts { get; init; } = SettingsMap.Empty;

    /// <summary>
    /// Shortcuts of connections (WP-66): connection id → key combination; the key shows the connection, connecting it
    /// first. In the settings, not in the profile: <see cref="ShortcutMap"/> checks them against the actions, and an
    /// imported connection brings no keys of someone else. Read through <see cref="ShortcutMap"/>.
    /// </summary>
    public SettingsMap ConnectionShortcuts { get; init; } = SettingsMap.Empty;

    /// <summary>
    /// Tables no way between two tables goes through (WP-74), per connection id: e.g. who created a row or the client,
    /// which would be on every way. In the settings like <see cref="ConnectionShortcuts"/>; forgotten with the connection.
    /// </summary>
    public TableListMap PathAvoidedTables { get; init; } = TableListMap.Empty;

    /// <summary>
    /// The change overview (WP-30) was open beside the tabs – the setting before the dock (WP-92), read only while
    /// <see cref="Dock"/> is not set (<see cref="ShownDock"/>) and written alongside it, so an older FerretSharp still finds it.
    /// </summary>
    public bool ChangesPanelOpen { get; init; }

    /// <summary>Width of the change overview before the dock (WP-92); read only while <see cref="DockWidth"/> is not set.</summary>
    public int? ChangesPanelWidth { get; init; }

    /// <summary>
    /// The panel open in the dock on the right (WP-92, ADR 0052) – it opens again after a restart. Null in settings of a
    /// version before the dock: then <see cref="ChangesPanelOpen"/> decides (<see cref="ShownDock"/>).
    /// </summary>
    public DockPanel? Dock { get; init; }

    /// <summary>Width of the dock in pixels, one for every panel, as the user dragged it; null for the default.</summary>
    public int? DockWidth { get; init; }

    /// <summary>The panel of the dock, also from settings written before the dock (an open change overview).</summary>
    [JsonIgnore]
    public DockPanel ShownDock => Dock ?? (ChangesPanelOpen ? DockPanel.Changes : DockPanel.None);

    /// <summary>The dragged width of the dock, also the one of the change overview before the dock; null for the default.</summary>
    [JsonIgnore]
    public int? ShownDockWidth => DockWidth ?? ChangesPanelWidth;

    /// <summary>Width of the explorer in pixels, as the user dragged it; null for the default. One for every connection.</summary>
    public int? ExplorerWidth { get; init; }

    /// <summary>
    /// Width of the list of ways beside the diagram of "Path to …" (WP-74) in pixels, as the user dragged it; null for the
    /// default. One for every relationship view.
    /// </summary>
    public int? PathsPanelWidth { get; init; }

    /// <summary>
    /// Height of the dock below the diagram of "Build query" in the relationship view (WP-97; until then a side panel with
    /// its width, <c>QueryPanelWidth</c>, ignored now) in pixels, as the user dragged it; null for the default. One for
    /// every relationship view.
    /// </summary>
    public int? QueryDockHeight { get; init; }

    /// <summary>
    /// Long lines wrap in the LOB editor – the dialog's switch for text with line breaks, kept for the next dialog and
    /// after a restart. Text without line breaks always starts wrapped.
    /// </summary>
    public bool LobWordWrap { get; init; }

    /// <summary>
    /// The audit template (WP-26, <c>docs/audit-templates.md</c>) as a file, e.g. in the company's repository; null or empty
    /// for the built-in one. Read through <see cref="Audit.AuditTemplateSource"/>. A connection group or a connection can
    /// have its own (<see cref="AuditTemplateGroups"/>, <see cref="Connections.ConnectionProfile.AuditTemplatePath"/>).
    /// </summary>
    public string? AuditTemplatePath { get; init; }

    /// <summary>
    /// Audit templates of connection groups (WP-51): group name → file. Each group of systems has its own template; a group
    /// without an entry takes <see cref="AuditTemplatePath"/>. An entry stays when no connection has the group any more
    /// (renamed): the settings page shows it as such (decision of the user, 2026-10-17).
    /// </summary>
    public SettingsMap AuditTemplateGroups { get; init; } = SettingsMap.Empty;

    /// <summary>
    /// The table designer starts with its audit box on when the table has an audit table (WP-26): a changed column is
    /// brought into the audit table and trigger in the same script. Off: the box starts off and is ticked when wanted.
    /// Opening the designer from the audit line above the columns turns it on either way. On by default.
    /// </summary>
    public bool SyncAuditInDesigner { get; init; } = true;

    /// <summary>
    /// FerretSharp offers to create audit tables (WP-26): "Create audit…" in the audit line, the audit box in the designer
    /// of a table without one and of a new table. Off: existing audit tables are still shown and brought up to date, new
    /// ones are never created. On by default.
    /// </summary>
    public bool CreateAuditTables { get; init; } = true;

    /// <summary>
    /// The grid of an audit table tints the cells that differ from the version before and marks inserts and deletes (WP-63):
    /// one query more per block of rows, on the audit table by its base key. On by default.
    /// </summary>
    public bool HighlightAuditChanges { get; init; } = true;

    /// <summary>
    /// Values of the display column beside foreign key values in the grid (WP-31): <c>4711 · PetersPizza</c>. On by default.
    /// </summary>
    public bool ShowDisplayNames { get; init; } = true;

    /// <summary>
    /// The file of the display columns (WP-31, ADR 0022), e.g. in the company's repository so colleagues share them; null or
    /// empty for <c>display-columns.json</c> in the data folder. Read through <see cref="Display.DisplayColumnSource"/>.
    /// </summary>
    public string? DisplayColumnsPath { get; init; }

    /// <summary>
    /// The exceptions file of the report (WP-72, ADR 0042): tables that are meant to have no entity, e.g. in the company's
    /// repository so colleagues share them; null or empty for <c>report-exceptions.json</c> in the data folder. A connection
    /// group can have its own (<see cref="ReportExceptionsGroups"/>). Read through <see cref="ClrModel.ReportExceptionSource"/>.
    /// </summary>
    public string? ReportExceptionsPath { get; init; }

    /// <summary>
    /// Exceptions files of connection groups (WP-72): group name → file, as <see cref="AuditTemplateGroups"/>. A group without
    /// an entry takes <see cref="ReportExceptionsPath"/>.
    /// </summary>
    public SettingsMap ReportExceptionsGroups { get; init; } = SettingsMap.Empty;

    /// <summary>
    /// The folder of the personal SQL scripts (WP-77, ADR 0046); null or empty for <c>scripts</c> in the data folder. Read
    /// through <see cref="Scripts.ScriptLibrary"/>.
    /// </summary>
    public string? SqlScriptsPath { get; init; }

    /// <summary>
    /// The folder of the general SQL scripts (WP-77): scripts for any Oracle database (locks, sessions), e.g. in a shared
    /// repository; null or empty for none. Every connection sees it.
    /// </summary>
    public string? SqlScriptsGeneralPath { get; init; }

    /// <summary>
    /// The script folders of connection groups (WP-77): group name → folder, as <see cref="AuditTemplateGroups"/>. Only the
    /// connections of a group see its folder – the scripts of a product.
    /// </summary>
    public SettingsMap SqlScriptsGroups { get; init; } = SettingsMap.Empty;

    /// <summary>The Oracle type on the last line of a column header (table grid and SQL result). On by default.</summary>
    public bool ShowColumnTypes { get; init; } = true;

    /// <summary>
    /// <c>NOT NULL</c> on the last line of a column header. On by default; with <see cref="ShowColumnTypes"/> off as well,
    /// the header has no such line.
    /// </summary>
    public bool ShowNotNull { get; init; } = true;

    /// <summary>What "SQL" in a table's filter bar shows: the grid's statement (default) or <c>SELECT t.*</c>.</summary>
    public FilterSqlColumns FilterSql { get; init; } = FilterSqlColumns.Listed;

    /// <summary>
    /// The DDL view leaves the object's own owner out (<see cref="Ddl.DdlOwner.Omit"/>), for running the DDL under another
    /// owner; other schemas stay. The view's switch and the settings page set it; off by default.
    /// </summary>
    public bool DdlWithoutOwner { get; init; }

    /// <summary>
    /// The completion of the SQL editor and the SQL condition inserts names of tables, views and columns in lower case
    /// (<c>kunden</c>), quoted names as they are (<c>"Kunden"</c>), keywords in upper case. Off by default (feedback
    /// 2026-12-10, decision of the user: an option).
    /// </summary>
    public bool CompletionLowercase { get; init; }

    /// <summary>How formatting SQL (Shift+Alt+F, WP-111) writes keywords, data types and built-in functions; default upper case.</summary>
    public Query.SqlKeywordCase SqlFormatKeywordCase { get; init; } = Query.SqlKeywordCase.Upper;

    /// <summary>Blanks per level when formatting SQL (WP-111): 2 or 4 (default).</summary>
    public int SqlFormatIndent { get; init; } = 4;

    /// <summary>
    /// The SQL editor shows the enum member behind a literal in grey (<c>STATUS = 'O'</c> Offen, WP-108); on by default (plan
    /// agreed 2026-12-21).
    /// </summary>
    public bool SqlEnumHints { get; init; } = true;

    /// <summary>
    /// The SQL editor marks tables and qualified columns the schema cache does not know, without a round trip (WP-108); on by
    /// default (plan agreed 2026-12-21).
    /// </summary>
    public bool SqlNameMarkers { get; init; } = true;

    /// <summary>
    /// The view a table tab opens on when nothing asks for another one (explorer, command palette, diagrams, a column
    /// header's menu): the data (default) or one of the detail views. A jump to referencing or referenced rows opens the
    /// data, a link its own view, a restored tab its saved view.
    /// </summary>
    public Workspaces.TabMode OpenView { get; init; } = Workspaces.TabMode.Data;

    /// <summary>
    /// A new table tab opens on the view chosen last at a table tab's view switch (<see cref="LastView"/>) instead of
    /// <see cref="OpenView"/> – the entry "Last chosen view" of the same list. Off by default; global and kept across
    /// restarts (decision of the user, 2026-12-10).
    /// </summary>
    public bool OpenLastView { get; init; }

    /// <summary>The view chosen last at a table tab's view switch; written only while <see cref="OpenLastView"/> is on.</summary>
    public Workspaces.TabMode LastView { get; init; } = Workspaces.TabMode.Data;

    /// <summary>
    /// An FK jump opens a preview tab (WP-90): the next jump out of it takes its place as long as it was not touched (filter,
    /// sort, view, edit, pin, double click on its title). Ctrl+click opens a tab that stays. On by default (decision of the user).
    /// </summary>
    public bool PreviewTabs { get; init; } = true;

    /// <summary>
    /// Where "Open linked" at an FK jump of a table tab opens the relationship (WP-114): in the tab's read-only detail pane
    /// (default, decision of the user 2026-12-09) or as a linked tab (WP-113). A jump from a query result always opens a tab.
    /// </summary>
    public LinkTarget LinkOpens { get; init; } = LinkTarget.DetailPane;

    /// <summary>When a newly opened table tab without filters reads its first rows; a restored tab reads them as before.</summary>
    public RowLoadMode LoadRows { get; init; } = RowLoadMode.Immediately;

    /// <summary>
    /// Whether a new table tab without a filter starts with the filter bar (default) or a SQL condition (WP-79). A tab that
    /// brings filter rows (an FK jump, a link, a preset) opens in the filter bar either way.
    /// </summary>
    public FilterStart FilterStart { get; init; } = FilterStart.FilterBar;

    /// <summary>
    /// How each linked project writes the C# of a query from the relationship diagram (WP-69): namespace, DTO, LinqKit, its
    /// own mapping lines – the last choice, read and written through <see cref="ClrModel.QueryCodeStyle"/>.
    /// </summary>
    public SettingsMap QueryCodeStyles { get; init; } = SettingsMap.Empty;

    /// <summary>
    /// FerretSharp's MCP server for agents (WP-99, ADR 0058): while on, an agent started with <c>FerretSharp.exe --mcp</c>
    /// reaches the connections open in the window that are released for it. Off by default.
    /// </summary>
    public bool AgentServer { get; init; }

    /// <summary>
    /// Agents may read the statements of the app attached on the page "App statements" (WP-99 M4, tool <c>app_statements</c>).
    /// Off by default (decision of the user 2026-12-04).
    /// </summary>
    public bool AgentAppStatements { get; init; }
}

/// <summary>
/// The one place that holds the current settings; every change goes through <see cref="UpdateAsync"/>, so changes
/// of different settings (theme, keep-alive) never overwrite each other.
/// </summary>
public sealed class AppSettingsService(SettingsStore store, AppSettings initial)
{
    private readonly Lock _lock = new();
    private AppSettings _current = initial;

    public AppSettings Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>A setting changed (raised before saving, on the caller's thread).</summary>
    public event Action? Changed;

    /// <summary>
    /// The settings of this session: read from the file, or – if it cannot be read – defaults, with a copy of the file kept
    /// and the user told at start (R4a). Without a copy, nothing is saved in this session, so the file stays as it is. A
    /// file with single settings this version cannot read keeps the others; those get their defaults, the same way.
    /// </summary>
    public static async Task<AppSettingsService> OpenAsync(SettingsStore store, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            var read = await store.ReadAsync(cancellationToken);
            if (read.Skipped.Count == 0)
            {
                return new AppSettingsService(store, read.Settings);
            }

            // Formatted when asked: the language is one of the settings read, and the app sets it only after this (code review).
            var names = string.Join(", ", read.Skipped);
            try
            {
                var copy = store.KeepCopy(now);
                return new AppSettingsService(store, read.Settings) { LaterNotice = () => TextFormat.Format(SettingsText.SomeNotReadKept, store.FilePath, names, copy) };
            }
            catch (Exception copyFailed) when (copyFailed is IOException or UnauthorizedAccessException)
            {
                return new AppSettingsService(store, read.Settings)
                {
                    LaterNotice = () => TextFormat.Format(SettingsText.SomeNotReadNotSaving, store.FilePath, names),
                    NotSavingLater = true,
                };
            }
        }
        catch (Exception ex) when (ex is SettingsStoreException or IOException or UnauthorizedAccessException)
        {
            try
            {
                var copy = store.KeepCopy(now);
                return new AppSettingsService(store, AppSettings.Default) { StartupNotice = TextFormat.Format(SettingsText.NotReadKept, ex.Message, copy) };
            }
            catch (Exception copyFailed) when (copyFailed is IOException or UnauthorizedAccessException)
            {
                return new AppSettingsService(store, AppSettings.Default)
                {
                    StartupNotice = TextFormat.Format(SettingsText.NotReadNotSaving, ex.Message),
                    NotSaving = SettingsText.NotSavingThisSession,
                };
            }
        }
    }

    /// <summary>What the user should know about the settings file at start (it could not be read, R4a); null if nothing.</summary>
    public string? StartupNotice
    {
        get => field ?? LaterNotice?.Invoke();
        init;
    }

    /// <summary>The notice of a file read in part, in the language of the moment it is shown.</summary>
    private Func<string>? LaterNotice { get; init; }

    /// <summary>
    /// Why changes are not saved in this session; null if they are. Set when the file could not be read and no copy of it
    /// could be kept: a save would replace it with defaults (R4a).
    /// </summary>
    public string? NotSaving
    {
        get => field ?? (NotSavingLater ? SettingsText.NotSavingThisSession : null);
        init;
    }

    private bool NotSavingLater { get; init; }

    /// <summary>Applies the change at once and saves all settings.</summary>
    /// <exception cref="IOException">The file could not be written (or is not, <see cref="NotSaving"/>); the change stays in effect for this session.</exception>
    public async Task UpdateAsync(Func<AppSettings, AppSettings> change, CancellationToken cancellationToken)
    {
        AppSettings snapshot;
        lock (_lock)
        {
            snapshot = _current = change(_current);
        }

        Changed?.Invoke();
        if (NotSaving is { } reason)
        {
            throw new IOException(reason);
        }

        await store.SaveAsync(snapshot, cancellationToken);
    }
}
