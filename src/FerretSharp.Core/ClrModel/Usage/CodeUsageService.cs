using FerretSharp.Core.Connections;

namespace FerretSharp.Core.ClrModel;

public enum CodeUsagePhase
{
    /// <summary>No model loaded (no project linked, not connected, or still loading the first time).</summary>
    None,

    /// <summary>Not read yet: the index is built when a view needs it, not on connecting.</summary>
    NotBuilt,
    Building,
    Ready,
    Failed,
}

/// <param name="Result">The index; kept while a rebuild runs.</param>
/// <param name="BuiltAt">When <paramref name="Result"/> was built.</param>
public sealed record CodeUsageState(CodeUsagePhase Phase, CodeUsageResult? Result, DateTimeOffset? BuiltAt, string? Error)
{
    public static readonly CodeUsageState None = new(CodeUsagePhase.None, null, null, null);
}

/// <summary>
/// The code usage index of the active connection's linked solution (WP-40, ADR 0030), one per connection scope. Built on
/// demand – the first time a view needs it – and again when the model or an assembly of the solution changed since; a
/// rebuild reads only the changed assemblies (<see cref="CodeUsageBuilder"/> caches by MVID).
/// </summary>
public sealed class CodeUsageService : IDisposable
{
    private readonly ClrModelManager _models;
    private readonly ActiveConnection _active;
    private readonly ConnectionManager _connections;
    private readonly CodeUsageBuilder _builder;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();

    /// <summary>A build is shared by every view asking for it: it runs for the service's lifetime, not the first caller's.</summary>
    private readonly CancellationTokenSource _lifetime = new();
    private Task<CodeUsageResult?>? _building;

    /// <summary>The model <see cref="_building"/> reads the uses of.</summary>
    private ModelExport? _buildingFor;

    /// <summary>A build asked for while another ran (another solution, a newer model, "read again"): it follows the running one.</summary>
    private Task<CodeUsageResult?>? _rerun;
    private (string ProjectFile, IReadOnlyList<string> Solutions)? _solutions;
    private ModelExport? _seenModel;

    /// <summary>A solution chosen that could not be saved with the connection: it applies all the same, until the scope ends.</summary>
    private string? _chosen;

    public CodeUsageService(ClrModelManager models, ActiveConnection active, ConnectionManager connections, CodeUsageBuilder builder, TimeProvider? time = null)
    {
        _models = models;
        _active = active;
        _connections = connections;
        _builder = builder;
        _time = time ?? TimeProvider.System;
        _models.Changed += OnModelChanged;
        OnModelChanged();
    }

    /// <summary>May fire on a background thread.</summary>
    public event Action? Changed;

    public CodeUsageState State { get; private set; } = CodeUsageState.None;

    /// <summary>The active connection's profile as currently saved.</summary>
    private ConnectionProfile? Profile =>
        _active.Profile is { } profile ? _connections.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile : null;

    /// <summary>
    /// The solutions containing the linked project (several: the user chooses), as found by the last build or check; empty
    /// before. Reads nothing: views render it (review of WP-40, no file system on the render thread).
    /// </summary>
    public IReadOnlyList<string> Solutions
    {
        get
        {
            lock (_lock)
            {
                return _solutions is { } known && known.ProjectFile == _models.State.Link?.ProjectFile ? known.Solutions : [];
            }
        }
    }

    /// <summary>The solution read: the one chosen for the connection if it still contains the project, else the first found.</summary>
    public string? Solution
    {
        get
        {
            var solutions = Solutions;
            return (_chosen ?? Profile?.CodeSolution) is { } chosen && solutions.Contains(chosen, StringComparer.OrdinalIgnoreCase)
                ? chosen
                : solutions.FirstOrDefault();
        }
    }

    /// <summary>
    /// The index for the current model and builds; builds it if missing or outdated. Null without a model. Cancelling stops
    /// the wait, not a build other views may wait for too.
    /// </summary>
    public Task<CodeUsageResult?> EnsureAsync(CancellationToken cancellationToken) =>
        Task.Run(() => GetAsync(force: false), CancellationToken.None).WaitAsync(cancellationToken); // the check reads the file system

