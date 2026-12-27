using System.Diagnostics;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

public enum ClrModelPhase
{
    /// <summary>No project linked (or not connected).</summary>
    None,
    Loading,
    Loaded,
    Failed,
}

/// <param name="Output">The build output read (also on a failure after it was found).</param>
/// <param name="Mapping">The model laid over the schema; kept while a reload runs.</param>
/// <param name="Step">While loading: what is being done right now, since <paramref name="StepStartedAt"/>.</param>
/// <param name="Steps">The steps of the last load with their durations (also of a failed one).</param>
/// <param name="CachedAt">The model came from the cache (WP-16): when the model host exported it; null if it ran now.</param>
/// <param name="BuildChanged">While loading: the load was started because the build output changed (ADR 0016).</param>
/// <param name="ModelFile">The linked model file (WP-64) instead of a project (<paramref name="Link"/> is then null).</param>
/// <param name="Origin">Where the loaded model file comes from; null until one is read.</param>
public sealed record ClrModelState(
    ClrModelPhase Phase,
    ClrProjectLink? Link,
    BuildOutput? Output,
    ClrModelMapping? Mapping,
    ModelHostError? Error,
    DateTimeOffset? LoadedAt,
    string? Step = null,
    DateTimeOffset? StepStartedAt = null,
    DateTimeOffset? LoadStartedAt = null,
    IReadOnlyList<LoadStep>? Steps = null,
    DateTimeOffset? CachedAt = null,
    bool BuildChanged = false,
    string? ModelFile = null,
    ModelFileOrigin? Origin = null)
{
    public static readonly ClrModelState None = new(ClrModelPhase.None, null, null, null, null, null);

    /// <summary>A model is linked: a project or a model file. LINQ console, code usage and builds need <see cref="Link"/>.</summary>
    public bool IsLinked => Link is not null || ModelFile is not null;
}

/// <summary>One step of loading the model or of connecting and how long it took (shown on the model page, logged).</summary>
public sealed record LoadStep(string Name, TimeSpan Duration)
{
    /// <summary>What the step did on the database (WP-86); empty if it did nothing there or was not measured.</summary>
    public DbUse Db { get; init; }
}

/// <summary>
/// The C# model of the active connection's linked project (WP-11): loaded in the background after connecting, again on
/// request ("Neu laden", after "Neu bauen"), when the link changes and when a build changed the output (ADR 0016: a
/// watcher on the output folder; the previous model stays usable meanwhile). Instead of a project a model file can be
/// linked (WP-64): read without build, cache or model host, again when the file changes. Nothing of it touches the
/// database except reading column lists through the schema cache.
/// </summary>
public sealed class ClrModelManager : IDisposable
{
    private readonly IModelHostRunner _runner;
    private readonly ActiveConnection _active;
    private readonly ConnectionManager _connections;
    private readonly ModelCache? _cache;
    private readonly Lock _lock = new();
    private readonly TimeSpan _buildQuiet;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _loading;

    /// <summary>
    /// The load (not a remap) that runs and has not ended with a state yet: the phase says so only from its first step on (deep
    /// review 3.84.0 clr-model, MS12).
    /// </summary>
    private CancellationTokenSource? _reading;

    /// <summary>Cancelled on dispose (connection closed): a running build is ended instead of going on for up to ten minutes.</summary>
    private readonly CancellationTokenSource _lifetime = new();
    private Guid? _profileId;
    private BuildOutputWatcher? _watcher;

    /// <summary>File events the build watcher handled and the quiet periods it reported so far; 0 without a watcher (tests).</summary>
    internal (int Seen, int Reported) WatcherCounts
    {
        get
        {
            lock (_lock)
            {
                return (_watcher?.Seen ?? 0, _watcher?.Reported ?? 0);
            }
        }
    }

    /// <summary>The watcher itself (tests: to make it fail).</summary>
    internal BuildOutputWatcher? Watcher
    {
        get
        {
            lock (_lock)
            {
                return _watcher;
            }
        }
    }

    /// <summary>The build output the current model was read from, with its files (to ignore watcher events without a change).</summary>
    private LoadedOutput? _loaded;

    private sealed record LoadedOutput(string DepsFile, IReadOnlyDictionary<string, FileStamp> Files)
    {
        public string Directory => Path.GetDirectoryName(DepsFile)!;
    }

    private LoadedOutput? Loaded
    {
        get
        {
            lock (_lock)
            {
                return _loaded;
            }
        }
    }

