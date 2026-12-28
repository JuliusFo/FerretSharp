using FerretSharp.Core.Data;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

public sealed partial class ShellState
{
    private readonly List<WorkspaceTabs> _workspaces;

    /// <summary>Per open connection its active workspace, kept while the connection is in the background.</summary>
    private readonly Dictionary<Guid, Guid> _activeByConnection;

    /// <summary>Open workspaces of all open connections (their tabs stay mounted); per connection in bar order.</summary>
    public IReadOnlyList<WorkspaceTabs> AllWorkspaces => _workspaces;

    /// <summary>Open workspaces of the shown connection, in bar order.</summary>
    public IReadOnlyList<WorkspaceTabs> Workspaces => _workspaces.Where(w => w.ConnectionId == CurrentConnection).ToList();

    /// <summary>A workspace's tabs, whichever connection it belongs to.</summary>
    public WorkspaceTabs? FindWorkspace(Guid workspaceId) => _workspaces.FirstOrDefault(w => w.WorkspaceId == workspaceId);

    /// <summary>
    /// The active workspace of an open connection, shown or in the background (WP-83: the DDL proposal of the schema
    /// comparison runs there without switching to it); null if the connection has none.
    /// </summary>
    public WorkspaceTabs? ActiveWorkspaceOf(Guid connectionId) =>
        _activeByConnection.TryGetValue(connectionId, out var active) ? FindWorkspace(active) : null;

    /// <summary>The connection shown (WP-24); null if none.</summary>
    public Guid? CurrentConnection { get; private set; }

    public WorkspaceTabs? ActiveWorkspace { get; private set; }

    public IReadOnlyList<WorkspaceTab> Tabs => ActiveWorkspace?.Tabs ?? [];

    public WorkspaceTab? ActiveTab => ActiveWorkspace?.ActiveTab;

    /// <summary>The tabs of the active workspace in the tab bar: all but those shown in a window of their own (WP-115).</summary>
    public IReadOnlyList<WorkspaceTab> BarTabs => ActiveWorkspace?.Bar ?? [];

    /// <summary>
    /// The user sees the tab: the active one with the explorer, or one in a window of its own (WP-115) – mounted only there,
    /// and on screen whatever this window shows.
    /// </summary>
    public bool Shows(WorkspaceTab tab) => !tab.InBar || (ReferenceEquals(ActiveTab, tab) && Page == ShellPage.Explorer);

    /// <summary>
    /// Aligns the tabs of one connection with its open workspaces: restores tabs of newly opened ones from their saved
    /// state (tables that no longer exist are dropped), forgets closed ones and follows its active workspace. Other
    /// connections' workspaces stay as they are.
    /// </summary>
    public void SyncWorkspaces(Guid connectionId, IReadOnlyList<Workspace> open, Guid? activeId, SchemaCache schema) => Set(() =>
    {
        var existing = _workspaces.Where(w => w.ConnectionId == connectionId).ToDictionary(w => w.WorkspaceId);
        var at = _workspaces.FindIndex(w => w.ConnectionId == connectionId);
        _workspaces.RemoveAll(w => w.ConnectionId == connectionId);
        var synced = open.Select(workspace => existing.GetValueOrDefault(workspace.Id) ?? Restored(workspace, connectionId, schema)).ToList();
        foreach (var closed in existing.Values.Except(synced))
        {
            closed.Clear(remember: false); // a workspace closed meanwhile: its tabs stop their work (second review of WP-44)
        }

        _schemas[connectionId] = schema;
        _workspaces.InsertRange(at < 0 ? _workspaces.Count : at, synced);

        // A satellite waiting for a workspace that did not come back (closed meanwhile, WP-115) has nothing to show.
        foreach (var satellite in Work.Satellites.Open.Where(s => s.IsWaiting && s.ConnectionId == connectionId && FindWorkspace(s.Tab.WorkspaceId) is null).ToList())
        {
            satellite.End();
        }

        var active = synced.FirstOrDefault(w => w.WorkspaceId == activeId) ?? synced.FirstOrDefault();
        if (active is null)
        {
            _activeByConnection.Remove(connectionId);
        }
        else
        {
            _activeByConnection[connectionId] = active.WorkspaceId;
        }

        if (connectionId == CurrentConnection)
        {
            FollowCurrent();
        }
    });

    /// <summary>
    /// Forgets the workspace tabs of a connection (disconnected, lost, connecting again). Their state is saved by then. The
    /// windows of its tabs (WP-115) wait for the workspace to come back (review WP-115, decision of the user); one whose tab
    /// is not saved (the draft of a new table) closes. The tabs' work ends; that a tab was watched is kept for the one restored
    /// in its place (review 2026-12-21, M1: it came back unwatched without a word, and its hold kept the watch session).
    /// </summary>
    public void ClearWorkspaces(Guid connectionId) => Set(() =>
    {
        foreach (var workspace in _workspaces.Where(w => w.ConnectionId == connectionId))
        {
            var saved = workspace.Tabs.Where(t => t.IsSaved).ToList(); // the list as SaveTabs saves it
            foreach (var tab in workspace.Tabs.Where(t => t.Satellite is not null).ToList())
            {
                if (saved.IndexOf(tab) is >= 0 and var index)
                {
                    tab.Satellite!.Wait(connectionId, index);
                }
                else
                {
                    tab.Satellite!.End();
                }
            }

            Work.EndedWatches[workspace.WorkspaceId] =
            [
                .. saved.OfType<TableTab>().Where(t => t.Watch is not null || t.WatchEnd is not null).Select(t => new EndedWatch(
                    saved.IndexOf(t), t.Table.Ref, t.Watch is { } watch ? new TabWatchEnd(watch.Interval, GridText.Watch_ConnectionGone) : t.WatchEnd!)),
            ];
            foreach (var tab in workspace.Tabs)
            {
                tab.StopWork();
            }
        }

        _workspaces.RemoveAll(w => w.ConnectionId == connectionId);
        _activeByConnection.Remove(connectionId);
        _schemas.Remove(connectionId);
        if (connectionId == CurrentConnection)
        {
            FollowCurrent();
        }
    });

    /// <summary>Another connection is shown (WP-24): its active workspace and tabs become the active ones.</summary>
    public void ShowConnection(Guid? connectionId) => Set(() =>
    {
        // The user went elsewhere: what waits for another connection does not open later on its own.
        DropPendingExcept(connectionId);
        if (PendingUnlock is { } asked && FindWorkspace(asked)?.ConnectionId != connectionId)
        {
            PendingUnlock = null; // its dialog is gone with the connection shown: it came up again unasked (review 3.83.0 windows, A15)
        }

        if (SchemaHistoryOf != connectionId)
        {
            SchemaHistoryOf = null; // likewise
        }

        CurrentConnection = connectionId;
        SwitcherOpen = false;
        FollowCurrent();
    });

    private void FollowCurrent()
    {
        ActiveWorkspace = CurrentConnection is { } id && _activeByConnection.TryGetValue(id, out var active)
            ? _workspaces.FirstOrDefault(w => w.WorkspaceId == active)
            : null;
        if (ActiveWorkspace?.ActiveTab is { } tab)
        {
            tab.Visited = true;
        }

        OpenPendingSql();
        OpenPendingLink();
    }

    /// <summary>
    /// The settings as they are now (Shell.razor hands in <see cref="Core.Settings.AppSettingsService.Current"/>): how a new
    /// table tab starts (<see cref="TableOpening"/>).
    /// </summary>
    public Func<Core.Settings.AppSettings> CurrentSettings { get; set; } = () => Core.Settings.AppSettings.Default;

    /// <summary>
    /// Activates the tab of <paramref name="table"/> in the workspace <paramref name="workspaceId"/> or opens a new one at the
    /// end – without <paramref name="mode"/> on the view of the setting, its rows loaded now or on request
    /// (<see cref="TableOpening"/>). An open tab keeps its view and rows. A click of the user: the workspace is the one of the
    /// tab or the connection it was made in, never "the shown one" (review 3.76.0 structure, A8). Null if the workspace is gone.
    /// </summary>
    /// <param name="jumpToColumn">The grid scrolls to this column once it shows (<see cref="TableTab.JumpToColumn"/>, WP-88).</param>
    public TableTab? OpenTable(Guid? workspaceId, TableSummary table, TabMode? mode = null, string? jumpToColumn = null)
    {
        if (workspaceId is not { } id || FindWorkspace(id) is not { } workspace)
        {
            return null;
        }

        // Never a time travel tab (WP-78): the explorer opens the table as it is now.
        var tab = workspace.Tabs.OfType<TableTab>().FirstOrDefault(t => t.Table.Ref == table.Ref && t.TimeTravel is null);
        Set(() =>
        {
            if (tab is null)
            {
                var settings = CurrentSettings();
                tab = new TableTab(workspace.WorkspaceId, table) { RowsDeferred = TableOpening.DefersRows(settings) };
                if (mode is null)
                {
                    tab.UseViewOrData(TableOpening.View(settings));
                }

                // A tab without filter rows: the setting says whether it starts with a SQL condition (WP-79).
                if (TableOpening.StartsWithCondition(settings, timeTravel: false))
                {
                    tab.StartCondition("");
                }

                workspace.Add(tab);
            }

            if (mode is { } m)
            {
                tab.Mode = m;
            }

            tab.JumpToColumn = jumpToColumn ?? tab.JumpToColumn;
            ShowOpen(workspace, tab);
        });
        Present(workspace, tab!); // set in the change above
        return tab;
    }

