using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components;
using FerretSharp.UI.Resources;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.State;

/// <summary>
/// A tab of a workspace: a table (<see cref="TableTab"/>), a LINQ console (<see cref="LinqTab"/>), a SQL editor
/// (<see cref="SqlTab"/>), a PL/SQL unit (<see cref="PlSqlTab"/>), a record diagram (<see cref="RecordTab"/>), the
/// schema's synonyms (<see cref="SynonymListTab"/>), the schema's object privileges (<see cref="GrantListTab"/>) or the
/// workspace's data diff (<see cref="DataDiffTab"/>).
/// </summary>
public abstract class WorkspaceTab(Guid workspaceId, string idPrefix)
{
    /// <summary>Unique element id (the grid's host element of a table tab).</summary>
    public string Id { get; } = idPrefix + Guid.NewGuid().ToString("N");

    /// <summary>The workspace whose session runs this tab's queries.</summary>
    public Guid WorkspaceId { get; } = workspaceId;

    /// <summary>
    /// Set once the tab has been shown. Restored tabs are mounted (and query) only when first shown, so reopening
    /// a workspace with many tabs does not fire all their queries at once.
    /// </summary>
    public bool Visited { get; set; }

    /// <summary>
    /// Pinned by the user (WP-34): stands at the left with the other pinned tabs, and closing other tabs, the tabs to the
    /// right or all tabs leaves it open. Set through <see cref="ShellState.SetPinned"/>, which keeps the order.
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>
    /// An agent opened the tab (WP-99 M3: open_tab, put_sql_in_editor; the tab of an accepted proposal is the user's): the tab bar marks it, and at most
    /// <see cref="Core.Agent.AgentToolbox.MaxAgentTabs"/> such tabs are open at once. Not saved: a restored tab is the user's.
    /// </summary>
    public bool FromAgent { get; init; }

    /// <param name="workspaceTabs">All tabs of the workspace in order (references between tabs are saved as indexes).</param>
    public abstract TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs);

    /// <summary>What is saved with the workspace: the state of the tab's kind and what every tab has (the pin).</summary>
    public TabState Save(IReadOnlyList<WorkspaceTab> workspaceTabs) => ToState(workspaceTabs) with { Pinned = Pinned };

    /// <summary>The tab is saved with the workspace (not the draft of a new table, WP-23).</summary>
    public virtual bool IsSaved => true;

    // What a kind of tab is, at one place (review 3.76.0 structure, A9): before, a new kind touched nine files and about
    // fourteen switches and type checks; the bar, the dialogs, the palette and the shell read it from here now.

    /// <summary>
    /// How the tab is named in the tab bar, the dialogs and the change overview (R5b: written three times; the overview
    /// named PL/SQL tabs with nothing).
    /// </summary>
    public abstract string Caption { get; }

    /// <summary>The tab's icon in the tab bar.</summary>
    internal abstract MarkupString Icon { get; }

    /// <summary>A class of the tab in the bar for kinds whose icon has its own colour (ferretsharp.css); empty for the others.</summary>
    public virtual string KindClass => "";

    /// <summary>Whether the tab's view carries out <paramref name="command"/> – the palette greys out what it does not.</summary>
    public virtual bool Handles(TabCommand command) => false;

    /// <summary>The tab leaves its workspace: work it runs ends (a data diff could otherwise no longer be cancelled, review of WP-44).</summary>
    public virtual void StopWork()
    {
    }

    /// <summary>
    /// The row with the focus in the tab's grid (a table tab) or result (SQL, LINQ), for the tabs linked to it (WP-113); the
    /// other kinds never report one.
    /// </summary>
    public RowFocus Focus { get; } = new();

    /// <summary>The tab leaves its workspace (closed, replaced): its work ends, and the tabs linked to it let go.</summary>
    public void Leave()
    {
        Satellite?.End(); // its own window closes with it (WP-115)
        Focus.End();
        StopWork();
    }

    /// <summary>
    /// The window of its own the tab is shown in (WP-115); null while it stands in the tab bar. Not saved: after a restart the
    /// tab is in its bar (decision of the user 2026-12-10).
    /// </summary>
    public TabSatellite? Satellite { get; internal set; }

    /// <summary>The tab stands in the tab bar of its window: not shown in a satellite (WP-115).</summary>
    public bool InBar => Satellite is null;

    /// <summary>After a schema refresh: whether the tab's object is gone from <paramref name="schema"/>, so the tab closes.</summary>
    public virtual bool IsVanished(SchemaCache schema) => false;

    /// <summary>The explorer's entry of the tab's table or unit in <paramref name="schema"/> ("Show in explorer", WP-70); neither if it has none.</summary>
    public virtual (TableSummary? Table, PlSqlObjectSummary? Unit) ListedIn(SchemaCache schema) => (null, null);
}

