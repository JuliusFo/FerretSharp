using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>How far a side of the comparison is: its step while loading, then its snapshot or why there is none.</summary>
public sealed class SideState(CompareSide side)
{
    public CompareSide Side { get; } = side;

    public bool Loading { get; set; }

    /// <summary>The run that loads this side: one cancelled before it no longer reports here (review 3.83.0, A4).</summary>
    internal object? Run { get; set; }

    /// <summary>The step while loading (<c>Verbinde</c>, <c>Spalten</c> …).</summary>
    public string? Step { get; set; }

    public SchemaSnapshot? Snapshot { get; set; }

    public DatabaseException? Error { get; set; }

    public bool NeedsPassword { get; set; }

    /// <summary>The profile the snapshot was read with: a run must meet the same database (review 3.83.0 schema-compare-audit, A3).</summary>
    public ConnectionProfile? ReadWith { get; set; }

    /// <summary>
    /// How the last run on this side ended, if not well: it stays with the side when the dialog goes – a connection lost during
    /// the run took both the matrix and what had run with it (review 3.83.0 schema-compare-audit, A20).
    /// </summary>
    public DdlRunResult? LastRun { get; set; }
}

/// <summary>Why the proposal must not run on its target as it is (<see cref="SchemaCompareService.MismatchOf"/>).</summary>
public enum CompareMismatch
{
    None,

    /// <summary>The saved connection leads elsewhere than when the side was read: compare again.</summary>
    ProfileChanged,

    /// <summary>The open connection was made before the change and still leads elsewhere: connect it again.</summary>
    OpenElsewhere,
}

/// <summary>The header's box of the matrix (<see cref="SchemaCompareService.Header"/>).</summary>
/// <param name="Matches">Rows of the filters and the search that can be chosen.</param>
/// <param name="Checked">All matches chosen.</param>
/// <param name="Partly">Shown as partly checked: some matches chosen, or objects waiting.</param>
/// <param name="Enabled">A match can be chosen or an object waits.</param>
/// <param name="Next">What a click does: true chooses the matches, false takes them and the waiting objects out.</param>
/// <param name="Title">The tooltip; null when the box is disabled.</param>
public sealed record HeaderChoice(IReadOnlyList<CompareRow> Matches, bool Checked, bool Partly, bool Enabled, bool Next, string? Title);

/// <summary>
/// The open DDL proposal dialog (WP-83): which sides it aligns – indexes into <see cref="SchemaCompareService.Sides"/>, not
/// into the matrix, whose columns shift when a side fails – and whether the user asked to run it on the target.
/// </summary>
/// <param name="Run">"Run" was asked for: the dialog shows the run panel once the target is connected (shown or in the background).</param>
/// <param name="Failed">How the last run on the target failed; shown in the run panel until it runs again.</param>
/// <param name="Window">The window that opened it; another one with the page open does not show it (review 3.83.0 schema-compare-audit, A56).</param>
public sealed record DdlChoice(int Reference, int Target, bool Run = false, DdlRunResult? Failed = null, object? Window = null);

