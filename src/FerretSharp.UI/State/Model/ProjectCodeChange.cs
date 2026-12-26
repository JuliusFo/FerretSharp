using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>What the C# project should get (WP-41).</summary>
public abstract record CodeChangeRequest
{
    /// <summary>
    /// A designer change of a mapped table: the table as it was and its columns as they are (or as the draft will make them,
    /// for the preview), with the renames the drafts meant. After a run the columns are the database's, not the draft's: a
    /// run that stopped halfway brings only what ran, and several runs before writing come together (review WP-41).
    /// </summary>
    /// <param name="Written">Written into the project: a later run starts anew instead of adding to it.</param>
    public sealed record ForTable(TableDetails Before, IReadOnlyList<ColumnInfo> After, IReadOnlyDictionary<string, string> Renames, bool Written = false)
        : CodeChangeRequest
    {
        /// <summary>The foreign keys a draft that has not run adds; those of a table as it is come from the schema (<see cref="ProjectCodeChange.Outgoing"/>).</summary>
        public IReadOnlyList<ForeignKeyInfo> DraftedKeys { get; init; } = [];

        /// <summary>Computed on each call – a record copy (<c>with</c>) must not keep the changes of other columns.</summary>
        public IReadOnlyList<ColumnChange> Changes => ColumnChanges.Of(Before, After, Renames);

        /// <summary>
        /// Whether the runs changed columns of the table as it is now (<paramref name="current"/>): a run that changed only an
        /// index or a comment leaves a request without changes, which must not hide the drift's bar, notice or preview
        /// (review WP-104).
        /// </summary>
        public bool ChangesColumns(IReadOnlyList<ColumnInfo> current) => (this with { After = current }).HasChanges;

        /// <summary>The preview of a draft that has not run.</summary>
        public static ForTable OfDraft(TableDetails before, TableDraft draft) => new(before, ColumnChanges.After(draft), ColumnChanges.RenamesOf(draft))
        {
            DraftedKeys = ColumnChanges.ForeignKeysOf(before.Table.Ref, draft),
        };

        /// <summary>
        /// What the tab keeps after a run (also one that stopped halfway): the table before the first run not yet written, the
        /// renames of all of them chained (A → B, then B → C is A → C); the columns come from the database when it is shown.
        /// </summary>
        public static ForTable AfterRun(ForTable? pending, TableDetails before, TableDraft draft)
        {
            var renames = ColumnChanges.RenamesOf(draft);
            if (pending is not { Written: false } earlier || earlier.Before.Table.Ref != before.Table.Ref)
            {
                return new ForTable(before, [], renames);
            }

            // A name an earlier rename gave up is another, new column now – if that rename ran: its target is there (deep review
            // 3.84.0 code-write, GW-8: "A → B, new A, A → X" became A → X, and the property read the new column).
            bool TakenOver(string column) => earlier.Renames.TryGetValue(column, out var to) && before.Columns.Any(c => c.Name == to);

            var chained = earlier.Renames.ToDictionary(r => r.Key, r => renames.GetValueOrDefault(r.Value, r.Value), StringComparer.Ordinal);
            foreach (var (from, to) in renames.Where(r => !earlier.Renames.Values.Contains(r.Key, StringComparer.Ordinal) && !TakenOver(r.Key)))
            {
                chained[from] = to;
            }

            return new ForTable(earlier.Before, [], chained);
        }
    }

    /// <summary>A table without entity: entity and configuration as new files.</summary>
    /// <param name="EntityFolder">The folder the user chose for the entity (relative to the work clone); null for the most used.</param>
    /// <param name="ConfigurationFolder">The same for the configuration.</param>
    public sealed record ForNewEntity(TableDetails Table, IReadOnlyList<ForeignKeyInfo> Outgoing, string Name, string? EntityFolder = null, string? ConfigurationFolder = null)
        : CodeChangeRequest;

    /// <summary>
    /// The model brought in line with a mapped table, whatever changed it (WP-104): the differences of the model and the
    /// database with the user's choices – planned against the model as it is when the plan runs.
    /// </summary>
    public sealed record ForDrift(TableRef Table, DriftChoice Choice) : CodeChangeRequest;