    /// <summary>Reads the solution again (new projects, a moved solution), the cache still serving unchanged assemblies.</summary>
    public Task<CodeUsageResult?> RefreshAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _solutions = null;
        }

        return Task.Run(() => GetAsync(force: true), CancellationToken.None).WaitAsync(cancellationToken);
    }

    /// <summary>Reads another solution from now on and remembers it for the connection.</summary>
    /// <returns>
    /// Why it could not be remembered (the connections' file locked or unreadable, an older profile the validation refuses);
    /// null if it was. Read from now on either way (review 3.44.0, A22: the error ended the whole tab).
    /// </returns>
    public async Task<string?> SelectSolutionAsync(string solution, CancellationToken cancellationToken)
    {
        _chosen = solution;
        string? notSaved = null;
        if (Profile is { } profile)
        {
            try
            {
                await _connections.SetCodeSolutionAsync(profile.Id, solution, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                notSaved = ex.Message;
            }
        }

        await Task.Run(() => GetAsync(force: true), CancellationToken.None).WaitAsync(cancellationToken);
        return notSaved;
    }

    /// <summary>The running build of the solution, stopped through it; null while none runs. With the flag, under the lock.</summary>
    private CancellationTokenSource? _solutionBuild;

    private bool _cancellingSolutionBuild;

    /// <summary>The solution is being built (<see cref="BuildSolutionAsync"/>).</summary>
    public bool IsBuildingSolution
    {
        get
        {
            lock (_lock)
            {
                return _solutionBuild is not null;
            }
        }
    }

    /// <summary>The running build of the solution was asked to stop (<see cref="CancelSolutionBuild"/>).</summary>
    public bool IsCancellingSolutionBuild
    {
        get
        {
            lock (_lock)
            {
                return _cancellingSolutionBuild;
            }
        }
    }

    private SolutionBuildProgress? _buildProgress;

    /// <summary>How far the running build of the solution has come; null while none runs.</summary>
    public SolutionBuildProgress? BuildProgress
    {
        get
        {
            lock (_lock)
            {
                return _buildProgress;
            }
        }
    }

    /// <summary>Output of the last <see cref="BuildSolutionAsync"/> of this connection; null before and after a cancelled one.</summary>
    /// <remarks>A failed one is over once its projects were built elsewhere (Visual Studio) or another project is linked.</remarks>
    public DotNetRun? LastSolutionBuild { get; private set; }

    /// <summary>The link <see cref="LastSolutionBuild"/> was built for, and when it ended.</summary>
    private (ClrProjectLink? Link, DateTime EndedAtUtc) _lastBuild;

    /// <summary>The last build of the solution was cancelled.</summary>
    public bool SolutionBuildCancelled { get; private set; }

    /// <summary>
    /// <c>dotnet build</c> of the solution read, so projects not built (which leave "unused" uncertain) are read too; then
    /// the index again, also after a failed or cancelled build (the projects that did build are read, the cache serves the
    /// others).
    /// </summary>
    /// <param name="cancellationToken">Stops waiting for the index afterwards, not the build (<see cref="CancelSolutionBuild"/>).</param>
    /// <returns>The build; null if cancelled, without a solution, or while another build of the linked project runs.</returns>
    public async Task<DotNetRun?> BuildSolutionAsync(CancellationToken cancellationToken)
    {
        if (Solution is not { } solution)
        {
            return null;
        }

        using var stop = new CancellationTokenSource();
        lock (_lock)
        {
            if (_solutionBuild is not null)
            {
                return null;
            }

            // Set and cleared together, under the lock: a cancel between the build's end and its clean-up left the flag set
            // for good – later builds showed "cancelling" and could not be cancelled (review of the PR).
            (_solutionBuild, _cancellingSolutionBuild, _buildProgress) = (stop, false, null);
        }

        (LastSolutionBuild, SolutionBuildCancelled) = (null, false);
        var link = _models.State.Link;
        Changed?.Invoke();
        DotNetRun? run;
        try
        {
            // Reports of this build only: the output of dotnet build may still be read while the next one starts.
            var progress = new SyncProgress<SolutionBuildProgress>(value =>
            {
                lock (_lock)
                {
                    if (_solutionBuild != stop)
                    {
                        return;
                    }

                    _buildProgress = value;
                }

                Changed?.Invoke();
            });
            run = await _models.BuildSolutionAsync(solution, progress, stop.Token);
            lock (_lock)
            {
                if (_models.State.Link == link) // another project linked meanwhile: nothing to say about it
                {
                    (LastSolutionBuild, _lastBuild) = (run, (link, _time.GetUtcNow().UtcDateTime));
                    SolutionBuildCancelled = run is null && stop.IsCancellationRequested;
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                (_solutionBuild, _cancellingSolutionBuild, _buildProgress) = (null, false, null);
            }

            Changed?.Invoke();
        }

        if (run is not null || stop.IsCancellationRequested)
        {
            await EnsureAsync(cancellationToken);
        }

        return run;
    }

    /// <summary>
    /// Stops a running build of the solution: <c>dotnet build</c> and its processes end, the index is read again. Ending the
    /// process tree walks every process of the system, so it runs on the pool, not on the caller's (the UI's) thread.
    /// </summary>
    public void CancelSolutionBuild()
    {
        CancellationTokenSource stop;
        lock (_lock)
        {
            if (_solutionBuild is null || _cancellingSolutionBuild)
            {
                return;
            }

            (stop, _cancellingSolutionBuild) = (_solutionBuild, true);
        }

        Changed?.Invoke();
        _ = Task.Run(() =>
        {
            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // the build ended meanwhile
            }
        });
    }

    private Task<CodeUsageResult?> GetAsync(bool force)
    {
        ClrProjectLink link;
        ModelExport model;
        CodeUsageResult? current;
        lock (_lock)
        {
            if (_building is { IsCompleted: false } running)
            {
                return Join(running, force);
            }

            if (_lifetime.IsCancellationRequested || _models.State.Link is not { } linked || _models.Mapping?.Model is not { } loaded)
            {
                return Task.FromResult<CodeUsageResult?>(null);
            }

            (link, model, current) = (linked, loaded, State.Result);
        }

        // Outside the lock: the check reads the file system.
        if (!force && current is not null && IsCurrent(current, model, link))
        {
            return Task.FromResult<CodeUsageResult?>(current);
        }

        lock (_lock)
        {
            if (_building is { IsCompleted: false } running)
            {
                return Join(running, force);
            }

            if (_lifetime.IsCancellationRequested)
            {
                return Task.FromResult<CodeUsageResult?>(null);
            }

            _buildingFor = model;
            return _building = BuildAsync(link, model, _lifetime.Token);
        }
    }

    /// <summary>
    /// The running build, or one after it if that will not do: forced – another solution, a moved one (review 3.44.0, A4: the
    /// view showed solution B in its list and the uses of A) –, or the running one reads for the model before (deep review
    /// 3.84.0 clr-model, MS5). Under the lock.
    /// </summary>
    private Task<CodeUsageResult?> Join(Task<CodeUsageResult?> running, bool force) =>
        force || !ReferenceEquals(_buildingFor, _models.Mapping?.Model) ? _rerun ??= RerunAfterAsync(running) : running;

    private async Task<CodeUsageResult?> RerunAfterAsync(Task<CodeUsageResult?> running)
    {
        await running; // never faults: BuildAsync ends in Failed or null
        lock (_lock)
        {
            _rerun = null;
        }

        return await GetAsync(force: true);
    }

    private async Task<CodeUsageResult?> BuildAsync(ClrProjectLink link, ModelExport model, CancellationToken cancellationToken)
    {
        await Task.Yield(); // leave the lock (and the caller's thread) before reading anything
        Update(s => s with { Phase = CodeUsagePhase.Building, Error = null });
        try
        {
            var result = await Task.Run(() =>
            {
                FindSolutions(link);
                return _builder.BuildAsync(link, Solution, model, cancellationToken);
            }, cancellationToken);

            var ofLink = true;
            Update(_ =>
            {
                var models = _models.State;
                if (models.Link != link)
                {
                    // Another project is linked now, or none: this result is not of it (deep review 3.84.0 clr-model, MS5).
                    ofLink = false;
                    return models.Mapping is null ? CodeUsageState.None : new CodeUsageState(CodeUsagePhase.NotBuilt, null, null, null);
                }

                if (LastSolutionBuild is { Succeeded: false } && result.Missing.Count == 0 && result.Stale.Count == 0
                    && result.Projects.Any(p => p.Build?.BuiltAtUtc > _lastBuild.EndedAtUtc))
                {
                    LastSolutionBuild = null; // built elsewhere since (MS7)
                }

                // The model changed while it ran (a build of the project), or another solution was chosen: the result is kept
                // but out of date, so views showing it build it again (review of WP-40: it ended as Ready, and nothing rebuilt it).
                var outdated = !ReferenceEquals(models.Mapping?.Model, model)
                               || !string.Equals(result.Solution, Solution, StringComparison.OrdinalIgnoreCase);
                return new CodeUsageState(outdated ? CodeUsagePhase.NotBuilt : CodeUsagePhase.Ready, result, _time.GetLocalNow(), null);
            });
            return ofLink ? result : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null; // the connection closed
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never left at Building: views would wait for ever, and the fault would reach every tab waiting for it.
            Update(s => s with { Phase = CodeUsagePhase.Failed, Error = ex.Message });
            return null;
        }
    }

    /// <summary>The solutions containing the linked project, read once per link (again after "Neu einlesen").</summary>
    private IReadOnlyList<string> FindSolutions(ClrProjectLink link)
    {
        lock (_lock)
        {
            if (_solutions is { } known && known.ProjectFile == link.ProjectFile)
            {
                return known.Solutions;
            }
        }

        var found = SolutionFile.Find(link.ProjectFile);
        lock (_lock)
        {
            _solutions = (link.ProjectFile, found);
        }

        return found;
    }

    /// <summary>Built from this model and the solution as chosen now, and no assembly of it changed (or appeared) since.</summary>
    private bool IsCurrent(CodeUsageResult result, ModelExport model, ClrProjectLink link)
    {
        try
        {
            FindSolutions(link);
            return ReferenceEquals(result.Index.Model, model)
                   && string.Equals(result.Solution, Solution, StringComparison.OrdinalIgnoreCase)
                   && result.Projects.All(p => p.Build switch
                   {
                       { Assembly: { } assembly, BuiltAtUtc: { } builtAt } => File.Exists(assembly) && File.GetLastWriteTimeUtc(assembly) == builtAt,
                       { } => !BuildOutputLocator.FindAssembly(p.ProjectFile, link.Configuration).IsBuilt,
                       null => true,
                   });
        }
        catch (Exception)
        {
            return false; // whatever is odd about a project file now: building the index says it
        }
    }

    private void OnModelChanged()
    {
        lock (_lock)
        {
            var models = _models.State;
            var model = models.Mapping?.Model;
            if (models.Link != _lastBuild.Link)
            {
                (LastSolutionBuild, SolutionBuildCancelled) = (null, false); // of another project (deep review 3.84.0 clr-model, MS7)
            }

            if (ReferenceEquals(model, _seenModel))
            {
                return;
            }

            _seenModel = model;

            // A new model: the index (kept meanwhile) is out of date; views showing it build it again.
            State = model is null
                ? CodeUsageState.None
                : State with { Phase = State.Phase is CodeUsagePhase.Building ? CodeUsagePhase.Building : CodeUsagePhase.NotBuilt };
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// One step from state to state: the end of a build and a new model come on two threads, and read, changed and written
    /// without the lock the later one undid the other – "ready" with the index of the model before, or "building" for good
    /// (deep review 3.84.0 clr-model, MS15).
    /// </summary>
    private void Update(Func<CodeUsageState, CodeUsageState> change)
    {
        lock (_lock)
        {
            State = change(State);
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        _models.Changed -= OnModelChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