/// <summary>A tab with a title of its own ("SQL 1", "Kunden suchen") that the user can rename – unlike a table tab, named after its table.</summary>
public interface ITitledTab
{
    string Title { get; set; }
}

/// <summary>
/// A tab with a form of its grid's row (WP-21; the result of the SQL editor and the LINQ console since WP-56), saved with
/// the tab as <see cref="TabState.Form"/>. Whether the form shows and how wide is the dock's (WP-92: the window's), not the tab's.
/// </summary>
public interface IFormTab
{
    /// <summary>In the tab bar, not in a window of its own: only there is a dock for the form (<see cref="WorkspaceTab.InBar"/>).</summary>
    bool InBar { get; }

    /// <summary>"Leere ausblenden" in the form, per tab (decision of the user).</summary>
    bool FormHideEmpty { get; set; }
}

/// <summary>
/// A tab whose query results can pin columns (WP-73: SQL editor, LINQ console), saved with the tab as
/// <see cref="TabState.ResultPins"/> – for all its results, by column name (<see cref="ResultPinning"/>).
/// </summary>
public interface IResultPinTab
{
    IReadOnlyList<ResultColumnPin> ResultPins { get; set; }
}

public static class FormTabs
{
    /// <summary>
    /// What is saved of the form: only "hide empty" since the dock (WP-92) – open and width of a file before it are not
    /// read any more; null if nothing differs from the default.
    /// </summary>
    public static FormTabState? Save(IFormTab tab) => tab.FormHideEmpty ? new FormTabState(Open: false, HideEmpty: true) : null;

    public static T WithForm<T>(this T tab, FormTabState? state) where T : IFormTab
    {
        tab.FormHideEmpty = state?.HideEmpty ?? false;
        return tab;
    }
}

/// <summary>A LINQ console tab (WP-13, ADR 0011): C# against the linked project's DbContext, run in the workspace's session.</summary>
public sealed class LinqTab(Guid workspaceId, string title) : WorkspaceTab(workspaceId, "linq-"), ITitledTab, IFormTab, IResultPinTab
{
    public string Title { get; set; } = title;

    public override string Caption => Title;

    internal override MarkupString Icon => Icons.Code;

    public override string KindClass => "linq";

    public override bool Handles(TabCommand command) => command is TabCommand.ApplyFilters or TabCommand.Refresh or TabCommand.FindColumn;

    public string Code { get; set; } = "";

    /// <summary>Declarations the code uses (<c>var customerId = 4711;</c>), kept apart so a copied query stays as it was.</summary>
    public string Variables { get; set; } = "";

    /// <summary>The last run: diagnostics, suggestions, the captured commands. Not saved.</summary>
    public LinqRunResult? LastRun
    {
        get;
        set
        {
            if (!ReferenceEquals(field?.Commands, value?.Commands))
            {
                Written.Clear();
            }

            field = value;
        }
    }

    /// <summary>
    /// The commands of <see cref="LastRun"/> that were written, until another run has replaced them. The view knew only the one
    /// shown: after a look at another command the first was offered again, as if nothing had happened (review 3.83.0 SQL run, A14).
    /// </summary>
    public Dictionary<Core.ClrModel.CapturedCommand, LinqWrite> Written { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The run of the tab: translating, reading or writing (review 3.83.0 SQL run, B2).</summary>
    public RunSlot Runs { get; } = new();

    public override void StopWork() => Runs.Abandon();

    /// <summary>Index into <c>LastRun.Commands</c> of the command shown.</summary>
    public int SelectedCommand { get; set; }

    /// <summary>Height of the query editor as dragged, in CSS pixels; null for the default (decision of the user: per tab).</summary>
    public int? EditorHeight { get; set; }

    public bool FormHideEmpty { get; set; }

    public IReadOnlyList<ResultColumnPin> ResultPins { get; set; } = [];

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) =>
        TabState.OfLinq(new LinqTabState(Title, Code, Variables, EditorHeight)) with { Form = FormTabs.Save(this), ResultPins = ResultPins.Count > 0 ? ResultPins : null };

