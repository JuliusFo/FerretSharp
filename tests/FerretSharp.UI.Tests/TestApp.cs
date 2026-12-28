using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace FerretSharp.UI.Tests;

/// <summary>
/// The shell's state classes wired like the app does (one DI scope per open connection, WP-24), with an in-memory
/// workspace store and a database that answers with one table. Lets tests open several connections at once.
/// </summary>
internal sealed class TestApp : IAsyncDisposable
{
    public static readonly TableSummary Kunden = new("APP_USER", "KUNDEN", TableKind.Table);

    public static readonly PlSqlObjectSummary Rechnung = new("APP_USER", "PKG_RECHNUNG", PlSqlKind.Package, "VALID", "VALID");

    private readonly TestFolder _folder = new();
    private readonly ServiceProvider _services;

    public TestApp()
    {
        var connector = FakeDatabase.Connector(_ =>
        {
            Interlocked.Increment(ref _openAttempts);
            return FailOpen?.Invoke() is { } failure ? throw failure : NewConnection();
        });

        var services = new ServiceCollection();
        services.AddSingleton<ISecretStore>(Secrets);
        services.AddSingleton(Substitute.For<IConnectionStore>());
        services.AddSingleton<ConnectionManager>();
        services.AddSingleton(new RecentConnections(_folder.Combine("recent.json")));
        services.AddSingleton(connector);
        services.AddSingleton<TimeProvider>(Time); // the limits on opening, the explorer's calls and the read session run on the test's clock (R13 B4)
        services.AddSingleton<IWorkspaceStore>(WorkspaceStore);
        services.AddSingleton(Substitute.For<IModelHostRunner>());
        services.AddSingleton(Substitute.For<IFileSaveService>());
        services.AddSingleton(new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), new AppSettings()));
        services.AddSingleton<FerretSharp.Core.Audit.AuditTemplateSource>(); // as the app: the schema pairs audit tables (WP-63)
        services.AddScoped<WorkspaceManager>();
        services.AddScoped<ActiveConnection>();
        services.AddScoped<ClrModelManager>();
        services.AddScoped<PresentationService>();
        services.AddScoped<LinqConsoleService>();
        services.AddSingleton<CodeUsageBuilder>(new UsesBuilder(_folder.Combine("code-usage"), () => CodeUses));
        services.AddSingleton(new WorkClones(_folder.Combine("work-clones.json")));
        services.AddSingleton(new ConnectionGroupState(_folder.Combine("connection-groups.json")));
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<ConnectionGroups>();
        services.AddScoped<CodeUsageService>();
        services.AddSingleton(new FerretSharp.Core.Quality.QualityStore(_folder.Combine("data-quality")));
        services.AddScoped<QualityService>();
        services.AddSingleton<ConnectionHub>();
        services.AddSingleton(_ => new AppWork(Time));
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<RolloutService>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        Hub = _services.GetRequiredService<ConnectionHub>();
        Shell = new ShellState(_services.GetRequiredService<AppWork>());
        Controller = new ShellController(
            Shell, Hub, Hub.MainWindow, Connections, Settings, History = new SqlHistoryStore(_folder.Combine("history")),
            new ConditionHistoryStore(_folder.Combine("conditions")), new RecentObjectStore(_folder.Combine("recent-objects")), _ui,
            new ListLoggerFactory(Log), Time, schemaRunRunning: () => SchemaRunRunning);
        Controller.Start();
    }

    /// <summary>The UI thread of the shell's wiring: what its events started runs once a test pumps it (<see cref="OpenAsync"/>).</summary>
    private readonly QueuedShellHost _ui = new();

    /// <summary>The window the shell is in (WP-112): the main window.</summary>
    public ShellWindow Window => Hub.MainWindow;

    /// <summary>The shell's wiring as the app has it (review 3.76.0 structure, A14).</summary>
    public ShellController Controller { get; }

    /// <summary>Runs on the test's thread what the services' events started for the shell (aligning tabs and workspaces).</summary>
    public void Pump() => _ui.Pump();

    /// <summary>A rollout or a comparison's DDL runs (what the shell asks the two services).</summary>
    public bool SchemaRunRunning { get; set; }

    /// <summary>The tables of the fake schema; KUNDEN unless a test adds some before connecting.</summary>
    public IReadOnlyList<TableSummary> Tables { get; set; } = [Kunden];

    /// <summary>What <c>ALL_OBJECTS</c> says of the schema's objects (WP-120); nothing unless a test says otherwise.</summary>
    public IReadOnlyList<ObjectStamp> Stamps { get; set; } = [];

    /// <summary>What asking for <see cref="Stamps"/> does first; completes at once unless a test holds it.</summary>
    public Func<CancellationToken, Task>? OnStamps { get; set; }

    /// <summary>What the login may read beside <see cref="Tables"/> (a grant without synonym); nothing unless a test says otherwise.</summary>
    public IReadOnlyList<ExistingName> ExistingNames { get; set; } = [];

    /// <summary>The declared foreign keys of the fake schema; none unless a test adds some before connecting.</summary>
    public IReadOnlyList<ForeignKeyInfo> ForeignKeys { get; set; } = [];

    /// <summary>The structure of tables other than KUNDEN by name; KUNDEN's (<see cref="KundenDetails"/>) for any other.</summary>
    public Dictionary<string, TableDetails> OtherDetails { get; } = [];

    /// <summary>A table whose structure never arrives (a silent VPN); <see cref="DetailsHung"/> once it was asked for.</summary>
    public string? HangDetailsOf { get; set; }

    public bool DetailsHung { get; private set; }

    /// <summary>Reading a table's structure fails with what this returns for its name; reads when null.</summary>
    public Func<string, Exception?>? FailDetails { get; set; }

    /// <summary>The DDL of every table (DDL view); with <see cref="FailDdlRead"/> GET_DDL fails instead.</summary>
    public string Ddl { get; set; } = "CREATE TABLE \"APP_USER\".\"KUNDEN\" (\"ID\" NUMBER)";

    /// <summary>What GET_DDL fails with (ORA-31603 without the catalog role); null reads <see cref="Ddl"/>.</summary>
    public Exception? FailDdlRead { get; set; }

    /// <summary>What reading a table's structure does first; completes at once unless a test holds it.</summary>
    public Func<Task>? OnDetails { get; set; }

    /// <summary>What reading the columns of a whole schema does first (WP-88); completes at once unless a test holds it.</summary>
    public Func<Task>? OnColumns { get; set; }

    /// <summary>What reading the columns of a whole schema fails with (WP-88); reads when null.</summary>
    public Func<Exception?>? FailColumns { get; set; }

    /// <summary>What the explorer session runs for (WP-86): the C# model holds it while it reads the columns.</summary>
    public DbAction? ExplorerHeldFor { get; set; }

    /// <summary>Rows a count on a workspace session finds (FK counts, references of changed keys); none unless a test says otherwise.</summary>
    public Func<IReadOnlyList<FilterCondition>, long> CountRows { get; set; } = _ => 0;

    /// <summary>The clock of the editing (stuck writes and statements, review 3.44.0, C2); it counts the timers started on it.</summary>
    public CountingTimeProvider Time { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public AppSettingsService Settings => _services.GetRequiredService<AppSettingsService>();

    /// <summary>The app's wiring, for components that inject its services (WP-96, <c>ComponentTest</c>).</summary>
    public IServiceProvider Services => _services;

    /// <summary>Opening a session (explorer or workspace) fails with what this returns; opens when null.</summary>
    public Func<Exception?>? FailOpen { get; set; }

    /// <summary>How often a session (explorer or workspace) was to be opened, also failed ones.</summary>
    public int OpenAttempts => Volatile.Read(ref _openAttempts);

    private int _openAttempts;

    public ConnectionManager Connections => _services.GetRequiredService<ConnectionManager>();

    /// <summary>Order and collapsed connection groups, renaming and moving (WP-66).</summary>
    public ConnectionGroups Groups => _services.GetRequiredService<ConnectionGroups>();

    /// <summary>A designer change brought to other connections (WP-105).</summary>
    public RolloutService Rollout => _services.GetRequiredService<RolloutService>();

    public ShortcutService Shortcuts => _services.GetRequiredService<ShortcutService>();

    public FerretSharp.Core.ClrModel.WorkClones WorkClones => _services.GetRequiredService<FerretSharp.Core.ClrModel.WorkClones>();

    public InMemoryWorkspaceStore WorkspaceStore { get; } = new();

    public ShellState Shell { get; }

    public ConnectionHub Hub { get; }

    /// <summary>What the classes of a window log (writes, queries of the lifecycle).</summary>
    public ListLogger Log { get; } = new();

    public WorkspaceEditing Editing => Controller.Editing;

    public WorkspaceLifecycle Lifecycle => Controller.Lifecycle;

    /// <summary>The SQL history the lifecycle writes (WP-23: DDL of the designer).</summary>
    public SqlHistoryStore History { get; }

    /// <summary>A profile as the connection dialog creates it: Prod is read-only (locked workspaces) unless a test says otherwise.</summary>
    public static ConnectionProfile Profile(string name, ConnectionKind? kind = null) => new(
        Guid.NewGuid(), name, kind ?? ConnectionKind.Test, new HostPortAddress("db01.example.com", 1521, "ORCLPDB", null), "app_user", null,
        ConnectionEnvironments.Default.IsProduction(kind ?? ConnectionKind.Test));

    private readonly List<ShellController> _otherWindows = [];

    /// <summary>
    /// Another window with its own shell state and controller (WP-112), on the same hub and the same work of the workspaces
    /// as the main window.
    /// </summary>
    /// <param name="window">A window the hub opened already (one opened again for its connection); a new one if null.</param>
    public ShellController OpenWindow(ShellWindow? window = null)
    {
        var controller = new ShellController(
            new ShellState(_services.GetRequiredService<AppWork>()), Hub, window ?? Hub.OpenWindow(), Connections, Settings, History,
            new ConditionHistoryStore(_folder.Combine("conditions")), new RecentObjectStore(_folder.Combine("recent-objects")), _ui,
            new ListLoggerFactory(Log), Time, schemaRunRunning: () => SchemaRunRunning);
        controller.Start();
        _otherWindows.Add(controller);
        return controller;
    }

    /// <summary>Opens and shows the connection in <paramref name="window"/>, then lets the shells align their tabs (<see cref="Pump"/>).</summary>
    public async Task<ConnectionScope> OpenInAsync(ShellWindow window, ConnectionProfile profile)
    {
        Secrets.SetPassword(profile.Id, "pw");
        var scope = window.Show(profile);
        if (ConnectionHub.NeedsConnect(scope))
        {
            await scope.Active.ConnectAsync(profile, CancellationToken.None);
        }

        Assert.True(scope.Active.IsConnected, scope.Active.Error?.Message);
        Pump();
        return scope;
    }

    /// <summary>Opens and shows the connection, then lets the shell align its tabs with the workspaces (<see cref="Pump"/>).</summary>
    public async Task<ConnectionScope> OpenAsync(ConnectionProfile profile)
    {
        Secrets.SetPassword(profile.Id, "pw");
        var scope = Window.Show(profile);
        if (ConnectionHub.NeedsConnect(scope))
        {
            await scope.Active.ConnectAsync(profile, CancellationToken.None);
        }

        Assert.True(scope.Active.IsConnected, scope.Active.Error?.Message);
        Pump();
        return scope;
    }

    /// <summary>
    /// For a test that sets the model's relationships by hand (<c>SetForeignKeys(FkSource.ClrModel, …)</c>): the load that
    /// connecting started runs in the background and, with no project, clears them – late under load, after the test set
    /// them (<c>LinkedTabTests</c>, flaky 2026-12-16). A new load supersedes it (its result is dropped) and ends here.
    /// </summary>
    public static Task SettleModelAsync(ConnectionScope scope) => scope.Models.LoadAsync();

    /// <summary>
    /// Opens a connection linked to a C# project (not a model file: <c>ClrModelState.Link</c> is set, as for writing into the
    /// project) whose build the model host reads as <paramref name="model"/>; returns once the model is mapped.
    /// </summary>
    /// <param name="mapped">False: returns once connected – a test holds the load (<see cref="OnColumns"/>).</param>
    public async Task<ConnectionScope> OpenWithProjectAsync(ModelExport model, ConnectionKind? kind = null, bool mapped = true)
    {
        var project = Path.Combine(Directory.CreateDirectory(_folder.Combine("Shop.Data")).FullName, "Shop.Data.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddHours(-1)); // older than the build: no "build outdated"
        var output = Directory.CreateDirectory(_folder.Combine("Shop.Data", "bin", "Debug", "net8.0"));
        File.WriteAllText(Path.Combine(output.FullName, "Shop.Data.dll"), "");
        File.WriteAllText(Path.Combine(output.FullName, "Shop.Data.deps.json"),
            """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
        _services.GetRequiredService<IModelHostRunner>()
            .ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(new ModelHostResult(model, null));
        var scope = await OpenAsync(Profile("Test", kind) with { ClrProject = new ClrProjectLink(project) });
        if (mapped)
        {
            // Shown, not only mapped: a grid created in between got the C# names as a change, which some tests count (R34).
            await Wait.UntilAsync(() => scope.Models.Mapping is not null && ReferenceEquals(scope.Presentations.Mapping, scope.Models.Mapping), "the project's model is mapped");
        }

        return scope;
    }

    /// <summary>The tabs of the connection's active workspace in the shell.</summary>
    public WorkspaceTabs WorkspaceOf(ConnectionScope scope) =>
        Shell.AllWorkspaces.Single(w => w.WorkspaceId == scope.Workspaces.Active!.Id);

    /// <summary>
    /// A statement written in the session of the connection's active workspace: its transaction is open, so a commit reaches
    /// the session (R11 C1 – without a write there is no transaction, as with Oracle).
    /// </summary>
    public async Task<WriteAction> WriteAsync(ConnectionScope scope)
    {
        var editor = await scope.Workspaces.GetEditorAsync(scope.Workspaces.Active!.Id, CancellationToken.None);
        return await editor.ExecuteAsync(new QuerySpec("UPDATE kunden SET name = 'x'", []), CancellationToken.None);
    }

    /// <summary>A KUNDEN tab with one pending new row in the connection's active workspace: uncommitted work.</summary>
    public TableTab AddPendingWork(ConnectionScope scope)
    {
        var workspace = WorkspaceOf(scope);
        var tab = new TableTab(workspace.WorkspaceId, Kunden);
        tab.TrackerFor(
            new TableDetails(Kunden, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false),
            Editing.GateOf(workspace.WorkspaceId))!.AddRow();
        workspace.Add(tab);
        return tab;
    }

    /// <summary>The structure of KUNDEN as the database reports it now (a test changes it to play DDL).</summary>
    public TableDetails KundenDetails { get; set; } = new(
        Kunden, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false);

    /// <summary>What the database has of a table besides its columns; the plan of a designer change reads it (review 3.83.0 table-design, C4).</summary>
    public IReadOnlyList<ConstraintInfo> Constraints { get; set; } = [];

    public IReadOnlyList<IndexInfo> Indexes { get; set; } = [];

    /// <summary>How often the indexes of a table were read.</summary>
    public int IndexReads => _indexReads;

    private int _indexReads;

    /// <summary>What reading the indexes waits for; null reads at once.</summary>
    public Task? HoldIndexRead { get; set; }

    /// <summary>Reading the indexes fails with this; null reads them.</summary>
    public Exception? FailIndexRead { get; set; }

    /// <summary>What the linked project's application code uses, for the code usage index; empty reads its (empty) assembly.</summary>
    public IReadOnlyList<CodeUse> CodeUses { get; set; } = [];

    private sealed class UsesBuilder(string cache, Func<IReadOnlyList<CodeUse>> uses) : CodeUsageBuilder(cache)
    {
        public override Task<CodeUsageResult> BuildAsync(ClrProjectLink link, string? solution, ModelExport model, CancellationToken cancellationToken) =>
            uses() is { Count: > 0 } given
                ? Task.FromResult(new CodeUsageResult(null, [], CodeUsageIndex.Build(model,
                    [new AssemblyUses(AssemblyUses.CurrentFormatVersion, Guid.NewGuid(), "Shop", ["Shop"], false, true, [], given)])))
                : base.BuildAsync(link, solution, model, cancellationToken);
    }

    /// <summary>Names of the schema's other constraints and indexes.</summary>
    public SchemaNames NamesElsewhere { get; set; } = SchemaNames.None;

    /// <summary>What reading <see cref="NamesElsewhere"/> waits for, with the token of the read; completes at once unless a test holds it.</summary>
    public Func<CancellationToken, Task>? OnNamesElsewhere { get; set; }

    public Tablespaces SchemaTablespaces { get; set; } = Tablespaces.None;

    /// <summary>A cancelled call holds the sessions since then (a VPN gone silent); null: every cancel is answered.</summary>
    public DateTimeOffset? SilentSince { get; set; }

    /// <summary>Unlocking hangs until this ends; null: it works at once.</summary>
    public Task? HangUnlock { get; set; }

    /// <summary>Runs as a session closes: a test holds it, like a silent path does.</summary>
    public Func<Task>? OnClose { get; set; }

    /// <summary>A count that hangs instead of <see cref="CountRows"/>; it ignores its cancel like a silent path.</summary>
    public Func<Task<long>>? OnCount { get; set; }

    /// <summary>Sessions with locks on any table; null = no rights on the V$ views.</summary>
    public IReadOnlyList<LockHolder>? LockHolders { get; set; }

    /// <summary>Runs before <see cref="LockHolders"/> are returned (a busy explorer session).</summary>
    public Func<CancellationToken, Task>? OnLockHolders { get; set; }

    /// <summary>What the database lists as PL/SQL units (on connect and on a schema refresh).</summary>
    public IReadOnlyList<PlSqlObjectSummary> PlSqlObjects { get; set; } = [Rechnung];

    /// <summary>The comment of every table.</summary>
    public string? TableComment { get; set; }

    public IReadOnlyList<PrimaryKeyInfo> PrimaryKeys { get; set; } = [];

    /// <summary>What the dictionary says about a PL/SQL unit; may throw.</summary>
    public Func<PlSqlObjectSummary, PlSqlObjectInfo> PlSqlInfo { get; set; } = unit => new PlSqlObjectInfo(unit.Status, null, null, null, null, null, null);

    /// <summary><c>ALL_TRIGGER_COLS</c> of any trigger.</summary>
    public IReadOnlyList<string> TriggerColumns { get; set; } = [];

    public static DatabaseException LostError() => new("ORA-03113: end-of-file on communication channel", "ORA-03113");

    /// <summary>Reading the schema's tables (connect, "Reload schema", the check of a cached schema) fails with what this returns; reads when null.</summary>
    public Func<Exception?>? FailSchemaRead { get; set; }

    /// <summary>The table list waits for this (a slow schema read after DDL); null answers at once.</summary>
    public Func<Task>? HoldTables { get; set; }

    /// <summary>DDL of any session: the error it fails with, or null to run (WP-23).</summary>
    public Func<string, Exception?>? FailDdl { get; set; }

    // Sessions open and run on pool threads (no UI dispatcher in the tests): both lists under a lock, read as a copy.
    private readonly Lock _lock = new();
    private readonly List<string> _ranDdl = [];
    private readonly List<FakeDataEditor> _editors = [];

    /// <summary>DDL that ran in any session, in order.</summary>
    public IReadOnlyList<string> RanDdl
    {
        get
        {
            lock (_lock)
            {
                return [.. _ranDdl];
            }
        }
    }

    /// <summary>The editors of the sessions opened so far (explorer and workspaces), oldest first.</summary>
    public IReadOnlyList<FakeDataEditor> Editors
    {
        get
        {
            lock (_lock)
            {
                return [.. _editors];
            }
        }
    }

    /// <summary>What a query of the SQL editor or the LINQ console reads (its first page); a test may make it fail or wait.</summary>
    /// <summary>The whole value of a LOB cell.</summary>
    public Func<CancellationToken, Task<LobRead>> ReadLob { get; set; } = _ => Task.FromResult(new LobRead(true, null));

    public Func<QuerySpec, CancellationToken, Task<SqlPage>> ReadSql { get; set; } = (_, _) =>
        Task.FromResult(new SqlPage([new SqlColumn("ID", new ColumnInfo("ID", "NUMBER", null, false, null, null, false, false, null, 1))], [[1m]], IsLastPage: true, TimeSpan.FromMilliseconds(5)));

    /// <summary>The SCN a data diff starts at (WP-44).</summary>
    public long CurrentScn { get; set; } = 4711;

    /// <summary>As <see cref="ReadSql"/>, with the rows to skip and to take (later pages of a result); null leaves it to that one.</summary>
    public Func<QuerySpec, int, int, CancellationToken, Task<SqlPage>>? ReadSqlPage { get; set; }

    /// <summary>Runs when the read session reads the SCN (WP-44): what has happened by then.</summary>
    public Action? ScnRead { get; set; }

    /// <summary>The database the SCNs belong to (WP-78): <c>DB_NAME/CON_NAME</c>.</summary>
    public string CurrentDatabase { get; set; } = "FREE/FREEPDB1";

    /// <summary>The SCN of a time before now (WP-78): <see cref="CurrentScn"/> less a second's worth per second back, unless a test says otherwise.</summary>
    public Func<TimeSpan, DatabasePoint> PointBack { get; set; } = null!;

    /// <summary>How far back the undo reaches (WP-78); null as without the right on V$UNDOSTAT.</summary>
    public TimeSpan? UndoReach { get; set; }

    /// <summary>The SCNs data was read <c>AS OF</c> (time travel, restoring rows – WP-78), in order.</summary>
    public List<long> AsOfReads { get; } = [];

    /// <summary>Rows by key (WP-78, restoring rows): per SCN read <c>AS OF</c> (null for now on the workspace's session); none unless a test says otherwise.</summary>
    public Func<long?, TableDetails, IReadOnlyList<IReadOnlyList<object>>, IReadOnlyList<RowData>> ByKeys { get; set; } = (_, _, _) => [];

    /// <summary>What the read session finds for a data diff (WP-44): no differing rows unless a test says otherwise.</summary>
    public Func<TableDetails, IReadOnlyList<FilterCondition>, long, CancellationToken, Task<DiffRead>> ReadDiff { get; set; } = (_, _, _, _) =>
        Task.FromResult(new DiffRead([], false, new HashSet<int>(), RowKeyKind.PrimaryKey, false));

    /// <summary>The versions of a row since an SCN (WP-124): none unless a test says otherwise.</summary>
    public Func<RowKey.PrimaryKey, long, CancellationToken, Task<RowVersionsRead>> ReadRowVersions { get; set; } = (_, _, _) => Task.FromResult(new RowVersionsRead([], false));

    /// <summary>Every session's transaction ends behind FerretSharp's back (<see cref="FakeDataEditor.End"/>).</summary>
    public void EndTransactions()
    {
        foreach (var editor in Editors)
        {
            editor.End();
        }
    }

    /// <summary>What a commit of any workspace session does; completes at once unless a test holds it.</summary>
    public Func<Task>? OnCommit { get; set; }

    /// <summary>What a writing statement of any workspace session does before it is written; completes at once unless a test holds it.</summary>
    public Func<Task>? OnExecute { get; set; }

    /// <summary>What a DDL statement of any workspace session does before it runs; completes at once unless a test holds it.</summary>
    public Func<Task>? OnDdl { get; set; }

    /// <summary>
    /// What else the dictionary of a test says (privileges, synonyms, PL/SQL sources …): called for each new connection, after the
    /// answers above are set. Set before connecting.
    /// </summary>
    public Action<ISchemaReader>? Dictionary { get; set; }

    private IDatabaseConnection NewConnection()
    {
        var reader = FakeDatabase.Reader(Kunden);
        reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            FailSchemaRead?.Invoke() is { } failure ? Task.FromException<IReadOnlyList<TableSummary>>(failure)
            : HoldTables is { } holdTables ? holdTables().ContinueWith(_ => Tables, TaskScheduler.Default) : Task.FromResult(Tables));
        reader.GetPlSqlObjectsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => PlSqlObjects);
        reader.GetObjectStampsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (OnStamps is { } wait)
            {
                await wait(call.Arg<CancellationToken>());
            }

            return Stamps;
        });
        reader.GetPlSqlInfoAsync(Arg.Any<PlSqlObjectSummary>(), Arg.Any<CancellationToken>()).Returns(call => PlSqlInfo(call.Arg<PlSqlObjectSummary>()));
        reader.GetTriggerColumnsAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => TriggerColumns);
        reader.GetObjectInfoAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(_ => new ObjectInfo("VALID", null, null, TableComment, null, null, null, false, false));
        reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(_ => PrimaryKeys);
        reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var name = call.Arg<TableSummary>().Name;
            if (name == HangDetailsOf)
            {
                DetailsHung = true;
                return new TaskCompletionSource<TableDetails>().Task;
            }

            if (FailDetails?.Invoke(name) is { } failure)
            {
                return Task.FromException<TableDetails>(failure);
            }

            var details = OtherDetails.GetValueOrDefault(name) ?? KundenDetails;
            return OnDetails is { } hold ? hold().ContinueWith(_ => details, TaskScheduler.Default) : Task.FromResult(details);
        });
        reader.GetLockHoldersAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (OnLockHolders is { } wait)
            {
                await wait(call.Arg<CancellationToken>());
            }

            return LockHolders;
        });
        reader.GetDdlAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(_ =>
            FailDdlRead is { } ddlFailure ? Task.FromException<string>(ddlFailure) : Task.FromResult(Ddl));
        // What the designer's plan reads besides the columns (WP-105 plans in the background): none, as for a plain table.
        reader.GetConstraintsAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(_ => Constraints);
        reader.GetIndexesAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            Interlocked.Increment(ref _indexReads);
            await (HoldIndexRead ?? Task.CompletedTask);
            return FailIndexRead is { } failure ? throw failure : Indexes;
        });
        reader.GetNamesElsewhereAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await (OnNamesElsewhere?.Invoke(call.Arg<CancellationToken>()) ?? Task.CompletedTask);
            return NamesElsewhere;
        });
        reader.GetTablespacesAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(_ => SchemaTablespaces);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(_ => ForeignKeys);
        // The columns of a schema, as a C# model maps them (WP-98): the structures its tables report – a table named twice
        // (a test that copies KundenDetails) takes the last, not a failure apart from the test.
        reader.GetExistingAsync(Arg.Any<IReadOnlyCollection<TableRef>>(), Arg.Any<CancellationToken>()).Returns(_ => ExistingNames);
        reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var owner = call.Arg<string>();
            if (OnColumns is { } hold)
            {
                await hold();
            }

            if (FailColumns?.Invoke() is { } failure)
            {
                throw failure;
            }

            return (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)OtherDetails.Values.Append(KundenDetails).Where(d => d.Table.Owner == owner)
                .GroupBy(d => d.Table.Name).ToDictionary(g => g.Key, g => g.Last().Columns);
        });
        var editor = new FakeDataEditor(() => OnCommit, sql =>
        {
            var failure = FailDdl?.Invoke(sql);
            if (failure is null)
            {
                lock (_lock)
                {
                    _ranDdl.Add(sql);
                }
            }

            return failure;
        }, () => OnExecute, () => OnDdl);
        lock (_lock)
        {
            _editors.Add(editor);
        }

        var data = Substitute.For<IDataAccess>();
        data.ReadSqlAsync(Arg.Any<QuerySpec>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => StatementGuard.IsQuery(call.Arg<QuerySpec>().Sql)
                ? ReadSqlPage?.Invoke(call.Arg<QuerySpec>(), call.ArgAt<int>(1), call.ArgAt<int>(2), call.Arg<CancellationToken>())
                    ?? ReadSql(call.Arg<QuerySpec>(), call.Arg<CancellationToken>())
                : throw new InvalidOperationException("Only plain queries are read (review 3.40.0, C1: as the session refuses them)."));
        data.CountAsync(Arg.Any<TableDetails>(), Arg.Any<RowFilter>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                // The filters are checked like the session does (review of `small-pk-edit`, 1: a refused filter got past the tests).
                QueryBuilder.BuildCount(call.Arg<TableDetails>(), call.Arg<RowFilter>());
                if (OnCount is { } hang)
                {
                    return hang();
                }

                return Task.FromResult(CountRows(call.Arg<RowFilter>().Conditions));
            });
        data.CurrentPointAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            ScnRead?.Invoke();
            return new DatabasePoint(CurrentScn, CurrentDatabase);
        });
        data.PointBackAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(call =>
            PointBack?.Invoke(call.Arg<TimeSpan>()) ?? new DatabasePoint(CurrentScn - (long)call.Arg<TimeSpan>().TotalSeconds, CurrentDatabase) { At = Time.GetUtcNow() - call.Arg<TimeSpan>() });
        data.UndoReachAsync(Arg.Any<CancellationToken>()).Returns(_ => UndoReach);
        data.ReadByKeysAsync(Arg.Any<TableDetails>(), Arg.Any<IReadOnlyList<int>?>(), Arg.Any<IReadOnlyList<IReadOnlyList<object>>>(), Arg.Any<bool>(),
                Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(call => ByKeys(null, call.Arg<TableDetails>(), call.Arg<IReadOnlyList<IReadOnlyList<object>>>()));
        data.ReadLobAsync(Arg.Any<TableDetails>(), Arg.Any<RowKey>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => ReadLob(call.Arg<CancellationToken>()));
        data.AsOf(Arg.Any<long>()).Returns(call => AsOfData(call.Arg<long>(), data));
        data.ReadDiffAsync(Arg.Any<TableDetails>(), Arg.Any<IReadOnlyList<FilterCondition>>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                QueryBuilder.BuildDiff(call.Arg<TableDetails>(), call.Arg<IReadOnlyList<FilterCondition>>(), call.Arg<long>(), DataDiff.ReadLimit); // refuses like the session
                return ReadDiff(call.Arg<TableDetails>(), call.Arg<IReadOnlyList<FilterCondition>>(), call.Arg<long>(), call.Arg<CancellationToken>());
            });
        data.ReadRowVersionsAsync(Arg.Any<TableDetails>(), Arg.Any<RowKey.PrimaryKey>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(call => ReadRowVersions(call.Arg<RowKey.PrimaryKey>(), call.Arg<long>(), call.Arg<CancellationToken>()));
        Dictionary?.Invoke(reader);
        var connection = FakeDatabase.Connection(reader);
        connection.HeldFor.Returns(_ => ExplorerHeldFor);
        connection.CancelUnansweredSince.Returns(_ => SilentSince);
        connection.SessionTag.Returns("FerretSharp " + Guid.NewGuid().ToString("N")[..12]); // like the app: one tag per session (WP-52)
        connection.Data.Returns(data);
        connection.Editor.Returns(editor);
        connection.UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (editor.Transaction.Mode == TransactionMode.ReadWrite)
            {
                return Task.FromException(new RefusedException(OracleText.WriteTransactionOpen));
            }

            editor.ReadOnly = true;
            return Task.CompletedTask;
        });
        connection.StopReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await (HangUnlock ?? Task.CompletedTask);
            editor.ReadOnly = false;
        });
        connection.DisposeAsync().Returns(_ => new ValueTask(OnClose?.Invoke() ?? Task.CompletedTask));
        connection.UsesReadOnlySnapshots.Returns(_ => editor.ReadOnly);
        connection.Transaction.Returns(_ => editor.Transaction);
        return connection;
    }

    /// <summary>The data access <c>AS OF</c> <paramref name="scn"/> (WP-78): each read is noted in <see cref="AsOfReads"/>; rows by key from <see cref="ByKeys"/>.</summary>
    private IDataAccess AsOfData(long scn, IDataAccess now)
    {
        void Note()
        {
            lock (_lock)
            {
                AsOfReads.Add(scn);
            }
        }

        var data = Substitute.For<IDataAccess>();
        data.ReadByKeysAsync(Arg.Any<TableDetails>(), Arg.Any<IReadOnlyList<int>?>(), Arg.Any<IReadOnlyList<IReadOnlyList<object>>>(), Arg.Any<bool>(),
                Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Note();
                return ByKeys(scn, call.Arg<TableDetails>(), call.Arg<IReadOnlyList<IReadOnlyList<object>>>());
            });
        data.ReadPageAsync(Arg.Any<TableDetails>(), Arg.Any<RowFilter>(), Arg.Any<IReadOnlyList<SortSpec>>(), Arg.Any<PageSpec>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Note();
                return new RowPage([], true, TimeSpan.Zero);
            });
        data.CountAsync(Arg.Any<TableDetails>(), Arg.Any<RowFilter>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Note();
                return now.CountAsync(call.Arg<TableDetails>(), call.Arg<RowFilter>(), call.Arg<CancellationToken>());
            });
        return data;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var window in _otherWindows)
        {
            window.Dispose();
        }

        Controller.Dispose();
        await _services.DisposeAsync();
        _folder.Dispose(); // retries: a reconnect may still write recent.json in the background
    }
}