    /// <summary>
    /// Whether the table change touches the project at all (a comment, a constraint or a new invisible column it need not know
    /// does not).
    /// </summary>
    public bool HasChanges => this is not ForTable table || table.Changes.Any(c => c.ConcernsProject);
}

/// <summary>Where a code change stands.</summary>
public enum CodeChangeStage
{
    /// <summary>No project linked or no work clone chosen for the group: nothing is looked at.</summary>
    NoWorkClone,

    /// <summary>The work clone does not hold the linked project (<see cref="ProjectCodeChange.Fit"/>).</summary>
    WorkCloneDoesNotFit,

    /// <summary>
    /// The work clone is the linked clone of a connection of the group: it must match its database and is pulled – never
    /// written into (decision of the user; review WP-41: it was taken, without even a warning).
    /// </summary>
    WorkCloneIsLinked,

    Planning,
    Planned,
    Writing,

    /// <summary>Written (see <see cref="ProjectCodeChange.Results"/>, a file may have been refused).</summary>
    Written,

    /// <summary>Reading the work clone failed (<see cref="ProjectCodeChange.Error"/>).</summary>
    Failed,
}

/// <summary>
/// One preview of a code change (WP-41, ADR 0050): reads the group's work clone, plans the change and checks the target in
/// the background, writes on request. Never the linked clone of a connection – only the work clone, and only one that holds
/// the linked project at the same place (decision of the user).
/// </summary>
/// <param name="linkedProjects">The projects linked to the connections of the group, for the branch warning.</param>
public sealed class ProjectCodeChange(ClrModelMapping mapping, ClrProjectLink? link, string? workClone, IReadOnlyList<string> linkedProjects, CodeChangeRequest request)
{
    private readonly Lock _lock = new();
    private IReadOnlyList<string> _linkedProjects = linkedProjects;

    public CodeChangeStage Stage { get; private set; } = CodeChangeStage.Planning;

    public WorkCloneFit? Fit { get; private set; }

    public string? WorkClone => workClone;

    public CodeChangePlan? Plan { get; private set; }

    public CodeTargetCheck? Target { get; private set; }

    public IReadOnlyList<FileWriteResult>? Results { get; private set; }

    public string? Error { get; private set; }

    /// <summary>Planned, something to write and nothing against it.</summary>
    public bool CanWrite => Stage == CodeChangeStage.Planned && Plan is { CanWrite: true };

    /// <summary>
    /// The work clone was another target when writing than in the preview (<see cref="WriteAsync"/>): nothing was written, the plan is
    /// a new one to look at.
    /// </summary>
    public bool TargetChanged { get; private set; }

    public event Action? Changed;

    /// <summary>The table's foreign keys as the schema has them: a property for a new column of one gets the type of the key it references.</summary>
    public IReadOnlyList<ForeignKeyInfo> Outgoing { get; init; } = [];

    /// <summary>Tests: called off the caller's thread when the work clone is about to be read (to hold a plan while something else changes).</summary>
    internal Action? Reading { get; init; }

