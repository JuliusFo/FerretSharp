using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Tests.Connections;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// A connection linked to a model file instead of a project (WP-64): the model loads without build, cache or model host,
/// a new export copied over the file reloads it, and what cannot be read ends in "Failed" with the reason.
/// </summary>
public sealed class ModelFileLoadingTests : IAsyncDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);

    private readonly TestFolder _folder = new();
    private readonly IModelHostRunner _runner = Substitute.For<IModelHostRunner>();
    private readonly FakeTimeProvider _time = new();
    private readonly ConnectionManager _connections;
    private readonly ActiveConnection _active;
    private readonly ClrModelManager _models;
    private readonly ConnectionProfile _profile;
    private readonly string _file;

    public ModelFileLoadingTests()
    {
        _file = _folder.Combine("Shop.Data.ferretmodel.json");
        _profile = TestProfiles.HostPort() with { ClrModelFile = _file };
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(_profile.Id, "pw");
        _connections = new ConnectionManager(Substitute.For<IConnectionStore>(), secrets);
        var reader = FakeDatabase.Reader();
        reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<TableSummary>)[new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table)]);
        reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)new Dictionary<string, IReadOnlyList<ColumnInfo>>
            {
                ["KUNDEN"] = [new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1)],
            });
        var connector = FakeDatabase.Connector(FakeDatabase.Connection(reader));
        var workspaces = new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, connector);
        _active = new ActiveConnection(_connections, connector, new RecentConnections(_folder.Combine("recent.json")), workspaces);
        _models = new ClrModelManager(_runner, _active, _connections, buildQuiet: Quiet, time: _time);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _models.Dispose();
        await _active.DisposeAsync();
        _folder.Dispose();
    }

    private static ModelExport Model(params string[] properties) => new(ModelExport.CurrentFormatVersion, "8.0.11", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            properties.Select(p => new PropertyExport(p, "int", false, false, p == "KundeId" ? "KUNDE_ID" : p.ToUpperInvariant(), null, null, null, false, null)).ToList(),
            ["KundeId"], []),
    ], "de-DE");

    private static readonly ModelFileOrigin Origin = new("Shop.Data", "Release", null, DateTimeOffset.Now, "release", "a1b2c3d", "3.53.0");

    [Fact]
    public async Task A_linked_model_file_loads_without_the_model_host()
    {
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);

        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);

        Assert.Equal((null, _file, Origin), (_models.State.Link, _models.State.ModelFile, _models.State.Origin));
        Assert.True(_models.State.IsLinked);
        Assert.Equal(1, _models.Mapping!.MappedEntityCount);
        Assert.Null(_models.State.Output);
        await _runner.DidNotReceiveWithAnyArgs().ReadModelAsync(default!, default!, Ct, default);
        Assert.Null(await _models.BuildAsync()); // nothing to build
    }

    [Fact]
    public async Task A_missing_file_fails_with_its_path_and_loads_once_it_is_copied_there()
    {
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Failed);
        Assert.Equal(ClrModelErrorKind.ModelFile, _models.State.Error!.Kind);
        Assert.Contains(_file, _models.State.Error.Message);

        // The colleague's file arrives: the watcher on the folder reloads after its quiet period.
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);
        for (var waited = 0; _models.State.Phase != ClrModelPhase.Loaded; waited += 20)
        {
            Assert.True(waited < 10_000, "The file was not reloaded.");
            await Task.Run(() => _time.Advance(Quiet), Ct);
            await Task.Delay(20, Ct);
        }

        Assert.Equal(Origin, _models.State.Origin);
    }

    [Fact]
    public async Task A_new_export_copied_over_the_file_reloads_the_model()
    {
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);
        Assert.DoesNotContain(_models.Mapping!.Issues, i => i.Kind == MappingIssueKind.PropertyWithoutColumn);

        // While the same file is read again, the page goes on saying where the model is from (random breaks of R34).
        var whileReading = new System.Collections.Concurrent.ConcurrentQueue<ModelFileOrigin?>();
        _models.Changed += () =>
        {
            if (_models.State is { Phase: ClrModelPhase.Loading } reading)
            {
                whileReading.Enqueue(reading.Origin);
            }
        };

        var newer = Origin with { Commit = "fffffff" };
        await ModelFile.WriteAsync(_file, Model("KundeId", "Fax"), newer, Ct);
        for (var waited = 0; _models.State.Origin != newer || _models.State.Phase != ClrModelPhase.Loaded; waited += 20)
        {
            Assert.True(waited < 10_000, "The file was not reloaded.");
            await Task.Run(() => _time.Advance(Quiet), Ct);
            await Task.Delay(20, Ct);
        }

        Assert.Contains(_models.Mapping!.Issues, i => i.Kind == MappingIssueKind.PropertyWithoutColumn);
        Assert.NotEmpty(whileReading);
        Assert.DoesNotContain(null, whileReading);
    }

    /// <summary>Links a built project instead of the file; the model host exports <paramref name="model"/>.</summary>
    private async Task<ConnectionProfile> ProjectLoadedAsync(ModelExport model)
    {
        var project = Path.Combine(Directory.CreateDirectory(_folder.Combine("Shop.Data")).FullName, "Shop.Data.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddHours(-1));
        var output = Directory.CreateDirectory(_folder.Combine("Shop.Data", "bin", "Release", "net8.0"));
        File.WriteAllText(Path.Combine(output.FullName, "Shop.Data.dll"), "");
        File.WriteAllText(Path.Combine(output.FullName, "Shop.Data.deps.json"),
            """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
        _runner.ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(new ModelHostResult(model, null));
        var linked = _profile with { ClrProject = new ClrProjectLink(project, "Release"), ClrModelFile = null };
        await _connections.SaveAsync(linked, null, Ct);
        await _active.ConnectAsync(linked, Ct);
        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loaded, Link: not null });
        return linked;
    }

    [Fact]
    public async Task A_project_s_model_exports_as_a_file_that_loads_like_the_project()
    {
        var linked = await ProjectLoadedAsync(Model("KundeId"));
        var exported = _folder.Combine("export", "Shop.Data.ferretmodel.json");

        await _models.ExportAsync(exported, "3.53.0", Ct);

        var read = await ModelFile.ReadAsync(exported, Ct);
        Assert.Equal(("Shop.Data", "Release", "3.53.0"), (read.Origin!.Project, read.Origin.Configuration, read.Origin.AppVersion));
        Assert.Equal(_models.Mapping!.Model.Entities[0], read.Model!.Entities[0], (a, b) => a.Name == b.Name && a.Properties.SequenceEqual(b.Properties));

        // Switching the connection to the file: the model now comes from there.
        await _connections.SaveAsync(linked with { ClrProject = null, ClrModelFile = exported }, null, Ct);
        await Wait.UntilAsync(() => _models.State is { Phase: ClrModelPhase.Loaded, ModelFile: not null });
        Assert.Null(_models.State.Link);
        Assert.Equal(read.Origin, _models.State.Origin);
    }

    /// <summary>Review of WP-64: who gets the file would only see it refused – the exporter can still look at the project.</summary>
    [Fact]
    public async Task A_model_the_recipient_would_refuse_is_not_exported()
    {
        await ProjectLoadedAsync(Model("KundeId", "Kunde Id"));
        var file = _folder.Combine("weiter.json");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => _models.ExportAsync(file, "3.53.0", Ct));

        Assert.Contains("Kunde Id", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Exporting_needs_a_project_s_model()
    {
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);
        await _active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _models.ExportAsync(_folder.Combine("weiter.json"), "3.53.0", Ct));
    }

    /// <summary>
    /// Review WP-47: with the schema shown from the cache the model maps only once the schema was read again – mapping the
    /// cached lists (here without KUNDEN) left a new table without entity until the next reload.
    /// </summary>
    [Fact]
    public async Task The_model_maps_the_schema_read_again_not_the_cached_lists()
    {
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);
        var store = new SchemaStateStore(_folder.Combine("schema"));
        var owner = _profile.EffectiveSchema;
        await store.SaveAsync(_profile.Id, new SchemaState(owner, DateTimeOffset.Now.AddDays(-1), [new TableSummary(owner, "ALT", TableKind.Table)], [], [], []), SchemaStateStore.SourceOf(_profile), Ct);
        var reader = FakeDatabase.Reader();
        reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<TableSummary>)[new TableSummary(call.ArgAt<string>(0), "KUNDEN", TableKind.Table)]);
        reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            (IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)new Dictionary<string, IReadOnlyList<ColumnInfo>>
            {
                ["KUNDEN"] = [new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1)],
            });
        var connector = FakeDatabase.Connector(FakeDatabase.Connection(reader));
        await using var active = new ActiveConnection(_connections, connector, new RecentConnections(_folder.Combine("recent2.json")),
            new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, connector), schemaStates: store);
        using var models = new ClrModelManager(_runner, active, _connections, buildQuiet: Quiet, time: _time);

        await active.ConnectAsync(_profile, Ct);
        var schema = active.Schema!;
        Assert.True(schema.IsFromCache);
        await Wait.UntilAsync(() => models.State.Phase == ClrModelPhase.Loading);
        await Task.Delay(100, Ct); // room for mapping the cached lists too early – it must not
        Assert.Equal(ClrModelPhase.Loading, models.State.Phase);

        await schema.LoadAsync(Ct); // the check

        await Wait.UntilAsync(() => models.State.Phase == ClrModelPhase.Loaded);
        Assert.Equal(1, models.Mapping!.MappedEntityCount);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS1: Windows switches a watcher off whose folder went away (a share behind a VPN that dropped).
    /// The file loaded again right after, but the dead watcher stayed: a colleague's next export was never noticed.
    /// </summary>
    [Fact]
    public async Task A_folder_that_was_gone_for_a_moment_is_watched_again()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere the watcher does not fail this way.");
        var share = Directory.CreateDirectory(_folder.Combine("share")).FullName;
        var file = Path.Combine(share, "Shop.Data.ferretmodel.json");
        await ModelFile.WriteAsync(file, Model("KundeId"), Origin, Ct);
        await _active.ConnectAsync(_profile with { ClrModelFile = file }, Ct);
        await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.Loaded, "the file is loaded");

        SafeDelete.DirectoryBelow(_folder.Path, share);
        Directory.CreateDirectory(share);
        var second = Origin with { Commit = "2222222" };
        await ModelFile.WriteAsync(file, Model("KundeId"), second, Ct);
        await ReloadedAsync(second);

        var third = Origin with { Commit = "3333333" };
        await ModelFile.WriteAsync(file, Model("KundeId"), third, Ct);
        await ReloadedAsync(third);
    }

    private async Task ReloadedAsync(ModelFileOrigin origin)
    {
        for (var waited = 0; _models.State.Origin != origin || _models.State.Phase != ClrModelPhase.Loaded; waited += 20)
        {
            Assert.True(waited < 10_000, $"The file of commit {origin.Commit} was not loaded.");
            await Task.Run(() => _time.Advance(Quiet), Ct);
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS2: whether the folder of the model file exists was asked under the lock the UI thread takes
    /// when it disconnects: on a share that did not answer the window stood still until its timeout.
    /// </summary>
    [Fact]
    public async Task A_share_that_does_not_answer_does_not_hold_up_disconnecting()
    {
        await ModelFile.WriteAsync(_file, Model("KundeId"), Origin, Ct);
        using var arrived = new ManualResetEventSlim();
        using var hold = new ManualResetEventSlim();
        using var passed = new ManualResetEventSlim();
        _models.LookingAtFolder = _ =>
        {
            arrived.Set();
            hold.Wait(Wait.Limit * 2, CancellationToken.None);
            passed.Set();
        };
        try
        {
            await _active.ConnectAsync(_profile, Ct);
            Assert.True(arrived.Wait(Wait.Limit, Ct));

            await Task.Run(() => _active.DisconnectAsync(), Ct).WaitAsync(Wait.Limit, Ct);
            await Wait.UntilAsync(() => _models.State.Phase == ClrModelPhase.None, "the model is gone with the connection");
        }
        finally
        {
            hold.Set();
            Assert.True(passed.Wait(Wait.Limit, CancellationToken.None)); // the events must not be disposed under it
        }
    }
}
