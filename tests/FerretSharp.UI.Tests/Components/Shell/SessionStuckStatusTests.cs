using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// Review 3.83.0, A5: the status bar offers "Disconnect session" for the shown workspace once a cancel stays unanswered – with
/// uncommitted work the write buttons beside it do.
/// </summary>
public sealed class SessionStuckStatusTests : ComponentTest
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_silent_session_offers_the_way_out_unless_the_write_buttons_do(bool withWork, bool shown)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.GetDataAsync(id, Ct);
        if (withWork)
        {
            App.AddPendingWork(scope);
        }

        var status = Render<SessionStuckStatus>(p => p.AddCascadingValue(App.Shell).Add(s => s.Lifecycle, App.Lifecycle));
        App.Time.Advance(SessionStuckStatus.Interval);
        Assert.Empty(status.FindAll("button"));

        App.SilentSince = App.Time.GetUtcNow();
        App.Time.Advance(SessionWaits.CancelGrace + SessionStuckStatus.Interval);

        if (!shown)
        {
            Assert.Empty(status.FindAll("button"));
            return;
        }

        await status.WaitForAssertionAsync(() => Assert.Equal(SqlEditorText.Run_DisconnectSessionAsk, status.Find("button.danger").TextContent));
        await status.Find("button.danger").ClickAsync(new());
        Assert.Equal(id, App.Lifecycle.ConfirmReset);

        // Review 3.83.0, A28: another workspace becoming active showed it for up to two seconds, with a button for that one.
        await scope.Workspaces.CreateAsync("Zweiter");
        App.Pump();
        status.Render();
        Assert.Empty(status.FindAll("button"));
        scope.Workspaces.Activate(id);
        App.Pump();

        App.SilentSince = null; // the session was given up
        App.Time.Advance(SessionStuckStatus.Interval);
        await status.WaitForAssertionAsync(() => Assert.Empty(status.FindAll("button")));
    }

    /// <summary>
    /// Code review R13, 1: DDL that merely runs long (an index of a minute) was called a session that does not answer – and
    /// confirming cancelled it. Locking that takes long offers the way out, in its own words.
    /// </summary>
    [Theory]
    [InlineData(WorkKind.Ddl, false)]
    [InlineData(WorkKind.Lock, true)]
    public async Task Work_that_runs_long_is_no_silent_session(WorkKind kind, bool offered)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        using var running = App.Editing.TryBegin(scope.Workspaces.Active!.Id, kind).Run!;
        var status = Render<SessionStuckStatus>(p => p.AddCascadingValue(App.Shell).Add(s => s.Lifecycle, App.Lifecycle));

        App.Time.Advance(SessionWaits.StuckAfter + SessionStuckStatus.Interval);

        if (offered)
        {
            await status.WaitForAssertionAsync(() => Assert.Contains(ShellText.Status_LockingLong, status.Markup, StringComparison.Ordinal));
            Assert.Single(status.FindAll("button"));
        }
        else
        {
            Assert.True(App.Editing.IsStuck(scope.Workspaces.Active!.Id)); // what the status bar asked before
            Assert.False(App.Editing.IsSilent(scope.Workspaces.Active!.Id));
            await Task.Delay(100, Ct); // rendered by a timer's callback, if at all
            Assert.Empty(status.FindAll("button"));
        }

        Assert.DoesNotContain(ShellText.Status_SessionSilent, status.Markup, StringComparison.Ordinal);
    }
}
