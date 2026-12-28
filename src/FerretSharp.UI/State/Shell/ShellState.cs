using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>What the connection dialog edits; the template modes (WP-116) edit a connection template.</summary>
public enum ConnectionDialogMode { New, Edit, Duplicate, NewTemplate, EditTemplate }

/// <param name="Profile">
/// The connection edited or duplicated; for <see cref="ConnectionDialogMode.NewTemplate"/> the connection the template is made
/// from (null: an empty one), for <see cref="ConnectionDialogMode.EditTemplate"/> the template.
/// </param>
/// <param name="Group">A new connection starts in this group (WP-66, from the group's menu).</param>
public sealed record ConnectionDialogRequest(ConnectionDialogMode Mode, ConnectionProfile? Profile, string? Group = null)
{
    /// <summary>The dialog edits a connection template (WP-116).</summary>
    public bool IsTemplate => Mode is ConnectionDialogMode.NewTemplate or ConnectionDialogMode.EditTemplate;
}

/// <summary>
/// A group name to type (WP-66): <paramref name="Group"/> renamed, or – without one – a new group for
/// <paramref name="Profile"/>.
/// </summary>
public sealed record GroupNameRequest(string? Group, ConnectionProfile? Profile);

/// <summary>
/// A time to choose (WP-78): for a time travel tab of <paramref name="Tab"/>, or – without one – for the start point of the
/// workspace's data diff.
/// </summary>
public sealed record TimePointRequest(Guid WorkspaceId, TableTab? Tab);

/// <summary>The password to ask for before connecting (WP-35).</summary>
/// <param name="ShowWhenConnected">
/// Asked on the way to the explorer (<c>ShellState.Connect</c>): the connection is shown afterwards. Otherwise the page
/// that connected on its own (app statements, schema comparison) stays.
/// </param>
public sealed record PasswordRequest(ConnectionProfile Profile, bool ShowWhenConnected);

/// <summary>Export all connections, or – <paramref name="OnlyGroup"/> – those of one group (null = without group).</summary>
/// <param name="Connection">Only this connection (WP-66, from its menu); the group is then not looked at.</param>
public sealed record ConnectionExportRequest(bool OnlyGroup = false, string? Group = null, Guid? Connection = null);

public enum ShellPage { Connections, Explorer, Settings, Model, Compare, AppStatements, Report, ServerLoad }

/// <summary>The sections of the report page (WP-72), for a link that opens one.</summary>
public enum ReportPart { Tables, Columns, Relations, Mismatches, ModelWithoutMatch, Entities, Unused, Quality }

/// <summary>
/// Shell-level UI state shared via a cascading value: current page, dialogs, notices, the events between components –
/// and the tabs per open workspace (<c>ShellState.Tabs.cs</c>). Components request actions here instead of knowing about
/// each other.
/// </summary>
public sealed partial class ShellState
{
    /// <param name="work">
    /// The work of all workspaces, shared by every window (WP-112); a state of its own without one (tests of one window).
    /// </param>
    public ShellState(AppWork? work = null)
    {
        Work = work ?? new AppWork();
        _workspaces = Work.Workspaces;
        _activeByConnection = Work.ActiveByConnection;
        _schemas = Work.Schemas;
    }

    /// <summary>The tabs and the work on the sessions of all workspaces: for the whole app, not for this window (WP-112).</summary>
    public AppWork Work { get; }

    public event Action? Changed;

    /// <summary>
    /// Tab state changed without anything to re-render (filter typing, scrolling, sorting); the shell saves it.
    /// <see cref="Changed"/> implies this too.
    /// </summary>
    public event Action? Dirty;

    /// <summary>
    /// A tab's title or tooltip changed without anything else to re-render – a linked tab followed its source (WP-113): only
    /// the tab bar draws anew, not the shell with every mounted tab, since it comes with every arrow key in the source.
    /// </summary>
    public event Action? TabLabelsChanged;

    public void RelabelTabs() => TabLabelsChanged?.Invoke();

    /// <summary>Handled by the shell, which owns the connection lifecycle.</summary>
    public event Action<ConnectionProfile>? ConnectRequested;

    /// <summary>Global shortcuts for the active tab (Ctrl+Enter, F5); handled by its tab view.</summary>
    public event Action<WorkspaceTab, TabCommand>? TabCommandRequested;

    /// <summary>
    /// Right before a workspace writes or commits (Ctrl+S, commit): the forms take over values typed but not yet
    /// confirmed (WP-21), so they are not silently left out. A handler returns why writing must not start (a typed
    /// value is invalid); null if it may.
    /// </summary>
    public event Func<Guid, string?>? BeforeWrite;