/// <summary>
/// The schema comparison page's state (WP-20), kept while the user visits other pages: the comparison being edited,
/// its sides with their snapshots, the matrix and the saved comparisons. Snapshots stay until the sides change or the
/// user compares again; changing the reference or the column order only recomputes the matrix.
/// </summary>
public sealed class SchemaCompareService(
    ComparisonStore store, SchemaCompareLoader loader, ConnectionManager connections, AppSettingsService settings, ILogger<SchemaCompareService> logger)
{
    /// <summary>The reads under way: a comparison of all sides, or single sides read again after a run, each on its own.</summary>
    private readonly List<Reading> _readings = [];

    private sealed record Reading(CancellationTokenSource Cancellation, IReadOnlyList<SideState> Sides);

    private bool _loaded;

    /// <summary>All sides were read, but no matrix took the choice down to what still differs yet (<see cref="RecomputeAsync"/>).</summary>
    private bool _trim;

    /// <summary>Counts matrix computations; a computation whose number is no longer the latest drops its result.</summary>
    private int _matrix;

    /// <summary>Raised on every change; may fire on a background thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<SavedComparison> Saved { get; private set; } = [];

    /// <summary>Why the saved comparisons could not be read or written; null if fine.</summary>
    public string? StoreError { get; private set; }

    /// <summary>The comparison on the page; its <see cref="SavedComparison.Id"/> is in <see cref="Saved"/> once saved.</summary>
    public SavedComparison Current { get; private set; } = NewComparison();

    public bool IsSaved => Saved.Any(s => s.Id == Current.Id);

    public IReadOnlyList<SideState> Sides { get; private set; } = [];

    public bool Loading => _readings.Count > 0;

    /// <summary>The matrix over the loaded sides; null before comparing or while fewer than one side is loaded.</summary>
    public SchemaComparison? Result { get; private set; }

    /// <summary>Indexes into <see cref="Sides"/> of the matrix columns (sides that failed are left out).</summary>
    public IReadOnlyList<int> ResultSides { get; private set; } = [];

    private readonly HashSet<string> _chosen = new(StringComparer.Ordinal);

    /// <summary>
    /// Keys of the objects chosen in the matrix for the DDL proposal: none at first, kept while filters hide them and over
    /// a new comparison of the same sides (objects no longer there or alike everywhere drop out once all sides loaded),
    /// not saved. What counts for the matrix is <see cref="IsChosen"/>.
    /// </summary>
    public IReadOnlySet<string> Chosen => _chosen;

    /// <summary>The chosen objects of the matrix in its order; what the DDL proposal covers.</summary>
    public IReadOnlyList<CompareRow> ChosenRows => Result is { } result ? result.Objects.Where(IsChosen).ToList() : [];

    /// <summary>Only an object that differs somewhere can be chosen: one alike on all sides never gets a step.</summary>
    public static bool CanChoose(CompareRow row) => row.HasDifferences;

    /// <summary>Chosen and differing in this matrix; a key that is alike here (a side missing, column order off) waits.</summary>
    public bool IsChosen(CompareRow row) => CanChoose(row) && _chosen.Contains(row.Key);

    /// <summary>Chooses objects for the DDL proposal or takes them out; rows that cannot be chosen are left alone.</summary>
    public void Choose(IEnumerable<CompareRow> rows, bool on)
    {
        foreach (var row in rows.Where(CanChoose))
        {
            if (on)
            {
                _chosen.Add(row.Key);
            }
            else
            {
                _chosen.Remove(row.Key);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Chosen objects that only wait: alike in this matrix (a side missing, column order off) or not in it. They have no
    /// box of their own; they count again once they differ.
    /// </summary>
    public int Waiting => Result is { } result ? _chosen.Count - result.Objects.Count(IsChosen) : 0;

    /// <summary>
    /// The header's box over the rows the filters and the search let through (also behind "Show more"). Usable while a
    /// match can be chosen or an object waits; with only waiting objects left a click takes them out – in a comparison of
    /// two sides whose target failed nothing differs, and they would come back unasked (review).
    /// </summary>
    public HeaderChoice Header(IReadOnlyList<CompareRow> visible)
    {
        var matches = visible.Where(CanChoose).ToList();
        var chosen = matches.Count(IsChosen);
        var waiting = Waiting;
        var all = matches.Count > 0 && chosen == matches.Count;
        var next = !all && matches.Count > 0;
        string? title = (matches.Count, waiting, next) switch
        {
            (0, 0, _) => null,
            (_, _, true) => TextFormat.Plural(matches.Count, CompareViewText.Compare_ChooseShownOne, CompareViewText.Compare_ChooseShownOther),
            (0, _, false) => TextFormat.Plural(waiting, CompareViewText.Compare_UnchooseWaitingOne, CompareViewText.Compare_UnchooseWaitingOther),
            (_, 0, false) => TextFormat.Plural(matches.Count, CompareViewText.Compare_UnchooseShownOne, CompareViewText.Compare_UnchooseShownOther),
            _ => TextFormat.Format(CompareViewText.Compare_UnchooseShownAndWaiting,
                TextFormat.Plural(matches.Count, CompareViewText.Compare_MatchesOne, CompareViewText.Compare_MatchesOther),
                TextFormat.Plural(waiting, CompareViewText.Compare_WaitingObjectsOne, CompareViewText.Compare_WaitingObjectsOther)),
        };
        return new HeaderChoice(matches, all, !all && (chosen > 0 || waiting > 0), matches.Count > 0 || waiting > 0, next, title);
    }

    /// <summary>
    /// The header's box: chooses the matches, or takes them out together with the objects that only wait (<see cref="Waiting"/>)
    /// – those would come back unasked once all sides load again (review).
    /// </summary>
    public void ChooseAll(IReadOnlyList<CompareRow> matches, bool on)
    {
        if (!on && Result is { } result)
        {
            var differing = result.Objects.Where(CanChoose).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
            _chosen.RemoveWhere(key => !differing.Contains(key));
        }

        Choose(matches, on);
    }

    // WP-83: what the page shows of the matrix lives here, not in the page – the page is built anew on every switch of the
    // shown connection (keyed on it, like every page), and "Run" in the DDL dialog switches to the target connection.

    /// <summary>Objects rendered at first and added per click: a matrix of thousands of rows froze the window while rendering.</summary>
    public const int RowsPerStep = 300;

    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private (SchemaComparison Result, bool OnlyDifferences, IReadOnlyList<CompareKind>? Kinds, string Search, IReadOnlyList<CompareRow> Rows)? _visible;

    /// <summary>The search over the object names; kept over a new comparison of the same sides, cleared by New and Open.</summary>
    public string Search { get; set; } = "";

    /// <summary>How many of the <see cref="Visible"/> objects the page renders; back to the first step with every new selection.</summary>
    public int ShownRows { get; private set; } = RowsPerStep;

    public void ShowMore() => ShownRows += RowsPerStep;

    /// <summary>The object row is opened to its columns, constraints and indexes.</summary>
    public bool IsOpen(string key) => _open.Contains(key);

    public void Toggle(string key)
    {
        if (!_open.Remove(key))
        {
            _open.Add(key);
        }
    }

    /// <summary>
    /// The objects the filters and the search let through, computed once per change of them rather than on every render
    /// (a click on a row rendered the page, which filtered all objects twice). A new selection starts with the first rows.
    /// </summary>
    public IReadOnlyList<CompareRow> Visible()
    {
        if (Result is not { } result)
        {
            return [];
        }

        var (only, kinds) = (Current.OnlyDifferences, Current.Kinds);
        if (_visible is { } known && ReferenceEquals(known.Result, result) && known.OnlyDifferences == only && ReferenceEquals(known.Kinds, kinds) && known.Search == Search)
        {
            return known.Rows;
        }

        var search = new TextSearch(Search);
        var rows = result.Objects.Where(row => CompareExport.Shown(row, only, kinds) && search.Matches(row.Name)).ToList();
        _visible = (result, only, kinds, Search, rows);
        ShownRows = RowsPerStep;
        return rows;
    }

    /// <summary>The DDL proposal dialog while it is open; closed when the matrix goes (other sides, comparing again).</summary>
    public DdlChoice? Ddl { get; private set; }

    /// <summary>Opens the DDL dialog in <paramref name="window"/>: the comparison's reference, aligning the first other side to it.</summary>
    public void OpenDdl(object? window = null)
    {
        if (DdlRunning)
        {
            return;
        }

        Ddl = DefaultDdl() is { } ddl ? ddl with { Window = window } : null;
        Changed?.Invoke();
    }

    /// <summary>The run on the target: its statement, how long, cancelling it. Outlives the panel, which is built anew with the page.</summary>
    public DdlRunState Run { get; } = new();

    /// <summary>The label of the side the run is on, as it was when it started.</summary>
    public string? RunLabel { get; private set; }

    /// <summary>The connection of the side the run is on.</summary>
    public Guid RunConnection { get; private set; }

    /// <summary>
    /// Whether the proposal, made from what the side was read with, meets the same database on <paramref name="open"/> – the
    /// connection as it is open (null: not connected, the saved profile will be used).
    /// </summary>
    public CompareMismatch MismatchOf(int side, ConnectionProfile? open)
    {
        if (side < 0 || side >= Sides.Count || Sides[side] is not { ReadWith: { } read } state)
        {
            return CompareMismatch.None;
        }

        var saved = connections.Profiles.FirstOrDefault(p => p.Id == state.Side.ConnectionId);
        return saved is not null && (!read.SameDatabase(saved) || state.Side.OwnerFor(saved) != state.Side.OwnerFor(read)) ? CompareMismatch.ProfileChanged
            : open is not null && !read.SameDatabase(open) ? CompareMismatch.OpenElsewhere
            : CompareMismatch.None;
    }

    /// <summary>
    /// What the confirmation repeats: every warning of a step that runs, each once with how often. Only the ones of risky steps
    /// were there: that a replaced view loses its INSTEAD OF triggers stood in the script alone (review 3.83.0
    /// schema-compare-audit, A9).
    /// </summary>
    public static IReadOnlyList<string> RunNotes(DdlProposal proposal, IEnumerable<FerretSharp.Core.Ddl.DdlStep> steps) =>
        [.. proposal.TargetNote is { } partial ? [partial] : Array.Empty<string>(), .. steps.Where(s => s.IsExecutable && s.Warning is not null).SelectMany(s => s.Warning!.Split('\n')).GroupBy(w => w, StringComparer.Ordinal)
            .Select(g => g.Count() == 1 ? g.Key : TextFormat.Format(CompareViewText.CompareDdl_NoteTimes, g.Key, g.Count()))];

    /// <summary>The comparison's reference (or the first side) and the first other side; null below two columns.</summary>
    private DdlChoice? DefaultDdl()
    {
        if (ResultSides.Count < 2)
        {
            return null;
        }

        var reference = Result?.Options.Reference ?? 0;
        return new DdlChoice(ResultSides[reference], ResultSides[reference == 0 ? 1 : 0]);
    }

    /// <summary>Closes the dialog – not while its DDL runs: the run's progress, cancel and failure live in it (review WP-83).</summary>
    public void CloseDdl()
    {
        if (DdlRunning)
        {
            return;
        }

        Ddl = null;
        Changed?.Invoke();
    }

    /// <summary>A new matrix waits for the end of the run.</summary>
    private bool _held;

    /// <summary>The side a run started on; read again when it ends, also if the dialog is gone by then.</summary>
    private int? _runTarget;

    /// <summary>
    /// The dialog's DDL is running on its target: the dialog stays open, its sides and other ways out are locked. So is the page in
    /// every other window: comparing anew there took progress and "Cancel" from the run, other sides also its place in the
    /// question before quitting (code review of R19, 4).
    /// </summary>
    public bool DdlRunning { get; private set; }

    /// <summary>The run panel started (true) or ended (false) its statements, however it ended.</summary>
    public void SetRunning(bool running)
    {
        if (running && Ddl is { } ddl)
        {
            _runTarget = ddl.Target;
            (RunLabel, RunConnection) = (LabelOf(ddl.Target), Sides[ddl.Target].Side.ConnectionId);
            Sides[ddl.Target].LastRun = null;
        }

        DdlRunning = running && _runTarget is not null;
        Changed?.Invoke();
        if (!running && _held)
        {
            _ = ReleaseAsync(); // the run ended without a result: an unexpected error
        }
    }

    /// <summary>The matrix that waited for the end of a run (<see cref="RecomputeAsync"/>).</summary>
    private async Task ReleaseAsync()
    {
        await RecomputeAsync(afterRead: true);
        Changed?.Invoke();
    }

    /// <summary>
    /// The dialog's sides as columns of the matrix. A side that is no longer a column (it failed when read again) falls back
    /// to the comparison's reference and the first other side, as when the dialog opens.
    /// </summary>
    public (int Reference, int Target) DdlColumns()
    {
        var reference = Ddl is { } ddl ? ColumnOf(ddl.Reference) : -1;
        var target = Ddl is { } choice ? ColumnOf(choice.Target) : -1;
        if (reference < 0)
        {
            reference = Result?.Options.Reference ?? 0;
        }

        if (target < 0 || target == reference)
        {
            target = reference == 0 ? 1 : 0;
        }

        return (reference, target);
    }

    /// <summary>The matrix column of a side; -1 if it is not one (it failed to load).</summary>
    private int ColumnOf(int side) => ResultSides.ToList().IndexOf(side);

    /// <summary>Another pair in the dialog (columns of the matrix); a run asked for or failed belongs to the old target.</summary>
    public void SetDdlColumns(int reference, int target)
    {
        if (Ddl is null || reference == target || reference >= ResultSides.Count || target >= ResultSides.Count)
        {
            return;
        }

        Ddl = new DdlChoice(ResultSides[reference], ResultSides[target], Window: Ddl.Window);
        Changed?.Invoke();
    }

    /// <summary>"Run" asked for (true) or the run panel closed (false) – not while it runs (review WP-83: a second run could start).</summary>
    public void RequestRun(bool on)
    {
        if (Ddl is { } ddl && (on || !DdlRunning))
        {
            Ddl = ddl with { Run = on, Failed = on ? ddl.Failed : null };
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// A run on the target ended: if a statement ran, or may have run (cancelled or cut off on its way; review 3.83.0
    /// schema-compare-audit, A21), the target is read again – the matrix and the proposal show what is left, objects now alike
    /// drop out of the choice. So is every other side that shows the same schema. A failure keeps the run panel with it; success
    /// closes the panel.
    /// </summary>
    public async Task RanAsync(DdlRunResult result)
    {
        var target = _runTarget ?? Ddl?.Target;
        Run.End(); // the statements are through: another target need not wait until this one is read again (code review of R19, 5)
        (_runTarget, DdlRunning) = (null, false);
        if (Ddl is { } ddl && ddl.Target == target)
        {
            Ddl = ddl with { Run = !result.Succeeded, Failed = result.Succeeded ? null : result };
        }

        if (target is { } ran && ran < Sides.Count)
        {
            Sides[ran].LastRun = result.Succeeded ? null : result;
        }

        Changed?.Invoke();
        if (target is { } side && side < Sides.Count && (result.Ran.Count > 0 || result.Uncertain))
        {
            await Task.WhenAll(Enumerable.Range(0, Sides.Count).Where(other => other == side || SameSchema(Sides[other], Sides[side])).Select(CompareSideAsync).ToList());
        }
        else if (_held)
        {
            await ReleaseAsync();
        }
    }

    /// <summary>Two connections may lead to the same schema: its owner and a user who reads it (A56).</summary>
    private static bool SameSchema(SideState a, SideState b) =>
        a is { Snapshot: { } one, ReadWith: { } with } && b is { Snapshot: { } other, ReadWith: { } otherWith } && one.Owner == other.Owner && with.Address == otherWith.Address;

    private static SavedComparison NewComparison() => new(Guid.NewGuid(), "", [new CompareSide(Guid.Empty), new CompareSide(Guid.Empty)]);

    /// <summary>
    /// Reads the saved comparisons once they could be read; a file that could not be read is reported and read again on the
    /// next visit or save – never overwritten (review 3.40.0, ST-8: the next save replaced all saved comparisons with the
    /// new one, as the filter presets never did).
    /// </summary>
    public async Task EnsureLoadedAsync()
    {
        if (!_loaded)
        {
            await ReadAsync();
        }

        if (Sides.Count == 0)
        {
            ResetSides();
        }

        Changed?.Invoke();
    }

    /// <summary>Reads the file; <see cref="StoreError"/> says why not.</summary>
    private async Task ReadAsync()
    {
        try
        {
            Saved = await store.LoadAsync(CancellationToken.None);
            _loaded = true;
            StoreError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreError = ex.Message;
        }
    }

    /// <summary>
    /// The label of a side for headers and the export: <c>Kunde A › ERP Test · ERP</c> – with the group, so two groups'
    /// connections of the same name stay apart.
    /// </summary>
    public string Label(CompareSide side) =>
        connections.Profiles.FirstOrDefault(p => p.Id == side.ConnectionId) is { } profile
            ? $"{ConnectionLabel.Of(profile, settings.Current)} · {side.OwnerFor(profile)}"
            : CompareViewText.Compare_MissingConnection;

    /// <summary>The label of a side with the schema that was read: the profile's may have changed since (review 3.83.0 schema-compare-audit, A3).</summary>
    public string LabelOf(int side) =>
        Sides[side] is { Snapshot: { } snapshot } state && connections.Profiles.FirstOrDefault(p => p.Id == state.Side.ConnectionId) is { } profile
            ? $"{ConnectionLabel.Of(profile, settings.Current)} · {snapshot.Owner}"
            : Label(Sides[side].Side);

    /// <summary>
    /// The connections to choose a side from, in the order of the switcher: by group in the user's order (WP-66; none:
    /// alphabetical, no group last), kind, name.
    /// </summary>
    public IReadOnlyList<ConnectionProfile> ChoicesIn(IReadOnlyList<string>? order) => ConnectionSearch.InListOrder(connections.Profiles, order, connections.Environments);

    /// <summary>A connection in the side's list: <c>Kunde A › ERP Test</c>.</summary>
    public string ChoiceLabel(ConnectionProfile profile) => ConnectionLabel.Of(profile, settings.Current);

    public void New()
    {
        if (DdlRunning)
        {
            return;
        }

        Cancel();
        Current = NewComparison();
        Search = "";
        ResetSides();
    }

    public void Open(SavedComparison saved)
    {
        if (DdlRunning)
        {
            return;
        }

        Cancel();
        Current = saved;
        Search = "";
        ResetSides();
    }

    /// <summary>Changes the sides (connection, schema, added, removed): the snapshots no longer fit.</summary>
    public void SetSides(IReadOnlyList<CompareSide> sides, int? reference)
    {
        if (DdlRunning)
        {
            return;
        }

        Cancel();
        Current = Current with { Sides = sides, Reference = reference is { } r && r < sides.Count ? r : null };
        ResetSides();
    }

    /// <summary>Takes a side out; the reference stays with its side, whatever number that has then.</summary>
    public void RemoveSide(int index)
    {
        var reference = Current.Reference is { } r ? r == index ? null : r > index ? r - 1 : r : (int?)null;
        SetSides(Current.Sides.Where((_, i) => i != index).ToList(), reference);
    }

    /// <summary>
    /// Reference, column order and filters. The first two recompute the matrix from the snapshots already read; the
    /// filters only change which rows the page shows.
    /// </summary>
    public async Task SetOptionsAsync(int? reference, bool columnOrder, bool onlyDifferences, IReadOnlyList<CompareKind>? kinds)
    {
        if (DdlRunning)
        {
            (reference, columnOrder) = (Current.Reference, Current.ColumnOrder);
        }

        var recompute = reference != Current.Reference || columnOrder != Current.ColumnOrder;
        Current = Current with { Reference = reference, ColumnOrder = columnOrder, OnlyDifferences = onlyDifferences, Kinds = kinds };
        Changed?.Invoke();
        if (recompute)
        {
            await RecomputeAsync();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// A password typed for a connection without a stored one; kept until FerretSharp ends – the same one connecting uses
    /// (review 3.31.0, A12: the comparison kept its own, and a mistyped one stayed until restart).
    /// </summary>
    public void SetPassword(Guid connectionId, string password) => connections.SetPassword(connectionId, password, remember: false);

    /// <summary>Reads all sides (or only those that failed for want of a password) and builds the matrix.</summary>
    public Task CompareAsync(bool onlyMissing = false) => DdlRunning ? Task.CompletedTask : ReadSidesAsync((state, _) => !onlyMissing || state.Snapshot is null, keepMatrix: false);

    /// <summary>
    /// Reads one side again (WP-83: the target after running DDL on it). The matrix, its snapshot and the DDL dialog stay
    /// until the new snapshot is there; if it fails, the side drops out of the matrix like on comparing.
    /// </summary>
    public Task CompareSideAsync(int side) => ReadSidesAsync((_, index) => index == side, keepMatrix: true);

    /// <remarks>
    /// Sides read again after a run are read each on its own: a run on a second target cancelled the read of the first, which
    /// then left the matrix without a word (review 3.83.0 schema-compare-audit, A22).
    /// </remarks>
    private async Task ReadSidesAsync(Func<SideState, int, bool> read, bool keepMatrix)
    {
        var targets = Sides.Select((state, index) => (state, index))
            .Where(s => s.state.Side.ConnectionId != Guid.Empty && read(s.state, s.index))
            .ToList();
        foreach (var other in _readings.Where(r => !keepMatrix || r.Sides.Any(s => targets.Any(t => ReferenceEquals(t.state, s)))).ToList())
        {
            // A comparison of all sides that is stopped for one of them would leave the others without a snapshot: read them too.
            targets.AddRange(keepMatrix ? Sides.Select((state, index) => (state, index)).Where(s => other.Sides.Contains(s.state) && !targets.Contains(s)) : []);
            Stop(other);
        }

        if (targets.Count == 0)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        var reading = new Reading(cts, targets.Select(t => t.state).ToList());
        _readings.Add(reading);
        foreach (var (state, _) in targets)
        {
            (state.Loading, state.Step, state.Run) = (true, null, cts);
            if (!keepMatrix)
            {
                (state.Snapshot, state.Error, state.NeedsPassword, state.LastRun) = (null, null, false, null);
            }
        }

        Interlocked.Increment(ref _matrix); // a matrix still being computed from the old snapshots is not wanted
        if (!keepMatrix)
        {
            (Result, Ddl) = (null, null);
        }

        Changed?.Invoke();
        try
        {
            await LoadAsync(targets, keepMatrix, cts);
            _readings.Remove(reading);
            if (cts.IsCancellationRequested && (_readings.Count > 0 || !targets.Exists(t => ReferenceEquals(t.state.Run, cts) && Sides.Contains(t.state))))
            {
                // A newer read builds the matrix when it ends, or is just building it – of these sides or of others chosen since: overtaken, it
                // ended without one for a moment (R34).
                return;
            }

            await RecomputeAsync(afterRead: true);
        }
        finally
        {
            _readings.Remove(reading);

            // Only now: until the matrix is there, the proposal is the one of before the run (review 3.83.0 schema-compare-audit, A52).
            foreach (var (state, _) in targets.Where(t => ReferenceEquals(t.state.Run, cts)))
            {
                (state.Loading, state.Step, state.Run) = (false, null, null);
            }

            Changed?.Invoke();
        }
    }

    private async Task LoadAsync(List<(SideState state, int index)> targets, bool keepMatrix, CancellationTokenSource cts)
    {
        try
        {
            var results = await loader.LoadAsync(targets.Select(t => t.state.Side).ToList(),
                (index, step) =>
                {
                    if (ReferenceEquals(targets[index].state.Run, cts))
                    {
                        targets[index].state.Step = step;
                        Changed?.Invoke();
                    }
                }, cts.Token);
            for (var i = 0; i < targets.Count; i++)
            {
                var (state, result) = (targets[i].state, results[i]);
                if (!ReferenceEquals(state.Run, cts))
                {
                    continue;
                }

                (state.Snapshot, state.Error, state.NeedsPassword, state.ReadWith) = (result.Snapshot, result.Error, result.NeedsPassword, result.ReadWith);
                if (result.Error is { } error && !result.NeedsPassword)
                {
                    logger.LogWarning("Schema comparison: {Side} failed: {Error}", Label(state.Side), error.LogText(MasksValues(state.Side)));
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Cancelled by the user or by changing the sides: the sides show nothing. Read again after a run, the old snapshot is
            // from before the DDL – show nothing instead of a matrix that looks current (review WP-83), whatever stopped the read.
            var cancelled = ex is OperationCanceledException;
            foreach (var (state, _) in targets.Where(t => ReferenceEquals(t.state.Run, cts) && (keepMatrix || !cancelled)))
            {
                (state.Snapshot, state.Error) = (null, cancelled ? state.Error : new DatabaseException(ex.Message));
            }

            if (!cancelled)
            {
                logger.LogError("Schema comparison failed: {Type}", ex.GetType().Name); // no message: it may hold values
            }
        }
    }

    /// <summary>The log of a Prod side names only the error's code (R11 A17).</summary>
    private bool MasksValues(CompareSide side) => connections.Profiles.FirstOrDefault(p => p.Id == side.ConnectionId)?.MasksValues != false;

    public void Cancel()
    {
        foreach (var reading in _readings.ToList())
        {
            Stop(reading);
        }
    }

    private void Stop(Reading reading)
    {
        _readings.Remove(reading);
        reading.Cancellation.Cancel();
    }

    /// <summary>Saves the current comparison under <paramref name="name"/> (a new one if <paramref name="asNew"/>).</summary>
    public async Task SaveAsync(string name, bool asNew)
    {
        Current = Current with { Id = asNew || !IsSaved ? Guid.NewGuid() : Current.Id, Name = name.Trim() };
        var current = Current;
        await UpdateAsync(saved => saved.Where(s => s.Id != current.Id).Append(current));
    }

    public async Task DeleteAsync(Guid id)
    {
        if (await UpdateAsync(saved => saved.Where(s => s.Id != id)) && Current.Id == id)
        {
            Current = Current with { Id = Guid.NewGuid() }; // stays on the page, now unsaved – only if it is gone from the file (A53)
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Changes the saved comparisons as the file has them now – never a list from memory: what is in a file that could not be read
    /// is not known, and writing would replace it (review 3.40.0, ST-8).
    /// </summary>
    private async Task<bool> UpdateAsync(Func<IEnumerable<SavedComparison>, IEnumerable<SavedComparison>> change)
    {
        try
        {
            Saved = await store.UpdateAsync(saved => change(saved).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), CancellationToken.None);
            (_loaded, StoreError) = (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreError = TextFormat.Format(_loaded ? CommonText.SaveFailed : CompareViewText.Compare_NotSavedUnread, ex.Message);
            return false;
        }
        finally
        {
            Changed?.Invoke();
        }

        return true;
    }

    private void ResetSides()
    {
        Interlocked.Increment(ref _matrix);
        Sides = Current.Sides.Select(side => new SideState(side)).ToList();
        (Result, ResultSides, Ddl) = (null, [], null);
        _chosen.Clear(); // other sides, other objects
        _open.Clear();
        _trim = false;
        Changed?.Invoke();
    }

    /// <summary>
    /// The matrix over the sides that loaded; the reference only if it loaded too. Computed on the thread pool – over
    /// large schemas the diff took long enough to freeze the window – and dropped if the sides or options changed meanwhile.
    /// </summary>
    /// <param name="afterRead">
    /// The sides were just read: if all of them loaded, chosen objects that are gone or alike everywhere drop out. Not
    /// after a side failed (an object that differs only against it would be lost, review) and not for a new matrix from
    /// the same snapshots (column order on and off) – there <see cref="IsChosen"/> only hides them.
    /// </param>
    private async Task RecomputeAsync(bool afterRead = false)
    {
        _trim |= afterRead; // kept over a computation another one overtakes (review 3.83.0 schema-compare-audit, A56)
        var version = Interlocked.Increment(ref _matrix);
        var loaded = Sides.Select((state, index) => (state, index)).Where(s => s.state.Snapshot is not null).ToList();
        if (Held())
        {
            return;
        }

        if (loaded.Count == 0)
        {
            (Result, ResultSides) = (null, []);
            return;
        }

        var reference = Current.Reference is { } r ? loaded.FindIndex(s => s.index == r) : -1;
        var snapshots = loaded.Select(s => s.state.Snapshot!).ToList();
        var options = new CompareOptions(reference >= 0 ? reference : null, Current.ColumnOrder);
        var result = await Task.Run(() => SchemaDiff.Compare(snapshots, options));
        if (version == Volatile.Read(ref _matrix) && !Held())
        {
            (Result, ResultSides) = (result, loaded.Select(s => s.index).ToList());
            if (Ddl is { } ddl && (!ResultSides.Contains(ddl.Reference) || !ResultSides.Contains(ddl.Target)))
            {
                // A side of the dialog failed when read again: start over with the default pair – never let a run asked
                // for on one target carry over to another one.
                Ddl = DefaultDdl() is { } start ? start with { Window = ddl.Window } : null;
            }

            if (_trim && loaded.Count == Sides.Count)
            {
                _trim = false;
                // e.g. compared again after running the script: aligned objects drop out
                _chosen.IntersectWith(result.Objects.Where(CanChoose).Select(o => o.Key));
            }
        }

        // A side of the dialog dropped out while its DDL runs: the matrix stays until the run is over. With the side went the dialog,
        // and the run went on without progress and "Cancel" (second code review of R19, 3).
        bool Held() => _held = DdlRunning && Ddl is { } running && !(loaded.Any(s => s.index == running.Reference) && loaded.Any(s => s.index == running.Target));
    }
}