    public static LinqTab Restore(Guid workspaceId, LinqTabState state, FormTabState? form = null, IReadOnlyList<ResultColumnPin>? pins = null) =>
        new LinqTab(workspaceId, state.Title) { Code = state.Code, Variables = state.Variables, EditorHeight = state.EditorHeight, ResultPins = pins ?? [] }.WithForm(form);
}

/// <summary>A command of the LINQ console written in the workspace's transaction.</summary>
/// <param name="Transaction">Start of that transaction (tells undo from commit or rollback, <see cref="WorkspaceEditing.FateOf"/>).</param>
public sealed record LinqWrite(Core.Data.WriteAction Action, DateTimeOffset? Transaction, TimeSpan Elapsed);

/// <summary>A SQL editor tab (WP-17, ADR 0014): a script whose statement at the cursor runs in the workspace's session.</summary>
public sealed class SqlTab(Guid workspaceId, string title) : WorkspaceTab(workspaceId, "sql-"), ITitledTab, IFormTab, IResultPinTab
{
    public string Title { get; set; } = title;

    public override string Caption => Title;

    internal override MarkupString Icon => Icons.Database;

    public override string KindClass => "sql";

    public override bool Handles(TabCommand command) => command is TabCommand.ApplyFilters or TabCommand.Refresh or TabCommand.FindColumn
        or TabCommand.RunScript or TabCommand.SaveScript or TabCommand.KeepResult;

    public string Text { get; set; } = "";

    /// <summary>Bind variables in order of use, with type and value; unused ones are kept at the end.</summary>
    public IReadOnlyList<Core.Query.SqlVariable> Variables { get; set; } = [];

    /// <summary>
    /// The kept results and the statements of the last run – one for Ctrl+Enter, several for a script (Alt+X; WP-81). Not
    /// saved: rows stay in memory only.
    /// </summary>
    public ResultShelf Results { get; } = new();

    public SqlRun? ShownRun => Results.Shown;

    /// <summary>The run of the tab, from the click to its last statement (review 3.83.0 SQL run, B2).</summary>
    public RunSlot Runs { get; } = new();

    public override void StopWork() => Runs.Abandon();

    /// <summary>The header above the result shows the whole statement and its variables (WP-81); not saved.</summary>
    public bool ResultHeaderOpen { get; set; }

    /// <summary>
    /// Opened just now (<see cref="ShellState.OpenSql"/>, WP-73): the editor takes the focus once, with the cursor at the end.
    /// Not saved, never set for a restored tab – a tab in the background would take the focus.
    /// </summary>
    public bool FocusOnOpen { get; set; }

    /// <summary>
    /// Started from a cell (WP-84, <see cref="ShellState.OpenScriptRun"/>): the whole script runs once – by the command if
    /// the view is there, else on its first render. Not saved.
    /// </summary>
    public bool RunOnOpen { get; set; }

    /// <summary>
    /// Started from a cell (<see cref="Core.Scripts.ScriptTargetRun.ValuesFrom"/>): the column the target's binds got their
    /// value from – a text bind compared with no column follows it (R12 review, 2). Replaced by the next start; not saved.
    /// </summary>
    public IReadOnlyDictionary<string, Core.Schema.ColumnInfo>? ValuesFrom { get; set; }

    /// <summary>Height of the editor as dragged, in CSS pixels; null for the default (decision of the user: per tab).</summary>
    public int? EditorHeight { get; set; }

    public bool FormHideEmpty { get; set; }

    public IReadOnlyList<ResultColumnPin> ResultPins { get; set; } = [];