    /// <summary>
    /// Opens a new tab (also if the table is already open) with the filters applied – used for FK jumps, so the tab
    /// the user came from keeps its own filters. It is placed right after the active tab. A jump from a time travel tab
    /// shows its target at the same point (WP-78, decision of the user) – unless <paramref name="now"/> asks for the table
    /// as it is now ("Jetzt öffnen" of a time travel tab).
    /// </summary>
    public TableTab? OpenFiltered(TableSummary table, IReadOnlyList<FilterCondition> filters, bool now = false)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var tab = FilteredTab(workspace, table, filters, now);
        return InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// An FK jump (WP-90) from the grid, the form, a SQL or LINQ result or the record diagram: like <see cref="OpenFiltered"/>,
    /// but with the setting on the new tab is a preview, and a jump out of an untouched preview tab takes its place – "Back"
    /// puts that one back. <paramref name="keepOpen"/> (Ctrl+click) opens a tab that stays.
    /// </summary>
    public TableTab? Jump(TableSummary table, IReadOnlyList<FilterCondition> filters, bool keepOpen = false)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var tab = FilteredTab(workspace, table, filters, now: false);
        if (keepOpen || !CurrentSettings().PreviewTabs)
        {
            return InsertAfterActive(workspace, tab);
        }

        tab.StartPreview();
        if (tab.Origin is { IsPreview: true } origin && !origin.LeavePreviewIfTouched() && workspace.Tabs.Contains(origin) && CanReplace(origin))
        {
            tab.ReplacedOrigin = true;
            Set(() =>
            {
                workspace.Replace(origin, tab);
                Page = ShellPage.Explorer;
            });
            return tab;
        }

        return InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// "Open linked" at an FK jump (WP-113): a tab of the jump's table right after <paramref name="source"/> that follows the
    /// focused row of the source along the relationship – it starts with the jump's rows. A tab that stays (never a preview);
    /// from a table tab it has the source as its origin ("Back") and its time travel point. Not for jumps into a base table
    /// (the link follows one relationship) or jumps without a target. <paramref name="resultSource"/>: the row source of a
    /// query result the jump starts from.
    /// </summary>
    public TableTab? OpenLinked(WorkspaceTab source, TableSummary table, FkJump jump, string? resultSource = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(jump);
        return CanLink(jump) ? OpenLinked(source, table, new FkLink(jump.ForeignKey, jump.Direction), jump.Filters, resultSource) : null;
    }

    /// <summary>
    /// "Open as tab" in a detail pane (WP-114): a linked tab beside the pane's tab along the same relationship, with the rows
    /// the pane shows – its own filters become the tab's filter rows (`feat/detail-pane-filters`); the pane closes (it keeps
    /// its relationship). Null if the pane has none.
    /// </summary>
    public TableTab? OpenDetailAsTab(DetailPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        if (pane.Tab is not { Link: { Confirmed: true } link } detail
            || OpenLinked(pane.Host, detail.Table, link.Relation, link.Filters, resultSource: null) is not { } tab)
        {
            return null;
        }

        tab.Sorts = detail.Sorts;
        tab.AppliedFilters = detail.AppliedFilters;
        tab.SetFilterRows(detail.EditedFilters());
        pane.SetOpen(false);
        return tab;
    }

    private TableTab? OpenLinked(WorkspaceTab source, TableSummary table, FkLink relation, IReadOnlyList<FilterCondition> filters, string? resultSource)
    {
        if (FindWorkspace(source.WorkspaceId) is not { } workspace || !workspace.Tabs.Contains(source))
        {
            return null;
        }

        var origin = source as TableTab;
        var tab = new TableTab(workspace.WorkspaceId, table)
        {
            Origin = origin, TimeTravel = origin?.TimeTravel, PointChecked = origin?.PointChecked == true,
        };
        origin?.Forward = null;
        origin?.KeepOpen(); // a preview source would give way to the next jump, and the link with it
        tab.LinkTo(new TabLink(source, relation, resultSource, filters));
        return Insert(workspace, tab, workspace.IndexOf(source) + 1);
    }

    /// <summary>
    /// "Open linked" at an FK jump, where the setting says (WP-114): from a table tab into its read-only detail pane
    /// (<see cref="LinkTarget.DetailPane"/>, the default), else – or from a query result – as a linked tab
    /// (<see cref="OpenLinked"/>). False if neither is possible: the caller jumps instead.
    /// </summary>
    public bool OpenLinkedWhereSet(WorkspaceTab source, TableSummary table, FkJump jump, string? resultSource = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(jump);
        if (!LinksToDetail(source))
        {
            return OpenLinked(source, table, jump, resultSource) is not null;
        }

        if (!CanLink(jump) || FindWorkspace(source.WorkspaceId) is not { } workspace || !workspace.Tabs.Contains(source))
        {
            return false;
        }

        var host = (TableTab)source;
        host.KeepOpen(); // a preview would give way to the next jump, the pane with it
        host.Detail!.Show(table, new FkLink(jump.ForeignKey, jump.Direction), jump.Filters);
        MarkDirty();
        NotifyChanged();
        return true;
    }

    /// <summary>"Open linked" from <paramref name="source"/> opens the detail pane (WP-114): a table tab, and the setting says so.</summary>
    public bool LinksToDetail(WorkspaceTab? source) =>
        source is TableTab { IsDetail: false } && CurrentSettings().LinkOpens == LinkTarget.DetailPane;

    /// <summary>The jump can open a linked tab (WP-113): it has a target, and it follows one relationship (not into a base table).</summary>
    public static bool CanLink(FkJump jump) => jump.IsAvailable && jump.Inherited is null;

    /// <summary>
    /// A new tab of a jump from the active tab – or the tab of the focused satellite (WP-115) – (its origin), with the filters
    /// applied – not placed yet.
    /// </summary>
    private TableTab FilteredTab(WorkspaceTabs workspace, TableSummary table, IReadOnlyList<FilterCondition> filters, bool now)
    {
        var origin = OpeningSource(workspace) as TableTab;
        var tab = new TableTab(workspace.WorkspaceId, table)
        {
            AppliedFilters = filters, Origin = origin, TimeTravel = now ? null : origin?.TimeTravel,
            PointChecked = origin?.PointChecked == true,
        };
        tab.SetFilterRows(filters);
        origin?.Forward = null; // a new jump replaces the way forward, like in a browser
        return tab;
    }

    /// <summary>
    /// Opens a new LINQ console tab ("LINQ 1", "LINQ 2" …) (WP-13), optionally with code and the declarations of its
    /// variables (a query from the diagram, WP-69). An empty one ("+ LINQ", shortcut) goes to the end, beside the button;
    /// one with code after the active tab.
    /// </summary>
    public LinqTab? OpenLinq(string? code = null, string? variables = null)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var title = Workspace.FirstFreeName("LINQ ", workspace.Tabs.OfType<LinqTab>().Select(t => t.Title));
        var tab = new LinqTab(workspace.WorkspaceId, title) { Code = code ?? "", Variables = variables ?? "" };
        return code is null ? AddAtEnd(workspace, tab) : InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// Opens a new SQL editor tab ("SQL 1", "SQL 2" …) (WP-17), optionally with a statement and its variables ("Open in SQL
    /// editor" from a table tab's SQL preview). An empty one ("+ SQL", shortcut) goes to the end, beside the button; one
    /// with a statement after the active tab – also the DDL proposal of the schema comparison in its target connection
    /// (<see cref="OpenSqlIn"/>). The editor takes the focus (WP-73).
    /// </summary>
    public SqlTab? OpenSql(string? text = null, IReadOnlyList<Core.Query.SqlVariable>? variables = null) =>
        OpeningWorkspace is { } workspace ? NewSql(workspace, text, variables, byUser: true) : null;