    /// <param name="cache">Exported models to reuse while the build is unchanged (WP-16); null = always run the host.</param>
    /// <param name="buildQuiet">How long the build output must be unchanged before the model is reloaded.</param>
    /// <param name="time">The clock of the build watcher's quiet period and of the load times (tests); the system's if null.</param>
    public ClrModelManager(IModelHostRunner runner, ActiveConnection active, ConnectionManager connections, ModelCache? cache = null, TimeSpan? buildQuiet = null,
        TimeProvider? time = null)
    {
        _runner = runner;
        _active = active;
        _connections = connections;
        _cache = cache;
        _buildQuiet = buildQuiet ?? BuildOutputWatcher.DefaultQuiet;
        _time = time ?? TimeProvider.System;
        _active.Changed += OnConnectionChanged;
        _connections.Changed += OnConnectionChanged;
    }

    /// <summary>May fire on a background thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// A build changed the output of the linked project (after the build finished writing); the model reloads. Fires on a
    /// background thread; the LINQ console restarts once that load has ended.
    /// </summary>
    public event Action? BuildOutputChanged;

    public ClrModelState State { get; private set; } = ClrModelState.None;

    /// <summary>
    /// A model is linked and its load has not ended: the schema may not have the model's relationships yet. True from the moment of
    /// connecting, before <see cref="State"/> says "Loading".
    /// </summary>
    public bool IsPending
    {
        get
        {
            if (CurrentLink is null && CurrentModelFile is null)
            {
                return false;
            }

            lock (_lock)
            {
                return _reading is not null;
            }
        }
    }

