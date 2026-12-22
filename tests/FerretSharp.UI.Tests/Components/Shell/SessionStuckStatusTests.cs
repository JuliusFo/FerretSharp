using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;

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

        App.SilentSince = null; // the session was given up
        App.Time.Advance(SessionStuckStatus.Interval);
        await status.WaitForAssertionAsync(() => Assert.Empty(status.FindAll("button")));
    }
}