    /// <param name="byUser">
    /// Asked for by a click right now: from the focused satellite's tab, if any (WP-115). False for a statement that waited
    /// for its connection (<see cref="OpenSqlIn"/>): the user may be in a satellite of another connection by then, and the
    /// statement went there (second review WP-115) – it opens in the shown workspace, after its active tab.
    /// </param>
    private SqlTab NewSql(WorkspaceTabs workspace, string? text, IReadOnlyList<Core.Query.SqlVariable>? variables, bool byUser)
    {
        var title = Workspace.FirstFreeName("SQL ", workspace.Tabs.OfType<SqlTab>().Select(t => t.Title));
        var tab = new SqlTab(workspace.WorkspaceId, title) { Text = text ?? "", Variables = variables ?? [], FocusOnOpen = true };
        if (!byUser)
        {
            return Insert(workspace, tab, workspace.ActiveTab is { } active ? workspace.IndexOf(active) + 1 : workspace.Tabs.Count, present: false);
        }

        return text is null ? AddAtEnd(workspace, tab) : InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// A SQL tab with a script of the library (WP-77): its text, its parameters as variables with their types, linked to
    /// the file and named after it. Nothing runs. A tab of the workspace already linked to the same file is shown instead of a
    /// second one. The workspace is the one that was active when the user chose the script (review 3.75.0, A16): the file is
    /// read in between, and a switch meanwhile would open it – and F5 run it – against the other connection. Null if the
    /// workspace is gone.
    /// </summary>
    public SqlTab? OpenScriptIn(Guid workspaceId, Core.Scripts.ScriptRoot root, string path, Core.Scripts.ScriptDocument document)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(document);
        if (FindWorkspace(workspaceId) is not { } workspace)
        {
            return null;
        }

        if (workspace.Tabs.OfType<SqlTab>().FirstOrDefault(t => t.Script is { } link && root.Is(link.Root, link.Group)
                && string.Equals(link.Path, path, StringComparison.OrdinalIgnoreCase)) is { } open)
        {
            ActivateTab(open);
            return open;
        }

        var script = document.Script;
        var text = Core.Scripts.ScriptHeaders.EditorText(script.Header, script.Body); // targets shown (fix-script-header-in-editor)
        var tab = new SqlTab(workspace.WorkspaceId, Workspace.FitName(Core.Scripts.ScriptPaths.NameOf(path))) // review WP-77, K5
        {
            Text = text,
            Variables = Core.Scripts.ScriptHeaders.Apply([], script.Header.Parameters),
            Script = Core.Scripts.ScriptLink.To(root, path, script.Header, text, document.FileHash),
           
            FocusOnOpen = true,
        };
        return InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// A script started from a cell (WP-84) in the workspace of the tab it was started from – not the active one: the file
    /// was read in between, the user may have switched. With <paramref name="spread"/> (the text with several values of a
    /// list parameter spread, <see cref="Core.Query.SqlBindLists"/>) a new tab with that text, not linked to the file – saving would write the spread binds into the shared script.
    /// Without, the tab linked to the file – an open one only if its text is the file's (review WP-84, S1: it ran its own
    /// edited text, a DML too; another text gets a new tab, not linked: one tab per file) and nothing runs in it (decision of the
    /// user, review 3.83.0 SQL run, A11: it took the new values, did not start, and showed the old run's rows under them) – or a new one. With
    /// <paramref name="run"/> it runs the whole script once it shows (<see cref="SqlTab.RunOnOpen"/>). Null if the
    /// workspace is gone.
    /// </summary>
    public SqlTab? OpenScriptRun(
        Guid workspaceId, Core.Scripts.ScriptRoot root, string path, Core.Scripts.ScriptDocument document,
        IReadOnlyList<Core.Query.SqlVariable> variables, string? spread, bool run,
        IReadOnlyDictionary<string, Core.Schema.ColumnInfo>? valuesFrom = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(variables);
        if (FindWorkspace(workspaceId) is not { } workspace)
        {
            return null;
        }

        var name = Workspace.FitName(Core.Scripts.ScriptPaths.NameOf(path));
        var script = document.Script;
        SqlTab tab;
        var linked = workspace.Tabs.OfType<SqlTab>().FirstOrDefault(t => t.Script is { } link && root.Is(link.Root, link.Group)
            && string.Equals(link.Path, path, StringComparison.OrdinalIgnoreCase));
        // The SQL counts, not the header lines above it: a tab of an older workspace shows none (fix-script-header-in-editor).
        if (spread is null && linked is { } open && !open.Runs.IsBusy
            && Core.Scripts.ScriptLink.BodyHash(Core.Scripts.ScriptHeaders.Parse(open.Text).Body) == Core.Scripts.ScriptLink.BodyHash(script.Body))
        {
            tab = open;
            Set(() =>
            {
                // The script's values replace the tab's of the same name; the tab's others stay.
                open.Variables =
                [
                    .. open.Variables.Select(v => variables.FirstOrDefault(n => string.Equals(n.Name, v.Name, StringComparison.OrdinalIgnoreCase)) ?? v),
                    .. variables.Where(n => !open.Variables.Any(v => string.Equals(v.Name, n.Name, StringComparison.OrdinalIgnoreCase))),
                ];
                open.RunOnOpen = run;
                open.ValuesFrom = valuesFrom;
                workspace.Activate(open);
                Page = ShellPage.Explorer;
            });
        }
        else
        {
            var text = Core.Scripts.ScriptHeaders.EditorText(script.Header, script.Body);
            tab = InsertAfterActive(workspace, new SqlTab(workspaceId, name)
            {
                Text = spread ?? text,
                Variables = variables,
                Script = spread is null && linked is null ? Core.Scripts.ScriptLink.To(root, path, script.Header, text, document.FileHash) : null,
               
                FocusOnOpen = !run,
                RunOnOpen = run,
                ValuesFrom = valuesFrom,
            });
        }

        if (run)
        {
            RequestTabCommand(tab, TabCommand.RunFromCell); // a view already shown runs now; a new one once its editor is there
        }

        return tab;
    }

    /// <summary>The help on SQL scripts (WP-89) in the dock (WP-92): it needs no SQL tab any more.</summary>
    public void ShowScriptHelp() => ShowHelp(HelpTopic.Scripts);

    /// <summary>The help on PL/SQL blocks in the SQL editor (WP-94) in the dock.</summary>
    public void ShowPlSqlHelp() => ShowHelp(HelpTopic.PlSql);

    /// <summary>The help on agents over MCP (WP-99) in the dock.</summary>
    public void ShowAgentHelp() => ShowHelp(HelpTopic.Agents);

    /// <summary>The help on the statements of an attached app (WP-45) in the dock, beside its page.</summary>
    public void ShowAppStatementsHelp() => ShowHelp(HelpTopic.AppStatements);

    /// <summary>
    /// The help on <paramref name="topic"/>, opened on the shown page (<see cref="HelpBesidePage"/>); renders also when the
    /// help is open already (review WP-92).
    /// </summary>
    private void ShowHelp(HelpTopic topic)
    {
        Set(() => (HelpTopic, HelpPage) = (topic, Page));
        ShowDock(DockPanel.Help);
        if (FocusedSatellite() is not null)
        {
            Focus?.Invoke(); // a tab's own window has no dock (ADR 0066): the help opened behind it (review 3.83.0, A11)
        }
    }

    /// <summary>
    /// Inserts a script of the library into the active SQL tab at its cursor (WP-77, explorer menu); false if the active
    /// tab is no SQL tab. The tab's view reads the file and inserts it.
    /// </summary>
    public bool InsertScript(Core.Scripts.ScriptEntry script)
    {
        if (ActiveTab is not SqlTab tab)
        {
            return false;
        }

        tab.PendingInsert = script;
        RequestTabCommand(tab, TabCommand.InsertScript);
        return true;
    }

    /// <summary>
    /// A record diagram of <paramref name="rows"/> of <paramref name="table"/> after the active tab (WP-60). Rows whose key has
    /// no exact text (<see cref="RecordKeys"/>) are left out; null if none is left.
    /// </summary>
    public RecordTab? OpenRecords(TableSummary table, TableDetails details, IReadOnlyList<RowData> rows)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var keys = rows.Select(r => RecordKeys.ToText(details, r.Key)).OfType<IReadOnlyList<string>>()
            .DistinctBy(k => string.Join("\u0001", k)).ToList();
        if (keys.Count == 0)
        {
            return null;
        }

        var rowIds = QueryBuilder.RowKeyOf(details) == RowKeyKind.RowId;
        var tab = new RecordTab(workspace.WorkspaceId, table, new RecordDiagramState(table.Ref, rowIds, keys, steps: null));
        return InsertAfterActive(workspace, tab);
    }

    /// <summary>Activates the tab of the schema's synonyms in the active workspace or opens it after the active tab (WP-68).</summary>
    public SynonymListTab? OpenSynonymList()
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        if (workspace.Tabs.OfType<SynonymListTab>().FirstOrDefault() is { } open)
        {
            ShowTab(open);
            return open;
        }

