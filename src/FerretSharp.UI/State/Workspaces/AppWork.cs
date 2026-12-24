using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>
/// The work of every open workspace, for the whole app and not for one window (WP-112): the tabs with their unwritten
/// changes, the active workspace and schema of each connection, what runs on the sessions (writes, their gates, halts and
/// history) and the exports reading in the background. One instance per app (a DI singleton); every window's
/// <see cref="ShellState"/> and <see cref="WorkspaceEditing"/> work on it. A connection belongs to exactly one window, so
/// a window only looks at its own connections' entries – and a connection moved to another window takes its work along
/// without copying anything. A page loaded anew (<see cref="CrashedPages{TPage}"/>) finds it as it was.
/// </summary>
/// <remarks>Used on the UI thread only, like the shell's state; all windows share the WPF dispatcher.</remarks>
/// <param name="time">The clock of the reads in the background (when a cancel counts as unanswered); the system's if null.</param>
public sealed class AppWork(TimeProvider? time = null)
{
    /// <summary>Open workspaces of all open connections; per connection in bar order.</summary>
    internal List<WorkspaceTabs> Workspaces { get; } = [];

    /// <summary>Per open connection its active workspace, kept while the connection is in the background.</summary>
    internal Dictionary<Guid, Guid> ActiveByConnection { get; } = [];

    /// <summary>The schema of each connection with workspaces, to find a linked table.</summary>
    internal Dictionary<Guid, SchemaCache> Schemas { get; } = [];

    /// <summary>Exports written in the background, per workspace (A13, WP-54).</summary>
    public BackgroundReads BackgroundReads { get; } = new(time);

    /// <summary>Per workspace: the grid writes with what to restore, those taken back, and the tabs statements ran in (R4b).</summary>
    public GridWriteHistory History { get; } = new();

    /// <summary>Per workspace what runs on its session (<see cref="WorkspaceEditing.TryBegin"/>).</summary>
    internal Dictionary<Guid, WorkspaceWrites> Writes { get; } = [];

    /// <summary>Per workspace how many runs of the SQL editor and the LINQ console go on (<see cref="BeginRun"/>).</summary>
    private readonly Dictionary<Guid, int> _runs = [];

    /// <summary>
    /// A run of the SQL editor or the LINQ console, from its start to its end, also while it only reads or translates: its view
    /// owns it, and moving the tab or its connection to another window builds that anew – a query of minutes was cancelled, a
    /// script stopped halfway (review 3.83.0, A7). Not in <see cref="Writes"/>: a commit goes beside a query.
    /// </summary>
    public IDisposable BeginRun(Guid workspaceId)
    {
        _runs[workspaceId] = _runs.GetValueOrDefault(workspaceId) + 1;
        return new Run(this, workspaceId);
    }

    /// <summary>A run of a view goes on in the workspace (<see cref="BeginRun"/>).</summary>
    public bool HasRun(Guid workspaceId) => _runs.ContainsKey(workspaceId);

    /// <summary>Per workspace the DDL run whose statements go on (<see cref="BeginDdl"/>).</summary>
    private readonly Dictionary<Guid, DdlRun> _ddl = [];

    /// <summary>
    /// Statements of a designer, or of any DDL panel, run one after the other in the workspace. Its tabs are not built anew
    /// meanwhile when another workspace's DDL or "Reload schema" changed their table: the view owns the run – it was cancelled
    /// – and the draft would be laid over the table before the run says how far it got (code review of R18).
    /// </summary>
    internal DdlRun BeginDdl(Guid workspaceId)
    {
        var run = new DdlRun(this, workspaceId);
        _ddl.TryAdd(workspaceId, run); // a second one is refused with its first statement: the first keeps its tabs
        return run;
    }

    internal DdlRun? DdlIn(Guid workspaceId) => _ddl.GetValueOrDefault(workspaceId);

    internal sealed class DdlRun(AppWork work, Guid workspaceId) : IDisposable
    {
        /// <summary>A tab kept its old structure for the run: the schema is read once more after it.</summary>
        public bool Postponed { get; set; }

        public void Dispose()
        {
            if (work.DdlIn(workspaceId) == this)
            {
                work._ddl.Remove(workspaceId);
            }
        }
    }

    private sealed class Run(AppWork work, Guid workspaceId) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            if (--work._runs[workspaceId] == 0)
            {
                work._runs.Remove(workspaceId);
            }
        }
    }

    /// <summary>Per workspace the gate of its trackers (<see cref="WorkspaceEditing.GateOf"/>).</summary>
    internal Dictionary<Guid, WriteGate> Gates { get; } = [];

    /// <summary>Per workspace what stopped its write, oldest first (<see cref="WorkspaceEditing.Halt"/>).</summary>
    internal List<WriteHalt> Halts { get; } = [];

    /// <summary>Per workspace gone with its connection: the watches that ended with it, until its tabs are restored.</summary>
    internal Dictionary<Guid, IReadOnlyList<EndedWatch>> EndedWatches { get; } = [];

    /// <summary>Reconnecting by itself that the page running it left behind (<see cref="AutoReconnect.TakeOver"/>), until its window's new page takes it.</summary>
    internal Dictionary<ConnectionScope, ReconnectRun> ReconnectRuns { get; } = [];

    /// <summary>The last notices of every window (WP-110, decision of the user in WP-112: one list for the whole app).</summary>
    public NoticeHistory Notices { get; } = new();

    /// <summary>The failures the history has: a connection moved to another window reports the same one again there.</summary>
    internal ConnectionFailures NotedFailures { get; } = new();

    /// <summary>The tabs shown in a window of their own (WP-115).</summary>
    public TabSatellites Satellites { get; } = new();

    /// <summary>
    /// The user closed a satellite's window (WP-115): its tab goes back into the bar of the window of its connection and
    /// becomes the active tab there. Without that window's shell (its page loading anew) the tab only leaves the satellite.
    /// </summary>
    public void Return(TabSatellite satellite, ConnectionHub hub)
    {
        if (!satellite.IsOpen)
        {
            return;
        }

        if (hub.OwnerOf(satellite.Tab.WorkspaceId) is { } scope && hub.WindowOf(scope).Controller is { } shell)
        {
            shell.State.ReturnFromSatellite(satellite);
        }
        else
        {
            satellite.End();
        }
    }

    /// <summary>
    /// The work of a workspace changed in one window (a write started or ended, a halt came or was answered): the other
    /// windows render too – the exit question and the status bar of every window count all of it.
    /// </summary>
    /// <remarks>The shell state of the window it happened in comes along: that window has rendered already (review WP-112).</remarks>
    public event Action<ShellState>? Changed;

    internal void NotifyChanged(ShellState from) => Changed?.Invoke(from);
}