    /// <summary>
    /// The script file the tab shows (WP-77): opened from the library or saved as a script. Saved only by "Save", never on
    /// its own – an <c>AND …</c> for one run does not change the shared script.
    /// </summary>
    public Core.Scripts.ScriptLink? Script { get; set; }

    /// <summary>A script from the library to insert at the cursor (<see cref="TabCommand.InsertScript"/>); not saved.</summary>
    public Core.Scripts.ScriptEntry? PendingInsert { get; set; }

    private (string Text, IReadOnlyList<Core.Query.SqlVariable> Variables, Core.Scripts.ScriptLink Link, bool Changed)? _changed;

    /// <summary>
    /// The tab's text or the types of its parameters differ from the linked file as last read or written: "●" beside the
    /// title. Worked out again only when text, variables or link changed (the tab bar asks on every render).
    /// </summary>
    public bool ScriptChanged
    {
        get
        {
            if (Script is not { } link)
            {
                return false;
            }

            if (_changed is not { } cached || !ReferenceEquals(cached.Text, Text) || !ReferenceEquals(cached.Variables, Variables) || cached.Link != link)
            {
                _changed = cached = (Text, Variables, link, link.IsChanged(Text, Variables));
            }

            return cached.Changed;
        }
    }

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) =>
        TabState.OfSql(new SqlTabState(Title, Text, Variables, EditorHeight) { Script = Script }) with { Form = FormTabs.Save(this), ResultPins = ResultPins.Count > 0 ? ResultPins : null };

    public static SqlTab Restore(Guid workspaceId, SqlTabState state, FormTabState? form = null, IReadOnlyList<ResultColumnPin>? pins = null) =>
        new SqlTab(workspaceId, state.Title)
        {
            Text = state.Text, Variables = state.Variables, EditorHeight = state.EditorHeight, ResultPins = pins ?? [],

            // A link from a workspace file edited by hand without path or header would break the tab bar (review WP-77, K2).
            Script = state.Script is { IsComplete: true } link ? link : null,
        }.WithForm(form);
}

/// <summary>
/// A PL/SQL tab (WP-28, view only): a package, procedure, function or trigger with its source, parameters, compile errors
/// and dependencies. Read on the explorer session like the detail views of a table.
/// </summary>
public sealed class PlSqlTab(Guid workspaceId, Core.Schema.PlSqlObjectSummary unit) : WorkspaceTab(workspaceId, "plsql-"), ISynonymTab
{
    public Core.Schema.PlSqlObjectSummary Unit { get; } = unit;

    public override string Caption => Unit.DisplayName;

    internal override MarkupString Icon => Icons.For(Unit.Kind);

    /// <summary>Ctrl+F only in the source (PlSqlTabView): elsewhere the palette says "not in this tab".</summary>
    public override bool Handles(TabCommand command) => command == TabCommand.Refresh
        || (command == TabCommand.FindColumn && View is PlSqlView.Source or PlSqlView.Body);

    /// <summary>
    /// A unit of another schema stays like a table there: dropping its last synonym (WP-68) closed the very tab that had just
    /// dropped it (review of WP-68).
    /// </summary>
    public override bool IsVanished(SchemaCache schema) =>
        schema.FindPlSql(Unit.Ref) is null && string.Equals(Unit.Owner, schema.Owner, StringComparison.Ordinal);

    public override (TableSummary? Table, PlSqlObjectSummary? Unit) ListedIn(SchemaCache schema) => (null, schema.FindPlSql(Unit.Ref));

    /// <summary>The view shown; another one than "Synonyms" gives up a requested drop (as <see cref="TableTab.Mode"/>).</summary>
    public PlSqlView View
    {
        get;
        set
        {
            field = value;
            if (value != PlSqlView.Synonyms)
            {
                DropRequested = null;
            }
        }
    } = PlSqlView.Source;

    /// <summary>A line to show once the source of the part is there (a compile error, a search hit); taken by the source view.</summary>
    public SourcePosition? Reveal { get; set; }

    /// <summary>The views this kind of unit has, in toolbar order: packages have a body, triggers no parameters.</summary>
    public IReadOnlyList<PlSqlView> Views => ViewsOf(Unit.Kind);

