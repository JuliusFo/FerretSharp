using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// WP-101: a read in the background on a workspace's session whose cancel the database never answers (a silent VPN) held the
/// session until TCP gave up – the status bar showed "Cancel" with nothing behind it. After the grace it offers to disconnect
/// the workspace's session; a read of no session (rows already loaded) has nothing to disconnect.
/// </summary>
public sealed class ExportStatusTests : ComponentTest
{
    private IRenderedComponent<ExportStatus> RenderStatus() =>
        Render<ExportStatus>(p => p.AddCascadingValue(App.Shell).Add(s => s.Lifecycle, App.Lifecycle));

    /// <summary>
    /// A read of a time travel or watched tab reads on another session than the workspace's (review WP-101, 4): disconnecting
    /// the workspace's would have cost its transaction and left the hang. That session goes without a question.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancel_the_session_does_not_answer_offers_to_disconnect_the_session_it_reads_on(bool ownSession)
    {
        var workspaceId = Guid.NewGuid();
        var resets = 0;
        var read = await InvokeOnRenderer(() => App.Shell.BackgroundReads.Start("Kunden.xlsx", null, workspaceId: workspaceId,
            resetSession: ownSession ? () => resets++ : null));
        var status = RenderStatus();

        await status.Find("button").ClickAsync(new());

        Assert.NotNull(read.CancelledAt);
        await status.WaitForAssertionAsync(() => Assert.Contains(SqlEditorText.Run_Canceling, status.Markup, StringComparison.Ordinal));
        Assert.Empty(status.FindAll("button"));

        App.Time.Advance(SessionWaits.CancelGrace);
        await status.WaitForAssertionAsync(() => Assert.Equal(
            ownSession ? SqlEditorText.Run_DisconnectSession : SqlEditorText.Run_DisconnectSessionAsk, status.Find("button.danger").TextContent));
        await status.Find("button.danger").ClickAsync(new());

        Assert.Equal(ownSession ? null : workspaceId, App.Lifecycle.ConfirmReset);
        Assert.Equal(ownSession ? 1 : 0, resets);
    }

    [Fact]
    public async Task A_cancelled_read_of_no_session_only_says_it_is_cancelling()
    {
        await InvokeOnRenderer(() => App.Shell.BackgroundReads.Start("Kunden.csv", null));
        var status = RenderStatus();

        await status.Find("button").ClickAsync(new());
        App.Time.Advance(SessionWaits.CancelGrace);

        await status.WaitForAssertionAsync(() => Assert.Contains(SqlEditorText.Run_Canceling, status.Markup, StringComparison.Ordinal));
        Assert.Empty(status.FindAll("button"));
    }

    private Task<T> InvokeOnRenderer<T>(Func<T> work) => Renderer.Dispatcher.InvokeAsync(work);
}
