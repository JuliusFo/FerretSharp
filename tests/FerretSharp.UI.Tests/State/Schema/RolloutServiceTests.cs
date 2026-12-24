using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Bringing a designer change to other connections (WP-105): which connections are offered and ticked, and the run one
/// after the other in each one's active workspace. The plan itself is <see cref="RolloutPlannerTests"/>.
/// </summary>
public sealed class RolloutServiceTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ColumnInfo Fax = new("FAX", "VARCHAR2", 30, true, null, null, true, false, null, 0);

    /// <summary>KUNDEN gets a column FAX – with NULL it extends, NOT NULL without default changes.</summary>
    private TableChange AddFax(bool mandatory = false)
    {
        var before = _app.KundenDetails;
        var columns = before.Columns.Select(c => new ColumnDraft(c.Name, c)).Append(new ColumnDraft(null, Fax with { Nullable = !mandatory })).ToList();
        return new TableChange(before, [], new TableDraft(columns));
    }

    private async Task<ConnectionProfile> SaveAsync(string name, string? group)
    {
        // A database of its own: one with the source's address and schema is the source's table (review WP-118).
        var profile = TestApp.Profile(name) with { Group = group, Address = new HostPortAddress($"{name.Replace(' ', '-')}.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(profile, null, Ct);
        return profile;
    }

    [Fact]
    public async Task The_changes_group_comes_first_and_is_ticked_for_an_extending_change_then_what_went_last()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var other = await SaveAsync("Werk 2", "Werk");
        var test = await SaveAsync("Test", "Kunde");
        var loose = await SaveAsync("Lokal", null);

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        var targets = _app.Rollout.Current!.Targets;
        Assert.Equal([test.Id], targets.Take(1).Select(t => t.Profile.Id));
        Assert.Equal(new[] { other.Id, loose.Id }.Order(), targets.Skip(1).Select(t => t.Profile.Id).Order());
        Assert.Equal([test.Id], targets.Where(t => t.Chosen).Select(t => t.Profile.Id));

        // A changing change comes with the release: nothing is ticked by itself.
        await _app.Rollout.CloseAsync(_app.Lifecycle);
        _app.Rollout.Open(AddFax(mandatory: true), source, "APP_USER");
        Assert.DoesNotContain(_app.Rollout.Current!.Targets, t => t.Chosen);

        // What went last from the group is ticked instead of the group.
        await _app.Rollout.CloseAsync(_app.Lifecycle);
        await _app.Groups.SetRolloutTargetsAsync("Kunde", [other.Id]);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        Assert.Equal([other.Id], _app.Rollout.Current!.Targets.Where(t => t.Chosen).Select(t => t.Profile.Id));
    }

    [Theory]
    // state there, ticked by the user → ticked
    [InlineData(RolloutState.ToDo, true)]
    [InlineData(RolloutState.Same, false)] // done there – also right after a run (E2E: stayed ticked and greyed)
    [InlineData(RolloutState.Conflict, false)]
    public void A_connection_with_nothing_to_run_is_never_ticked(RolloutState state, bool expected)
    {
        DdlStep[] steps = state == RolloutState.ToDo ? [new DdlStep("KUNDEN", DdlStepKind.AddColumn, "ALTER TABLE X ADD (FAX VARCHAR2(30))")] : [];
        var target = new RolloutTarget(TestApp.Profile("Test"), suggested: true, ChangeReach.Extending)
        {
            Check = new RolloutCheck(state, steps, [], [], [], [], ChangeReach.Extending),
        };

        target.Choose(true);

        Assert.Equal(expected, target.Chosen);
    }

    [Fact]
    public async Task Each_ticked_connection_runs_in_its_workspace_a_failure_stops_only_its_own_and_the_choice_is_remembered()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var first = await SaveAsync("Test", "Kunde");
        var second = await SaveAsync("Abnahme", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(first);
        await _app.OpenAsync(second);

        var change = AddFax();
        _app.Rollout.Open(change, source, "APP_USER");
        await _app.Rollout.CloseAsync(_app.Lifecycle); // closed without a run: the offer in the tab stays (review WP-105)
        Assert.False(_app.Rollout.HasRun(change));
        _app.Rollout.Open(change, source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var targets = _app.Rollout.Current!.Targets;
        Assert.All(targets, t => Assert.Equal(RolloutState.ToDo, t.Check?.State));
        Assert.Equal(2, _app.Rollout.Runnable(_app.Shell, _app.Lifecycle).Count);

        var calls = 0;
        _app.FailDdl = sql => Interlocked.Increment(ref calls) == 1 ? new DatabaseException("ORA-01430: column being added already exists in table", "ORA-01430") : null;
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        var running = _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);
        Assert.Empty(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle)); // a second click meanwhile runs nothing twice (review WP-105)
        var ran = await running;

        Assert.Equal(2, ran.Count);
        Assert.False(ran[0].Result!.Succeeded);
        Assert.True(ran[1].Result!.Succeeded);
        var ddl = Assert.Single(_app.RanDdl);
        Assert.StartsWith("""ALTER TABLE "APP_USER"."KUNDEN" ADD""", ddl, StringComparison.Ordinal);
        Assert.Equal(targets, ran); // in the order of the list
        Assert.False(_app.Rollout.Current.Running);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), _app.Groups.RolloutTargetsOf("Kunde")!.Order());
        Assert.True(_app.Rollout.HasRun(change)); // ran (one failed): the offer is taken
    }

    /// <summary>
    /// Review 3.75.0, A4: every render of the dialog starts a pass over the unchecked targets. A pass that waited on the first
    /// target checked the second again after another pass had checked it – reads over the VPN twice, "Run" locked meanwhile.
    /// </summary>
    [Fact]
    public async Task A_target_checked_by_another_pass_is_not_checked_again()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var first = await SaveAsync("Test", "Kunde");
        var second = await SaveAsync("Abnahme", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(first);
        await _app.OpenAsync(second);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        var checks = new Dictionary<Guid, int>();
        var checking = new HashSet<Guid>();
        _app.Rollout.Changed += () =>
        {
            lock (checks)
            {
                foreach (var t in _app.Rollout.Current!.Targets)
                {
                    if (t.Checking && checking.Add(t.Profile.Id))
                    {
                        checks[t.Profile.Id] = checks.GetValueOrDefault(t.Profile.Id) + 1; // a check starts
                    }
                    else if (!t.Checking)
                    {
                        checking.Remove(t.Profile.Id);
                    }
                }
            }
        };
        var held = new TaskCompletionSource();
        var reads = 0;
        _app.OnDetails = () => Interlocked.Increment(ref reads) == 1 ? held.Task : Task.CompletedTask; // the first target's structure is slow

        var slow = _app.Rollout.CheckAllAsync(_app.Shell);
        await Wait.UntilAsync(() => Volatile.Read(ref reads) >= 1, "the first target's read");
        await _app.Rollout.CheckAllAsync(_app.Shell); // a render meanwhile: checks the second
        held.SetResult();
        await slow;

        Assert.All(_app.Rollout.Current!.Targets, t => Assert.Equal(RolloutState.ToDo, t.Check?.State));
        Assert.Equal([1, 1], _app.Rollout.Current.Targets.Select(t => checks.GetValueOrDefault(t.Profile.Id)));
    }

    [Fact]
    public async Task Only_what_the_confirmation_listed_runs()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var listed = await SaveAsync("Test", "Kunde");
        var late = await SaveAsync("Abnahme", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(listed);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);

        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        // Connected and checked while the user reads the list (review WP-105): ticked and runnable, but not listed.
        await _app.OpenAsync(late);
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var lateTarget = _app.Rollout.Current!.Targets.Single(t => t.Profile.Id == late.Id);
        Assert.Null(lateTarget.Check); // no check behind the confirmation's back
        await _app.Rollout.CheckAsync(_app.Shell, lateTarget);
        Assert.True(lateTarget.Chosen && _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, lateTarget) is null);

        var ran = await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);

        Assert.Equal([listed.Id], ran.Select(t => t.Profile.Id));
        Assert.Single(_app.RanDdl);
    }

    [Theory]
    // TEST ticked and run; WERK (not connected) unticked by the user; ABNAHME done there already, untouched
    [InlineData(true, "Abnahme,Test")] // unticking forgets, what could not run and was not unticked keeps its place
    [InlineData(false, "Abnahme,Test,Werk")] // a changing change is chosen case by case: nothing remembered anew (review WP-105)
    public async Task A_run_remembers_only_for_an_extending_change_and_keeps_what_could_not_run(bool extends, string expected)
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        var werk = await SaveAsync("Werk", "Werk");
        var other = await SaveAsync("Abnahme", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(test);
        await _app.OpenAsync(other);
        await _app.Groups.SetRolloutTargetsAsync("Kunde", [test.Id, werk.Id, other.Id]);
        _app.Rollout.Open(AddFax(mandatory: !extends), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        foreach (var target in _app.Rollout.Current!.Targets)
        {
            if (target.Profile.Id == other.Id)
            {
                target.Check = target.Check! with { State = RolloutState.Same, Steps = [] }; // done there already
            }
            else
            {
                target.Choose(target.Profile.Id == test.Id);
            }
        }

        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Single(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));

        var names = new Dictionary<Guid, string> { [test.Id] = "Test", [werk.Id] = "Werk", [other.Id] = "Abnahme" };
        var remembered = _app.Groups.RolloutTargetsOf("Kunde")!.Select(id => names[id]).Order();
        Assert.Equal(expected, string.Join(",", remembered));
    }

    [Fact]
    public async Task A_target_checked_again_runs_neither_the_new_plan_nor_while_checking_and_a_run_without_statements_leaves_the_offer()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var first = await SaveAsync("Test", "Kunde");
        var second = await SaveAsync("Abnahme", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(first);
        await _app.OpenAsync(second);
        var change = AddFax();
        _app.Rollout.Open(change, source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var targets = _app.Rollout.Current!.Targets;

        targets[0].Checking = true; // "Check again" going on: not to be confirmed with its old plan (review WP-105)
        Assert.Equal(RolloutBlock.Checking, _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, targets[0]));
        targets[0].Checking = false;

        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        await _app.Rollout.CheckAsync(_app.Shell, targets[1]); // a new plan after the confirmation
        _app.FailDdl = _ => new DatabaseException("ORA-00054: resource busy", "ORA-00054");
        var ran = await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);

        Assert.Equal([targets[0]], ran); // the second's plan was not the one confirmed
        Assert.Empty(ran[0].Result!.Ran);
        Assert.False(_app.Rollout.HasRun(change)); // nothing ran anywhere: the offer stays (review WP-105)
    }

    /// <summary>WP-47: the schema there shown from the cache – the check waits for it to be read again (review WP-105).</summary>
    [Fact]
    public async Task A_target_shown_from_the_cache_is_checked_once_its_schema_was_read_again()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var target = await SaveAsync("Test", "Kunde");
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(target);
        var schema = scope.Active.Schema!;
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [new TableSummary(schema.Owner, "ALT", TableKind.Table)], [], [], []));
        _app.Rollout.Open(AddFax(), source, "APP_USER");

        var checking = _app.Rollout.CheckAllAsync(_app.Shell);
        await Task.Delay(100, Ct); // room for the check to read the cached list too early – it must not
        Assert.False(checking.IsCompleted);

        await _app.Lifecycle.CheckCachedSchemaAsync(scope, schema);
        await checking.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(RolloutState.ToDo, Assert.Single(_app.Rollout.Current!.Targets).Check?.State); // not "table missing"
    }

    /// <summary>Lost while the check waits for the cached schema: the wait ends instead of "checking" for good (review WP-105).</summary>
    [Fact]
    public async Task A_check_waiting_for_the_cached_schema_ends_when_the_connection_is_lost()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var target = await SaveAsync("Test", "Kunde");
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(target);
        var schema = scope.Active.Schema!;
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [new TableSummary(schema.Owner, "ALT", TableKind.Table)], [], [], []));
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        var checking = _app.Rollout.CheckAllAsync(_app.Shell);
        await Wait.UntilAsync(() => _app.Rollout.Current!.Targets[0].Checking, "the check waits");

        scope.Active.ReportLost(TestApp.LostError());
        await checking.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var row = Assert.Single(_app.Rollout.Current!.Targets);
        Assert.False(row.Checking);
        Assert.Null(row.Check);
    }

    [Fact]
    public async Task A_locked_workspace_there_does_not_run_until_unlocked()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde" };
        await _app.Connections.SaveAsync(prod, null, Ct);
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(prod);

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var target = Assert.Single(_app.Rollout.Current!.Targets);

        Assert.Equal(RolloutBlock.Locked, _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, target));
        Assert.Empty(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));
        Assert.Empty(_app.RanDdl);

        await _app.Lifecycle.UnlockAsync(scope.Workspaces.Active!.Id);
        Assert.Null(_app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, target));
    }

    [Fact]
    public async Task A_target_connects_in_the_background_and_the_shown_connection_stays()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var target = await SaveAsync("Test", "Kunde");
        var shown = await _app.OpenAsync(source);
        _app.Secrets.SetPassword(target.Id, "pw");

        Assert.True(await _app.Lifecycle.ConnectInBackgroundAsync(target));

        Assert.Same(shown, _app.Window.Current);
        Assert.True(_app.Hub.Find(target.Id) is { Active.IsConnected: true });
        Assert.NotNull(_app.Hub.Find(target.Id)!.HiddenSince); // idle LINQ hosts of a hidden connection stop
        Assert.False(await _app.Lifecycle.ConnectInBackgroundAsync(target)); // connected already

        var gone = TestApp.Profile("Gone"); // deleted while the dialog was open (review WP-105)
        _app.Secrets.SetPassword(gone.Id, "pw");
        Assert.False(await _app.Lifecycle.ConnectInBackgroundAsync(gone));
        Assert.Null(_app.Hub.Find(gone.Id));
    }

    /// <summary>C3 (review 3.83.0 schema-compare-audit): a target's audit follows the template of its own connection.</summary>
    [Fact]
    public async Task A_target_plans_its_audit_with_its_own_template()
    {
        using var folder = new FerretSharp.Testing.TestFolder();
        var file = folder.Combine("test.sql");
        await File.WriteAllTextAsync(file, FerretSharp.Core.Audit.AuditTemplates.DefaultText.Replace("AUDIT_{table}", "HISTO_{table}", StringComparison.Ordinal), Ct);
        var source = await SaveAsync("Dev", "Kunde");
        var target = await SaveAsync("Test", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(target);
        await _app.Connections.SaveAsync(target = target with { AuditTemplatePath = file }, null, Ct); // not read by the connect

        _app.Rollout.Open(AddFax() with { Audit = true, AuditCreated = true }, source, "APP_USER");
        // On a share slower than the UI thread waits: the plan waits for it (code review of R19, 2).
        _app.Services.GetRequiredService<FerretSharp.Core.Audit.AuditTemplateSource>().Looking = () => Thread.Sleep(200);
        using var ui = new FerretSharp.Testing.UiThread();
        await ui.RunAsync(() => _app.Rollout.CheckAllAsync(_app.Shell));

        var check = Assert.Single(_app.Rollout.Current!.Targets).Check!;
        Assert.Contains(check.Steps, s => s.Sql.Contains("\"HISTO_KUNDEN\"", StringComparison.Ordinal));
        Assert.DoesNotContain(check.Steps, s => s.Sql.Contains("AUDIT_KUNDEN", StringComparison.Ordinal) && !s.Sql.Contains("HISTO_", StringComparison.Ordinal));
    }

    // --- WP-118: before the first run, and what the dialog unlocked ---------------------------------------------------------

    /// <summary>The designer's own statement – unlike what the planner writes for a target, to tell them apart.</summary>
    private static readonly DdlStep SourceStep = new("KUNDEN", DdlStepKind.AddColumn, """COMMENT ON TABLE "APP_USER"."KUNDEN" IS 'source'""");

    /// <summary>What the designer is told about the source's run.</summary>
    private sealed class SourceCalls
    {
        public List<DdlRunResult> Ended { get; } = [];

        public List<DdlRunResult> After { get; } = [];

        /// <summary>The designer throws after the run (gone meanwhile).</summary>
        public bool Throw { get; init; }
    }

    private static RolloutSource Source(Guid workspaceId, SourceCalls calls, Func<bool>? valid = null) => new(workspaceId, [SourceStep], [], ["code uses FAX"],
        calls.Ended.Add, result =>
        {
            calls.After.Add(result);
            return calls.Throw ? throw new InvalidOperationException("designer gone") : Task.CompletedTask;
        }, valid);

    [Fact]
    public async Task Before_its_first_run_the_source_is_ticked_for_good_and_runs_first_in_its_own_workspace()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        var werk = await SaveAsync("Werk", "Werk 2");
        var sourceScope = await _app.OpenAsync(source);
        await _app.OpenAsync(test);
        await _app.OpenAsync(werk);
        var calls = new SourceCalls();
        var change = AddFax();

        _app.Rollout.Open(change, source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, calls));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var session = _app.Rollout.Current!;
        var first = session.Upfront!;
        first.Choose(false);
        Assert.True(first.Chosen); // ticked for good
        Assert.DoesNotContain(first, session.Targets);
        Assert.Equal([SourceStep], first.Check!.Steps); // the designer's plan, never checked here
        Assert.Equal([source.Id, test.Id], _app.Rollout.Runnable(_app.Shell, _app.Lifecycle).Select(t => t.Profile.Id));

        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Equal([source.Id, test.Id], session.Confirmed!.Select(c => c.Target.Profile.Id)); // the confirmation lists the source too
        var ran = await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);

        Assert.Equal([source.Id, test.Id], ran.Select(t => t.Profile.Id));
        Assert.Equal(2, _app.RanDdl.Count);
        Assert.Equal(SourceStep.Sql, _app.RanDdl[0]);
        Assert.True(Assert.Single(calls.Ended).Succeeded); // before the schema reload, as the designer's own run
        Assert.Same(calls.Ended[0], Assert.Single(calls.After));
        Assert.Equal([test.Id], _app.Groups.RolloutTargetsOf("Kunde")); // the source is not remembered
        Assert.True(_app.Rollout.HasRun(change));
        // Ran: not again – the dialog offered "Run on 1 connection" with the source's DDL once more (E2E WP-118).
        Assert.Equal(RolloutBlock.NothingToRun, _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, first));

        // One more run from the open dialog, on another group's connection: remembered as after the bar (review WP-118).
        session.Targets.Single(t => t.Profile.Id == test.Id).Choose(false);
        session.Targets.Single(t => t.Profile.Id == werk.Id).Choose(true);
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Equal([werk.Id], (await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle)).Select(t => t.Profile.Id));
        Assert.Equal([werk.Id], _app.Groups.RolloutTargetsOf("Kunde"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_source_that_fails_or_is_cancelled_starts_no_target(bool cancel)
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        var sourceScope = await _app.OpenAsync(source);
        await _app.OpenAsync(test);
        var calls = new SourceCalls();
        var change = AddFax();
        _app.Rollout.Open(change, source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, calls));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.FailDdl = sql =>
        {
            if (sql != SourceStep.Sql)
            {
                return null;
            }

            if (cancel)
            {
                _app.Rollout.Cancel();
                return new OperationCanceledException();
            }

            return new DatabaseException("ORA-01430: column being added already exists in table", "ORA-01430");
        };

        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        var ran = await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);

        Assert.Equal([source.Id], ran.Select(t => t.Profile.Id));
        Assert.Empty(_app.RanDdl);
        Assert.False(Assert.Single(calls.After).Succeeded); // the designer stays with its draft
        Assert.Null(_app.Rollout.Current!.Targets[0].Result);
        Assert.False(_app.Rollout.HasRun(change));
        Assert.Empty(_app.Rollout.Runnable(_app.Shell, _app.Lifecycle)); // the target waits for the source, which goes on in the designer
        Assert.Null(_app.Groups.RolloutTargetsOf("Kunde")); // remembered only after the source ran through (review WP-118)
    }

    [Fact]
    public async Task A_conflict_on_a_target_does_not_hold_the_source_and_a_run_on_the_source_alone_leaves_the_offer()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        var sourceScope = await _app.OpenAsync(source);
        await _app.OpenAsync(test);
        var change = AddFax();
        _app.Rollout.Open(change, source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, new SourceCalls()));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var target = _app.Rollout.Current!.Targets[0];
        target.Check = target.Check! with { State = RolloutState.Conflict, Conflicts = ["FAX fehlt dort."] };

        Assert.Equal([source.Id], _app.Rollout.Runnable(_app.Shell, _app.Lifecycle).Select(t => t.Profile.Id));
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Single(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));

        Assert.Equal([SourceStep.Sql], _app.RanDdl);
        Assert.False(_app.Rollout.HasRun(change)); // ran on no other connection: the offer in the tab stays
    }

    /// <param name="stale">
    /// The designer changed its plan or closed since (a tab in a window of its own, review WP-118) – else the source is a
    /// locked Prod.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_source_that_cannot_run_lets_nothing_run(bool stale)
    {
        var source = TestApp.Profile("Prod", stale ? ConnectionKind.Dev : ConnectionKind.Prod) with { Group = "Kunde" };
        await _app.Connections.SaveAsync(source, null, Ct);
        var test = await SaveAsync("Test", "Kunde");
        var sourceScope = await _app.OpenAsync(source);
        await _app.OpenAsync(test);
        var valid = true;
        _app.Rollout.Open(AddFax(), source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, new SourceCalls(), () => valid));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        if (stale)
        {
            _app.Rollout.Confirm(_app.Shell, _app.Lifecycle); // confirmed – and then the draft changed in the other window
            valid = false;
        }

        Assert.Equal(stale ? RolloutBlock.Stale : RolloutBlock.Locked, _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, _app.Rollout.Current!.Upfront!));
        Assert.Empty(_app.Rollout.Runnable(_app.Shell, _app.Lifecycle)); // the test would be runnable – the source is the reference
        await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);
        Assert.Empty(_app.RanDdl);
    }

    [Fact]
    public async Task Another_connection_to_the_source_s_table_is_never_ticked_checked_or_run()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var twin = source with { Id = Guid.NewGuid(), Name = "Dev (copy)" }; // same database, same schema (review WP-118)
        await _app.Connections.SaveAsync(twin, null, Ct);
        var sourceScope = await _app.OpenAsync(source);
        await _app.OpenAsync(twin);

        _app.Rollout.Open(AddFax(), source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, new SourceCalls()));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var row = Assert.Single(_app.Rollout.Current!.Targets);
        Assert.True(row.SourceTable);
        Assert.False(row.Chosen);
        Assert.Null(row.Check); // planned before the source ran, it would run the change there a second time
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);
        Assert.Equal([SourceStep.Sql], _app.RanDdl);

        // After the run (the bar) too: the details cached there before the run would plan it again (review WP-118).
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        Assert.True(Assert.Single(_app.Rollout.Current!.Targets).SourceTable);
    }

    [Fact]
    public async Task A_designer_that_throws_after_the_source_ran_stops_neither_the_targets_nor_the_relocking()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde", Address = new HostPortAddress("prod.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(prod, null, Ct);
        var sourceScope = await _app.OpenAsync(source);
        var prodScope = await _app.OpenAsync(prod);
        var prodWorkspace = prodScope.Workspaces.Active!.Id;
        _app.Rollout.Open(AddFax(), source, "APP_USER", upfront: Source(sourceScope.Workspaces.Active!.Id, new SourceCalls { Throw = true }));
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.Rollout.RequestUnlock(_app.Lifecycle, prodWorkspace);
        await _app.Lifecycle.UnlockAsync(prodWorkspace);
        _app.Shell.CloseUnlock();
        _app.Rollout.Current!.Targets[0].Choose(true);
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);

        Assert.Equal(2, (await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle)).Count);
        Assert.False(prodScope.Workspaces.IsWritable(prodWorkspace)); // Prod unlocked here stayed unlocked (review WP-118)
    }

    [Fact]
    public async Task What_the_dialog_unlocked_is_locked_again_after_the_run_and_on_closing_what_was_unlocked_before_stays()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde" };
        var other = TestApp.Profile("Prod 2", ConnectionKind.Prod) with { Group = "Kunde", Address = new HostPortAddress("prod2.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(prod, null, Ct);
        await _app.Connections.SaveAsync(other, null, Ct);
        await _app.OpenAsync(source);
        var prodScope = await _app.OpenAsync(prod);
        var otherScope = await _app.OpenAsync(other);
        var prodWorkspace = prodScope.Workspaces.Active!.Id;
        var otherWorkspace = otherScope.Workspaces.Active!.Id;
        await _app.Lifecycle.UnlockAsync(otherWorkspace); // unlocked before the dialog

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.Rollout.RequestUnlock(_app.Lifecycle, prodWorkspace);
        Assert.Equal(prodWorkspace, _app.Shell.PendingUnlock); // the shell's question, for the workspace shown
        await _app.Lifecycle.UnlockAsync(prodWorkspace); // the user confirms it
        _app.Rollout.RequestUnlock(_app.Lifecycle, otherWorkspace); // unlocked already: not the dialog's
        _app.Shell.CloseUnlock();
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Equal(2, (await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle)).Count);

        Assert.False(prodScope.Workspaces.IsWritable(prodWorkspace));
        Assert.True(otherScope.Workspaces.IsWritable(otherWorkspace));

        // Unlocked and closed without a run: locked again too – also when the dialog was opened anew meanwhile (from a tab
        // in a window of its own, review WP-118).
        _app.Rollout.RequestUnlock(_app.Lifecycle, prodWorkspace);
        await _app.Lifecycle.UnlockAsync(prodWorkspace);
        Assert.True(_app.Rollout.Open(AddFax(), source, "APP_USER"));
        await _app.Rollout.CloseAsync(_app.Lifecycle);
        Assert.False(prodScope.Workspaces.IsWritable(prodWorkspace));
        Assert.True(otherScope.Workspaces.IsWritable(otherWorkspace));
    }

    [Fact]
    public async Task After_the_run_the_tab_it_was_opened_from_is_shown_again()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        var sourceScope = await _app.OpenAsync(source);
        var workspace = _app.Shell.FindWorkspace(sourceScope.Workspaces.Active!.Id)!;
        // A time travel of the table before it: not the tab to go back to (review WP-118).
        workspace.Add(new TableTab(workspace.WorkspaceId, TestApp.Kunden) { TimeTravel = new TimeTravelState(42, DateTimeOffset.Now, "DB") });
        var tab = _app.Shell.OpenTableIn(sourceScope.Workspaces.Active!.Id, TestApp.Kunden, TabMode.Structure)!;
        var testScope = await _app.OpenAsync(test);
        Assert.Same(testScope, _app.Window.Current); // the user went to the target (say, to unlock it)

        _app.Rollout.Open(AddFax(), source, "APP_USER", tab);
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);
        _app.Pump(); // the shell follows the window to the workspace shown

        Assert.Same(sourceScope, _app.Window.Current);
        Assert.Same(tab, _app.Shell.ActiveTab);
    }

    /// <summary>Everything the plan needs of the target reaches it (review 3.83.0 table-design, C4): rows, names, foreign keys, tablespaces.</summary>
    [Theory]
    [InlineData("rows", "BUDGET")]
    [InlineData("names", "UK_NEU")]
    [InlineData("incoming", "FK_AUFTRAG")]
    public async Task What_the_target_has_against_the_change_stops_it_there(string what, string named)
    {
        var source = await SaveAsync("Dev", "Kunde");
        await _app.OpenAsync(source);
        var before = _app.KundenDetails;
        var columns = before.Columns.Select(c => new ColumnDraft(c.Name, c)).ToList();
        var draft = what switch
        {
            "rows" => new TableDraft([.. columns, new ColumnDraft(null, Fax with { Name = "BUDGET", Nullable = false })]),
            "names" => new TableDraft([.. columns, new ColumnDraft(null, Fax)]) { AddedConstraints = [new ConstraintDraft("UK_NEU", ConstraintType.Unique, ["FAX"])] },
            _ => new TableDraft([columns[0] with { Dropped = true }, new ColumnDraft(null, Fax)]),
        };
        _app.CountRows = _ => 5;
        _app.NamesElsewhere = new SchemaNames(new HashSet<string> { "UK_NEU" }, new HashSet<string>());
        _app.ForeignKeys = [new ForeignKeyInfo("FK_AUFTRAG", new TableRef("APP_USER", "AUFTRAG"), ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared)];
        await _app.OpenAsync(await SaveAsync("Test", "Kunde"));

        _app.Rollout.Open(new TableChange(before, [], draft), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);

        var check = Assert.Single(_app.Rollout.Current!.Targets).Check!;
        Assert.False(check.CanRun);
        Assert.Contains(check.Problems, p => p.Contains(named, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_schema_of_the_same_database_is_a_target_like_any_other()
    {
        var source = await SaveAsync("Dev", "Kunde");
        await _app.Connections.SaveAsync(source with { Id = Guid.NewGuid(), Name = "Werk 2", User = "werk2" }, null, Ct);

        _app.Rollout.Open(AddFax(), source, "APP_USER");

        Assert.True(Assert.Single(_app.Rollout.Current!.Targets) is { SourceTable: false, SameAs: null, Chosen: true });
    }

    // ---- the confirmation holds, a plan is used once (review 3.83.0 table-design) ----

    /// <summary>A target with an open write transaction, ticked to be rolled back, and a second workspace beside it.</summary>
    private async Task<(ConnectionScope Scope, Guid Confirmed, Guid Second)> ConfirmedWithTransactionAsync()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(test);
        var confirmed = scope.Workspaces.Active!.Id;
        await _app.WriteAsync(scope);
        var second = (await scope.Workspaces.CreateAsync("Zweiter")).Id;
        scope.Workspaces.Activate(confirmed);
        Sync(scope);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var target = Assert.Single(_app.Rollout.Current!.Targets);
        Assert.Equal(RolloutBlock.OpenTransaction, _app.Rollout.BlockOf(_app.Shell, _app.Lifecycle, target));
        target.RollBack = true;
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        Assert.Equal(confirmed, Assert.Single(_app.Rollout.Current.Confirmed!).Workspace);
        return (scope, confirmed, second);
    }

    private void Sync(ConnectionScope scope) =>
        _app.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active!.Id, scope.Active.Schema!);

    /// <summary>A4: the workspace was looked up when the target's turn came – shown another one meanwhile, that one's work went.</summary>
    [Fact]
    public async Task A_target_runs_in_the_workspace_confirmed_whichever_is_shown_by_then()
    {
        var (scope, confirmed, second) = await ConfirmedWithTransactionAsync();
        scope.Workspaces.Activate(second);
        await _app.WriteAsync(scope);
        Sync(scope);

        Assert.Single(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));

        Assert.Null(_app.Lifecycle.OpenTransactionOf(confirmed));
        Assert.NotNull(_app.Lifecycle.OpenTransactionOf(second)); // untouched
        Assert.Single(_app.RanDdl);
    }

    [Fact]
    public async Task More_written_there_since_the_confirmation_keeps_the_target_from_running()
    {
        var (scope, confirmed, _) = await ConfirmedWithTransactionAsync();
        await _app.WriteAsync(scope); // in no list the user read

        Assert.Empty(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));

        Assert.Empty(_app.RanDdl);
        Assert.NotNull(_app.Lifecycle.OpenTransactionOf(confirmed));
        Assert.StartsWith("nicht gestartet", Assert.Single(_app.Rollout.Current!.Targets).Skipped, StringComparison.Ordinal);
    }

    /// <summary>A3, A6: the plan is gone with the run, the target no longer ticked – until the user ticks it again.</summary>
    [Fact]
    public async Task A_target_that_ran_through_is_neither_ticked_nor_runnable_with_its_old_plan()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(test);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);
        var target = Assert.Single(_app.Rollout.Current!.Targets);

        Assert.True(target is { Check: null, HasRun: true, Chosen: false });
        await _app.Rollout.CheckAllAsync(_app.Shell); // the table there is unchanged in this test: statements again
        Assert.True(target.Check!.CanRun);
        Assert.False(target.Chosen);
        Assert.Empty(_app.Rollout.Runnable(_app.Shell, _app.Lifecycle));
        target.Choose(true);
        Assert.Single(_app.Rollout.Runnable(_app.Shell, _app.Lifecycle));

        _app.FailDetails = _ => new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
        await _app.Rollout.CheckAsync(_app.Shell, target);
        Assert.NotNull(target.CheckError);
        Assert.Empty(_app.Rollout.Runnable(_app.Shell, _app.Lifecycle)); // the plan from before the failed check does not run
        Assert.NotNull(scope);
    }

    [Fact]
    public async Task Cancelling_starts_no_further_target_and_says_so()
    {
        var source = await SaveAsync("Dev", "Kunde");
        await _app.OpenAsync(source);
        await _app.OpenAsync(await SaveAsync("Abnahme", "Kunde"));
        await _app.OpenAsync(await SaveAsync("Test", "Kunde"));
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        _app.Rollout.Confirm(_app.Shell, _app.Lifecycle);
        _app.OnDdl = () =>
        {
            _app.Rollout.Cancel();
            return Task.CompletedTask;
        };

        Assert.Single(await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle));

        Assert.Equal("nicht gestartet: Der Lauf wurde abgebrochen", _app.Rollout.Current!.Targets[1].Skipped);
    }

    /// <summary>A21: two profiles on one schema got the change twice – and one that reaches the source's table by a synonym too.</summary>
    [Fact]
    public async Task Connections_to_the_same_table_get_the_change_once()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var test = await SaveAsync("Test", "Kunde");
        await _app.Connections.SaveAsync(test with { Id = Guid.NewGuid(), Name = "Test (Admin)" }, null, Ct);

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        var targets = _app.Rollout.Current!.Targets;
        Assert.Null(targets[0].SameAs);
        Assert.Equal(targets[0].Profile, targets[1].SameAs);
        await _app.Rollout.CloseAsync(_app.Lifecycle);

        // The designer stood on DATA.KUNDEN through a synonym: DATA's own connection has that very table.
        var owner = source with { Id = Guid.NewGuid(), Name = "Dev DATA", User = "data", DefaultSchema = null };
        await _app.Connections.SaveAsync(owner, null, Ct);
        var change = AddFax();
        change = change with { Before = change.Before with { Table = change.Before.Table with { Owner = "DATA" } } };
        _app.Rollout.Open(change, source, "APP_USER");
        Assert.True(_app.Rollout.Current!.Targets.Single(t => t.Profile.Id == owner.Id).SourceTable);
    }

    /// <summary>A20: closed while the unlocking was still on its way, production stayed unlocked and nobody knew.</summary>
    [Fact]
    public async Task Closed_while_a_workspace_is_being_unlocked_it_is_locked_once_that_is_done()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde", Address = new HostPortAddress("prod.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(prod, null, Ct);
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(prod);
        var workspace = scope.Workspaces.Active!.Id;
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        var held = new TaskCompletionSource();
        _app.HangUnlock = held.Task;
        _app.Rollout.RequestUnlock(_app.Lifecycle, workspace);
        var unlocking = _app.Lifecycle.UnlockAsync(workspace);

        var closing = _app.Rollout.CloseAsync(_app.Lifecycle);
        Assert.Null(_app.Rollout.Current); // the dialog is gone at once
        held.SetResult();
        await unlocking;
        await closing.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.False(scope.Workspaces.IsWritable(workspace));
    }

    [Fact]
    public async Task A_question_still_open_goes_with_the_dialog_and_a_refused_one_locks_nothing_later()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde", Address = new HostPortAddress("prod.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(prod, null, Ct);
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(prod);
        var workspace = scope.Workspaces.Active!.Id;

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        _app.Rollout.RequestUnlock(_app.Lifecycle, workspace);
        await _app.Rollout.CloseAsync(_app.Lifecycle);
        Assert.Null(_app.Shell.PendingUnlock); // answered after the close, nobody would lock again

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        _app.Rollout.RequestUnlock(_app.Lifecycle, workspace);
        _app.Shell.CloseUnlock(); // refused
        await _app.Lifecycle.UnlockAsync(workspace); // later, by the user's own choice
        await _app.Rollout.CloseAsync(_app.Lifecycle);
        Assert.True(scope.Workspaces.IsWritable(workspace));
    }

    /// <summary>Code review of R18: the dialog opened anew had a copy – the refusal reached only the one before.</summary>
    [Fact]
    public async Task Refused_after_the_dialog_was_opened_anew_the_workspace_stays_the_users()
    {
        var source = await SaveAsync("Dev", "Kunde");
        var prod = TestApp.Profile("Prod", ConnectionKind.Prod) with { Group = "Kunde", Address = new HostPortAddress("prod.example.com", 1521, "ORCLPDB", null) };
        await _app.Connections.SaveAsync(prod, null, Ct);
        await _app.OpenAsync(source);
        var scope = await _app.OpenAsync(prod);
        var workspace = scope.Workspaces.Active!.Id;

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        _app.Rollout.RequestUnlock(_app.Lifecycle, workspace);
        _app.Rollout.Open(AddFax(), source, "APP_USER");
        _app.Shell.CloseUnlock(); // refused
        await _app.Lifecycle.UnlockAsync(workspace); // later, by the user's own choice
        await _app.Rollout.CloseAsync(_app.Lifecycle);

        Assert.True(scope.Workspaces.IsWritable(workspace));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