    /// <summary>
    /// The state of the window the workspace's connection is in now: its views hang on that one, whichever window asks – to quit,
    /// disconnect or commit from another window took no form along and reloaded no tab (review 3.83.0 windows, A8).
    /// </summary>
    private ShellState StateOf(Guid workspaceId) => FindWorkspace(workspaceId) is { } workspace ? OtherWindowOf(workspace.ConnectionId) ?? this : this;

    /// <summary>
    /// Runs every <see cref="BeforeWrite"/> handler for the workspace – in the window its connection is in –; the first reason
    /// against writing, or null.
    /// </summary>
    public string? PrepareWrite(Guid workspaceId) =>
        (StateOf(workspaceId).BeforeWrite?.GetInvocationList() ?? [])
            .Cast<Func<Guid, string?>>()
            .Select(handler => handler(workspaceId))
            .ToList()
            .FirstOrDefault(reason => reason is not null);

    /// <summary>
    /// Whether a tab has values typed but not yet confirmed (the form beside the grid, WP-21): closing the tab would lose
    /// them. A handler answers for its own tab only.
    /// </summary>
    public event Func<WorkspaceTab, bool>? TypedValuesOf;

    /// <summary>Whether any <see cref="TypedValuesOf"/> handler has typed values for the tab, in the window its connection is in.</summary>
    public bool HasTypedValues(WorkspaceTab tab) =>
        (StateOf(tab.WorkspaceId).TypedValuesOf?.GetInvocationList() ?? []).Cast<Func<WorkspaceTab, bool>>().Any(handler => handler(tab));

    public ShellPage Page
    {
        get;
        private set
        {
            field = value;

            // Also a side page opened by a link (the report from the LINQ console or the model page) goes back there.
            if (!IsSidePage(value))
            {
                _pageBefore = value;
            }
        }
    } = ShellPage.Connections;

    /// <summary>The last page that was not a side page: where settings, the schema comparison … go back to.</summary>
    private ShellPage _pageBefore = ShellPage.Connections;

    private static bool IsSidePage(ShellPage page) =>
        page is ShellPage.Settings or ShellPage.Compare or ShellPage.AppStatements or ShellPage.Report or ShellPage.ServerLoad;

    /// <summary>
    /// Settings, the schema comparison, the app statements, the server load and the report: open from anywhere, the same
    /// button goes back (<see cref="LeaveSidePage"/>). <paramref name="shown"/>: the shown connection.
    /// </summary>
    public void ToggleSidePage(ShellPage page, ActiveConnection shown)
    {
        if (Page == page)
        {
            LeaveSidePage(shown);
            return;
        }

        switch (page)
        {
            case ShellPage.Compare:
                ShowCompare();
                break;
            case ShellPage.AppStatements:
                ShowAppStatements();
                break;
            case ShellPage.Report:
                ShowReport();
                break;
            case ShellPage.ServerLoad:
                ShowServerLoad();
                break;
            default:
                ShowSettings();
                break;
        }
    }

    /// <summary>Back to where the user came from; the explorer or the model page only if <paramref name="shown"/> is still connected.</summary>
    public void LeaveSidePage(ActiveConnection shown)
    {
        if (_pageBefore == ShellPage.Explorer && shown.Status != ConnectionStatus.Disconnected)
        {
            ShowExplorer();
        }
        else if (_pageBefore == ShellPage.Model && shown.IsConnected)
        {
            ShowModel();
        }
        else
        {
            ShowConnections();
        }
    }

    /// <summary>The home button: the connections, or back to the explorer from there.</summary>
    public void ToggleHome()
    {
        if (Page == ShellPage.Connections)
        {
            ShowExplorer();
        }
        else
        {
            ShowConnections();
        }
    }

    /// <summary>
    /// The page <see cref="Connect"/> left for the explorer, until the lifecycle takes it (<see cref="TakeConnectOrigin"/>):
    /// back there if the connection still needs a password.
    /// </summary>
    private (Guid ProfileId, ShellPage Page)? _connectOrigin;

    public ConnectionDialogRequest? ConnectionDialog { get; private set; }

    public ConnectionProfile? PendingDelete { get; private set; }

    public bool SwitcherOpen { get; private set; }

    /// <summary>Shown in the error dialog (code, message, statement).</summary>
    public DatabaseException? ErrorDetails { get; private set; }

    /// <summary>
    /// The bind values of <see cref="ErrorDetails"/> stay hidden: the statement ran on a connection that masks values (Prod).
    /// The connection it ran on decides, not the one shown when the dialog opens (review 3.40.0, A8).
    /// </summary>
    public bool ErrorMasked { get; private set; }

    /// <summary>
    /// The text Ctrl+C or "Copy value" last put on the clipboard for one cell, as it is: Ctrl+V on a cell takes exactly this
    /// text as one value, line breaks and all (<see cref="ClipboardCell"/>, fix-grid-paste). In memory only.
    /// It counts only while the clipboard holds that text – or holds nothing, for "" (Ctrl+C on NULL leaves it empty). So a
    /// new way of copying forgets it (null) after copying only if it copies cells (rows, marks, column values: their text
    /// could equal it) or may leave the clipboard empty; one that copies one cell's value sets it like Ctrl+C.
    /// </summary>
    public string? CopiedCell { get; private set; }