    /// <summary>Reads the work clone and plans the change; the file system is read off the caller's thread.</summary>
    public async Task PlanAsync(CancellationToken cancellationToken)
    {
        if (link is null || workClone is null)
        {
            Set(CodeChangeStage.NoWorkClone);
            return;
        }

        Set(CodeChangeStage.Planning);
        try
        {
            // The file system and git off the render thread – a linked clone may lie on a share (review WP-41).
            var (stage, fit, plan, target) = await Task.Run(async () =>
            {
                Reading?.Invoke();
                var fits = WorkCloneMapping.Check(link.ProjectFile, workClone);
                if (fits != WorkCloneFit.Fits)
                {
                    return (CodeChangeStage.WorkCloneDoesNotFit, fits, (CodeChangePlan?)null, (CodeTargetCheck?)null);
                }

                if (IsLinkedClone(workClone, _linkedProjects.Append(link.ProjectFile)))
                {
                    return (CodeChangeStage.WorkCloneIsLinked, fits, null, null);
                }

                var planned = Planned(cancellationToken);
                var checkedTarget = planned.Files.Count > 0 ? await CodeTarget.CheckAsync(planned, _linkedProjects, cancellationToken) : null;
                return (CodeChangeStage.Planned, fits, planned, checkedTarget);
            }, cancellationToken);
            (Fit, Plan, Target) = (fit, plan, target);
            Set(stage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            Set(CodeChangeStage.Failed);
        }
    }

    /// <summary>
    /// Writes the planned files; a refused file is in <see cref="Results"/>, nothing else of the plan then. A work clone that is on
    /// another branch than shown, or a connection's linked clone by now, is planned anew instead (<see cref="TargetChanged"/>; deep
    /// review 3.84.0 code-write, GW-9: the target was checked only when planning).
    /// </summary>
    /// <param name="linkedNow">The projects linked to the connections of the group now; null for those of the plan.</param>
    public async Task WriteAsync(CancellationToken cancellationToken, IReadOnlyList<string>? linkedNow = null)
    {
        lock (_lock)
        {
            if (!CanWrite)
            {
                return;
            }

            Stage = CodeChangeStage.Writing;
        }

        TargetChanged = false;
        _linkedProjects = linkedNow ?? _linkedProjects;
        Changed?.Invoke();
        try
        {
            if (await Task.Run(() => IsLinkedClone(workClone!, _linkedProjects.Append(link!.ProjectFile)) || GitFolder.Branch(Plan!.Root) != Target?.Branch, cancellationToken))
            {
                TargetChanged = true;
                await PlanAsync(cancellationToken);
                return;
            }

            Results = await Task.Run(() => CodeChangeWriter.WriteAsync(Plan!, cancellationToken), cancellationToken);
            Set(CodeChangeStage.Written);
        }
        catch (OperationCanceledException)
        {
            Set(CodeChangeStage.Planned);
            throw;
        }
    }

    /// <summary>The folder is the working copy of one of the linked projects (the same Git root).</summary>
    internal static bool IsLinkedClone(string workClone, IEnumerable<string> linkedProjects)
    {
        var root = GitFolder.FindRoot(workClone) ?? workClone;
        return linkedProjects.Select(GitFolder.FindRoot).OfType<string>().Any(r => Core.IO.UserFolderPaths.SameFolder(r, root));
    }

    private CodeChangePlan Planned(CancellationToken cancellationToken)
    {
        switch (request)
        {
            case CodeChangeRequest.ForTable table:
                if (mapping.EntityOf(table.Before.Table.Ref)?.Entity is not { } entity)
                {
                    return new CodeChangePlan(workClone!, [], [], [Core.Resources.CodeEditText.Problem_NoEntity]);
                }

                var designed = table.Changes;
                var scan = CodeScan.Read(workClone!, EntityCodeChanges.Words(mapping.Model, entity, designed), cancellationToken);
                return EntityCodeChanges.Plan(mapping, table.Before.Table.Ref, designed, scan, [.. table.DraftedKeys, .. Outgoing]);
            case CodeChangeRequest.ForDrift drifted:
                if (ModelDrift.Of(mapping, drifted.Table) is not { } drift)
                {
                    return new CodeChangePlan(workClone!, [], [], [Core.Resources.CodeEditText.Problem_NoEntity]);
                }

                var differences = drift.Changes(drifted.Choice);
                var files = CodeScan.Read(workClone!, EntityCodeChanges.Words(mapping.Model, drift.Entity.Entity, differences), cancellationToken);
                return EntityCodeChanges.Plan(mapping, drifted.Table, differences, files, Outgoing);
            case CodeChangeRequest.ForNewEntity created:
                var name = created.Name.Trim().Length > 0 ? created.Name.Trim() : EntityCode.SuggestName(mapping.Model, created.Table.Table.Name);
                var all = CodeScan.Read(workClone!, NewEntityCode.Words(mapping.Model, name), cancellationToken);
                return NewEntityCode.Plan(mapping, created.Table, created.Outgoing, name, all, created.EntityFolder, created.ConfigurationFolder);
            default:
                throw new InvalidOperationException($"Unknown request {request.GetType().Name}.");
        }
    }

    private void Set(CodeChangeStage stage)
    {
        lock (_lock)
        {
            Stage = stage;
        }

        Changed?.Invoke();
    }
}