    /// <summary>The views a kind of unit has (<see cref="Views"/>; the object menu offers them before a tab is open, WP-70).</summary>
    public static IReadOnlyList<PlSqlView> ViewsOf(Core.Schema.PlSqlKind kind) => kind switch
    {
        Core.Schema.PlSqlKind.Package => [PlSqlView.Source, PlSqlView.Body, PlSqlView.Parameters, PlSqlView.Errors, PlSqlView.Dependencies, PlSqlView.Synonyms, PlSqlView.Grants],
        Core.Schema.PlSqlKind.Trigger => [PlSqlView.Source, PlSqlView.Errors, PlSqlView.Dependencies],
        _ => [PlSqlView.Source, PlSqlView.Parameters, PlSqlView.Errors, PlSqlView.Dependencies, PlSqlView.Synonyms, PlSqlView.Grants],
    };

    /// <summary>A synonym the object menu asked to drop (WP-68); the "Synonyms" view takes it. Not saved.</summary>
    public Core.Schema.SynonymInfo? DropRequested { get; set; }

    /// <summary>Shows a part's source at a line: switches to that view and leaves the position for the source view.</summary>
    public void ShowSource(Core.Schema.PlSqlPart part, int line, int column = 1)
    {
        View = SourceView(part);
        Reveal = new SourcePosition(part, line, column);
    }

    public static PlSqlView SourceView(Core.Schema.PlSqlPart part) => part == Core.Schema.PlSqlPart.Body ? PlSqlView.Body : PlSqlView.Source;

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) =>
        TabState.OfPlSql(new PlSqlTabState(Unit.Owner, Unit.Name, Unit.Kind, View));

    /// <summary>The tab of a saved state; a view the kind does not have falls back to the source.</summary>
    public static PlSqlTab Restore(Guid workspaceId, Core.Schema.PlSqlObjectSummary unit, PlSqlTabState state)
    {
        var tab = new PlSqlTab(workspaceId, unit);
        tab.View = tab.Views.Contains(state.View) ? state.View : PlSqlView.Source;
        return tab;
    }
}

/// <summary>
/// A record diagram (WP-60): the rows connected to rows of a table, read on the workspace's session as the user expands
/// them. Saved with the start rows' keys and what was expanded; the rows are read again when the tab is shown.
/// </summary>
public sealed class RecordTab(Guid workspaceId, TableSummary table, RecordDiagramState diagram) : WorkspaceTab(workspaceId, "records-")
{
    public override string Caption => Title;

    internal override MarkupString Icon => Icons.Records;

    public override bool Handles(TabCommand command) => command is TabCommand.Refresh;

    public override bool IsVanished(SchemaCache schema) =>
        schema.Find(Table.Ref) is null && string.Equals(Table.Owner, schema.Owner, StringComparison.Ordinal);

    /// <summary>The table of the start rows.</summary>
    public TableSummary Table { get; } = table;

    public RecordDiagramState Diagram { get; } = diagram;

    /// <summary>"AUFTRAG 4711" for one start row, "AUFTRAG ×3" for several; ROWIDs say nothing to the user.</summary>
    public string Title => Diagram.Keys switch
    {
        [var key] when !Diagram.RowIds => $"{Table.DisplayName} {string.Join(" · ", key)}",
        { Count: > 1 } keys => $"{Table.DisplayName} ×{keys.Count}",
        _ => Table.DisplayName,
    };

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) =>
        TabState.OfRecords(new RecordTabState(Table.Owner, Table.Name, Diagram.RowIds, Diagram.Keys, Diagram.Steps, Diagram.Depth));

    /// <summary>
    /// The tab of a saved state. No steps is a new diagram, expanded on both sides: a tab saved before its first load ended
    /// (closed meanwhile, cancelled, the connection lost) has none (review) – and start rows without any relationship
    /// expand to nothing either way.
    /// </summary>
    public static RecordTab Restore(Guid workspaceId, TableSummary table, RecordTabState state) =>
        new(workspaceId, table, new RecordDiagramState(table.Ref, state.RowIds, state.Keys, state.Steps.Count == 0 ? null : state.Steps, state.Depth));
}