    /// <summary>Done once no load is under way (<see cref="IsPending"/>), also one that failed. Continues on the caller's context.</summary>
    public async Task WhenLoadedAsync(CancellationToken cancellationToken)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (!IsPending)
            {
                ended.TrySetResult();
            }
        }

        Changed += Check;
        try
        {
            Check();
            await ended.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            Changed -= Check;
        }
    }

    public bool IsBuilding { get; private set; }

    /// <summary>
    /// Output of the last "Neu bauen"; null again once another project is linked, or a build made elsewhere is read – the log
    /// of the failed one stayed under a model loaded since (deep review 3.84.0 clr-model, MS7).
    /// </summary>
    public DotNetRun? LastBuild => _lastBuild?.Run;

    /// <param name="Files">The build output as the build left it; empty without one.</param>
    private sealed record FinishedBuild(DotNetRun Run, ClrProjectLink Link, IReadOnlyDictionary<string, FileStamp> Files);

    private FinishedBuild? _lastBuild;

    /// <summary>The mapping if a model is loaded (also while it reloads).</summary>
    public ClrModelMapping? Mapping => State.Mapping;

    /// <summary>The link of the active connection as currently saved (the dialog may have changed it).</summary>
    private ClrProjectLink? CurrentLink => CurrentProfile?.ClrProject;

    /// <summary>The model file of the active connection as currently saved; only without a project (never both).</summary>
    private string? CurrentModelFile => CurrentProfile is { ClrProject: null, ClrModelFile: { } file } ? file : null;

    private ConnectionProfile? CurrentProfile =>
        _active.Profile is { } profile ? _connections.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile : null;

    /// <summary>
    /// Writes the loaded model of the linked project as a model file (WP-64), with its origin (project, Git branch and
    /// commit). Only with a project's model loaded – a model file is passed on as it is.
    /// </summary>
    /// <param name="appVersion">The FerretSharp writing it.</param>
    /// <exception cref="InvalidOperationException">No project's model is loaded, or it holds a name a model file may not (the message says which).</exception>
    public async Task ExportAsync(string path, string appVersion, CancellationToken cancellationToken)
    {
        if (State is not { Link: { } link, Mapping: { } mapping })
        {
            throw new InvalidOperationException("No project's model loaded.");
        }

        // The recipient would refuse it: better said now, to whom can still look at the project.
        if (ModelFile.Problem(mapping.Model) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        var origin = await Task.Run(() => ModelFile.OriginOf(link, _time.GetLocalNow(), appVersion), cancellationToken);
        await ModelFile.WriteAsync(path, mapping.Model, origin, cancellationToken);
    }

    /// <summary>Reads the model again from the project ("Neu laden"), not from the cache; a load still running is cancelled.</summary>
    public Task LoadAsync() => LoadAsync(useCache: false, buildChanged: false, freshColumns: true);

    /// <summary>
    /// Lays the loaded model over the schema again (WP-22: after DDL, after "Schema neu laden") – without the model host,
    /// whose export does not depend on the database. Also the model kept after a failed load, whose state stays "failed" (deep
    /// review 3.84.0 clr-model, MS4). Does nothing without a model or while one is loading (that load maps against the
    /// refreshed schema: <c>MapAsync</c>). A load started meanwhile wins.
    /// </summary>
    /// <returns>The new mapping; null if nothing was mapped.</returns>
    public async Task<ClrModelMapping?> RemapAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource cts;
        ClrModelState state;
        lock (_lock)
        {
            state = State;
            if (_reading is not null || state.Mapping is null || _active.Schema is null || _lifetime.IsCancellationRequested)
            {
                return null;
            }

            _loading?.Cancel();
            _loading = cts = new CancellationTokenSource(); // not _reading: the relationships are there meanwhile, nobody waits for this
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);
        using var measure = DbMeasure.Begin(DbAction.ModelLoad); // a tab waiting behind it says why (WP-86)
        var schema = _active.Schema;
        var model = state.Mapping!.Model;
        try
        {
            var mapping = (await Task.Run(() => ClrModelMapping.BuildAsync(model, schema, linked.Token), linked.Token)).Since(state.Mapping, schemaChanged: true);
            linked.Token.ThrowIfCancellationRequested();
            // After a failed load the model is still as old as it was.
            var loadedAt = state.Phase == ClrModelPhase.Loaded ? _time.GetLocalNow() : state.LoadedAt;
            Set(state with { Mapping = mapping, LoadedAt = loadedAt }, cts, schema, mapping.ForeignKeys);
            return mapping;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return null; // superseded by a load
        }
    }

    /// <param name="useCache">Take the cached model if the build output is unchanged (connecting, link changed, new build).</param>
    /// <param name="buildChanged">Started by the watcher: the status bar says why the model reloads.</param>
    /// <param name="freshColumns">
    /// Read the columns of the schema again instead of taking those read before (WP-88, review): a reload, a new build or
    /// model file may come with a change of the database made outside the app. Not on connecting, which read the schema just now.
    /// </param>
    private Task LoadAsync(bool useCache, bool buildChanged, bool freshColumns)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_lifetime.IsCancellationRequested)
            {
                return Task.CompletedTask; // disposed: a late watcher event starts nothing
            }

            _loading?.Cancel();
            _loading = _reading = cts = new CancellationTokenSource();
        }

        // Entirely off the caller's thread: mapping a large model (hundreds of entities) must not stall the UI.
        return Task.Run(() => LoadAsync(useCache, buildChanged, freshColumns, cts));
    }

    /// <summary>Tests: called on the thread pool once a load has read the link, before it acts on it (to hold a load that a newer one supersedes).</summary>
    internal Action? LinkRead { get; set; }

    private async Task LoadAsync(bool useCache, bool buildChanged, bool freshColumns, CancellationTokenSource cts)
    {
        var link = CurrentLink;
        var modelFile = CurrentModelFile;
        var schema = _active.Schema;
        LinkRead?.Invoke();
        if (link is null && modelFile is null || schema is null || !_active.IsConnected)
        {
            Watch(null, null, cts);
            Set(ClrModelState.None, cts, schema, []); // unlinked: the model's relationships go too
            return;
        }

        // The build as it was when this load began: one that ends meanwhile is newer than what this load reads.
        var build = Volatile.Read(ref _lastBuild);
        if (build is not null && build.Link != link)
        {
            Interlocked.CompareExchange(ref _lastBuild, null, build);
        }

        var previous = State.Link == link && State.ModelFile == modelFile ? State.Mapping : null;
        var loadedAt = State.LoadedAt;
        using var measure = DbMeasure.Begin(DbAction.ModelLoad); // WP-86: what each step reads, and a tab says it waits for it
        var startedAt = _time.GetLocalNow();
        var steps = new DbSteps(measure);
        BuildOutput? output = null;
        var origin = modelFile is not null && State.ModelFile == modelFile ? State.Origin : null;

        // Progress: the step (also those the model host reports from its process) with its start, for the model page.
        void Report(string step)
        {
            steps.Start(step);
            Set(new ClrModelState(ClrModelPhase.Loading, link, link is null ? null : output ?? State.Output, previous, null, loadedAt,
                step, _time.GetLocalNow(), startedAt, BuildChanged: buildChanged, ModelFile: modelFile, Origin: origin), cts);
        }

        DateTimeOffset? cachedAt = null;

        // The schema holds the relationships of the model the state shows: a failed load keeps the previous model of the
        // same link (again its relationships), without one none – those of another model linked before went with it
        // (review of fix-clr-model-stale-load, V1).
        void Finish(ClrModelPhase phase, ClrModelMapping? mapping, ModelHostError? error, DateTimeOffset? at) =>
            Set(new ClrModelState(phase, link, output, mapping, error, at, Steps: steps.Finish(), CachedAt: cachedAt, ModelFile: modelFile,
                Origin: origin), cts, schema, mapping?.ForeignKeys ?? []);

        try
        {
            if (link is null)
            {
                Report(ClrModelText.StepReadModelFile);
                WatchFile(modelFile!, cts); // also while it is missing: a file copied there later loads
                var read = await ModelFile.ReadAsync(modelFile!, cts.Token);
                if (read is not { Model: { } fromFile, Origin: { } fileOrigin })
                {
                    Finish(ClrModelPhase.Failed, previous, new ModelHostError(ClrModelErrorKind.ModelFile, read.Error ?? ClrModelText.NoModelReturned), loadedAt);
                    return;
                }

                origin = fileOrigin;
                await MapAsync(fromFile);
                return;
            }

            Report(ClrModelText.StepFindBuild);
            try
            {
                output = BuildOutputLocator.Find(link);
            }
            finally
            {
                // Also without a build: the first one is noticed.
                Watch(link, output, cts);
            }

            if (build is not null && Loaded is { } loaded && !BuildFiles.Same(build.Files, loaded.Files))
            {
                Interlocked.CompareExchange(ref _lastBuild, null, build);
            }

            CachedModel? cached = null;
            if (useCache && _cache is not null)
            {
                Report(ClrModelText.StepCheckCache);
                cached = await _cache.TryLoadAsync(link, output, cts.Token);
            }

            // "Reload" and "Rebuild" (without the cache) read for themselves and wait for nobody.
            using var exporting = cached is null && useCache && _cache is not null
                ? await _cache.EnterAsync(link, () => Report(ClrModelText.StepWaitForExport), cts.Token)
                : null;
            if (exporting is not null)
            {
                cached = await _cache!.TryLoadAsync(link, output, cts.Token); // the one before may just have ended
            }

            ModelExport model;
            if (cached is not null)
            {
                model = cached.Model;
                cachedAt = cached.ExportedAt;
            }
            else
            {
                // Before the export: a build finishing during it must not get the old model as its own (R4a).
                var fingerprint = _cache?.Fingerprint(link, output);
                if (fingerprint is not null && exporting?.FailureOf(fingerprint) is { } failed)
                {
                    Finish(ClrModelPhase.Failed, previous, failed, loadedAt);
                    return;
                }

                exporting?.Started(); // whoever waits hears of this export only, not of one before it
                var result = await _runner.ReadModelAsync(link, output, cts.Token, new SyncProgress<string>(Report));
                var error = result.Model is null ? result.Error ?? new ModelHostError(ClrModelErrorKind.HostFailed, ClrModelText.NoModelReturned) : null;
                exporting?.Ended(fingerprint!, error);
                if (result.Model is not { } exported)
                {
                    Finish(ClrModelPhase.Failed, previous, error, loadedAt);
                    return;
                }

                model = exported;
                if (_cache is not null && fingerprint is not null)
                {
                    await _cache.SaveAsync(link, fingerprint, model, cts.Token);
                }
            }

            exporting?.Dispose(); // the others need the file only, not this connection's columns
            await MapAsync(model);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // superseded by a newer load or the connection ended
        }
        catch (ClrModelException ex)
        {
            Finish(ClrModelPhase.Failed, previous, ex.ToError(), loadedAt);
        }
        catch (DatabaseException ex)
        {
            Finish(ClrModelPhase.Failed, previous, new ModelHostError(ClrModelErrorKind.HostFailed, TextFormat.Format(ClrModelText.ColumnsNotRead, ex.Display)), loadedAt);
        }
        catch (Exception ex)
        {
            // Runs in the background (nobody awaits it): anything unexpected – a deps.json rewritten by a build running right
            // now, a truncated result file – must end in "Failed", never leave the state at "Loading".
            Finish(ClrModelPhase.Failed, previous, new ModelHostError(ClrModelErrorKind.HostFailed, TextFormat.Format(ClrModelText.ModelNotLoaded, ex.Message)), loadedAt);
        }

        async Task MapAsync(ModelExport model)
        {
            // A schema shown from the cache (WP-47) is being read again: mapping now would match the cached lists, and the
            // check's remap does nothing while this load runs – a new table would stay without entity (review WP-47).
            if (schema.IsChecking)
            {
                Report(ClrModelText.StepWaitForSchemaCheck);
                await schema.WhenCheckedAsync(cts.Token);
            }

            if (freshColumns)
            {
                schema.ForgetColumns();
            }

            var version = schema.ColumnsVersion;
            var mapping = (await ClrModelMapping.BuildAsync(model, schema, cts.Token, new SyncProgress<string>(Report))).Since(previous, schemaChanged: false);
            while (schema.ColumnsVersion != version)
            {
                // The schema was read again meanwhile (DDL, "Schema neu laden"), and its remap left the matching to this load,
                // which had taken the lists before (deep review 3.84.0 clr-model, MS13).
                version = schema.ColumnsVersion;
                mapping = (await ClrModelMapping.BuildAsync(model, schema, cts.Token, new SyncProgress<string>(Report))).Since(mapping, schemaChanged: true);
            }

            cts.Token.ThrowIfCancellationRequested();
            Finish(ClrModelPhase.Loaded, mapping, null, _time.GetLocalNow());
        }
    }

    /// <summary>
    /// The project's build waits for another build of the app (one at a time, review 3.54.0, A6) – "Build" said nothing
    /// about it and could not be stopped (review 3.70.0, A13).
    /// </summary>
    public bool WaitingForBuild { get; private set; }

    /// <summary>The project's own build runs (not a solution build of the code usage): only it can be cancelled here (code review of R9, finding 4).</summary>
    public bool IsBuildingProject => _building is not null;

    private CancellationTokenSource? _building;

    /// <summary>Stops the project's build, also while it waits for another one; its result is then null.</summary>
    public void CancelBuild()
    {
        try
        {
            _building?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // ended meanwhile
        }
    }

    /// <summary><c>dotnet build</c> of the linked project, then reads the model again if the build succeeded.</summary>
    public Task<DotNetRun?> BuildAsync() => BuildAsync((link, ct) =>
    {
        WaitingForBuild = true;
        Changed?.Invoke(); // the page shows that it waits (code review of R9, finding 3: set without telling, never shown)
        return _runner.BuildAsync(link, ct, onStart: () =>
        {
            WaitingForBuild = false;
            Changed?.Invoke();
        });
    }, ofProject: true);

    /// <summary>
    /// <c>dotnet build</c> of a solution with the linked project, in its configuration (code usage: projects not built). One
    /// build at a time with <see cref="BuildAsync()"/>; <see cref="LastBuild"/> stays the project's – the result is the
    /// caller's. The model is not read again here: if the build changed the linked project, the build output watcher does,
    /// like after a build in Visual Studio (review of the PR: a forced reload without the cache took up to 12 s more, and
    /// could not be cancelled).
    /// </summary>
    /// <param name="progress">How many of the solution's projects are built; may be called on any thread.</param>
    /// <param name="cancellationToken">Stops the build (<c>dotnet build</c> and its processes end); the result is then null.</param>
    public Task<DotNetRun?> BuildSolutionAsync(string solution, IProgress<SolutionBuildProgress>? progress, CancellationToken cancellationToken) =>
        BuildAsync((link, ct) => _runner.BuildSolutionAsync(solution, link.Configuration, progress, ct), ofProject: false, cancellationToken);

    /// <param name="ofProject">The project's own build: remembered as <see cref="LastBuild"/>, the model read again after it.</param>
    private async Task<DotNetRun?> BuildAsync(Func<ClrProjectLink, CancellationToken, Task<DotNetRun>> build, bool ofProject,
        CancellationToken cancellationToken = default)
    {
        if (CurrentLink is not { } link || IsBuilding)
        {
            return null;
        }

        IsBuilding = true;
        Changed?.Invoke();
        DotNetRun? run = null;
        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            if (ofProject)
            {
                _building = cancel;
            }

            run = await Task.Run(() => build(link, cancel.Token));
        }
        catch (OperationCanceledException)
        {
            return null; // closed or cancelled meanwhile
        }
        catch (Exception ex) when (ex is ClrModelException or IOException or System.ComponentModel.Win32Exception)
        {
            // A build past its time limit brings what it wrote up to then: where it hung (review 3.54.0, A19).
            run = new DotNetRun(-1, (ex as ClrModelException)?.Detail ?? ex.Message, ex.Message);
        }
        finally
        {
            if (ofProject)
            {
                _building = null;
                WaitingForBuild = false;
                if (run is not null && CurrentLink == link)
                {
                    Volatile.Write(ref _lastBuild, new FinishedBuild(run, link, await Task.Run(() => FilesOf(link))));
                }
            }

            IsBuilding = false;
            Changed?.Invoke();
        }

        if (ofProject && run.Succeeded)
        {
            await LoadAsync();
        }

        return run;
    }

    /// <summary>The files of the link's build output; none without one, or while it cannot be read.</summary>
    private static IReadOnlyDictionary<string, FileStamp> FilesOf(ClrProjectLink link)
    {
        try
        {
            return BuildFiles.List(Path.GetDirectoryName(BuildOutputLocator.Find(link, checkSources: false).DepsFile)!);
        }
        catch (Exception ex) when (ex is ClrModelException or IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, FileStamp>();
        }
    }

    public void Dispose()
    {
        _active.Changed -= OnConnectionChanged;
        _connections.Changed -= OnConnectionChanged;
        lock (_lock)
        {
            _lifetime.Cancel();
            // No load owns anything any more (R4a): one still finding the build output would otherwise start a watcher
            // after this – never disposed – and set the state of a closed connection.
            _loading?.Cancel();
            _loading = _reading = null;
        }

        Watch(null, null, owner: null);
    }

    /// <summary>
    /// Watches the folder the project's builds write to (<see cref="BuildOutputLocator.WatchedFolder"/>); remembers the files of
    /// the output being read to tell a real change from events without one. Null link: stops watching.
    /// </summary>
    /// <param name="owner">The load asking; a load superseded meanwhile changes nothing. Null: always (dispose).</param>
    private void Watch(ClrProjectLink? link, BuildOutput? output, CancellationTokenSource? owner)
    {
        var directory = link is null ? null : BuildOutputLocator.WatchedFolder(link, output);
        var depsOnly = link is not null && output is null;
        LoadedOutput? loaded = null;
        if (output is not null)
        {
            try
            {
                var deps = Path.GetFullPath(output.DepsFile);
                loaded = new LoadedOutput(deps, BuildFiles.List(Path.GetDirectoryName(deps)!));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a build deleting the folder right now: the next event reloads anyway
            }
        }

        Watch(directory, loaded, w => w.File is null && w.Directory == directory && w.DepsOnly == depsOnly,
            () => new BuildOutputWatcher(directory!, depsOnly, _buildQuiet, () => OnBuildOutputChanged(link!), _time), owner);
    }

    /// <summary>
    /// Keeps the current watcher if it is the <paramref name="same"/> and works, else puts a new one in its place – without one
    /// "Neu laden" and the console's own check still see a new build or file. Looking at the folder and starting to watch wait
    /// for a share that does not answer: not under the lock, which the UI thread takes when it disconnects or a link changes
    /// (deep review 3.84.0 clr-model, MS2).
    /// </summary>
    /// <param name="directory">Null: nothing is watched any more.</param>
    /// <param name="loaded">The build output read now (<see cref="_loaded"/>).</param>
    private void Watch(string? directory, LoadedOutput? loaded, Func<BuildOutputWatcher, bool> same, Func<BuildOutputWatcher> create,
        CancellationTokenSource? owner)
    {
        lock (_lock)
        {
            if (!Owns(owner))
            {
                return;
            }

            if (_watcher is { NeedsReplacing: false } current && same(current))
            {
                _loaded = loaded;
                return;
            }
        }

        BuildOutputWatcher? watcher = null;
        if (directory is not null)
        {
            LookingAtFolder?.Invoke(directory);
            if (Directory.Exists(directory))
            {
                try
                {
                    watcher = create();
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
                {
                    // it cannot be watched
                }
            }
        }

        BuildOutputWatcher? old;
        lock (_lock)
        {
            if (Owns(owner))
            {
                (old, _watcher, _loaded) = (_watcher, watcher, loaded);
            }
            else
            {
                old = watcher; // superseded meanwhile: the newer load has its own
            }
        }

        old?.Dispose();
    }

    /// <summary>Whether <paramref name="owner"/> is still the current load (under <see cref="_lock"/>); null, the end of the connection, always is.</summary>
    private bool Owns(CancellationTokenSource? owner) => owner is null || ReferenceEquals(_loading, owner);

    /// <summary>Tests: called with a folder before it is looked at, on the thread of the load (to hold it like a share that does not answer).</summary>
    internal Action<string>? LookingAtFolder { get; set; }

    /// <summary>
    /// Watches a linked model file (WP-64): a new export copied over it reloads the model. Its folder must exist; without
    /// one, "Neu laden" reads the file again.
    /// </summary>
    private void WatchFile(string path, CancellationTokenSource owner)
    {
        var full = Path.GetFullPath(path);
        Watch(Path.GetDirectoryName(full), null,
            w => w.File is not null && string.Equals(Path.Combine(w.Directory, w.File), full, StringComparison.OrdinalIgnoreCase),
            () => BuildOutputWatcher.ForFile(full, _buildQuiet, () => OnModelFileChanged(path), _time), owner);
    }

    /// <summary>The linked model file was replaced or changed: read it again.</summary>
    private void OnModelFileChanged(string path)
    {
        if (_active.IsConnected && CurrentLink is null && CurrentModelFile == path)
        {
            _ = LoadAsync(useCache: false, buildChanged: false, freshColumns: true);
        }
    }

    /// <summary>The watcher saw a finished build: reload the model (from the cache if the output is the same after all).</summary>
    private void OnBuildOutputChanged(ClrProjectLink link)
    {
        // Another DbContext of the same project keeps the watcher: the build is the same, only the link it was made for is not.
        if (!_active.IsConnected || CurrentLink is not { } current || current with { ContextType = link.ContextType } != link)
        {
            return;
        }

        BuildOutputWatcher? watcher;
        LoadedOutput? loaded;
        lock (_lock)
        {
            (watcher, loaded) = (_watcher, _loaded);
        }

        if (watcher is { DepsOnly: false } && loaded is not null)
        {
            try
            {
                // The same files, and no newer output beside them (another target framework).
                if (BuildFiles.Same(loaded.Files, BuildFiles.List(loaded.Directory))
                    && Path.GetFullPath(BuildOutputLocator.Find(link, checkSources: false).DepsFile) == loaded.DepsFile)
                {
                    if (watcher.NeedsReplacing)
                    {
                        _ = LoadAsync(useCache: true, buildChanged: false, freshColumns: false); // the same build, but nobody watches it any more
                    }

                    return; // touched, not changed (e.g. an up-to-date build)
                }
            }
            catch (Exception ex) when (ex is ClrModelException or IOException or UnauthorizedAccessException)
            {
                // changing right now, or no build any more: reload
            }
        }

        BuildOutputChanged?.Invoke();
        _ = LoadAsync(useCache: true, buildChanged: true, freshColumns: true);
    }

    /// <summary>Connected (to another profile), disconnected, or the link of the active profile changed.</summary>
    private void OnConnectionChanged()
    {
        var connected = _active.IsConnected ? _active.Profile?.Id : null;
        var link = connected is null ? null : CurrentLink;
        var modelFile = connected is null ? null : CurrentModelFile;
        if (connected != _profileId || link != State.Link || modelFile != State.ModelFile)
        {
            _profileId = connected;
            _ = LoadAsync(useCache: true, buildChanged: false, freshColumns: false);
        }
    }

    /// <param name="relationships">
    /// The model's relationships to put into <paramref name="schema"/> with the state – only while <paramref name="owner"/>
    /// is the current load: one superseded meanwhile took away those of the newer load (fix-clr-model-stale-load). Null:
    /// leaves them as they are.
    /// </param>
    private void Set(ClrModelState state, CancellationTokenSource owner, SchemaCache? schema = null, IReadOnlyList<ForeignKeyInfo>? relationships = null)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_loading, owner))
            {
                return; // a newer load owns the state
            }

            // Under the lock, so no newer load can take over between the check and this. SetForeignKeys takes only the
            // schema's own lock and calls nothing back: no other order of the two locks exists.
            if (relationships is not null)
            {
                schema?.SetForeignKeys(FkSource.ClrModel, relationships);
            }

            State = state;
            if (state.Phase != ClrModelPhase.Loading)
            {
                _reading = null;
            }
        }

        Changed?.Invoke();
    }
}