    /// <param name="text">The copied text; null forgets it – another copy, or a value not copied whole (a LOB preview).</param>
    public void CellCopied(string? text) => CopiedCell = text;

    /// <summary>Short-lived message (export done, warnings), shown as a toast.</summary>
    public Notice? Notice { get; private set; }

    /// <summary>Exports written in the background, shown in the status bar (A13, WP-54); for the whole app (<see cref="AppWork"/>).</summary>
    public BackgroundReads BackgroundReads => Work.BackgroundReads;

    /// <summary>
    /// The state of the window a connection is open in, if that is another window (WP-112); null if it is open here or not
    /// at all. Set by the shell's controller.
    /// </summary>
    internal Func<Guid, ShellState?> OtherWindowOf { get; set; } = _ => null;

    /// <summary>
    /// Connects the connection in the window it was in last, opened again if need be (WP-112); false if it connects here.
    /// Set by the controller.
    /// </summary>
    internal Func<ConnectionProfile, bool> ConnectInRememberedWindow { get; set; } = _ => false;

    /// <summary>
    /// Hands a link from outside for a connection not open to the window that takes it (WP-112); false if it opens here.
    /// Set by the controller.
    /// </summary>
    public Func<ConnectionProfile, Core.Links.TableLink, bool> HandOverLink { get; internal set; } = (_, _) => false;

    /// <summary>Brings this state's window to the front (the host does it); set by the shell's controller.</summary>
    internal Action? Focus { get; set; }

    /// <summary>
    /// Shows the connection, opening it if needed (WP-24). Whether it was lost is the lifecycle's business: switching away
    /// keeps it. One open in another window is shown there, and that window comes to the front (WP-112).
    /// </summary>
    public void Connect(ConnectionProfile profile)
    {
        if (OtherWindowOf(profile.Id) is { } other)
        {
            other.Connect(profile);
            other.Focus?.Invoke();
            return;
        }

        if (ConnectInRememberedWindow(profile))
        {
            return;
        }

        Set(() =>
        {
            _connectOrigin = (profile.Id, Page);
            PendingPassword = null;
            SwitcherOpen = false;
            Page = ShellPage.Explorer;
        });
        ConnectRequested?.Invoke(profile);
    }

