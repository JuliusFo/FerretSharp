using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Tests.ClrModel.UsageSamples;
using FerretSharp.Core.Tests.Connections;
using FerretSharp.Core.Workspaces;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel.Usage;

/// <summary>The index per connection: built on demand, reused while model and builds are the same, rebuilt after a build.</summary>
public sealed class CodeUsageServiceTests : IAsyncDisposable
{
    private readonly TestFolder _folder = new();
    private readonly IModelHostRunner _runner = Substitute.For<IModelHostRunner>();
    private readonly ActiveConnection _active;
    private readonly ConnectionManager _connections;
    private readonly IConnectionStore _store = Substitute.For<IConnectionStore>();
    private readonly ClrModelManager _models;
    private readonly CodeUsageService _usage;
    private readonly ConnectionProfile _profile;
    private readonly string _dll;

    public CodeUsageServiceTests()
    {
        var project = Path.Combine(Directory.CreateDirectory(_folder.Combine("Shop.Data")).FullName, "Shop.Data.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddHours(-2));
        var output = Directory.CreateDirectory(_folder.Combine("Shop.Data", "bin", "Debug", "net8.0"));
        _dll = Path.Combine(output.FullName, "Shop.Data.dll");
        var source = typeof(Customer).Assembly.Location;
        File.Copy(source, _dll);
        File.Copy(Path.ChangeExtension(source, ".pdb"), Path.ChangeExtension(_dll, ".pdb"));
        File.SetLastWriteTimeUtc(_dll, DateTime.UtcNow.AddHours(-1));
        File.WriteAllText(Path.Combine(output.FullName, "Shop.Data.deps.json"),
            """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """<Solution><Project Path="Shop.Data/Shop.Data.csproj" /></Solution>""");
        File.WriteAllText(_folder.Combine("Other.sln"), """Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Shop.Data", "Shop.Data\Shop.Data.csproj", "{22222222-2222-2222-2222-222222222222}" """);
        _profile = TestProfiles.HostPort() with { ClrProject = new ClrProjectLink(project) };

        var secrets = new InMemorySecretStore();
        secrets.SetPassword(_profile.Id, "pw");
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([_profile]));
        _connections = new ConnectionManager(_store, secrets);
        var connector = FakeDatabase.Connector(FakeDatabase.Connection(FakeDatabase.Reader()));
        var workspaces = new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, connector);
        _active = new ActiveConnection(_connections, connector, new RecentConnections(_folder.Combine("recent.json")), workspaces);
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(_ => new ModelHostResult(CodeUsageIndexTests.Model(), null));
        _models = new ClrModelManager(_runner, _active, _connections, buildQuiet: TimeSpan.FromHours(1));
        _usage = new CodeUsageService(_models, _active, _connections, new CodeUsageBuilder(_folder.Combine("cache")));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task ConnectAsync()
    {
        await _connections.LoadAsync(Ct);
        await _active.ConnectAsync(_profile, Ct);
        // The model's Changed reaches the service after the state is set: wait for both.
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded && _usage.State.Phase != CodeUsagePhase.None, "the model to load");
    }

    [Fact]
    public async Task Nothing_is_built_before_a_view_asks_and_then_once_while_nothing_changed()
    {
        Assert.Null(await _usage.EnsureAsync(Ct));
        await ConnectAsync();
        Assert.Equal(CodeUsagePhase.NotBuilt, _usage.State.Phase);

        var first = await _usage.EnsureAsync(Ct);
        var again = await _usage.EnsureAsync(Ct);

        Assert.NotNull(first);
        Assert.Same(first, again);
        Assert.Equal(CodeUsagePhase.Ready, _usage.State.Phase);
        var customer = first.Index.Model.Entities.Single(e => e.Name == "Customer");
        Assert.NotEmpty(first.Index.ForProperty(customer, "Email"));
    }

    [Fact]
    public async Task A_new_build_of_an_assembly_is_read_again()
    {
        await ConnectAsync();
        var first = await _usage.EnsureAsync(Ct);

        File.SetLastWriteTimeUtc(_dll, DateTime.UtcNow);

        Assert.NotSame(first, await _usage.EnsureAsync(Ct));
    }

    /// <summary>"Unused" was uncertain because of it: once it is built elsewhere, the index is not current any more.</summary>
    [Fact]
    public async Task A_project_built_for_the_first_time_is_read()
    {
        Directory.CreateDirectory(_folder.Combine("Shop.Web"));
        File.WriteAllText(_folder.Combine("Shop.Web", "Shop.Web.csproj"), """<Project><ItemGroup><ProjectReference Include="../Shop.Data/Shop.Data.csproj" /></ItemGroup></Project>""");
        File.WriteAllText(_folder.Combine("Other.slnx"), """<Solution><Project Path="Shop.Data/Shop.Data.csproj" /><Project Path="Shop.Web/Shop.Web.csproj" /></Solution>""");
        File.Delete(_folder.Combine("Other.sln"));
        await ConnectAsync();
        Assert.Equal(["Shop.Web"], (await _usage.EnsureAsync(Ct))!.Missing.Select(p => p.Name));

        File.Copy(_dll, Path.Combine(Directory.CreateDirectory(_folder.Combine("Shop.Web", "bin", "Debug", "net8.0")).FullName, "Shop.Web.dll"));

        Assert.Empty((await _usage.EnsureAsync(Ct))!.Missing);
    }

    [Fact]
    public async Task Of_several_solutions_the_first_is_read_until_another_is_chosen_for_the_connection()
    {
        await ConnectAsync();

        Assert.Equal(_folder.Combine("Other.sln"), (await _usage.EnsureAsync(Ct))!.Solution);
        Assert.Equal([_folder.Combine("Other.sln"), _folder.Combine("Shop.slnx")], _usage.Solutions);

        await _usage.SelectSolutionAsync(_folder.Combine("Shop.slnx"), Ct);

        Assert.Equal(_folder.Combine("Shop.slnx"), _connections.Profiles.Single().CodeSolution);
        Assert.Equal(_folder.Combine("Shop.slnx"), _usage.State.Result!.Solution);
        Assert.Same(_usage.State.Result, await _usage.EnsureAsync(Ct));

        // Gone (another branch): "read again" notices, and the choice left with the connection does not stand in the way.
        File.Delete(_folder.Combine("Shop.slnx"));
        Assert.Equal(_folder.Combine("Other.sln"), (await _usage.RefreshAsync(Ct))?.Solution);
    }

    /// <summary>Review 3.44.0, A22: the connections' file is locked – the choice is read all the same, and the view says that it was not saved.</summary>
    [Fact]
    public async Task A_solution_that_cannot_be_saved_with_the_connection_is_read_all_the_same()
    {
        await ConnectAsync();
        _store.SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("connections.json is locked")));

        Assert.Equal("connections.json is locked", await _usage.SelectSolutionAsync(_folder.Combine("Shop.slnx"), Ct));

        Assert.Equal(_folder.Combine("Shop.slnx"), _usage.State.Result!.Solution);
        Assert.Equal(CodeUsagePhase.Ready, _usage.State.Phase);
    }

    /// <summary>A builder that waits for the test, then builds or throws (the failure paths of the service).</summary>
    private sealed class GatedBuilder(string cache, Exception? failure = null) : CodeUsageBuilder(cache)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<CodeUsageResult> BuildAsync(ClrProjectLink link, string? solution, ModelExport model, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return failure is null ? await base.BuildAsync(link, solution, model, cancellationToken) : throw failure;
        }
    }

    [Fact]
    public async Task An_unexpected_failure_ends_in_failed_not_in_building_for_ever()
    {
        await ConnectAsync();
        var builder = new GatedBuilder(_folder.Combine("cache2"), new InvalidOperationException("odd metadata"));
        builder.Release.SetResult();
        using var usage = new CodeUsageService(_models, _active, _connections, builder);

        Assert.Null(await usage.EnsureAsync(Ct)); // no fault for the views waiting for it

        Assert.Equal(CodeUsagePhase.Failed, usage.State.Phase);
        Assert.Equal("odd metadata", usage.State.Error);
    }

    [Fact]
    public async Task A_model_loaded_while_the_index_is_built_leaves_it_out_of_date()
    {
        await ConnectAsync();
        var builder = new GatedBuilder(_folder.Combine("cache2"));
        using var usage = new CodeUsageService(_models, _active, _connections, builder);
        var building = usage.EnsureAsync(Ct);
        await builder.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var before = _models.Mapping!.Model;
        await _models.LoadAsync(); // a build of the project: a new model while the index is read
        Assert.NotSame(before, _models.Mapping!.Model);
        builder.Release.SetResult();
        var result = await building;

        Assert.Same(before, result!.Index.Model);
        Assert.Equal(CodeUsagePhase.NotBuilt, usage.State.Phase); // views showing it build it again
        Assert.Same(_models.Mapping!.Model, (await usage.EnsureAsync(Ct))!.Index.Model);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS5: whoever asked while the index of the model before was still being read got that one –
    /// an agent then reported no use of a property the build had just added, with nothing missing.
    /// </summary>
    [Fact]
    public async Task Asked_for_while_the_index_of_the_model_before_is_read_the_new_one_is_awaited()
    {
        await ConnectAsync();
        var builder = new GatedBuilder(_folder.Combine("cache2"));
        using var usage = new CodeUsageService(_models, _active, _connections, builder);
        _ = usage.EnsureAsync(Ct);
        await builder.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await _models.LoadAsync();

        var asked = usage.EnsureAsync(Ct);
        builder.Release.SetResult();

        Assert.Same(_models.Mapping!.Model, (await asked)!.Index.Model);
        Assert.Equal(CodeUsagePhase.Ready, usage.State.Phase);
    }

    /// <summary>MS5: another project linked while the index of the first is read – its result must not stand for the new one.</summary>
    [Fact]
    public async Task An_index_of_a_project_no_longer_linked_is_dropped()
    {
        await ConnectAsync();
        var builder = new GatedBuilder(_folder.Combine("cache2"));
        using var usage = new CodeUsageService(_models, _active, _connections, builder);
        var building = usage.EnsureAsync(Ct);
        await builder.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await _connections.SaveAsync(_profile with { ClrProject = null }, null, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.None, "the model to go");
        builder.Release.SetResult();

        Assert.Null(await building);
        Assert.Equal(CodeUsageState.None, usage.State);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS7: the error of "Build projects" stayed after the projects were built elsewhere, and
    /// under another project linked later.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_build_of_the_solution_is_over_once_built_elsewhere_or_another_project_is_linked(bool builtElsewhere)
    {
        await ConnectAsync();
        await _usage.EnsureAsync(Ct);
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new DotNetRun(1, "error CS1002"));
        await _usage.BuildSolutionAsync(Ct);
        await _usage.RefreshAsync(Ct);
        Assert.NotNull(_usage.LastSolutionBuild); // read again, but nothing was built since

        if (builtElsewhere)
        {
            File.SetLastWriteTimeUtc(_dll, DateTime.UtcNow.AddSeconds(5));
            await _usage.EnsureAsync(Ct);
        }
        else
        {
            await _connections.SaveAsync(_profile with { ClrProject = null }, null, Ct);
            await Wait.UntilAsync(() => _usage.State.Phase == CodeUsagePhase.None, "the model to go");
        }

        Assert.Null(_usage.LastSolutionBuild);
    }

    /// <summary>
    /// Review 3.44.0, A4: choosing another solution while the first build ran returned that build – the view listed the new
    /// solution and showed the uses of the old one, as Ready.
    /// </summary>
    [Fact]
    public async Task A_solution_chosen_while_the_index_is_built_is_read_after_it()
    {
        await ConnectAsync();
        var builder = new GatedBuilder(_folder.Combine("cache2"));
        using var usage = new CodeUsageService(_models, _active, _connections, builder);
        var building = usage.EnsureAsync(Ct);
        await builder.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var choosing = usage.SelectSolutionAsync(_folder.Combine("Shop.slnx"), Ct);
        builder.Release.SetResult();

        Assert.Equal(_folder.Combine("Other.sln"), (await building)!.Solution);
        await choosing;
        Assert.Equal(_folder.Combine("Shop.slnx"), usage.State.Result!.Solution);
        Assert.Equal(CodeUsagePhase.Ready, usage.State.Phase);
    }

    /// <summary>
    /// "Build projects" builds the solution read, in the link's configuration, and reads what it wrote – also after a failed
    /// build. Its progress is shown while it runs and gone after it.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Building_the_solution_reads_the_new_builds_afterwards(int exitCode)
    {
        await ConnectAsync();
        var first = await _usage.EnsureAsync(Ct);
        _runner.ClearReceivedCalls();
        var step = new SolutionBuildProgress(1, 3, "Shop.Data");
        IProgress<SolutionBuildProgress>? progress = null;
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            Assert.True(_usage.IsBuildingSolution);
            Assert.True(_models.IsBuilding); // no build of the linked project meanwhile
            Assert.Null(_usage.BuildProgress);
            var changed = 0;
            _usage.Changed += () => changed++;
            progress = call.Arg<IProgress<SolutionBuildProgress>?>()!;
            progress.Report(step);
            Assert.Equal(step, _usage.BuildProgress);
            Assert.Equal(1, changed);
            File.SetLastWriteTimeUtc(_dll, DateTime.UtcNow);
            return new DotNetRun(exitCode, "output");
        });

        var run = await _usage.BuildSolutionAsync(Ct);
        Assert.Null(_usage.BuildProgress);

        // Review of the PR: a line of dotnet build read after its end changes nothing, nor fires.
        var late = 0;
        _usage.Changed += () => late++;
        progress!.Report(step with { Done = 3 });
        Assert.Null(_usage.BuildProgress);
        Assert.Equal(0, late);

        await _runner.Received(1).BuildSolutionAsync(_folder.Combine("Other.sln"), "Debug", Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>());
        Assert.Equal(exitCode, run!.ExitCode);
        Assert.Same(run, _usage.LastSolutionBuild);
        Assert.Null(_models.LastBuild); // the project's build result stays the project's
        Assert.False(_usage.IsBuildingSolution);
        Assert.NotSame(first, _usage.State.Result);
        Assert.Equal(CodeUsagePhase.Ready, _usage.State.Phase);
        // Review of the PR: no forced reload of the model (up to 12 s without the cache, not cancellable); the build output
        // watcher reads it again if the build changed the linked project.
        await _runner.DidNotReceiveWithAnyArgs().ReadModelAsync(default!, default!, Ct, default);
    }

    /// <summary>"Cancel" stops dotnet build through its token; what was built until then is read, and another build can follow.</summary>
    [Fact]
    public async Task A_cancelled_build_of_the_solution_ends_and_reads_what_was_built()
    {
        await ConnectAsync();
        var first = await _usage.EnsureAsync(Ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            File.SetLastWriteTimeUtc(_dll, DateTime.UtcNow); // one project built before the cancel
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            return new DotNetRun(0, "");
        });

        var building = _usage.BuildSolutionAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var cancelling = false; // the build may end on the pool before the next line runs: seen through Changed
        _usage.Changed += () => cancelling |= _usage.IsCancellingSolutionBuild;
        _usage.CancelSolutionBuild();

        Assert.Null(await building.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(cancelling);
        Assert.True(_usage.SolutionBuildCancelled);
        Assert.Null(_usage.LastSolutionBuild);
        Assert.False(_usage.IsBuildingSolution);
        Assert.False(_usage.IsCancellingSolutionBuild);
        Assert.False(_models.IsBuilding);
        Assert.NotSame(first, _usage.State.Result);

        // The next build starts without the cancel of the last one and can be cancelled again (review of the PR: the flag could stay).
        var again = _usage.BuildSolutionAsync(Ct);
        Assert.False(_usage.IsCancellingSolutionBuild);
        _usage.CancelSolutionBuild();
        Assert.Null(await again.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(_usage.SolutionBuildCancelled);

        _usage.CancelSolutionBuild(); // nothing running: no effect
        Assert.False(_usage.IsCancellingSolutionBuild);
        _runner.BuildSolutionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<SolutionBuildProgress>?>(), Arg.Any<CancellationToken>()).Returns(new DotNetRun(0, ""));
        Assert.NotNull(await _usage.BuildSolutionAsync(Ct));
        Assert.False(_usage.SolutionBuildCancelled);
    }

    [Fact]
    public async Task The_solutions_are_known_after_the_first_build_and_reading_them_reads_nothing()
    {
        await ConnectAsync();
        Assert.Empty(_usage.Solutions);

        await _usage.EnsureAsync(Ct);

        Assert.Equal(2, _usage.Solutions.Count);
    }

    public async ValueTask DisposeAsync()
    {
        _usage.Dispose();
        _models.Dispose();
        await _active.DisposeAsync();
        _folder.Dispose();
    }
}