/// <summary>A tab whose object has the view "Synonyms" (WP-68): a table, view or PL/SQL unit.</summary>
public interface ISynonymTab
{
    /// <summary>
    /// A synonym the object menu asked to drop ("Synonym löschen" on an entry reached through it); the view shows the drop
    /// with its confirmation and clears this. Not saved.
    /// </summary>
    Core.Schema.SynonymInfo? DropRequested { get; set; }
}

/// <summary>
/// The private synonyms of the schema with where they point (WP-68), to find and drop those that lead nowhere. Read on the
/// explorer session; one per workspace.
/// </summary>
public sealed class SynonymListTab(Guid workspaceId) : WorkspaceTab(workspaceId, "synonyms-")
{
    public override string Caption => SchemaViewText.SynonymList_Title;

    internal override MarkupString Icon => Icons.Synonyms;

    public override bool Handles(TabCommand command) => command is TabCommand.Refresh;

    /// <summary>Only the synonyms whose target is missing or not visible (not those over a database link).</summary>
    public bool OnlyBroken { get; set; }

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) => TabState.OfSynonymList(new SynonymListTabState(OnlyBroken));

    public static SynonymListTab Restore(Guid workspaceId, SynonymListTabState state) => new(workspaceId) { OnlyBroken = state.OnlyBroken };
}

/// <summary>
/// The object privileges on the schema's objects (WP-71), by grantee, and the objects a grantee has no privilege on – to grant
/// it there. Read on the explorer session; one per workspace.
/// </summary>
public sealed class GrantListTab(Guid workspaceId) : WorkspaceTab(workspaceId, "grants-")
{
    public override string Caption => SchemaViewText.GrantList_Title;

    internal override MarkupString Icon => Icons.Grants;

    public override bool Handles(TabCommand command) => command is TabCommand.Refresh;

    /// <summary>The grantee the list is filtered by, as in the dictionary; null for every grantee.</summary>
    public string? Grantee { get; set; }

    /// <summary>The objects <see cref="Grantee"/> has no privilege on (directly or through PUBLIC) instead of its privileges.</summary>
    public bool OnlyWithout { get; set; }

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) => TabState.OfGrantList(new GrantListTabState(Grantee, OnlyWithout));

    public static GrantListTab Restore(Guid workspaceId, GrantListTabState state) =>
        new(workspaceId) { Grantee = state.Grantee, OnlyWithout = state.OnlyWithout };
}

/// <summary>
/// A table to create in the designer (WP-23, stage 3): name, comment and the draft of its columns and constraints. Not
/// saved with the workspace – a restart drops the draft; once the table exists it opens as a table tab.
/// </summary>
public sealed class NewTableTab : WorkspaceTab
{
    public override string Caption => Table.Name.Length > 0 ? Table.Name : ShellText.TabBar_NewTable;

    internal override MarkupString Icon => Icons.For(TableKind.Table);

    public NewTableTab(Guid workspaceId, string owner) : base(workspaceId, "newtable-")
    {
        Owner = owner;
        Designer = new TableDesignerDraft(new TableDetails(new TableSummary(owner, "", TableKind.Table), [], [], [], false), []);
    }

    /// <summary>The schema the table is created in (the connection's).</summary>
    public string Owner { get; }

    /// <summary>The name as typed: without quotes upper-cased (<see cref="Core.Oracle.OracleIdentifier.Normalize"/>).</summary>
    public string Name { get; set; } = "";

    public string Comment { get; set; } = "";

    /// <summary>The tablespace to create it in (WP-67, dictionary form); empty for the owner's default.</summary>
    public string Tablespace { get; set; } = "";

    public TableDesignerDraft Designer { get; }

    /// <summary>How the last run failed, while the table does not exist yet.</summary>
    public DdlRunResult? Failure { get; set; }

    /// <summary>The DDL runs: name, comment and tablespace stay what runs.</summary>
    public bool IsRunning { get; set; }

    /// <summary>
    /// The table is created, but the schema could not be read again and does not show it: what goes on in its table tab once it
    /// does (review 3.83.0 table-design, A13). Null before, and when it could be opened at once.
    /// </summary>
    public DesignerSession? Rest { get; set; }