    public void ShowConnections() => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.Connections;
    });

    public void ShowExplorer() => Set(() => Page = ShellPage.Explorer);

    /// <param name="part">The section to open (WP-66: the audit templates from a group's menu); null: where it was left.</param>
    public void ShowSettings(SettingsPart? part = null) => Set(() => GoToSettings(part));

    /// <summary>
    /// The settings from a link in the help: the help goes along and stays beside them (<see cref="HelpBesidePage"/>), as
    /// the reader follows what it says (review WP-99).
    /// </summary>
    public void ShowSettingsFromHelp(SettingsPart part) => Set(() =>
    {
        GoToSettings(part);
        HelpPage = Page;
    });

    private void GoToSettings(SettingsPart? part)
    {
        SwitcherOpen = false;
        Page = ShellPage.Settings;
        RequestedSettingsPart = part;
    }

    /// <summary>The section the settings page opens with, once (<see cref="TakeSettingsPart"/>).</summary>
    public SettingsPart? RequestedSettingsPart { get; private set; }

    public SettingsPart? TakeSettingsPart()
    {
        var part = RequestedSettingsPart;
        RequestedSettingsPart = null;
        return part;
    }

    /// <summary>Schema comparison of several connections (WP-20); needs no active connection.</summary>
    public void ShowCompare() => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.Compare;
    });

    /// <summary>The statements of a running app (WP-33); needs no active connection.</summary>
    public void ShowAppStatements() => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.AppStatements;
    });

    /// <summary>The load of the shown connection's database server and its top statements (WP-75).</summary>
    public void ShowServerLoad() => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.ServerLoad;
    });

    /// <summary>The C# model of the connection's linked project and its differences to the schema (WP-11).</summary>
    public void ShowModel() => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.Model;
    });

    /// <summary>
    /// The report of how the shown connection's C# model and database fit (WP-72).
    /// </summary>
    /// <param name="part">The section to open and scroll to (from the mismatches link of the LINQ console); null: as left.</param>
    public void ShowReport(ReportPart? part = null) => Set(() =>
    {
        SwitcherOpen = false;
        Page = ShellPage.Report;
        RequestedReportPart = part;
    });

    /// <summary>The section the report opens with, once (<see cref="TakeReportPart"/>).</summary>
    public ReportPart? RequestedReportPart { get; private set; }

    public ReportPart? TakeReportPart()
    {
        var part = RequestedReportPart;
        RequestedReportPart = null;
        return part;
    }

    /// <summary>Workspace the user wants to unlock for writing; the shell asks first (WP-10).</summary>
    public Guid? PendingUnlock { get; private set; }

    /// <summary>Only through <see cref="WorkspaceLifecycle.RequestUnlock"/>, which shows the workspace first.</summary>
    internal void RequestUnlock(Guid workspaceId) => Set(() => PendingUnlock = workspaceId);

    public void CloseUnlock() => Set(() => PendingUnlock = null);

    /// <summary>Waits until <paramref name="holds"/>, looked at again with every change of the state (on the UI thread, like all of it).</summary>
    internal async Task UntilAsync(Func<bool> holds)
    {
        while (!holds())
        {
            var changed = new TaskCompletionSource();
            void OnChanged() => changed.TrySetResult();
            Changed += OnChanged;
            try
            {
                await changed.Task;
            }
            finally
            {
                Changed -= OnChanged;
            }
        }
    }

    public void NotifyChanged()
    {
        // Edits of a tab changed (discard, undo, revert …): a stale tab without changes takes the new structure (A30).
        foreach (var tab in _workspaces.SelectMany(w => w.TableTabs))
        {
            tab.DropStaleStructure();
            tab.LeavePreviewIfTouched(); // WP-90: an edit, a pin, an applied filter …
        }

        Changed?.Invoke();
        Dirty?.Invoke();
    }

    /// <summary>
    /// Tab state changed (see <see cref="Dirty"/>); no re-render – unless a preview tab was touched by it (WP-90: sorted),
    /// whose title then loses its italics.
    /// </summary>
    public void MarkDirty()
    {
        if (_workspaces.SelectMany(w => w.TableTabs).Any(t => t.IsPreview && t.LeavePreviewIfTouched()))
        {
            NotifyChanged();
            return;
        }

        Dirty?.Invoke();
    }

    /// <param name="group">The group the new connection starts in (WP-66); none by default.</param>
    public void NewConnection(string? group = null) => Set(() => ConnectionDialog = new(ConnectionDialogMode.New, null, group));

    /// <summary>The group name being typed (WP-66): rename a group or put a connection into a new one.</summary>
    public GroupNameRequest? GroupName { get; private set; }

    public void RenameGroup(string group) => Set(() => GroupName = new(group, null));

    public void NewGroupFor(ConnectionProfile profile) => Set(() => GroupName = new(null, profile));

    public void CloseGroupName() => Set(() => GroupName = null);

    /// <summary>The time being chosen (WP-78): for a time travel tab or a data diff's start point.</summary>
    public TimePointRequest? TimePoint { get; private set; }

    /// <summary>"Zeitreise …" of a table tab: the time to show it at.</summary>
    public void AskTimeTravel(TableTab tab) => Set(() => TimePoint = new(tab.WorkspaceId, tab));

    /// <summary>"Vergleich starten ab Zeitpunkt …": the time the workspace's data diff starts at.</summary>
    public void AskDiffStart(Guid workspaceId) => Set(() => TimePoint = new(workspaceId, null));

    public void CloseTimePoint() => Set(() => TimePoint = null);

    public void EditConnection(ConnectionProfile profile) => Set(() => ConnectionDialog = new(ConnectionDialogMode.Edit, profile));

    public void DuplicateConnection(ConnectionProfile profile) => Set(() => ConnectionDialog = new(ConnectionDialogMode.Duplicate, profile));

    public void CloseConnectionDialog() => Set(() => ConnectionDialog = null);

    /// <summary>A new connection template (WP-116): empty, or made from <paramref name="from"/> (its user left out).</summary>
    public void NewTemplate(ConnectionProfile? from = null, string? group = null) =>
        Set(() => ConnectionDialog = new(ConnectionDialogMode.NewTemplate, from, group));

    public void EditTemplate(ConnectionProfile template) => Set(() => ConnectionDialog = new(ConnectionDialogMode.EditTemplate, template));

    /// <summary>The connection template whose user is being picked to connect (WP-116); null if none.</summary>
    public ConnectionProfile? PendingTemplate { get; private set; }

    /// <summary>Connecting with a template: the user is asked for first (WP-116). Not a connection, so the switcher closes and the page stays.</summary>
    public void ConnectTemplate(ConnectionProfile template) => Set(() =>
    {
        SwitcherOpen = false;
        PendingTemplate = template;
    });

    public void CloseTemplate() => Set(() => PendingTemplate = null);

    /// <summary>The connection template to delete once confirmed (WP-116); null if none.</summary>
    public ConnectionProfile? PendingTemplateDelete { get; private set; }

    public void RequestDeleteTemplate(ConnectionProfile template) => Set(() => PendingTemplateDelete = template);

    public void CancelDeleteTemplate() => Set(() => PendingTemplateDelete = null);

    public void RequestDelete(ConnectionProfile profile) => Set(() => PendingDelete = profile);

    public void CancelDelete() => Set(() => PendingDelete = null);

    /// <summary>An open connection was saved with changes that only a new connection applies (review 3.31.0, A8).</summary>
    public ConnectionProfile? ReconnectOffer { get; private set; }

    /// <summary>Further connections to offer, one after the other (a template made safer, review WP-116).</summary>
    private readonly List<ConnectionProfile> _reconnectsWaiting = [];

    /// <summary>Offers to reconnect; while an offer is shown, another connection waits for its turn (the newest save per connection).</summary>
    public void OfferReconnect(ConnectionProfile profile) => Set(() =>
    {
        if (ReconnectOffer is null || ReconnectOffer.Id == profile.Id)
        {
            ReconnectOffer = profile;
            return;
        }

        _reconnectsWaiting.RemoveAll(p => p.Id == profile.Id);
        _reconnectsWaiting.Add(profile);
    });

    /// <summary>
    /// Offers it for every open connection the saved profiles changed in a way its sessions do not take over: a template made
    /// safer, an import over an open connection (review 3.83.0, A11: made Prod by it, the open one stayed unprotected unsaid).
    /// </summary>
    /// <param name="openBefore">The open connections' profiles before saving.</param>
    public void OfferReconnects(IEnumerable<ConnectionProfile> openBefore, IEnumerable<ConnectionProfile> saved)
    {
        foreach (var changed in ConnectionTemplates.ToReconnect(openBefore, saved))
        {
            OfferReconnect(changed);
        }
    }

    /// <summary>The offer is answered: the next waiting one, if any.</summary>
    public void CancelReconnectOffer() => Set(() =>
    {
        ReconnectOffer = _reconnectsWaiting.Count > 0 ? _reconnectsWaiting[0] : null;
        if (_reconnectsWaiting.Count > 0)
        {
            _reconnectsWaiting.RemoveAt(0);
        }
    });

    /// <param name="maskValues">The connection the statement ran on masks values (<see cref="ConnectionProfile.MasksValues"/>).</param>
    public void ShowError(DatabaseException error, bool maskValues) => Set(() => (ErrorDetails, ErrorMasked) = (error, maskValues));

    /// <summary>
    /// An action failed that has no place of its own to say so: the error dialog opens by itself, and the notice history
    /// keeps the error (WP-110) – not for "Details" of an error shown somewhere already (<see cref="ShowError"/>).
    /// </summary>
    /// <param name="on">The connection it failed on; the shown one if null.</param>
    public void ShowFailed(DatabaseException error, bool maskValues, NoticeSource? on = null)
    {
        if (!IsNotedAsLoss(error, on))
        {
            Note(new Notice(ShellText.ErrorDialog_Title, [error.Display], DateTimeOffset.UtcNow), NoticeLevel.Error, on, error, maskValues: maskValues);
        }

        ShowError(error, maskValues);
    }

    public void CloseError() => Set(() => ErrorDetails = null);

    /// <summary>Shows a notice and keeps it in the history (WP-110, <see cref="NoticeHistory"/>).</summary>
    /// <param name="links">Actions under the text (WP-104: the tables whose C# model differs now).</param>
    /// <param name="level">An error with <paramref name="error"/>, a warning with <paramref name="warnings"/>, else info, if null.</param>
    /// <param name="on">
    /// The connection it is about; if null the one the user works on now. Named by what runs across an <c>await</c> or in the
    /// background – the user may be on another connection by then, and Prod masking follows this one.
    /// </param>
    /// <param name="error">Whose message is in the text or the warnings: the history keeps only its Oracle codes on Prod.</param>
    /// <param name="masked">Kept by the history on Prod instead: text or warnings name a value (typed, a filter, a key).</param>
    /// <param name="maskValues">Masked also where that connection does not mask: rows of Prod copied into another one.</param>
    public void Notify(
        string text, IReadOnlyList<string>? warnings = null, IReadOnlyList<NoticeLink>? links = null,
        NoticeLevel? level = null, NoticeSource? on = null, Exception? error = null, string? masked = null, bool maskValues = false) =>
        Set(() => ShowNotice(text, warnings, links, level, on, error, masked, maskValues));

    /// <summary>
    /// <see cref="Notify"/> for warnings that name values (a filter not taken over, a cell without a C# literal): the history
    /// keeps only <paramref name="text"/> on Prod.
    /// </summary>
    public void NotifyNamingValues(string text, IReadOnlyList<string> warnings, NoticeLevel? level = null, NoticeSource? on = null) =>
        Notify(text, warnings, level: level, on: on, masked: warnings.Count > 0 ? text : null);

    /// <summary><see cref="Notify"/> inside <see cref="Set"/>.</summary>
    private void ShowNotice(
        string text, IReadOnlyList<string>? warnings = null, IReadOnlyList<NoticeLink>? links = null,
        NoticeLevel? level = null, NoticeSource? on = null, Exception? error = null, string? masked = null, bool maskValues = false)
    {
        Notice = new Notice(text, warnings ?? [], DateTimeOffset.UtcNow) { Links = links ?? [] };
        // Warnings beside the error (tabs that kept their old structure after a reload) say more than the loss: kept.
        if (!IsNotedAsLoss(error, on) || Notice.Warnings.Any(w => !w.Contains(error!.Message, StringComparison.Ordinal)))
        {
            Note(Notice, level ?? (error is not null ? NoticeLevel.Error : Notice.Warnings.Count > 0 ? NoticeLevel.Warning : NoticeLevel.Info), on, error, masked, maskValues);
        }
    }

    /// <summary>Into the history only, without a toast.</summary>
    private void Note(Notice notice, NoticeLevel level, NoticeSource? on, Exception? error = null, string? masked = null, bool maskValues = false) =>
        Work.Notices.Add(notice, level, SourceIdOf(on) is { } id ? ProfileOf(id) : null, error, masked, maskValues);

    private Guid? SourceIdOf(NoticeSource? on) => (on ?? new(OpeningWorkspace?.ConnectionId ?? CurrentConnection)).ConnectionId;

    /// <summary>
    /// The history has a line for the loss itself (<see cref="ReportConnectionFailure"/>): an action or a read in the
    /// background that failed with it adds none. Without a lost connection (disconnected meanwhile) the error is kept.
    /// </summary>
    private bool IsNotedAsLoss(Exception? error, NoticeSource? on) =>
        error is DatabaseException { IsConnectionLost: true } && SourceIdOf(on) is { } id && IsDown(id);

    /// <summary>The connection is lost, or connects again after that. Set by the shell's controller.</summary>
    internal Func<Guid, bool> IsDown { get; set; } = _ => false;

    /// <summary>The profile of a connection, open or not, for the notices about it. Set by the shell's controller.</summary>
    internal Func<Guid, ConnectionProfile?> ProfileOf { get; set; } = _ => null;

    /// <summary>
    /// The connection of a workspace, for a notice about it. None if the workspace is closed – not the shown connection: the
    /// history would keep a text about Prod as one about Dev, values included.
    /// </summary>
    public NoticeSource SourceOf(Guid workspaceId) => FindWorkspace(workspaceId) is { } workspace ? new(workspace.ConnectionId) : NoticeSource.App;

    public void DismissNotice(Notice notice) => Set(() =>
    {
        if (Notice == notice)
        {
            Notice = null;
        }
    });

    /// <summary>
    /// The panel open in the dock on the right (WP-92, ADR 0052): one at a time, for the whole window – form and inspector
    /// show the active tab's row and column, the change overview and the help belong to no tab.
    /// </summary>
    public DockPanel Dock { get; private set; }

    /// <summary>The topic of the help in the dock (WP-89).</summary>
    public HelpTopic HelpTopic { get; private set; } = HelpTopic.Scripts;

    /// <summary>The page the help was opened on; null after the start (the open dock is restored, this is not).</summary>
    public ShellPage? HelpPage { get; private set; }

    /// <summary>
    /// The help stands beside the shown page instead of beside the tabs (WP-99): only where it was opened, and only while
    /// the work area with its dock is not on screen – so it shows beside the settings or without a connection, but a help
    /// left open in the explorer never takes room from another page or the start page (decision of the user 2026-12-04).
    /// </summary>
    public bool HelpBesidePage(bool workareaShown) => Dock == DockPanel.Help && !workareaShown && HelpPage == Page;

    /// <summary>The user opened, switched or closed a panel of the dock; the shell remembers it in the settings.</summary>
    public event Action<DockPanel>? DockChanged;

    /// <summary>The change overview of the active workspace is open in the dock (WP-30).</summary>
    public bool ChangesOpen => Dock == DockPanel.Changes;

    /// <summary>The panel, or closed if it is the open one (a click in the dock's bar, a shortcut).</summary>
    public void ToggleDock(DockPanel panel) => SetDock(Dock == panel ? DockPanel.None : panel);

    /// <summary>The panel, whichever was open.</summary>
    public void ShowDock(DockPanel panel) => SetDock(panel);

    /// <summary>Closes the panel if it is the open one (its ✕: another panel opened meanwhile stays).</summary>
    public void CloseDock(DockPanel panel)
    {
        if (Dock == panel)
        {
            SetDock(DockPanel.None);
        }
    }

    public void ToggleChanges() => ToggleDock(DockPanel.Changes);

    public void CloseChanges() => CloseDock(DockPanel.Changes);

    /// <summary>As it was when the app was closed (start, no event).</summary>
    public void RestoreDock(DockPanel panel) => Dock = Enum.IsDefined(panel) ? panel : DockPanel.None;

    private void SetDock(DockPanel panel)
    {
        if (Dock == panel)
        {
            return;
        }

        Set(() =>
        {
            Dock = panel;
            if (panel == DockPanel.Help)
            {
                HelpPage = Page;
            }
        });
        DockChanged?.Invoke(panel);
    }

    /// <summary>
    /// Shows a row of a table tab (change overview, WP-30): the tab becomes active and focuses the row once it is loaded.
    /// </summary>
    public void ShowRow(TableTab tab, RowChange row)
    {
        tab.FocusRequest = row;
        ActivateTab(tab);
        RequestTabCommand(tab, TabCommand.FocusRow);
    }

    /// <summary>A connection without a password the user wants to open (WP-35): the shell asks for it first.</summary>
    public PasswordRequest? PendingPassword { get; private set; }

    /// <summary>
    /// The page <see cref="Connect"/> came from, once: the lifecycle takes it when it starts to connect, so a later connect
    /// that does not go through <see cref="Connect"/> (app statements, schema comparison) never jumps to an old page.
    /// </summary>
    public ShellPage? TakeConnectOrigin(Guid profileId)
    {
        var origin = _connectOrigin is { } o && o.ProfileId == profileId ? o.Page : (ShellPage?)null;
        _connectOrigin = null;
        return origin;
    }

    /// <summary>
    /// Asks for the password instead of connecting. Through <see cref="Connect"/> (<paramref name="returnTo"/> set) the
    /// shell goes back to the page it left for the explorer; a page that connects on its own stays as it is.
    /// </summary>
    public void RequestPassword(ConnectionProfile profile, ShellPage? returnTo) => Set(() =>
    {
        if (returnTo is { } page)
        {
            Page = page;
        }

        PendingPassword = new PasswordRequest(profile, ShowWhenConnected: returnTo is not null);
    });

    public void ClosePassword() => Set(() => PendingPassword = null);

    /// <summary>
    /// The user cancelled the password: a link (WP-37) or script (review 3.40.0, A17) waiting for that connection does not
    /// open later on its own.
    /// </summary>
    public void CancelPassword() => Set(() =>
    {
        if (PendingPassword is { } request)
        {
            DropPendingFor(request.Profile.Id);
        }

        PendingPassword = null;
    });

    /// <summary>A link from outside waiting for the user's confirmation (WP-37); null if none.</summary>
    public IncomingLink? IncomingLink { get; private set; }

    /// <summary>Shows a link from outside for confirmation (<see cref="TakeLinks"/>: never over one not yet answered).</summary>
    public void ShowIncomingLink(IncomingLink link) => Set(() => IncomingLink = link);

    /// <summary>
    /// Shows the newest waiting link for confirmation (older ones of a burst are dropped: one dialog at a time). While a link
    /// is being confirmed, new ones wait (review 3.40.0, A25): replacing the dialog's content, a click on "Open" meant for
    /// the link just read opened another one. Out of the shell's component, with a test (review 3.44.0, C1).
    /// </summary>
    public void TakeLinks(LinkInbox inbox, IReadOnlyList<ConnectionProfile> profiles)
    {
        if (IncomingLink is not null)
        {
            return;
        }

        string? latest = null;
        while (inbox.TryTake(out var link))
        {
            latest = link;
        }

        if (latest is not null)
        {
            ShowIncomingLink(IncomingLink.Read(latest, profiles));
            Focus?.Invoke(); // another window may be in front of this one (review 3.83.0 windows, A17)
        }
    }

    public void CloseIncomingLink()
    {
        Set(() => IncomingLink = null);
        IncomingLinkClosed?.Invoke();
    }

    /// <summary>The link dialog was answered: a link that arrived meanwhile is shown now (review 3.40.0, A25).</summary>
    public event Action? IncomingLinkClosed;

    /// <summary>The import dialog is open (WP-35).</summary>
    public bool ImportOpen { get; private set; }

    public void OpenImport() => Set(() => ImportOpen = true);

    public void CloseImport() => Set(() => ImportOpen = false);

    /// <summary>The connection whose schema history is open in a dialog (WP-120): from the status bar, the command palette or the connection's menu.</summary>
    public Guid? SchemaHistoryOf { get; private set; }

    public void OpenSchemaHistory(Guid connectionId) => Set(() => SchemaHistoryOf = connectionId);

    public void CloseSchemaHistory() => Set(() => SchemaHistoryOf = null);

    /// <summary>The work clone dialog is open (WP-40): from the status bar or the command palette.</summary>
    public bool WorkClonesOpen { get; private set; }

    public void OpenWorkClones() => Set(() => WorkClonesOpen = true);

    public void CloseWorkClones() => Set(() => WorkClonesOpen = false);

    /// <summary>The export dialog is open (WP-35), for all connections or one group.</summary>
    public ConnectionExportRequest? ExportRequest { get; private set; }

    public void OpenExport(ConnectionExportRequest request) => Set(() => ExportRequest = request);

    public void CloseExport() => Set(() => ExportRequest = null);

    /// <summary>The dialog of the environments is open (WP-103): from the connections page or the connection dialog.</summary>
    public bool EnvironmentsOpen { get; private set; }

    public void OpenEnvironments() => Set(() => EnvironmentsOpen = true);

    public void CloseEnvironments() => Set(() => EnvironmentsOpen = false);

    public void OpenSwitcher() => Set(() =>
    {
        SwitcherOpen = true;
        Palette = null;
    });

    public void CloseSwitcher() => Set(() => SwitcherOpen = false);

    /// <summary>
    /// The quick open box is open (WP-38) with this text to start with: empty for the quick open, the command prefix for
    /// the command palette; null if closed. A new value opens it again with that text.
    /// </summary>
    public PaletteRequest? Palette { get; private set; }

    /// <summary>
    /// Opens the quick open box, or closes it if it shows that mode already (the same key again). Showing the other mode,
    /// it opens again in this one.
    /// </summary>
    public void TogglePalette(bool commands) => Set(() =>
    {
        Palette = Palette is { } open && open.ShowsCommands == commands ? null : new PaletteRequest(commands);
        SwitcherOpen = false;
    });

    public void ClosePalette() => Set(() => Palette = null);

    private void Set(Action change)
    {
        change();
        NotifyChanged();
    }
}

