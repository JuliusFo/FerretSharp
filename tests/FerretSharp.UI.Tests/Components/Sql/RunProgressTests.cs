using Bunit;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>What a run offers while it waits behind a call whose cancel nobody answers (review 3.83.0, A5).</summary>
public sealed class RunProgressTests : ComponentTest
{
    /// <summary>
    /// Code review R13, 2: only "Disconnect session" was left, which costs the open transaction – cancelling the wait costs nothing.
    /// </summary>
    [Fact]
    public async Task A_run_waiting_behind_a_silent_call_can_be_cancelled_or_the_session_given_up()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.GetDataAsync(id, Ct);
        App.SilentSince = DateTimeOffset.Now.AddMinutes(-1);
        var cancelled = false;

        var run = Render<RunProgress>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(App.Window)
            .Add(r => r.WorkspaceId, id).Add(r => r.Title, "Abfrage").Add(r => r.Started, DateTimeOffset.Now).Add(r => r.OnCancel, () => cancelled = true));

        Assert.Equal([CommonText.Cancel, SqlEditorText.Run_DisconnectSessionAsk], run.FindAll("button").Select(b => b.TextContent.Trim()));
        await run.Find("button").ClickAsync(new());
        Assert.True(cancelled);
        Assert.Equal([SqlEditorText.Run_DisconnectSessionAsk], run.FindAll("button").Select(b => b.TextContent.Trim()));
    }
}
