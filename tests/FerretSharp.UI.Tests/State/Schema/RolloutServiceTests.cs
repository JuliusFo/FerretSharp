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

        _app.Rollout.Open(AddFax(), source, "APP_USER");
        await _app.Rollout.CheckAllAsync(_app.Shell);
        var targets = _app.Rollout.Current!.Targets;
        Assert.All(targets, t => Assert.Equal(RolloutState.ToDo, t.Check?.State));
        Assert.Equal(2, _app.Rollout.Runnable(_app.Shell, _app.Lifecycle).Count);

        var calls = 0;
        _app.FailDdl = sql => Interlocked.Increment(ref calls) == 1 ? new DatabaseException("ORA-01430: column being added already exists in table", "ORA-01430") : null;
        var ran = await _app.Rollout.RunAsync(_app.Shell, _app.Lifecycle);

        Assert.Equal(2, ran.Count);
        Assert.False(ran[0].Result!.Succeeded);
        Assert.True(ran[1].Result!.Succeeded);
        var ddl = Assert.Single(_app.RanDdl);
        Assert.StartsWith("""ALTER TABLE "APP_USER"."KUNDEN" ADD""", ddl, StringComparison.Ordinal);
        Assert.Equal(targets, ran); // in the order of the list
        Assert.False(_app.Rollout.Current.Running);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), _app.Groups.RolloutTargetsOf("Kunde")!.Order());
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

        Assert.Same(shown, _app.Hub.Current);
        Assert.True(_app.Hub.Find(target.Id) is { Active.IsConnected: true });
        Assert.NotNull(_app.Hub.Find(target.Id)!.HiddenSince); // idle LINQ hosts of a hidden connection stop
        Assert.False(await _app.Lifecycle.ConnectInBackgroundAsync(target)); // connected already
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