/// <summary>Leaving workspaces with uncommitted changes (close, disconnect, switch connection, exit).</summary>
/// <param name="What">What is about to happen, e.g. "Close workspace".</param>
/// <param name="WorkspaceIds">Workspaces whose changes are at stake.</param>
/// <param name="Continue">Runs after the changes were committed or discarded.</param>
public sealed record LeaveRequest(string What, IReadOnlyList<Guid> WorkspaceIds, Func<Task> Continue)
{
    /// <summary>
    /// The work of each workspace when the question was asked. An answer counts for what was shown, not for more (review
    /// 3.44.0, A19 – a statement finishing meanwhile was committed unseen, as R4a ruled out for the commit confirmation).
    /// </summary>
    public IReadOnlyDictionary<Guid, EditSummary> Shown { get; init; } = new Dictionary<Guid, EditSummary>();

    /// <summary>Discarding leaves what is typed in a form: locking drops nothing but what can be committed.</summary>
    public bool KeepsForms { get; init; }

    /// <summary>Asks once more: there is more than was shown.</summary>
    public Func<Task> AskAgain { get; init; } = () => Task.CompletedTask;

    /// <summary>Asked once more because of that; the dialog says so – it looks the same otherwise.</summary>
    public bool Again { get; init; }

    /// <summary>The tabs of <see cref="WorkspaceIds"/> as asked about.</summary>
    public IReadOnlyList<WorkspaceTabs> Workspaces { get; init; } = [];

