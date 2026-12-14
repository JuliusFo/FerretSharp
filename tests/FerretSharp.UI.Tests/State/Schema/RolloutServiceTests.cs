using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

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
        var profile = TestApp.Profile(name) with { Group = group };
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
        _app.Rollout.Close();
        _app.Rollout.Open(AddFax(mandatory: true), source, "APP_USER");
        Assert.DoesNotContain(_app.Rollout.Current!.Targets, t => t.Chosen);

        // What went last from the group is ticked instead of the group.
        _app.Rollout.Close();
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
        _app.Rollout.Close(); // closed without a run: the offer in the tab stays (review WP-105)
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

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
