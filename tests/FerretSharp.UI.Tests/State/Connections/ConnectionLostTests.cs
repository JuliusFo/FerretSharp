using FerretSharp.Core.Connections;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// A lost session belongs to its connection (WP-24: several are open). Before R3a the shell kept one global "lost" flag:
/// a background connection's loss showed the banner on the healthy one, and "Neu verbinden" stopped every later question
/// about uncommitted work.
/// </summary>
public sealed class ConnectionLostTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>
    /// Review 3.76.0 structure, B7 (A4): "Try again" after a failed connection passes the profile the session tried with – the
    /// address or user corrected in the dialog meanwhile (offer to reconnect declined) was not taken. Connecting looks up the
    /// saved profile itself now.
    /// </summary>
    [Fact]
    public async Task Trying_again_after_a_failed_connection_takes_the_profile_as_saved_since()
    {
        var profile = TestApp.Profile("Test");
        await _app.Connections.SaveAsync(profile, "pw", TestContext.Current.CancellationToken);
        _app.FailOpen = () => new DatabaseException("ORA-01017: invalid username/password; logon denied", "ORA-01017");
        await _app.Lifecycle.ConnectAsync(profile);
        var scope = _app.Hub.Find(profile.Id)!;
        await Wait.UntilAsync(() => scope.Active.Status == ConnectionStatus.Failed, "the failed connection");

        await _app.Connections.SaveAsync(profile with { User = "app_owner" }, null, TestContext.Current.CancellationToken);
        _app.FailOpen = null;
        await _app.Lifecycle.ConnectAsync(scope.Active.Profile!); // what "Try again" passes

        await Wait.UntilAsync(() => scope.Active.IsConnected, "the connection tried again");
        Assert.Equal("app_owner", scope.Active.Profile!.User);
    }

    [Fact]
    public async Task Lost_session_of_a_background_connection_marks_only_that_connection()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));

        var result = await _app.Shell.CallDbAsync<int>(NullLogger.Instance, test.Active, () => throw TestApp.LostError());

        Assert.NotNull(result.Error);
        Assert.NotNull(test.Lost);
        Assert.Null(dev.Lost);
        Assert.Same(dev, _app.Window.Shown);
    }

    [Fact]
    public async Task Other_errors_do_not_count_as_lost()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));

        await _app.Shell.CallDbAsync<int>(NullLogger.Instance, test.Active, () => throw new DatabaseException("table or view does not exist", "ORA-00942"));

        Assert.Null(test.Lost);
    }

    [Fact]
    public async Task Leaving_still_asks_about_the_healthy_connection_while_another_is_lost()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        _app.AddPendingWork(test);
        _app.AddPendingWork(dev);
        test.Active.ReportLost(TestApp.LostError());

        var exited = false;
        await _app.Lifecycle.RequestExitAsync(() => exited = true);

        Assert.False(exited);
        Assert.Equal([test.Workspaces.Active!.Id], _app.Lifecycle.ConfirmDrop!.Items.Select(i => i.Workspace.WorkspaceId)); // named first: it cannot be written
        await _app.Lifecycle.DropAndContinueAsync();
        Assert.False(exited);
        Assert.Equal([dev.Workspaces.Active!.Id], _app.Lifecycle.PendingLeave!.WorkspaceIds);
        Assert.False(_app.Lifecycle.CanExit);
    }

    /// <summary>Review 3.83.0 windows, A4, decision of the user: it went without a word, unlike with "Disconnect" and "Reconnect".</summary>
    [Fact]
    public async Task Work_of_a_lost_connection_is_named_before_exiting()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.OpenAsync(TestApp.Profile("Dev"));
        _app.AddPendingWork(test);

        Assert.False(_app.Lifecycle.CanExit);

        test.Active.ReportLost(TestApp.LostError());

        Assert.False(_app.Lifecycle.CanExit);
        var exited = false;
        await _app.Lifecycle.RequestExitAsync(() => exited = true);
        Assert.NotNull(_app.Lifecycle.ConfirmDrop);
        await _app.Lifecycle.DropAndContinueAsync();
        Assert.True(exited);
    }

    [Fact]
    public async Task Reconnecting_one_connection_keeps_asking_about_the_others()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        _app.AddPendingWork(dev);
        test.Active.ReportLost(TestApp.LostError());

        await _app.Lifecycle.ReconnectAsync(test.Profile!);

        Assert.Null(test.Lost); // the banner goes away right away
        var closed = false;
        await _app.Lifecycle.GuardAsync("Workspace schließen", [_app.WorkspaceOf(dev)], () =>
        {
            closed = true;
            return Task.CompletedTask;
        });

        Assert.False(closed);
        Assert.NotNull(_app.Lifecycle.PendingLeave);
    }

    /// <summary>
    /// CI on main after #241: "Reconnect" took the banner away while the connection still counted as connected, with the lost
    /// sessions attached – until the connect task set "connecting". A UI turn in that gap restored the workspaces' tabs on
    /// the lost sessions and showed a waiting tab window's tab again; closing those sessions then left no active workspace.
    /// The connection counts as connecting from the moment the banner goes.
    /// </summary>
    [Fact]
    public async Task Reconnecting_restores_nothing_on_the_lost_sessions()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        test.Active.ReportLost(TestApp.LostError());
        bool? connectedInGap = null;
        var restoredInGap = false;
        test.Active.Changed += () =>
        {
            if (connectedInGap is null && test.Lost is null)
            {
                _app.Pump(); // the UI thread gets to the change before the connect task does
                connectedInGap = test.Active.IsConnected;
                restoredInGap = _app.Shell.AllWorkspaces.Any(w => w.ConnectionId == test.Id);
            }
        };

        await _app.Lifecycle.ReconnectAsync(test.Profile!);

        Assert.False(connectedInGap);
        Assert.False(restoredInGap);
        await Wait.UntilAsync(() =>
        {
            _app.Pump();
            return test.Active.IsConnected && _app.Shell.AllWorkspaces.Any(w => w.ConnectionId == test.Id);
        }, "the workspaces restored once connected");
        var restored = _app.Shell.AllWorkspaces.Where(w => w.ConnectionId == test.Id).ToList();
        Assert.Equal(test.Workspaces.Open.Select(w => w.Id), restored.Select(w => w.WorkspaceId)); // each once, none twice
        Assert.Contains(restored, w => w.WorkspaceId == test.Workspaces.Active!.Id);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