    /// <summary>The change for other connections that waits with <see cref="Rest"/>.</summary>
    public RolloutOffer? Offer { get; set; }

    /// <summary>The table to create, as the designer needs it.</summary>
    public NewTable Table => new(Owner, Core.Oracle.OracleIdentifier.Normalize(Name), Comment.Length > 0 ? Comment : null, Tablespace.Length > 0 ? Tablespace : null);

    public override bool IsSaved => false;

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) =>
        throw new NotSupportedException("The draft of a new table is not saved.");
}

/// <param name="Line">From 1, as in <c>ALL_SOURCE.LINE</c>.</param>
/// <param name="Column">From 1.</param>
public sealed record SourcePosition(Core.Schema.PlSqlPart Part, int Line, int Column);

/// <summary>A statement the SQL editor ran and what came of it.</summary>
/// <param name="Number">Position in the script (1, 2 …); 0 for a single statement (Ctrl+Enter).</param>
/// <param name="Query">The bound statement: read for a query (more pages later by the result grid), executed once for DML.</param>
/// <param name="FirstPage">A query's first page, read when the statement ran – a later UPDATE of the script does not change it.</param>
/// <param name="Changed">DML: rows changed; null for queries and failures.</param>
/// <param name="Transaction">DML: start of the workspace transaction it ran in – to tell whether that one is still open.</param>
/// <param name="Error">Why it failed (or "Abgebrochen."); the script stopped here.</param>
/// <param name="Action">DML: its write in the transaction – undo (↶) may take it back (<c>WorkspaceEditing.FateOf</c>).</param>
/// <param name="Elapsed">From start to result (a query: its first page) as the user waited for it; null while it runs.</param>
/// <param name="Cancelled">Stopped by "Abbrechen" (or the session was given up); <see cref="Error"/> says so.</param>
/// <param name="SchemaChanged">DDL that ran (WP-22): committed at once, nothing to undo.</param>
/// <param name="Lock">DDL that met a table another session holds (WP-22): which table, and who holds it.</param>
public sealed record SqlRun(
    int Number,
    Core.Query.SqlStatement Statement,
    Core.Query.SqlStatementInfo Info,
    Core.Query.QuerySpec Query,
    DateTimeOffset At,
    Core.Data.SqlPage? FirstPage = null,
    int? Changed = null,
    DateTimeOffset? Transaction = null,
    Core.Connections.DatabaseException? Error = null,
    Guid? Action = null,
    TimeSpan? Elapsed = null,
    bool Cancelled = false,
    bool SchemaChanged = false,
    TableLock? Lock = null)
{
    /// <summary>Tells results apart in the bar (WP-81) – also two runs of the same statement; kept by <c>with</c>.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The variables the statement bound, with the values it ran with (WP-81: the result's header shows them).</summary>
    public IReadOnlyList<Core.Query.SqlVariable> Variables { get; init; } = [];

    /// <summary>
    /// A query read while the workspace had an open write transaction: since when. Its rows may show uncommitted writes
    /// that a rollback took back (WP-81: a kept result says so).
    /// </summary>
    public DateTimeOffset? ReadInTransaction { get; init; }

    /// <summary>The rows held in memory (WP-81: kept, or all loaded): the grid shows these and never reads again.</summary>
    public HeldRows? Held { get; init; }

    /// <summary>A name of the user's for a kept result; null for the label of table and time (<see cref="ResultShelf.Label"/>).</summary>
    public string? Name { get; init; }

    /// <summary>
    /// A PL/SQL block or CALL (WP-94): what it wrote to DBMS_OUTPUT – also up to its error; null for other statements and
    /// for a block that never reached the database.
    /// </summary>
    public IReadOnlyList<string?>? Output { get; init; }

    /// <summary>The block wrote more lines than are read: the rest was dropped.</summary>
    public bool OutputCut { get; init; }

    /// <summary>
    /// The block ended the workspace's transaction through dynamic SQL (WP-94): what was written before is committed or rolled
    /// back, nothing can be undone.
    /// </summary>
    public bool TransactionEnded { get; init; }
}