    /// <summary>
    /// The workspaces it is about now: one closed since, or of a connection disconnected and opened anew, is no longer among
    /// them – its work is another's, which the answer must not touch (review 3.83.0 windows, A20).
    /// </summary>
    public Func<IReadOnlyList<WorkspaceTabs>> StillMeant { get; init; } = () => [];

    /// <summary>The workspaces whose forms hold a value the user agreed to drop: it does not stop the commit.</summary>
    public IReadOnlyCollection<Guid> FormsDropped { get; init; } = [];
}

/// <param name="Warnings">Shown below the text, e.g. LOB values that were not exported.</param>
public sealed record Notice(string Text, IReadOnlyList<string> Warnings, DateTimeOffset At)
{
    /// <summary>Links below the warnings, each doing something (WP-104: open a table's preview); the notice closes on a click.</summary>
    public IReadOnlyList<NoticeLink> Links { get; init; } = [];

    /// <summary>How long the toast stays: longer with warnings to read or a link to click; the history keeps it after that.</summary>
    public TimeSpan ShownFor => TimeSpan.FromSeconds(Warnings.Count > 0 || Links.Count > 0 ? 12 : 5);
}

/// <summary>A link of a <see cref="Notice"/>.</summary>
/// <param name="Title">The tooltip: what a click does.</param>
/// <param name="Open">Awaited by the click handler, so an exception ends like one of any button.</param>
public sealed record NoticeLink(string Label, string Title, Func<Task> Open)
{
    /// <summary>Whether its target is still there: toast and history grey the link out otherwise (WP-110). Always, if null.</summary>
    public Func<bool>? IsAvailable { get; init; }

    /// <summary><see cref="Label"/> is the name of a table: shown like one, not like an action.</summary>
    public bool NamesTable { get; init; }
}
