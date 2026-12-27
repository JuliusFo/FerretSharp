using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Tests.Connections;
using FerretSharp.Testing;
using FerretSharp.Core.Workspaces;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// Model and LINQ console load in the background: whatever goes wrong must end in "Failed" with a message – never leave
/// the status bar at "Lädt …" (a deps.json rewritten by a build running right now, a model host that cannot start). A new
/// build is picked up by itself (ADR 0016), the previous model and console stay usable until the new ones are ready.
/// </summary>
public sealed class ClrModelLoadingTests : IAsyncDisposable
{
    private readonly TestFolder _folder = new();
    private static readonly TimeSpan BuildQuiet = TimeSpan.FromMilliseconds(200);

    private readonly IModelHostRunner _runner = Substitute.For<IModelHostRunner>();
    private readonly FakeTimeProvider _time = new();
    private readonly ActiveConnection _active;
    private readonly ConnectionManager _connections;
    private ClrModelManager _models;
    private readonly string _deps;
    private readonly string _dll;
    private readonly ConnectionProfile _profile;
    private readonly ISchemaReader _reader;

    public ClrModelLoadingTests()
    {
        var project = Path.Combine(Directory.CreateDirectory(_folder.Combine("Shop.Data")).FullName, "Shop.Data.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddHours(-1));
        var output = Directory.CreateDirectory(_folder.Combine("Shop.Data", "bin", "Debug", "net8.0"));
        _dll = Path.Combine(output.FullName, "Shop.Data.dll");
        File.WriteAllText(_dll, "");
        _deps = Path.Combine(output.FullName, "Shop.Data.deps.json");
        File.WriteAllText(_deps, """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
        _profile = TestProfiles.HostPort() with { ClrProject = new ClrProjectLink(project) };

        var secrets = new InMemorySecretStore();
        secrets.SetPassword(_profile.Id, "pw");
        var connections = _connections = new ConnectionManager(Substitute.For<IConnectionStore>(), secrets);
        var connector = FakeDatabase.Connector(FakeDatabase.Connection(_reader = FakeDatabase.Reader()));
        var workspaces = new WorkspaceManager(new InMemoryWorkspaceStore(), connections, connector);
        _active = new ActiveConnection(connections, connector, new RecentConnections(_folder.Combine("recent.json")), workspaces);
        // No reloads by the watcher here (a test writing a broken deps.json would race with them); see WatchBuildsQuickly.
        _models = new ClrModelManager(_runner, _active, connections, buildQuiet: TimeSpan.FromHours(1));
    }

    /// <summary>For the tests of the watcher: reload 200 ms after the build output stopped changing.</summary>
    private void WatchBuildsQuickly()
    {
        _models.Dispose();
        _models = new ClrModelManager(_runner, _active, _connections, buildQuiet: BuildQuiet, time: _time);
    }

    /// <summary>
    /// Changes the build output, waits until the watcher saw it and ends its quiet period – on the fake clock (R5b), so a
    /// slow machine cannot end it early or a test wait too short.
    /// </summary>
    private async Task BuildAsync(Func<Task> write)
    {
        var (seen, reported) = _models.WatcherCounts;
        await write();
        await Wait.UntilAsync(() => _models.WatcherCounts.Seen > seen);

        // A later event of the same write may move the end of the quiet period while the clock moves on: on until it reported.
        for (var waited = 0; _models.WatcherCounts.Reported == reported; waited += 20)
        {
            Assert.True(waited < 10_000, "The watcher did not report.");
            await Task.Run(() => _time.Advance(BuildQuiet), Ct); // on a pool thread, as with the system clock
            await Task.Delay(20, Ct);
        }
    }

    private static ModelHostResult Model() => new(new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, []), null);

    private ILinqConsole Console(string name)
    {
        var console = Substitute.For<ILinqConsole>();
        console.IsAlive.Returns(true);
        console.Output.Returns(BuildOutputLocator.Find(_profile.ClrProject!));
        console.RunAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new LinqRunResult([], [], [], name, null, TimeSpan.Zero));
        return console;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Review 3.70.0, A13: "Build" behind another build of the app (one at a time) waited silently and could not be stopped.
    /// It says that it waits, and cancelling ends it without a result.
    /// </summary>
    [Fact]
    public async Task A_build_waiting_for_another_says_so_and_can_be_cancelled()
    {
        await ConnectAsync();
        var started = new TaskCompletionSource();
        _runner.BuildAsync(Arg.Any<ClrProjectLink>(), Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(async call =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()); // the other build does not end
            return new DotNetRun(0, "", "");
        });

        var told = false;
        _models.Changed += () => told |= _models.WaitingForBuild; // the page hears of the wait (code review of R9, finding 3)
        var build = _models.BuildAsync();
        await started.Task.WaitAsync(Wait.Limit, Ct);
        Assert.True(_models.WaitingForBuild);
        Assert.True(told);
        Assert.True(_models.IsBuildingProject);

        _models.CancelBuild();

        Assert.Null(await build.WaitAsync(Wait.Limit, Ct));
        Assert.False(_models.IsBuilding);
        Assert.False(_models.WaitingForBuild);
        Assert.False(_models.IsBuildingProject);
    }

    /// <summary>
    /// Connects and waits for the model load that connecting starts in the background. While it runs it reads the deps.json
    /// (<c>File.OpenRead</c>), so a test that rewrites the file or deletes the folder at that moment fails with a sharing
    /// violation; a load cancelled by <see cref="ClrModelManager.LoadAsync()"/> keeps reading until its step ends.
    /// </summary>
    private async Task ConnectAsync()
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged()
        {
            if (_models.State.Phase != ClrModelPhase.Loading)
            {
                settled.TrySetResult();
            }
        }

        _models.Changed += OnChanged;
        try
        {
            await _active.ConnectAsync(_profile, Ct);
            OnChanged();
            await settled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally
        {
            _models.Changed -= OnChanged;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _models.Dispose();
        await _active.DisposeAsync();
        _folder.Dispose();
    }

    /// <summary>
    /// WP-22: after DDL the loaded model is laid over the new schema again – a new column shows up as "column without
    /// property" – without running the model host (about 12 s on a large project), whose export does not depend on the DB.
    /// </summary>
    [Fact]
    public async Task Remap_matches_the_loaded_model_against_the_new_schema_without_the_model_host_and_marks_new_columns()
    {
        IReadOnlyList<string> columns = ["KUNDE_ID"];
        _reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<TableSummary>)[new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table)]);
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)new Dictionary<string, IReadOnlyList<ColumnInfo>>
            {
                ["KUNDEN"] = columns.Select((c, i) => new ColumnInfo(c, "NUMBER", null, false, 10, 0, false, false, null, i + 1)).ToList(),
            });
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new PropertyExport("KundeId", "int", false, false, "KUNDE_ID", null, null, null, false, null)], [], []);
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(new ModelHostResult(new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, [kunde]), null));
        await ConnectAsync();
        // ConnectAsync settles on any phase but Loading – also on None before the load has begun (CI runners are slower).
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        Assert.DoesNotContain(_models.Mapping!.Issues, i => i.Kind == MappingIssueKind.ColumnWithoutProperty);

        columns = ["KUNDE_ID", "FAX"]; // ALTER TABLE kunden ADD fax …
        await _active.Schema!.RefreshAsync(Ct);
        _runner.ClearReceivedCalls();
        var mapping = await _models.RemapAsync(Ct);

        Assert.Same(mapping, _models.Mapping);
        Assert.Contains(mapping!.Issues, i => i is { Kind: MappingIssueKind.ColumnWithoutProperty, Column: "FAX" });
        Assert.Equal([("KUNDEN", "FAX")], mapping.NewColumns.Select(c => (c.Table.Name, c.Column))); // a rename pair with it is preselected (review WP-104)
        Assert.Equal(ClrModelPhase.Loaded, _models.State.Phase);
        await _runner.DidNotReceive().ReadModelAsync(
            Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>());
    }

    /// <summary>
    /// WP-88: the model comparison and the quick open box share one read of the columns – but a reload or a new build reads
    /// them again (review WP-88): a column added outside the app reached the model only after "Schema neu laden" before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reload_or_a_new_build_reads_the_columns_again_which_the_quick_open_box_shares(bool build)
    {
        if (build)
        {
            WatchBuildsQuickly();
        }

        IReadOnlyList<string> columns = ["KUNDE_ID"];
        _reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<TableSummary>)[new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table)]);
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)new Dictionary<string, IReadOnlyList<ColumnInfo>>
            {
                ["KUNDEN"] = columns.Select((c, i) => new ColumnInfo(c, "NUMBER", null, false, 10, 0, false, false, null, i + 1)).ToList(),
            });
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new PropertyExport("KundeId", "int", false, false, "KUNDE_ID", null, null, null, false, null)], [], []);
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ => new ModelHostResult(new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, [kunde]), null));
        await ConnectAsync();
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        var schema = _active.Schema!;
        var searched = (await schema.GetSearchColumnsAsync(Ct)).Tables;
        Assert.Equal(["KUNDE_ID"], searched.Single().Columns.Select(c => c.Name));
        await _reader.Received(1).GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        var version = schema.ColumnsVersion;

        columns = ["KUNDE_ID", "FAX"]; // ALTER TABLE kunden ADD fax … in another tool: no schema load
        var first = _models.Mapping;
        if (build)
        {
            await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));
            await Wait.UntilAsync(() => _models.Mapping != first && _models.State.Phase == ClrModelPhase.Loaded);
        }
        else
        {
            await _models.LoadAsync();
        }

        Assert.Contains(_models.Mapping!.Issues, i => i is { Kind: MappingIssueKind.ColumnWithoutProperty, Column: "FAX" });
        Assert.NotEqual(version, schema.ColumnsVersion); // the box sees that what it kept is out of date
        Assert.Equal(["KUNDE_ID", "FAX"], (await schema.GetSearchColumnsAsync(Ct)).Tables.Single().Columns.Select(c => c.Name));
        await _reader.Received(2).GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// fix-clr-model-stale-load: a load that a newer one had superseded still changed the model's relationships in the
    /// schema – one that found no project took away those of the load for the project linked meanwhile (relinking quickly
    /// while connecting). It now sets them only while it is the current load, like its state.
    /// </summary>
    [Fact]
    public async Task A_superseded_load_leaves_the_model_s_relationships_to_the_newer_one()
    {
        RelationshipInTheModel();
        var unlinked = _profile with { ClrProject = null };
        await _connections.SaveAsync(unlinked, null, Ct);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _models.Changed += () => connected.TrySetResult(); // without a project the only change of a load is its end
        await _active.ConnectAsync(unlinked, Ct);
        await connected.Task.WaitAsync(Wait.Limit, Ct);

        // The load holds once it found no project – until the project has been linked and loaded.
        using var arrived = new ManualResetEventSlim();
        using var hold = new ManualResetEventSlim();
        _models.LinkRead = () =>
        {
            _models.LinkRead = null;
            arrived.Set();
            hold.Wait(Wait.Limit, TestContext.Current.CancellationToken); // bounded: a regression fails instead of hanging
        };
        var superseded = _models.LoadAsync();
        try
        {
            Assert.True(arrived.Wait(Wait.Limit, Ct));
            await _connections.SaveAsync(_profile, null, Ct); // linking the project starts a newer load
            await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the newer load is loaded");
            Assert.Contains(_active.Schema!.ForeignKeys, f => f is { Source: FkSource.ClrModel, Name: "Auftrag.Kunde" });
        }
        finally
        {
            hold.Set(); // also when an assert failed: the held load must not wait on an event disposed under it
        }

        await superseded.WaitAsync(Wait.Limit, Ct);

        Assert.Contains(_active.Schema!.ForeignKeys, f => f is { Source: FkSource.ClrModel, Name: "Auftrag.Kunde" });
        Assert.Equal(ClrModelPhase.Loaded, _models.State.Phase);
    }

    /// <summary>
    /// Review of fix-clr-model-stale-load, V1: linking another model that cannot be loaded (no build, a missing model file)
    /// showed no model any more, but the relationships of the one linked before stayed – as "from the C# model" in
    /// foreign-key jumps, the detail pane and the diagram.
    /// </summary>
    [Fact]
    public async Task A_failed_load_of_another_model_takes_the_relationships_of_the_old_one_away()
    {
        RelationshipInTheModel();
        await _connections.SaveAsync(_profile, null, Ct);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the project's model is loaded");
        Assert.Contains(_active.Schema!.ForeignKeys, f => f.Source == FkSource.ClrModel);

        await _connections.SaveAsync(_profile with { ClrProject = null, ClrModelFile = _folder.Combine("missing.ferretmodel.json") }, null, Ct);
        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Failed, ModelFile: not null }, "the model file fails");

        Assert.Null(_models.Mapping);
        Assert.DoesNotContain(_active.Schema.ForeignKeys, f => f.Source == FkSource.ClrModel);
    }

    /// <summary>
    /// Deep review 3.84.0 outside-input, OL1: who needs the model's relationships waits from the moment of connecting, when the state
    /// says nothing yet, until the load ends – loaded or failed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_model_is_pending_from_connecting_until_its_load_ends(bool loads)
    {
        RelationshipInTheModel();
        var profile = loads ? _profile : _profile with { ClrProject = null, ClrModelFile = _folder.Combine("missing.ferretmodel.json") };
        await _connections.SaveAsync(profile, null, Ct);
        Assert.False(_models.IsPending);
        using var hold = new ManualResetEventSlim();
        _models.LinkRead = () => hold.Wait(Wait.Limit, TestContext.Current.CancellationToken);
        Task waited;
        try
        {
            await _active.ConnectAsync(profile, Ct);
            Assert.Equal(ClrModelPhase.None, _models.State.Phase);
            Assert.True(_models.IsPending);
            waited = _models.WhenLoadedAsync(Ct);
            Assert.False(waited.IsCompleted);
        }
        finally
        {
            hold.Set();
        }

        await waited.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(loads ? ClrModelPhase.Loaded : ClrModelPhase.Failed, _models.State.Phase);
        Assert.False(_models.IsPending);
        Assert.Equal(loads, _active.Schema!.ForeignKeys.Any(f => f.Source == FkSource.ClrModel));
    }

    /// <summary>Tables KUNDEN and AUFTRAG; the project's model relates them by the navigation <c>Auftrag.Kunde</c>.</summary>
    private void RelationshipInTheModel()
    {
        _reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => (IReadOnlyList<TableSummary>)
            [new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table), new TableSummary(call.ArgAt<string>(0), "AUFTRAG", TableKind.Table)]);
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)new Dictionary<string, IReadOnlyList<ColumnInfo>>
            {
                ["KUNDEN"] = [new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1)],
                ["AUFTRAG"] = [new ColumnInfo("AUFTRAG_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
                    new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 2)],
            });
        static PropertyExport Prop(string name, string column) => new(name, "int", false, false, column, null, null, null, false, null);
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, [Prop("KundeId", "KUNDE_ID")], ["KundeId"], []);
        var auftrag = new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
            [Prop("AuftragId", "AUFTRAG_ID"), Prop("KundeId", "KUNDE_ID")], ["AuftragId"],
            [new ForeignKeyExport(["KundeId"], "Shop.Kunde", ["KundeId"], "Kunde", null, false)]);
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(new ModelHostResult(new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, [kunde, auftrag]), null));
    }

    [Fact]
    public async Task Remap_without_a_loaded_model_does_nothing()
    {
        await _active.ConnectAsync(_profile, Ct);

        Assert.Null(await _models.RemapAsync(Ct));
    }

    [Fact]
    public async Task A_deps_json_that_cannot_be_read_fails_the_model_load()
    {
        await ConnectAsync();
        File.WriteAllText(_deps, "{ halb geschrieben");

        await _models.LoadAsync();

        Assert.Equal(ClrModelPhase.Failed, _models.State.Phase);
        Assert.NotNull(_models.State.Error);
    }

    [Fact]
    public async Task An_unexpected_runner_failure_fails_the_model_load()
    {
        await ConnectAsync();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .ThrowsAsync(new InvalidOperationException("kaputt"));

        await _models.LoadAsync();

        Assert.Equal(ClrModelPhase.Failed, _models.State.Phase);
        Assert.Contains("kaputt", _models.State.Error!.Message);
    }

    /// <summary>Code review of R9, finding 4: the solution build of the code usage runs, but Cancel on the model page does nothing for it.</summary>
    [Fact]
    public async Task A_solution_build_is_no_build_of_the_project_and_offers_no_cancel_on_the_model_page()
    {
        await ConnectAsync();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource<DotNetRun>();
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                started.SetResult();
                return release.Task;
            });

        var build = _models.BuildSolutionAsync("App.sln", null, Ct);
        await started.Task.WaitAsync(Wait.Limit, Ct);

        Assert.True(_models.IsBuilding);
        Assert.False(_models.IsBuildingProject);
        release.SetResult(new DotNetRun(0, "", ""));
        await build.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>Review 3.54.0, A19: a build past its time limit showed "exit code -1" and lost what it wrote up to then.</summary>
    [Fact]
    public async Task A_build_past_its_time_limit_keeps_its_output_and_says_why()
    {
        await ConnectAsync();
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new ClrModelException(ClrModelErrorKind.Timeout, "nicht in 1800 s fertig", "Restore läuft …"));

        var run = await _models.BuildSolutionAsync("App.sln", null, Ct);

        Assert.Equal(("Restore läuft …", "nicht in 1800 s fertig"), (run!.Output, run.Error));
        Assert.False(run.Succeeded);
    }

    [Fact]
    public async Task A_console_that_cannot_start_fails_with_a_message()
    {
        await ConnectAsync();
        await _models.LoadAsync();
        using var consoles = new LinqConsoleService(_runner, _models);
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .ThrowsAsync(new System.ComponentModel.Win32Exception("dotnet fehlt"));

        var error = await Assert.ThrowsAsync<ClrModelException>(() => consoles.RunAsync("1", "", Ct));
        await consoles.WarmUpAsync(); // fire and forget: must not throw either

        Assert.Contains("dotnet fehlt", error.Message);
        Assert.Equal(LinqConsolePhase.Failed, consoles.State.Phase);
    }

    [Fact]
    public async Task An_idle_console_of_a_connection_in_the_background_is_stopped()
    {
        await ConnectAsync();
        await _models.LoadAsync();
        var console = Console("x");
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(console);
        await using var consoles = new LinqConsoleService(_runner, _models);

        Assert.False(await consoles.StopIdleAsync()); // nothing running yet
        await consoles.WarmUpAsync();

        Assert.True(await consoles.StopIdleAsync());
        await console.Received(1).DisposeAsync();
        Assert.Equal(LinqConsolePhase.Stopped, consoles.State.Phase);
    }

    /// <summary>
    /// Deep review 3.83.0 SQL run: a cancel reaches the host (C3), two runs go one after the other (C12), and a host the cancel ended is
    /// not "ready" any more (A29).
    /// </summary>
    [Fact]
    public async Task A_cancelled_run_ends_the_host_and_the_console_says_so()
    {
        await ConnectAsync();
        await _models.LoadAsync();
        var console = Console("x");
        var alive = true;
        console.IsAlive.Returns(_ => alive);
        var runs = 0;
        console.RunAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            Interlocked.Increment(ref runs);
            try
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            }
            finally
            {
                alive = false;
            }

            return null!;
        });
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>()).Returns(console);
        await using var consoles = new LinqConsoleService(_runner, _models);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var never = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var first = consoles.RunAsync("1", "", cancel.Token);
        await Wait.UntilAsync(() => runs == 1, "the first run is at the host");
        var second = consoles.RunAsync("2", "", never.Token);
        Assert.Equal((1, LinqConsolePhase.Ready), (runs, consoles.State.Phase));
        await never.CancelAsync(); // while it waits for its turn
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        Assert.Equal((1, LinqConsolePhase.Stopped), (runs, consoles.State.Phase));
    }

    [Fact]
    public async Task A_new_build_reloads_the_model_and_the_old_one_stays_until_the_new_one_is_ready()
    {
        WatchBuildsQuickly();
        var reads = 0;
        var second = new TaskCompletionSource<ModelHostResult>();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ => Interlocked.Increment(ref reads) == 1 ? Task.FromResult(Model()) : second.Task);
        var changed = 0;
        _models.BuildOutputChanged += () => Interlocked.Increment(ref changed);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        var first = _models.Mapping;

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));

        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loading, BuildChanged: true });
        Assert.Same(first, _models.State.Mapping);
        second.SetResult(Model());
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        Assert.NotSame(first, _models.Mapping);
        Assert.False(_models.State.BuildChanged);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Touching_the_build_output_without_changing_it_does_not_reload()
    {
        WatchBuildsQuickly();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Model());
        var changed = 0;
        _models.BuildOutputChanged += () => Interlocked.Increment(ref changed);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);

        var written = File.GetLastWriteTimeUtc(_dll);
        await BuildAsync(async () =>
        {
            await File.WriteAllTextAsync(_dll, "", Ct);
            File.SetLastWriteTimeUtc(_dll, written);
        });

        Assert.Equal(0, changed);
        await _runner.Received(1).ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>());
    }

    [Fact]
    public async Task After_a_build_the_console_restarts_in_the_background_and_the_old_one_answers_meanwhile()
    {
        WatchBuildsQuickly();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Model());
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        await using var consoles = new LinqConsoleService(_runner, _models);
        var old = Console("alt");
        var started = new TaskCompletionSource<ILinqConsole>();
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Task.FromResult(old), started.Task);
        await consoles.WarmUpAsync();
        Assert.Equal(LinqConsolePhase.Ready, consoles.State.Phase);

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));

        await Wait.UntilAsync(() => consoles.State.IsReloading);
        Assert.Equal("alt", (await consoles.RunAsync("x", "", Ct)).ResultType);
        var fresh = Console("neu");
        started.SetResult(fresh);
        await Wait.UntilAsync(() => consoles.State is { Phase: LinqConsolePhase.Ready, Step: null });
        Assert.Equal("neu", (await consoles.RunAsync("x", "", Ct)).ResultType);
        await Wait.UntilAsync(() => old.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(ILinqConsole.DisposeAsync)));
    }

    [Fact]
    public async Task A_restart_that_ends_after_the_connection_closed_leaves_no_host_running()
    {
        WatchBuildsQuickly();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Model());
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        var consoles = new LinqConsoleService(_runner, _models);
        var old = Console("alt");
        var started = new TaskCompletionSource<ILinqConsole>();
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Task.FromResult(old), started.Task);
        await consoles.WarmUpAsync();
        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));
        await Wait.UntilAsync(() => consoles.State is { IsReloading: true, Step: not null } && consoles.State.Step.EndsWith("lade neu", StringComparison.Ordinal));

        // The connection closes while the new host is still starting; the start then completes anyway.
        var closing = consoles.DisposeAsync().AsTask();
        var fresh = Console("neu");
        started.SetResult(fresh);
        await closing;

        await Wait.UntilAsync(() => fresh.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(ILinqConsole.DisposeAsync)));
        Assert.Contains(old.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ILinqConsole.DisposeAsync));
    }

    /// <summary>R4a: a first start that became ready just as the connection closed kept its host running until FerretSharp ended.</summary>
    [Fact]
    public async Task A_start_that_ends_after_the_connection_closed_leaves_no_host_running()
    {
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Model());
        // Loaded, not just "not loading": right after connecting the load may not have begun, and without a linked
        // project the start gives up before it says "Starting" (failed on the slower release runner).
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        var consoles = new LinqConsoleService(_runner, _models);
        var started = new TaskCompletionSource<ILinqConsole>();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ =>
            {
                called.TrySetResult();
                return started.Task;
            });
        var warmUp = consoles.WarmUpAsync();
        // The host start itself, not just "Starting": that is set before the start is handed to the pool, and closing
        // before the pool thread runs drops the start without calling the runner (failed on the CI runner).
        await called.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await consoles.DisposeAsync();
        var fresh = Console("spät");
        started.SetResult(fresh);
        await warmUp;

        await Wait.UntilAsync(() => fresh.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(ILinqConsole.DisposeAsync)));
    }

    [Fact]
    public async Task A_new_build_that_cannot_be_loaded_keeps_the_old_console()
    {
        WatchBuildsQuickly();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Model());
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        await using var consoles = new LinqConsoleService(_runner, _models);
        var old = Console("alt");
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Task.FromResult(old), Task.FromException<ILinqConsole>(new ClrModelException(ClrModelErrorKind.HostFailed, "OnModelCreating kaputt")));
        await consoles.WarmUpAsync();

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "kaputter Build", Ct));

        await Wait.UntilAsync(() => consoles.State.Error is not null);
        Assert.Equal(LinqConsolePhase.Ready, consoles.State.Phase);
        Assert.Contains("OnModelCreating kaputt", consoles.State.Error!.Message);
        Assert.Equal("alt", (await consoles.RunAsync("x", "", Ct)).ResultType);
        // Not tried again on every run while the output is the same.
        await _runner.Received(2).StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>());
    }

    [Fact]
    public async Task A_console_start_can_be_cancelled()
    {
        await _active.ConnectAsync(_profile, Ct);
        await _models.LoadAsync();
        await using var consoles = new LinqConsoleService(_runner, _models);
        var hanging = new TaskCompletionSource<ILinqConsole>();
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().Register(() => hanging.TrySetCanceled());
                return hanging.Task;
            });

        var warmUp = consoles.WarmUpAsync();
        await Wait.UntilAsync(() => consoles.State.Phase == LinqConsolePhase.Starting);
        consoles.CancelStart();
        await warmUp;

        Assert.Equal(LinqConsolePhase.Stopped, consoles.State.Phase);
    }

    [Fact]
    public async Task After_a_build_the_console_restarts_only_once_the_model_is_reloaded()
    {
        WatchBuildsQuickly();
        var reads = 0;
        var second = new TaskCompletionSource<ModelHostResult>();
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ => Interlocked.Increment(ref reads) == 1 ? Task.FromResult(Model()) : second.Task);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        await using var consoles = new LinqConsoleService(_runner, _models);
        var old = Console("alt");
        var fresh = Console("neu");
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(Task.FromResult(old), Task.FromResult(fresh));
        await consoles.WarmUpAsync();

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));

        // Two hosts building a large model at the same time made the UI stutter: the console waits for the model.
        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loading, BuildChanged: true });
        await Wait.UntilAsync(() => consoles.Restart.IsWaiting); // parked on the reload (review 3.40.0, C8: was a fixed wait of 300 ms)
        Assert.True(consoles.State.IsReloading);
        await _runner.Received(1).StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>());
        second.SetResult(Model());
        await Wait.UntilAsync(() => consoles.State is { Phase: LinqConsolePhase.Ready, Step: null });
        Assert.Equal("neu", (await consoles.RunAsync("x", "", Ct)).ResultType);
    }

    /// <summary>The model of one entity on KUNDEN; the table's columns are what <paramref name="columns"/> says at the time of the read.</summary>
    private void CustomersOf(Func<IReadOnlyList<string>> columns)
    {
        _reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<TableSummary>)[new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table)]);
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Customers(columns()));
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new PropertyExport("KundeId", "int", false, false, "KUNDE_ID", null, null, null, false, null)], [], []);
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ => new ModelHostResult(new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, [kunde]), null));
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>> Customers(IReadOnlyList<string> columns) =>
        new Dictionary<string, IReadOnlyList<ColumnInfo>>
        {
            ["KUNDEN"] = columns.Select((c, i) => new ColumnInfo(c, "NUMBER", null, false, 10, 0, false, false, null, i + 1)).ToList(),
        };

    private bool ReportsFax => _models.Mapping!.Issues.Any(i => i is { Kind: MappingIssueKind.ColumnWithoutProperty, Column: "FAX" });

    private async Task LoadedAsync()
    {
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the model is loaded");
    }

    /// <summary>
    /// MS8, MS9: looking whether the build changed lists its folder, and ending the host waits for the process – neither may happen on
    /// the thread that opens a LINQ tab, runs a query or disconnects.
    /// </summary>
    [Fact]
    public async Task Nothing_of_the_console_s_host_runs_on_the_caller_s_thread()
    {
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        using var ui = new UiThread();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<(string Call, bool OnUi)>();
        var output = BuildOutputLocator.Find(_profile.ClrProject!);
        var console = Substitute.For<ILinqConsole>();
        console.IsAlive.Returns(true);
        console.Output.Returns(_ =>
        {
            calls.Enqueue(("newer build?", ui.IsCurrent));
            return output;
        });
        console.RunAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            calls.Enqueue(("run", ui.IsCurrent));
            return new LinqRunResult([], [], [], "x", null, TimeSpan.Zero);
        });
        console.DisposeAsync().Returns(_ =>
        {
            calls.Enqueue(("end", ui.IsCurrent));
            return ValueTask.CompletedTask;
        });
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>()).Returns(console);
        var consoles = new LinqConsoleService(_runner, _models);

        await ui.RunAsync(async () =>
        {
            await consoles.WarmUpAsync();
            await consoles.WarmUpAsync();
            await consoles.RunAsync("x", "", Ct);
            await consoles.DisposeAsync();
        });

        Assert.Equal(["end", "newer build?", "run"], calls.Select(c => c.Call).Distinct().Order());
        Assert.Empty(calls.Where(c => c.OnUi).Select(c => c.Call));
    }

    /// <summary>MS11: a build during the start of the console was missed – "ready" with the old one, and the first run computed with it.</summary>
    [Fact]
    public async Task A_build_during_the_start_of_the_console_is_loaded_once_it_is_ready()
    {
        WatchBuildsQuickly();
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        await using var consoles = new LinqConsoleService(_runner, _models);
        var old = Console("alt");
        var fresh = Console("neu");
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starting = new TaskCompletionSource<ILinqConsole>(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ =>
            {
                called.TrySetResult();
                return Interlocked.Increment(ref starts) == 1 ? starting.Task : Task.FromResult(fresh);
            });
        var warmUp = consoles.WarmUpAsync();
        await called.Task.WaitAsync(Wait.Limit, Ct);
        var first = _models.Mapping;

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));
        await Wait.UntilAsync(() => _models.Mapping != first && _models.State.Phase == ClrModelPhase.Loaded, "the new model is loaded");
        starting.SetResult(old);
        await warmUp;

        await Wait.UntilAsync(() => old.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(ILinqConsole.DisposeAsync)), "the console on the old build is replaced");
        Assert.Equal("neu", (await consoles.RunAsync("x", "", Ct)).ResultType);
        Assert.Equal(2, starts);
    }

    /// <summary>
    /// MG-3: a project file with conflict marks is no XML. The exception left the console at "starting" for every LINQ tab and
    /// brought down the one that asked.
    /// </summary>
    [Fact]
    public async Task A_project_file_that_is_no_xml_right_now_fails_the_console_with_the_reason()
    {
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        await using var consoles = new LinqConsoleService(_runner, _models);
        var project = _profile.ClrProject!.ProjectFile;
        var text = await File.ReadAllTextAsync(project, Ct);
        await File.WriteAllTextAsync(project, "<<<<<<< HEAD\n" + text, Ct);

        await consoles.WarmUpAsync();
        Assert.Equal(LinqConsolePhase.Failed, consoles.State.Phase);
        Assert.StartsWith(TextFormat.Format(ClrModelText.ProjectNotReadable, ""), consoles.State.Error!.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ClrModelException>(() => consoles.RunAsync("x", "", Ct));

        await File.WriteAllTextAsync(project, text, Ct);
        var console = Console("wieder da");
        _runner.StartConsoleAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>()).Returns(console);
        Assert.Equal("wieder da", (await consoles.RunAsync("x", "", Ct)).ResultType);
    }

    /// <summary>MS1: a watcher that failed over a build output left as it was is replaced all the same – without telling of a new build.</summary>
    [Fact]
    public async Task A_failed_watcher_is_replaced_also_when_the_build_is_the_same()
    {
        WatchBuildsQuickly();
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        var changed = 0;
        _models.BuildOutputChanged += () => Interlocked.Increment(ref changed);
        _time.Advance(TimeSpan.FromMinutes(1));
        var dead = _models.Watcher!;

        dead.OnBroken();
        await Task.Run(() => _time.Advance(BuildQuiet), Ct);

        await Wait.UntilAsync(() => _models.Watcher is { } watcher && watcher != dead, "a new watcher");
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the model is loaded");
        Assert.Equal(0, changed);
    }

    /// <summary>
    /// MS4: after "Rebuild" with a compile error the previous model stays on show, but DDL no longer reached it: a new column was
    /// not reported, and relationships over a dropped one stayed.
    /// </summary>
    [Fact]
    public async Task Remap_also_takes_a_model_kept_after_a_failed_load()
    {
        IReadOnlyList<string> columns = ["KUNDE_ID"];
        CustomersOf(() => columns);
        await LoadedAsync();
        var loadedAt = _models.State.LoadedAt;
        File.Delete(_deps); // "Rebuild" cleaned the output, the compiler gave up
        await _models.LoadAsync();
        var failed = _models.State;
        Assert.Equal(ClrModelPhase.Failed, failed.Phase);
        Assert.NotNull(failed.Mapping);
        Assert.Equal(loadedAt, failed.LoadedAt); // the page says how old the model shown is

        columns = ["KUNDE_ID", "FAX"];
        await _active.Schema!.RefreshAsync(Ct);
        Assert.NotNull(await _models.RemapAsync(Ct));

        Assert.True(ReportsFax);
        Assert.Equal((ClrModelPhase.Failed, failed.Error, failed.LoadedAt), (_models.State.Phase, _models.State.Error, _models.State.LoadedAt));
    }

    /// <summary>
    /// MS12: a load that has just started has not said so yet; DDL at that moment laid the old model over the schema and took the
    /// load of the new build away.
    /// </summary>
    [Fact]
    public async Task Remap_leaves_a_load_alone_that_has_only_just_started()
    {
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        var first = _models.Mapping!.Model;
        using var arrived = new ManualResetEventSlim();
        using var hold = new ManualResetEventSlim();
        _models.LinkRead = () =>
        {
            _models.LinkRead = null;
            arrived.Set();
            hold.Wait(Wait.Limit, TestContext.Current.CancellationToken);
        };
        var load = _models.LoadAsync();
        try
        {
            Assert.True(arrived.Wait(Wait.Limit, Ct));
            Assert.Equal(ClrModelPhase.Loaded, _models.State.Phase);
            Assert.Null(await _models.RemapAsync(Ct));
        }
        finally
        {
            hold.Set();
        }

        await load.WaitAsync(Wait.Limit, Ct);
        Assert.Equal(ClrModelPhase.Loaded, _models.State.Phase);
        Assert.NotSame(first, _models.Mapping!.Model); // the load ended with the model it read
    }

    /// <summary>
    /// MS13: the schema is read again while a load matches against the lists it took before. The remap leaves it to the load –
    /// which ended with the old schema.
    /// </summary>
    [Fact]
    public async Task A_load_the_schema_changes_under_matches_again()
    {
        IReadOnlyList<string> columns = ["KUNDE_ID"];
        CustomersOf(() => columns);
        await LoadedAsync();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new TaskCompletionSource<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        _reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (Interlocked.Increment(ref reads) > 1)
            {
                return Task.FromResult(Customers(columns));
            }

            asked.SetResult();
            return old.Task;
        });
        var load = _models.LoadAsync();
        await asked.Task.WaitAsync(Wait.Limit, Ct);

        columns = ["KUNDE_ID", "FAX"];
        await _active.Schema!.RefreshAsync(Ct);
        Assert.Null(await _models.RemapAsync(Ct)); // the load will match against the new schema
        old.SetResult(Customers(["KUNDE_ID"]));
        await load.WaitAsync(Wait.Limit, Ct);

        Assert.True(ReportsFax);
        Assert.Contains(_models.Mapping!.NewColumns, c => c.Column == "FAX"); // as after a remap: a rename pair with it is preselected
    }

    /// <summary>
    /// Deep review 3.84.0 long-run, LB2: after a build every connection to the same project started a model host of its own. The second waits
    /// for the first and takes its model.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // code review of R35, 4: nor does it fail once more for each that waited
    public async Task A_model_being_read_for_another_connection_is_waited_for_not_read_twice(bool succeeds)
    {
        _models.Dispose();
        var cache = new ModelCache(_folder.Combine("cache"), _folder.Combine("host.dll"));
        _models = new ClrModelManager(_runner, _active, _connections, cache, TimeSpan.FromHours(1));
        var other = await cache.EnterAsync(_profile.ClrProject!, () => Assert.Fail("nobody reads yet"), Ct);

        await _connections.SaveAsync(_profile, null, Ct);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Step == ClrModelText.StepWaitForExport, "it waits");
        var output = BuildOutputLocator.Find(_profile.ClrProject!);
        if (succeeds)
        {
            await cache.SaveAsync(_profile.ClrProject!, output, Model().Model!, Ct);
        }
        else
        {
            other.Ended(cache.Fingerprint(_profile.ClrProject!, output), new ModelHostError(ClrModelErrorKind.Timeout, "hangs"));
        }

        other.Dispose();
        await Wait.UntilAsync(() => _models.State.Phase is ClrModelPhase.Loaded or ClrModelPhase.Failed, "the end");

        Assert.Equal(succeeds ? null : "hangs", _models.State.Error?.Message);
        Assert.Equal(succeeds, _models.State.CachedAt is not null);
        await _runner.DidNotReceiveWithAnyArgs().ReadModelAsync(default!, default!, Ct, default);
        (await cache.EnterAsync(_profile.ClrProject!, () => Assert.Fail("it kept the project"), Ct)).Dispose();
    }

    /// <summary>
    /// The cache through the manager: linking a project takes the model exported from the same build, "Reload" always reads the project.
    /// A build that ends during the export leaves no model in the cache that passes as its own (R4a).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_cached_model_serves_the_same_build_and_reload_reads_the_project(bool builtMeanwhile)
    {
        _models.Dispose();
        _models = new ClrModelManager(_runner, _active, _connections, new ModelCache(_folder.Combine("cache"), _folder.Combine("host.dll")), TimeSpan.FromHours(1));
        var reads = 0;
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>()).Returns(_ =>
        {
            if (++reads == 1 && builtMeanwhile)
            {
                File.WriteAllText(_dll, "neuer Build");
            }

            return Model();
        });
        await _connections.SaveAsync(_profile, null, Ct);
        await LoadedAsync();

        await _connections.SaveAsync(_profile with { ClrProject = null }, null, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.None, "the model to go");
        await _connections.SaveAsync(_profile, null, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the model to come back");

        Assert.Equal((builtMeanwhile ? 2 : 1, !builtMeanwhile), (reads, _models.State.CachedAt is not null)); // the page says that it is from the cache
        reads = 0;
        await _models.LoadAsync();
        Assert.Equal((1, null), (reads, _models.State.CachedAt));
    }

    /// <summary>"Rebuild" shows the model of the new build at once, not only when the watcher sees it; a failed one leaves the model as it is.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_build_of_the_project_reads_the_model_again_only_if_it_succeeded(int exitCode)
    {
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();
        var before = _models.Mapping;
        _runner.BuildAsync(Arg.Any<ClrProjectLink>(), Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new DotNetRun(exitCode, ""));

        await _models.BuildAsync();

        Assert.Equal(exitCode == 0, _models.Mapping != before);
        Assert.Equal(ClrModelPhase.Loaded, _models.State.Phase);
    }

    /// <summary>MS7: the log of a failed build stayed under a model loaded from a later build made elsewhere, and under another project.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_log_of_a_failed_build_goes_with_a_newer_build_or_another_project(bool relinked)
    {
        CustomersOf(() => ["KUNDE_ID"]);
        await _connections.SaveAsync(_profile, null, Ct);
        await LoadedAsync();
        _runner.BuildAsync(Arg.Any<ClrProjectLink>(), Arg.Any<CancellationToken>(), Arg.Any<Action?>()).Returns(new DotNetRun(1, "CS1002"));
        await _models.BuildAsync();
        await _models.LoadAsync(); // the same output: the build has still failed
        Assert.Equal("CS1002", _models.LastBuild?.Output);

        if (relinked)
        {
            await _connections.SaveAsync(_profile with { ClrProject = new ClrProjectLink(_folder.Combine("Other", "Other.csproj")) }, null, Ct);
            await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Failed }, "the other project is not found");
        }
        else
        {
            await File.WriteAllTextAsync(_dll, "built in Visual Studio", Ct);
            await _models.LoadAsync();
        }

        Assert.Null(_models.LastBuild);
    }

    /// <summary>MS17: after the change of the target framework the build writes beside the folder that was watched.</summary>
    [Fact]
    public async Task A_build_for_another_target_framework_is_noticed()
    {
        WatchBuildsQuickly();
        CustomersOf(() => ["KUNDE_ID"]);
        await LoadedAsync();

        await BuildAsync(() =>
        {
            WriteBuild(_folder.Combine("Shop.Data", "bin", "Debug", "net10.0"), "Shop.Data", "10.0");
            return Task.CompletedTask;
        });

        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loaded, Output.TargetFramework.Major: 10 }, "the new build is read");
    }

    /// <summary>MS17: with <c>UseArtifactsOutput</c> the first build writes beside Directory.Build.props, not below the project.</summary>
    [Fact]
    public async Task The_first_build_into_an_artifacts_folder_is_noticed()
    {
        WatchBuildsQuickly();
        CustomersOf(() => ["KUNDE_ID"]);
        var root = Directory.CreateDirectory(_folder.Combine("Artifacts")).FullName;
        await File.WriteAllTextAsync(Path.Combine(root, "Directory.Build.props"),
            "<Project><PropertyGroup><UseArtifactsOutput>true</UseArtifactsOutput></PropertyGroup></Project>", Ct);
        var project = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "src", "Shop.Api")).FullName, "Shop.Api.csproj");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />", Ct);
        await _active.ConnectAsync(_profile with { ClrProject = new ClrProjectLink(project) }, Ct);
        await Wait.UntilAsync(() => _models.State.Error?.Kind == ClrModelErrorKind.NotBuilt, "there is no build yet");

        WriteBuild(Path.Combine(root, "artifacts", "bin", "Shop.Api", "debug"), "Shop.Api", "8.0");

        // Not BuildAsync: the load puts another watcher in place, whose counts start anew.
        for (var waited = 0; _models.State.Phase != ClrModelPhase.Loaded; waited += 20)
        {
            Assert.True(waited < 10_000, "The first build was not read.");
            await Task.Run(() => _time.Advance(BuildQuiet), Ct);
            await Task.Delay(20, Ct);
        }
    }

    private static void WriteBuild(string directory, string assembly, string framework)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, assembly + ".dll"), "");
        File.WriteAllText(Path.Combine(directory, assembly + ".deps.json"),
            $$"""{ "runtimeTarget": { "name": ".NETCoreApp,Version=v{{framework}}" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
    }

    /// <summary>
    /// Found beside MS1: another DbContext of the same project keeps the watcher, which still asked for the link as it was when it
    /// was made – no build was noticed any more.
    /// </summary>
    [Fact]
    public async Task Builds_are_still_noticed_after_choosing_another_context_of_the_project()
    {
        WatchBuildsQuickly();
        CustomersOf(() => ["KUNDE_ID"]);
        await _connections.SaveAsync(_profile, null, Ct);
        await LoadedAsync();
        var other = _profile.ClrProject! with { ContextType = "Shop.OtherCtx" };
        await _connections.SaveAsync(_profile with { ClrProject = other }, null, Ct);
        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loaded } state && state.Link == other, "the other context is loaded");
        var first = _models.Mapping;

        await BuildAsync(() => File.WriteAllTextAsync(_dll, "neuer Build", Ct));

        await Wait.UntilAsync(() => _models.Mapping != first && _models.State.Phase == ClrModelPhase.Loaded, "the new build is read");
    }
}