        return InsertAfterActive(workspace, new SynonymListTab(workspace.WorkspaceId));
    }

    /// <summary>Activates the tab of the schema's object privileges in the active workspace or opens it after the active tab (WP-71).</summary>
    public GrantListTab? OpenGrantList()
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        if (workspace.Tabs.OfType<GrantListTab>().FirstOrDefault() is { } open)
        {
            ShowTab(open);
            return open;
        }

        return InsertAfterActive(workspace, new GrantListTab(workspace.WorkspaceId));
    }

    /// <summary>
    /// Shows the data diff tab of <paramref name="workspace"/> (WP-44) or opens it after the active tab: one per workspace.
    /// The workspace itself is activated by the caller.
    /// </summary>
    public DataDiffTab OpenDataDiff(WorkspaceTabs workspace)
    {
        if (workspace.Tabs.OfType<DataDiffTab>().FirstOrDefault() is { } open)
        {
            Set(() => ShowOpen(workspace, open));
            Present(workspace, open);
            return open;
        }

        return InsertAfterActive(workspace, new DataDiffTab(workspace.WorkspaceId));
    }

    /// <summary>
    /// The "Columns" view of <paramref name="table"/> in the workspace <paramref name="workspaceId"/> with the preview that brings
    /// the C# model in line with it (WP-104: the notice after DDL, the model report). A designer change not yet written stays –
    /// it knows its renames for sure – if it changed columns of the table as it is now (<paramref name="columns"/>; review
    /// WP-104). Null if the workspace is gone.
    /// </summary>
    public TableTab? OpenModelDrift(Guid workspaceId, TableSummary table, IReadOnlyList<ColumnInfo> columns)
    {
        if (OpenTableIn(workspaceId, table) is not { } tab)
        {
            return null;
        }

        Set(() =>
        {
            tab.Mode = TabMode.Structure;
            if (tab.CodeChange is not CodeChangeRequest.ForTable { Written: false } designed || !designed.ChangesColumns(columns))
            {
                tab.CodeChange = new CodeChangeRequest.ForDrift(table.Ref, Core.ClrModel.DriftChoice.Default);
            }

            Page = ShellPage.Explorer;
        });
        return tab;
    }

    /// <summary>
    /// The tab of <paramref name="table"/> as it is now in the workspace <paramref name="workspaceId"/> – whichever connection is
    /// shown –, opened after its active tab if there is none, on the data view (setting rows back, WP-78; unlike
    /// <see cref="OpenTable"/>, which follows the settings and opens at the end). Null if the workspace is gone.
    /// <paramref name="mode"/>: the designer opens a table it created on its columns (review 3.76.0 structure, B5). A watched
    /// tab (WP-109) is passed over like a time travel tab: it is read only, and rows set back or proposed by an agent would be
    /// pending changes in it – written by the next commit, unseen (review WP-109, 3).
    /// </summary>
    public TableTab? OpenTableIn(Guid workspaceId, TableSummary table, TabMode mode = TabMode.Data)
    {
        if (FindWorkspace(workspaceId) is not { } workspace)
        {
            return null;
        }

        if (workspace.Tabs.OfType<TableTab>().FirstOrDefault(t => t.Table.Ref == table.Ref && t.TimeTravel is null && t.Watch is null) is { } open)
        {
            Set(() =>
            {
                open.Mode = mode;
                if (open.Satellite is { } satellite)
                {
                    satellite.RequestFocus(); // WP-115: its window comes forward
                }
                else
                {
                    workspace.Activate(open);
                }
            });
            Present(workspace, open);
            return open;
        }

        return InsertAfterActive(workspace, new TableTab(workspaceId, table) { Mode = mode });
    }

    /// <summary>
    /// A time travel tab (WP-78) of <paramref name="table"/> at <paramref name="at"/>, right after the active tab: read only,
    /// with the filters and sort order it was asked with (those of the tab it came from, or of a diff's table).
    /// </summary>
    /// <param name="fit">The filters came with a link and were not checked against the table yet (<see cref="TableTab.FitToStructure"/>).</param>
    public TableTab? OpenTimeTravel(
        Guid workspaceId, TableSummary table, IReadOnlyList<FilterCondition> filters, IReadOnlyList<SortSpec> sorts, TimeTravelState at, bool fit = false)
    {
        if (FindWorkspace(workspaceId) is not { } workspace)
        {
            return null;
        }

        var tab = new TableTab(workspaceId, table) { TimeTravel = at, PointChecked = true, AppliedFilters = filters, Sorts = sorts, FitToStructure = fit };
        tab.SetFilterRows(filters);
        return InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// "Synonym löschen" in the object menu (WP-68): the object's tab in its "Synonyms" view, which shows the drop with its
    /// confirmation. A PL/SQL unit opens on that view as well.
    /// </summary>
    public void RequestSynonymDrop(TableSummary table, SynonymInfo synonym)
    {
        if (OpenTable(OpeningWorkspace?.WorkspaceId, table, TabMode.Synonyms) is { } tab)
        {
            Set(() => tab.DropRequested = synonym);
        }
    }

    /// <summary>
    /// The same from the head of a table tab: that tab, not the first one of its table – a second tab of it (FK jump,
    /// duplicate) keeps its own (review of WP-68).
    /// </summary>
    public void RequestSynonymDrop(TableTab tab, SynonymInfo synonym)
    {
        ShowTab(tab, TabMode.Synonyms);
        Set(() => tab.DropRequested = synonym);
    }

    /// <inheritdoc cref="RequestSynonymDrop(TableSummary, SynonymInfo)"/>
    public void RequestSynonymDrop(PlSqlObjectSummary unit, SynonymInfo synonym)
    {
        if (OpenPlSql(unit, PlSqlView.Synonyms) is { } tab)
        {
            Set(() => tab.DropRequested = synonym);
        }
    }

    /// <summary>A tab for a new table in the designer (WP-23, stage 3), after the active tab; the table goes into <paramref name="owner"/>.</summary>
    public NewTableTab? OpenNewTable(string owner)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var tab = InsertAfterActive(workspace, new NewTableTab(workspace.WorkspaceId, owner));
        tab.Designer.AddColumn(); // something to start with: the key, usually
        return tab;
    }

    /// <summary>
    /// Activates the tab of a PL/SQL unit in the active workspace or opens a new one after the active tab (WP-28),
    /// optionally on a view or at a line of its source (a compile error, a search hit).
    /// </summary>
    public PlSqlTab? OpenPlSql(PlSqlObjectSummary unit, PlSqlView? view = null, SourcePosition? at = null)
    {
        if (OpeningWorkspace is not { } workspace)
        {
            return null;
        }

        var tab = workspace.Tabs.OfType<PlSqlTab>().FirstOrDefault(t => t.Unit.Ref == unit.Ref);
        if (tab is null)
        {
            tab = InsertAfterActive(workspace, new PlSqlTab(workspace.WorkspaceId, unit));
        }

        Set(() =>
        {
            if (at is not null)
            {
                tab.ShowSource(at.Part, at.Line, at.Column);
            }
            else if (view is { } v && tab.Views.Contains(v))
            {
                tab.View = v;
            }

            ShowOpen(workspace, tab);
        });
        Present(workspace, tab);
        return tab;
    }

    /// <summary>
    /// A new tab right after the active one – or the tab of the focused satellite (WP-115) – (or at the end) – after the pinned
    /// tabs, if that one is pinned –, activated, with the explorer shown.
    /// </summary>
    private T InsertAfterActive<T>(WorkspaceTabs workspace, T tab) where T : WorkspaceTab =>
        Insert(workspace, tab, OpeningSource(workspace) is { } source ? workspace.IndexOf(source) + 1 : workspace.Tabs.Count);

    /// <summary>A new tab at the end of the list, activated, with the explorer shown.</summary>
    private T AddAtEnd<T>(WorkspaceTabs workspace, T tab) where T : WorkspaceTab => Insert(workspace, tab, workspace.Tabs.Count);

    /// <param name="present">False for a tab not asked for from a satellite right now (<see cref="Present"/>).</param>
    private T Insert<T>(WorkspaceTabs workspace, T tab, int index, bool present = true) where T : WorkspaceTab
    {
        Set(() =>
        {
            workspace.Insert(tab, index);
            workspace.Activate(tab);
            Page = ShellPage.Explorer;
        });
        if (present)
        {
            Present(workspace, tab);
        }

        return tab;
    }

    /// <summary>
    /// The satellite of this window whose native window has the focus (WP-115; set by the controller): what opens or shows
    /// a tab without saying where – a jump, "Open as SQL", a table of the relations – was asked for there, from its tab.
    /// </summary>
    internal Func<TabSatellite?> FocusedSatellite { get; set; } = () => null;

    /// <summary>Shows a workspace of one of this window's connections (WP-115); set by the controller.</summary>
    internal Action<Guid>? ShowWorkspaceOf { get; set; }

    /// <summary>
    /// Where a tab opened without a workspace goes: the workspace of the focused satellite's tab (WP-115, review: a jump there
    /// went into the workspace this window showed, maybe another connection's), else the active one.
    /// </summary>
    private WorkspaceTabs? OpeningWorkspace => FocusedSatellite()?.Tab is { } source ? FindWorkspace(source.WorkspaceId) : ActiveWorkspace;

    /// <summary>
    /// Where a table clicked in a view of a connection opens (<see cref="OpenTable"/>): the workspace of the tab window the click was
    /// made in, else the connection's active one. From a tab window it went into the active one – another session, another
    /// transaction (review 3.83.0, A12).
    /// </summary>
    public Guid? WorkspaceFor(WorkspaceManager workspaces)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        return FocusedSatellite()?.Tab.WorkspaceId is { } id && workspaces.Find(id) is not null ? id : workspaces.Active?.Id;
    }

    /// <summary>The tab an opening in <paramref name="workspace"/> starts from: the focused satellite's tab (WP-115), else the active one.</summary>
    private WorkspaceTab? OpeningSource(WorkspaceTabs workspace) =>
        FocusedSatellite()?.Tab is { } source && source.WorkspaceId == workspace.WorkspaceId ? source : workspace.ActiveTab;

    /// <summary>Shows an open tab (inside <see cref="Set"/>): the window of its satellite comes forward (WP-115), else it becomes active with the explorer.</summary>
    private void ShowOpen(WorkspaceTabs workspace, WorkspaceTab tab)
    {
        if (tab.Satellite is { } satellite)
        {
            satellite.RequestFocus();
            return;
        }

        workspace.Activate(tab);
        Page = ShellPage.Explorer;
    }

    /// <summary>
    /// A tab of the bar opened or shown while a satellite has the focus (WP-115, decision of the user): this window shows its
    /// workspace and comes forward – it went there unseen before (review).
    /// </summary>
    private void Present(WorkspaceTabs workspace, WorkspaceTab tab)
    {
        if (!tab.InBar || FocusedSatellite() is null)
        {
            return;
        }

        if (workspace != ActiveWorkspace)
        {
            ShowWorkspaceOf?.Invoke(workspace.WorkspaceId);
        }

        Set(() => Page = ShellPage.Explorer);
        Focus?.Invoke();
    }

    /// <summary>Renames a SQL or LINQ tab (saved with the workspace); an empty or too long name changes nothing.</summary>
    public void RenameTab(ITitledTab tab, string? name)
    {
        if (Workspace.NormalizeName(name) is { } title && title != tab.Title)
        {
            Set(() => tab.Title = title);
        }
    }

    /// <summary>"Back" (Alt+←): activates the tab the active one was opened from by an FK jump.</summary>
    /// <param name="cellEditing">A grid cell of the active tab is being edited (from the shortcut): see <see cref="GoToTrailLink"/>.</param>
    public void GoBack(bool cellEditing = false)
    {
        if (ActiveTab is TableTab tab && BackTarget() is { } target)
        {
            GoToTrailLink(tab, target, cellEditing); // review of WP-90: the place the trail knows, also another tab's
        }
    }

    /// <summary>"Forward" (Alt+→): returns to the tab the user went back from.</summary>
    public void GoForward(bool cellEditing = false)
    {
        if (ActiveTab is TableTab tab && ForwardTarget() is { } target)
        {
            GoToTrailLink(tab, target, cellEditing);
        }
    }

    /// <summary>
    /// A link of the trail above the grid (WP-90): goes to that tab of the chain, back or forward. Going back sets the way
    /// forward along the chain, so "Forward" walks it again step by step. A link out of the bar goes back on the place it
    /// was replaced on (<see cref="TableTab.PlaceOf"/>), which need not be the current tab's.
    /// </summary>
    /// <param name="cellEditing">
    /// A grid cell of the active tab is being edited, or an editor has keys not reported yet (<c>shortcuts.js typing</c>): a
    /// preview with a value typed but not confirmed is not replaced, the link opens beside it (review of WP-90: the value was
    /// gone without a question).
    /// </param>
    public void GoToTrailLink(TableTab current, TableTab link, bool cellEditing = false)
    {
        // The workspace of the tab the trail is shown in – in a satellite (WP-115) not necessarily the one this window shows.
        var tabs = FindWorkspace(current.WorkspaceId)?.Tabs ?? [];
        if (current == link || current.PlaceOf(link, tabs.ToList()) is not { } place)
        {
            return;
        }

        var open = tabs.ToList();
        var trail = current.Trail().ToList();
        var (from, to) = (trail.IndexOf(link), trail.IndexOf(current));
        // The way forward skips links that lead nowhere (closed): "Forward" from the link reaches the next one that does
        // (review of WP-90, second pass – Back over a closed tab left Forward pointing at it).
        for (int i = from, next = from + 1; i >= 0 && next <= to; next++)
        {
            if (next == to || current.IsReachable(trail[next], open))
            {
                trail[i].Forward = trail[next];
                i = next;
            }
        }

        Bring(place, link, after: from > trail.IndexOf(place), cellEditing);
    }

    /// <summary>
    /// Whether a preview tab (WP-90) may give its place to another – every replacement asks here (review 3.76.0 structure, A8;
    /// B14: the jump out of the form did not, and a value typed there was gone): untouched, not pinned, and no value typed but
    /// not confirmed – in the form (<see cref="HasTypedValues"/>) or, with <paramref name="cellEditing"/>, in a grid cell of
    /// the active tab (review of WP-90). Removing a tab otherwise asks like <see cref="CloseTabQuestion"/>.
    /// </summary>
    private bool CanReplace(TableTab preview, bool cellEditing = false) =>
        preview is { IsPreview: true, Pinned: false } && !(cellEditing && preview == ActiveTab) && !HasTypedValues(preview);

    /// <summary>
    /// Activates <paramref name="target"/>, an open tab – or one out of the bar because a preview jump replaced it (WP-90):
    /// it takes the place of <paramref name="current"/> if that may be replaced (<see cref="CanReplace"/>), else it opens
    /// beside it (before it going back, after it going forward), so a tab the user touched stays.
    /// </summary>
    private void Bring(TableTab current, TableTab target, bool after, bool cellEditing)
    {
        if (FindWorkspace(current.WorkspaceId) is not { } workspace)
        {
            return;
        }

        if (workspace.Tabs.Contains(target))
        {
            ActivateTab(target);
            return;
        }

        var index = workspace.IndexOf(current);
        if (index < 0)
        {
            return;
        }

        current.LeavePreviewIfTouched();
        if (CanReplace(current, cellEditing))
        {
            Set(() => workspace.Replace(current, target));
            return;
        }

        Insert(workspace, target, index + (after ? 1 : 0));
    }

    /// <summary>Where <see cref="GoBack"/> would go; null if nowhere (the command palette greys it out, WP-38).</summary>
    public TableTab? BackTarget() =>
        ActiveTab is TableTab tab && Page == ShellPage.Explorer ? tab.BackTarget(Tabs.ToList()) : null;

    /// <summary>Where <see cref="GoForward"/> would go; null if nowhere.</summary>
    public TableTab? ForwardTarget() =>
        ActiveTab is TableTab tab && Page == ShellPage.Explorer ? tab.ForwardTarget(Tabs.ToList()) : null;

    /// <summary>
    /// Shows an open tab of the active workspace with the explorer (quick open, WP-38): that tab, also if another tab has
    /// the same table (FK jumps open a second one).
    /// </summary>
    public void ShowTab(WorkspaceTab tab) => ActivateTab(tab, showExplorer: true);

    /// <summary>
    /// Shows a table tab in one of its views (the views of the right-click menu, WP-70) – that tab, not the first one of its
    /// table; with <paramref name="designer"/> the "Columns" view opens its edit mode (<see cref="TableTab.OpenDesignerAt"/>).
    /// </summary>
    public void ShowTab(TableTab tab, TabMode mode, DesignerSection? designer = null) => Set(() =>
    {
        if (tab.Satellite is { } satellite)
        {
            tab.Mode = designer is null ? mode : TabMode.Structure;
            tab.OpenDesignerAt = designer ?? tab.OpenDesignerAt;
            satellite.RequestFocus();
            return;
        }

        if (ActiveWorkspace is { } workspace && workspace.Activate(tab))
        {
            tab.Mode = designer is null ? mode : TabMode.Structure;
            tab.OpenDesignerAt = designer ?? tab.OpenDesignerAt;
            Page = ShellPage.Explorer;
        }
    });

    /// <summary>
    /// A second tab of <paramref name="source"/>'s table right after it (WP-70): the applied filters with their groups and
    /// preset, the sort order, the view and the pinned columns. Edited but not applied filter rows stay with the source. Not pinned.
    /// A tab in SQL mode (WP-79) gives its applied condition, or the one it started with.
    /// </summary>
    public TableTab? DuplicateTab(TableTab source)
    {
        if (FindWorkspace(source.WorkspaceId) is not { } workspace || !workspace.Tabs.Contains(source))
        {
            return null;
        }

        var copy = new TableTab(workspace.WorkspaceId, source.Table)
        {
            TimeTravel = source.TimeTravel,
            AppliedFilters = source.ShownFilters, // a copy of a linked tab (WP-113) filters by itself
            Sorts = source.Sorts,
            FitToStructure = source.FitToStructure, // a link's tab whose structure is still to come
            Preset = source.Preset,
            Mode = source.Mode,
            PinnedColumns = source.PinnedColumns,
            ShowInvisible = source.ShowInvisible,
            RowsDeferred = source.RowsDeferred, // a copy of a tab that has not read its rows does not read them either
           
        };
        copy.SetFilterRows(source.ShownFilters);
        copy.UseCondition(source.SqlCondition is { } condition ? condition with { Text = condition.Applied ?? condition.Origin } : null);
        return Insert(workspace, copy, workspace.IndexOf(source) + 1);
    }

    /// <summary>The last "Reload schema" asked for by key or palette: the explorer of the connection takes it once, by its id, and shows it like its own button.</summary>
    public (int Id, Guid ConnectionId)? SchemaReload { get; private set; }

    /// <summary>"Reload schema" of the shown connection.</summary>
    public void RequestSchemaReload()
    {
        if (CurrentConnection is { } shown)
        {
            Set(() => SchemaReload = ((SchemaReload?.Id ?? 0) + 1, shown));
        }
    }

    /// <summary>The last "Show in explorer" (WP-70): the explorer of <see cref="ExplorerReveal.ConnectionId"/> takes it once, by its id.</summary>
    public ExplorerReveal? Reveal { get; private set; }

    /// <summary>
    /// "Show in explorer" (WP-70): activates the tab and asks the explorer of its connection to show its table or PL/SQL
    /// unit. A table the explorer does not list (another schema without synonym, reached by an FK jump) is only named in
    /// a notice; false then.
    /// </summary>
    public bool RevealInExplorer(WorkspaceTab tab)
    {
        if (FindWorkspace(tab.WorkspaceId) is not { } workspace || ListedIn(tab) is not { } listed)
        {
            return false;
        }

        if (listed.Table is null && listed.Unit is null)
        {
            Notify(RevealUnavailable(tab)!);
            return false;
        }

        var (table, unit) = (listed.Table, listed.Unit);
        Set(() =>
        {
            workspace.Activate(tab);
            Page = ShellPage.Explorer;
            Reveal = new ExplorerReveal((Reveal?.Id ?? 0) + 1, workspace.ConnectionId, table?.Ref, unit?.Ref);
        });
        return true;
    }

    /// <summary>Why "Show in explorer" cannot show the tab's object (the tab menu greys it out); null if it can.</summary>
    public string? RevealUnavailable(WorkspaceTab tab) =>
        ListedIn(tab) is { Table: null, Unit: null } ? TextFormat.Format(ShellText.Reveal_NotListed, tab is TableTab t ? t.Table.DisplayName : tab.Caption) : null;

    /// <summary>The explorer's entry of the tab's table or unit (none of either if it lists neither); null without a schema.</summary>
    private (TableSummary? Table, PlSqlObjectSummary? Unit)? ListedIn(WorkspaceTab tab) =>
        FindWorkspace(tab.WorkspaceId) is { } workspace && _schemas.TryGetValue(workspace.ConnectionId, out var schema) ? tab.ListedIn(schema) : null;

    /// <summary>
    /// The tab becomes the active one of its own workspace, active or not (WP-39: the workspace overview opens a tab of another
    /// workspace, which the caller then activates). With <paramref name="showExplorer"/> the explorer shows it, if its workspace
    /// is the active one. One way for what were three (review 3.76.0 structure, A10).
    /// </summary>
    public void ActivateTab(WorkspaceTab tab, bool showExplorer = false)
    {
        Set(() =>
        {
            if (tab.Satellite is { } satellite)
            {
                satellite.RequestFocus(); // shown in a window of its own (WP-115): that one comes forward
                return;
            }

            if (FindWorkspace(tab.WorkspaceId) is { } workspace && workspace.Activate(tab) && showExplorer && workspace == ActiveWorkspace)
            {
                Page = ShellPage.Explorer;
            }
        });

        if (FindWorkspace(tab.WorkspaceId) is { } shown)
        {
            Present(shown, tab);
        }
    }

    /// <summary>
    /// Pins or unpins a tab (WP-34). Pinned tabs stand first: a pinned tab goes to the end of them, an unpinned one right
    /// after them, so the order of the others stays.
    /// </summary>
    public void SetPinned(WorkspaceTab tab, bool pinned) => Set(() => FindWorkspace(tab.WorkspaceId)?.Pin(tab, pinned));

    /// <summary>
    /// Moves a tab before or after another one of its workspace (dragged in the tab bar). Only within its group: a pinned
    /// tab among the pinned ones, another among the others, so the pinned ones stay first (WP-34); pinning stays with the
    /// menu, the pin and the shortcut. With <paramref name="activate"/> the tab also becomes the active one, in the same
    /// change (a drop: one render, code review #5). Returns false if nothing moved – then nothing is activated either,
    /// except on its own place (dropped after its left neighbor, before its right one).
    /// </summary>
    public bool MoveTab(WorkspaceTab tab, WorkspaceTab target, bool after, bool activate = false)
    {
        if (tab.WorkspaceId != target.WorkspaceId || tab.Pinned != target.Pinned
            || FindWorkspace(tab.WorkspaceId) is not { } workspace || !workspace.Tabs.Contains(target) || !workspace.Tabs.Contains(tab))
        {
            return false;
        }

        var moved = workspace.Move(tab, target, after);
        var activated = activate && workspace.ActiveTab != tab && workspace.Activate(tab);

        if (moved || activated)
        {
            NotifyChanged();
        }

        return moved;
    }

    /// <summary>Closes a tab of any open workspace (an error in a background connection's tab offers to close it too).</summary>
    /// <param name="remember">
    /// False when the app closes it, not the user (a time travel point that does not fit, review of WP-90): it would only
    /// close again after "Reopen closed tab".
    /// </param>
    public void CloseTab(WorkspaceTab tab, bool remember = true) => Set(() =>
    {
        if (FindWorkspace(tab.WorkspaceId) is not { } workspace)
        {
            return;
        }

        workspace.Remove(tab, remember);
    });

    /// <summary>
    /// Closes several tabs of one workspace (right-click menu of a tab, 3.27). The active tab stays if it stays open, else
    /// <paramref name="target"/> (the tab the menu was used on) becomes active, else the next one to the right of the old
    /// active tab, or the last one.
    /// </summary>
    public void CloseTabs(WorkspaceTab target, IReadOnlyCollection<WorkspaceTab> tabs) => Set(() =>
    {
        if (FindWorkspace(target.WorkspaceId) is not { } workspace || tabs.Count == 0)
        {
            return;
        }

        var after = workspace.Tabs.Skip(Math.Max(workspace.ActiveIndex, 0)).Where(t => !tabs.Contains(t)).ToList();
        workspace.RemoveAll(tabs.Contains, remember: true);
        if (workspace.ActiveTab is null)
        {
            workspace.Activate(workspace.Bar.Contains(target) ? target : after.FirstOrDefault(t => t.InBar) ?? workspace.Bar.LastOrDefault());
        }
    });

    /// <summary>
    /// Shows the tab in a window of its own (WP-115): it leaves the bar, the tab beside it becomes active, and the host opens
    /// the window – at <paramref name="at"/> if the tab was dragged out of the window. A preview tab (WP-90) stays open from
    /// now on. Null if the tab is not open here.
    /// </summary>
    public TabSatellite? ShowInOwnWindow(WorkspaceTab tab, ScreenPoint? at = null)
    {
        if (FindWorkspace(tab.WorkspaceId) is not { } workspace || !workspace.Tabs.Contains(tab))
        {
            return null;
        }

        if (tab.Satellite is { } open)
        {
            open.RequestFocus();
            return open;
        }

        TabSatellite? satellite = null;
        Set(() =>
        {
            if (tab is TableTab { IsPreview: true } preview)
            {
                preview.KeepOpen(); // a jump would replace it in a window nobody looks at
            }

            satellite = Work.Satellites.Add(tab, at);
            workspace.LeftBar(tab);
        });
        return satellite;
    }

    /// <summary>
    /// A satellite's window closed (WP-115): its tab comes back into the bar, at its place, and becomes the active tab of its
    /// workspace (decision of the user 2026-12-10: closing the satellite does not close the tab).
    /// </summary>
    public void ReturnFromSatellite(TabSatellite satellite) => Set(() =>
    {
        if (!satellite.IsOpen)
        {
            return;
        }

        satellite.End();
        FindWorkspace(satellite.Tab.WorkspaceId)?.Activate(satellite.Tab);
    });

    /// <summary>Closes the tabs of a workspace's bar; a tab in a window of its own (WP-115) stays – the bar's error is not its.</summary>
    /// <param name="remember">False after an error of the tab bar (review of WP-90): reopening could bring the error back.</param>
    public void CloseAllTabs(WorkspaceTabs? workspace, bool remember = true) => Set(() => workspace?.RemoveAll(t => t.InBar, remember));

    /// <summary>Whether "Reopen closed tab" (WP-90) has something to bring back in the active workspace.</summary>
    public bool CanReopenClosedTab => ActiveWorkspace is { Closed.Count: > 0 };

    /// <summary>
    /// "Reopen closed tab" (WP-90): the last tab closed in the active workspace comes back with its saved state (filters,
    /// view, SQL text), on its old place if it can, and becomes active. One whose object is gone meanwhile is skipped. Null
    /// if nothing came back.
    /// </summary>
    public WorkspaceTab? ReopenClosedTab()
    {
        if (ActiveWorkspace is not { } workspace || !_schemas.TryGetValue(workspace.ConnectionId, out var schema))
        {
            return null;
        }

        while (workspace.TakeClosed() is { } closed)
        {
            if (RestoreTab(workspace.WorkspaceId, closed.State, schema) is not { } tab)
            {
                continue;
            }

            tab.Pinned = closed.State.Pinned;
            if (tab is TableTab table)
            {
                table.Origin = closed.Origin;
                table.KeepFilters(closed.State.Link?.Filters ?? []); // a reopened linked tab filters by itself (WP-113)
            }

            workspace.Reopened(closed.Tab, tab);

            Set(() =>
            {
                // Pinned tabs come back among the pinned ones, the others after them (WP-34).
                workspace.Insert(tab, closed.Index);
                workspace.Activate(tab);
                Page = ShellPage.Explorer;
            });
            return tab;
        }

        NotifyChanged(); // the menu's entry greys out
        return null;
    }

    /// <summary>Marks a preview tab (WP-90) as one that stays: a double click on its title.</summary>
    public void KeepTab(TableTab tab)
    {
        if (tab.IsPreview)
        {
            Set(tab.KeepOpen);
        }
    }

    /// <summary>
    /// After a schema refresh: drops the table and PL/SQL tabs of the connection whose object is gone – in the workspaces of
    /// that connection only, another connection's schema may well have the object. A unit of another schema stays like a
    /// table there: dropping its last synonym (WP-68) closed the very tab that had just dropped it (review of WP-68).
    /// </summary>
    public void RemoveVanishedTabs(Guid connectionId, SchemaCache schema)
    {
        // The tabs a preview jump replaced are in no bar: "Back" would bring them back only to say that the table is gone.
        foreach (var tab in _workspaces.Where(w => w.ConnectionId == connectionId).SelectMany(w => w.TableTabs).SelectMany(t => t.Trail()).Distinct())
        {
            tab.TableGone = tab.IsVanished(schema);
        }

        RemoveWhere(connectionId, tab => tab.IsVanished(schema));
    }

    /// <summary>A table of another schema that the cache does not know, as opened by name (an FK jump); null in the browsed schema.</summary>
    /// <remarks>
    /// A saved tab on a table of another schema that no synonym reaches was opened by name and is restored the same way
    /// (review 3.40.0, A5) – before, it was dropped on every start. A table of the browsed schema that is gone stays dropped –
    /// and so does a tab without a name: a kind of tab only a newer version knows, saved as <see cref="LinqTabState.NoTable"/>.
    /// </remarks>
    internal static TableSummary? OpenedByName(TableRef table, SchemaCache schema) =>
        string.IsNullOrEmpty(table.Owner) || string.IsNullOrEmpty(table.Name) || string.Equals(table.Owner, schema.Owner, StringComparison.Ordinal)
            ? null
            : new TableSummary(table.Owner, table.Name, TableKind.Table);

    /// <summary>
    /// The same for a PL/SQL unit: its tab stays open in the session (<see cref="PlSqlTab.IsVanished"/>) and was gone after a restart, also
    /// after the connection's schema was changed (review 3.84.0 saved-state, GS12). The views read its status themselves.
    /// </summary>
    internal static PlSqlObjectSummary? OpenedByName(PlSqlRef unit, SchemaCache schema) =>
        string.IsNullOrEmpty(unit.Owner) || string.IsNullOrEmpty(unit.Name) || !Enum.IsDefined(unit.Kind) || string.Equals(unit.Owner, schema.Owner, StringComparison.Ordinal)
            ? null
            : new PlSqlObjectSummary(unit.Owner, unit.Name, unit.Kind, "VALID");

    private void RemoveWhere(Guid connectionId, Predicate<WorkspaceTab> predicate) => Set(() =>
    {
        foreach (var workspace in _workspaces.Where(w => w.ConnectionId == connectionId))
        {
            if (workspace.RemoveAll(predicate, remember: false))
            {
                workspace.Activate(workspace.Bar.LastOrDefault());
            }
        }
    });

    public void RequestTabCommand(TabCommand command)
    {
        if (ActiveTab is { } tab && Page == ShellPage.Explorer)
        {
            TabCommandRequested?.Invoke(tab, command);
        }
    }

    /// <summary>
    /// A command for a particular tab, also an inactive one (reload after writing, commit, rollback). It goes to the window the
    /// tab's connection is in, whichever window asked (<see cref="StateOf"/>).
    /// </summary>
    public void RequestTabCommand(WorkspaceTab tab, TabCommand command) => StateOf(tab.WorkspaceId).TabCommandRequested?.Invoke(tab, command);

    /// <summary>
    /// After a write in the workspace's transaction (a statement, undo, a lost session): its table tabs fetch the loaded rows
    /// again, they may show changed ones. Whichever connection it belongs to. <paramref name="except"/>: tabs the caller
    /// reloads itself (rollback, its tabs with edits). A hidden tab without changes of its own reads once it is shown
    /// (<see cref="TableTab.ReloadDue"/>). <paramref name="afterTyping"/>: a tab with an open cell editor once that is closed –
    /// the caller could ask nobody first.
    /// </summary>
    public void ReloadTableTabs(Guid workspaceId, IReadOnlySet<TableTab>? except = null, bool afterTyping = false)
    {
        // A time travel tab shows a fixed point: nothing written changes it, a reload is a needless round trip (review of WP-78).
        var tables = FindWorkspace(workspaceId)?.TableTabs.ToList() ?? [];
        foreach (var tab in tables.Where(t => t.TimeTravel is null && except?.Contains(t) != true))
        {
            // A tab another one follows reads at once though hidden: the other shows the rows of its focused row (code review of R35, 3).
            if (!StateOf(workspaceId).Shows(tab) && tab.Changes is not { PendingCount: > 0 } and not { FlushedCount: > 0 }
                && !tables.Exists(t => ReferenceEquals(t.Link?.Source, tab)))
            {
                tab.ReloadDue = true;
                tab.Loaded.ForgetCount(); // the jump trail names it
                continue;
            }

            RequestTabCommand(tab, afterTyping ? TabCommand.ReloadAfterTyping : TabCommand.Reload);
        }
    }

    /// <summary>
    /// A workspace restored (connected again): a satellite waiting for it (WP-115) shows the tab restored from its tab's
    /// saved state again – out of the bar –, or closes if that tab did not come back.
    /// </summary>
    private WorkspaceTabs Restored(Workspace workspace, Guid connectionId, SchemaCache schema)
    {
        var (result, bySaved) = Restore(workspace, connectionId, schema);
        if (Work.EndedWatches.Remove(workspace.Id, out var ended))
        {
            foreach (var watch in ended)
            {
                if (bySaved.GetValueOrDefault(watch.SavedAt) is TableTab watched && watched.Table.Ref == watch.Table)
                {
                    watched.ShowWatchEnd(watch.End);
                }
            }
        }

        foreach (var satellite in Work.Satellites.Open.Where(s => s.IsWaiting && s.Tab.WorkspaceId == workspace.Id).ToList())
        {
            if (bySaved.GetValueOrDefault(satellite.WaitingAt!.Value) is { InBar: true } tab && SameTab(satellite.Tab, tab))
            {
                satellite.Resume(tab);
                result.LeftBar(tab);
            }
            else
            {
                satellite.End();
            }
        }

        return result;
    }

    /// <summary>Whether <paramref name="restored"/> is <paramref name="shown"/> again: same kind and object (a caption may change with the C# model).</summary>
    private static bool SameTab(WorkspaceTab shown, WorkspaceTab restored) => (shown, restored) switch
    {
        (TableTab a, TableTab b) => a.Table.Ref == b.Table.Ref,
        (PlSqlTab a, PlSqlTab b) => a.Unit.Ref == b.Unit.Ref,
        _ => shown.GetType() == restored.GetType() && shown.Caption == restored.Caption,
    };

    private static (WorkspaceTabs Tabs, IReadOnlyDictionary<int, WorkspaceTab> BySaved) Restore(Workspace workspace, Guid connectionId, SchemaCache schema)
    {
        var result = new WorkspaceTabs(workspace.Id, connectionId);
        var restored = new Dictionary<int, TableTab>(); // saved index → tab
        var all = new Dictionary<int, WorkspaceTab>(); // saved index → tab of any kind (a link's source, WP-113)
        WorkspaceTab? active = null;
        for (var i = 0; i < workspace.Tabs.Count; i++)
        {
            var state = workspace.Tabs[i];
            if (RestoreTab(workspace.Id, state, schema) is not { } tab)
            {
                continue; // dropped, or no longer reachable through a synonym
            }

            if (tab is TableTab tableTab)
            {
                restored[i] = tableTab;
            }

            all[i] = tab;
            tab.Pinned = state.Pinned;
            result.Add(tab); // pinned tabs first (WP-34), whatever order the file has
            if (i == workspace.ActiveTabIndex)
            {
                active = tab;
            }
        }

        foreach (var (i, tab) in restored)
        {
            if (workspace.Tabs[i].OriginTab is { } origin && origin != i)
            {
                tab.Origin = restored.GetValueOrDefault(origin);
            }

            if (workspace.Tabs[i].Link is { } link)
            {
                RestoreLink(tab, link, link.SourceTab == i ? null : all.GetValueOrDefault(link.SourceTab), schema);
            }
        }

        result.Select(active ?? result.Tabs.FirstOrDefault()); // visited once shown
        return (result, all);
    }

    /// <summary>
    /// A saved link (WP-113) again: the tab follows <paramref name="source"/> along the relationship as the schema has it now.
    /// Without the source or the relationship (dropped, the C# model no longer linked, the file changed by hand) the tab keeps
    /// the link's last conditions as its own filter rows.
    /// </summary>
    private static void RestoreLink(TableTab tab, TabLinkState saved, WorkspaceTab? source, SchemaCache schema)
    {
        // The source shows the relationship's rows: a tab of its table, or a query result (SQL, LINQ) – not, say, a PL/SQL tab
        // the index points to in a file changed by hand.
        var fits = source switch
        {
            TableTab table => table.Table.Ref == saved.Link.RowTable,
            SqlTab or LinqTab => true,
            _ => false,
        };
        if (!saved.IsValid || !fits || saved.Link.Target != tab.Table.Ref)
        {
            tab.KeepFilters(saved.Filters);
        }
        else if (saved.Link.In(schema.LinksOf, schema.IncomingOf) is { } relation)
        {
            tab.LinkTo(new TabLink(source!, relation, saved.ResultSource, saved.Filters));
        }
        else if (MayComeYet(saved.Link, schema, modelLoaded: false))
        {
            // The C# model's relationships come after connecting, in the background (review WP-113): the link waits for them
            // (ConfirmLinks) instead of ending – the next save would lose it for good. So for one worked out from what could not
            // be read just now (review 3.84.0 saved-state, GS3).
            tab.LinkTo(new TabLink(source!, saved.Link, saved.ResultSource, saved.Filters, confirmed: false));
        }
        else
        {
            tab.KeepFilters(saved.Filters);
        }
    }

    /// <summary>
    /// The C# model of a connection is loaded (review WP-113): linked tabs restored before its relationships were known follow
    /// along the relationship as the schema has it now, or – the relationship is gone from the model – keep their conditions
    /// as filter rows. One restored along an inferred relationship takes the model's for the same columns, if it has one now.
    /// </summary>
    /// <param name="modelLoaded">
    /// False: something else came, the schema read again or the audit template (GS3); what waits for the model waits on.
    /// </param>
    public void ConfirmLinks(Guid connectionId, SchemaCache schema, bool modelLoaded = true)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var tabs = _workspaces.Where(w => w.ConnectionId == connectionId).SelectMany(w => w.TableTabs).ToList();
        var waiting = tabs.Where(t => t.Link is { Confirmed: false }).ToList();
        var panes = tabs.Select(t => t.Detail).OfType<DetailPane>().Where(d => d.Tab?.Link is { Confirmed: false }).ToList();
        var changed = modelLoaded && ReplaceGuesses(tabs, schema);
        foreach (var pane in panes) // WP-114: a detail pane along a relationship of the C# model waits the same way
        {
            if (pane.Relation!.In(schema.LinksOf, schema.IncomingOf) is { } relation)
            {
                pane.Confirm(relation);
            }
            else if (MayComeYet(pane.Relation, schema, modelLoaded))
            {
                continue;
            }
            else
            {
                pane.Drop();
            }

            changed = true;
        }

        foreach (var tab in waiting)
        {
            var link = tab.Link!;
            if (link.Relation.In(schema.LinksOf, schema.IncomingOf) is { } relation)
            {
                link.Confirm(relation);
                tab.FollowLink();
            }
            else if (MayComeYet(link.Relation, schema, modelLoaded))
            {
                continue;
            }
            else
            {
                tab.Unlink();
            }

            changed = true;
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    /// <summary>A relationship the schema does not have now, but may once its source was read: it is not gone.</summary>
    private static bool MayComeYet(FkLink relation, SchemaCache schema, bool modelLoaded) =>
        (relation.ForeignKey.Source == FkSource.ClrModel && !modelLoaded) || !schema.KnowsRelationsLike(relation.ForeignKey);

    /// <summary>
    /// Review WP-87: a link restored before the C# model loaded follows an inferred relationship the model may relate since –
    /// the guess is gone from the schema then, and the link takes the model's relationship over the same columns (its rows
    /// stay); otherwise it would keep the guess, marked and saved as one. If the model relates the column to another table,
    /// nothing replaces the guess: the link ends like a waiting one whose relationship is gone (second pass, N3).
    /// </summary>
    /// <returns>True if a link changed.</returns>
    private static bool ReplaceGuesses(IEnumerable<TableTab> tabs, SchemaCache schema)
    {
        static bool Guess(TabLink? link) => link is { Confirmed: true } && link.Relation.ForeignKey.IsInferred;

        var changed = false;
        foreach (var tab in tabs.ToList())
        {
            if (Guess(tab.Link))
            {
                var replaced = Replaced(tab.Link!);
                if (replaced is false)
                {
                    tab.Unlink();
                }

                changed |= replaced is not null;
            }

            if (tab.Detail is { } pane && Guess(pane.Tab?.Link))
            {
                var replaced = Replaced(pane.Tab!.Link!);
                if (replaced is false)
                {
                    pane.Drop();
                }

                changed |= replaced is not null;
            }
        }

        return changed;

        // True: the model's relationship took the guess's place; false: the guess is gone without one; null: still a guess.
        bool? Replaced(TabLink link)
        {
            switch (link.Relation.In(schema.LinksOf, schema.IncomingOf))
            {
                case null:
                    return schema.KnowsRelationsLike(link.Relation.ForeignKey) ? false : null;
                case { ForeignKey.IsInferred: false } now:
                    link.Confirm(now);
                    return true;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// One saved tab as a tab again (on start, and "Reopen closed tab", WP-90) – without its pin, origin and link, which the
    /// caller sets. Null if its object is gone or no longer reachable through a synonym.
    /// </summary>
    internal static WorkspaceTab? RestoreTab(Guid workspaceId, TabState state, SchemaCache schema)
    {
        if (state.Linq is { } linq)
        {
            return LinqTab.Restore(workspaceId, linq, state.Form, state.ResultPins);
        }

        if (state.Sql is { } sql)
        {
            return SqlTab.Restore(workspaceId, sql, state.Form, state.ResultPins);
        }

        if (state.Records is { Owner: not null, Name: not null } records)
        {
            return (schema.Find(records.Table) ?? OpenedByName(records.Table, schema)) is { } recordTable
                ? RecordTab.Restore(workspaceId, recordTable, records)
                : null;
        }

        if (state.SynonymList is { } synonyms)
        {
            return SynonymListTab.Restore(workspaceId, synonyms);
        }

        if (state.GrantList is { } grants)
        {
            return GrantListTab.Restore(workspaceId, grants);
        }

        if (state.DataDiff is not null)
        {
            return new DataDiffTab(workspaceId);
        }

        if (state.PlSql is { } plSql)
        {
            return (schema.FindPlSql(plSql.Ref) ?? OpenedByName(plSql.Ref, schema)) is { } unit ? PlSqlTab.Restore(workspaceId, unit, plSql) : null;
        }

        if ((schema.Find(state.Table) ?? OpenedByName(state.Table, schema)) is not { } table)
        {
            return null;
        }

        var tab = TableTab.Restore(workspaceId, table, state);
        if (state.Detail is { } detail)
        {
            RestoreDetail(tab, detail, schema);
        }

        return tab;
    }

    /// <summary>
    /// A saved detail pane (WP-114) again, along the relationship as the schema has it now. One whose source is not read yet waits
    /// for it like a link (<see cref="ConfirmLinks"/>); a relationship that is gone leaves the tab without a pane.
    /// </summary>
    private static void RestoreDetail(TableTab tab, DetailPaneState saved, SchemaCache schema)
    {
        var link = saved.Link;
        if (link.RowTable != tab.Table.Ref)
        {
            return; // changed by hand: the pane would follow rows the tab does not show
        }

        var target = schema.Find(link.Target) ?? OpenedByName(link.Target, schema) ?? new TableSummary(link.Target.Owner, link.Target.Name, TableKind.Table);
        if (link.In(schema.LinksOf, schema.IncomingOf) is { } relation)
        {
            tab.Detail!.Show(target, relation, saved.Filters, saved.Sorts, open: saved.Open);
        }
        else if (MayComeYet(link, schema, modelLoaded: false))
        {
            tab.Detail!.Show(target, link, saved.Filters, saved.Sorts, confirmed: false, open: saved.Open);
        }
        else
        {
            return;
        }

        tab.Detail.UseOwnFilters(saved.FilterRows, saved.AppliedFilters);
        tab.Detail.Height = saved.Height;
    }
}
