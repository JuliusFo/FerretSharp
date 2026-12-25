using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// Review 3.76.0 structure, B8: the confirmation of a Prod commit names the connection of the workspace that commits – a commit
/// can be asked for a workspace in the background (the workspace overview), while another connection is shown.
/// </summary>
public sealed class CommitConfirmationTests : ComponentTest
{
    [Fact]
    public async Task A_prod_commit_names_the_connection_of_its_workspace_not_the_one_shown()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        var workspace = App.WorkspaceOf(prod);
        var dev = await App.OpenAsync(TestApp.Profile("Spielwiese")); // shown
        await App.Lifecycle.RequestCommitAsync(workspace);

        var host = Render<DialogHost>(p => p
            .AddCascadingValue(dev.Active)
            .AddCascadingValue(App.Shell)
            .Add(d => d.Lifecycle, App.Lifecycle));

        var text = host.Find(".modal").TextContent;
        Assert.Contains("Kasse", text);
        Assert.DoesNotContain("Spielwiese", text);
    }

    /// <summary>
    /// Review of fix-backlog-ui: the dialog took what it compared with from its latest render, so nothing was ever new. The same
    /// cell with another value changes neither number nor list: only what was shown as it was asked tells.
    /// </summary>
    [Fact]
    public async Task Another_value_of_the_same_cell_while_the_question_is_open_is_asked_about_again()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        var workspace = App.WorkspaceOf(prod);
        await App.Lifecycle.UnlockAsync(workspace.WorkspaceId);
        var tab = App.AddPendingWork(prod);
        await App.Lifecycle.RequestCommitAsync(workspace);
        var host = Render<DialogHost>(p => p
            .AddCascadingValue(prod.Active)
            .AddCascadingValue(App.Shell)
            .Add(d => d.Lifecycle, App.Lifecycle));
        var asked = host.Find(".modal").TextContent;

        var change = tab.Changes!.PendingOperations().Single().Change;
        tab.Changes.SetValue(change, 0, "7");
        App.Shell.NotifyChanged();
        host.Render();
        Assert.Equal(asked, host.Find(".modal").TextContent);
        await host.Find(".danger-solid").ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.Equal(1, App.Editing.SummaryOf(workspace).Pending); // not committed
        Assert.Contains(ShellText.Leave_Again, host.Find(".modal").TextContent);
    }

    /// <summary>The same before disconnecting; and rows that became pending since are named, not "nothing open" (second pass of the review).</summary>
    [Theory]
    [InlineData("-solid")] // commit
    [InlineData("")] // discard
    public async Task A_row_changed_while_the_leave_question_is_open_is_shown_and_asked_about_again(string button)
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        var workspace = App.WorkspaceOf(prod);
        await App.Lifecycle.UnlockAsync(workspace.WorkspaceId);
        await App.WriteAsync(prod);
        await App.Lifecycle.DisconnectAsync(prod);
        var host = Render<DialogHost>(p => p
            .AddCascadingValue(prod.Active)
            .AddCascadingValue(App.Shell)
            .Add(d => d.Lifecycle, App.Lifecycle));

        App.AddPendingWork(prod);
        host.Render();
        Assert.Contains(TextFormat.Format(ShellText.Dialogs_CommitPendingTab, TestApp.Kunden.DisplayName, 1), host.Find(".modal").TextContent);
        await host.Find($".danger{button}").ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.Equal((1, true), (App.Editing.SummaryOf(workspace).Pending, App.Lifecycle.PendingLeave?.Again));

        await host.Find($".danger{button}").ClickAsync(new MouseEventArgs { Detail = 2 }); // nobody has read the new question yet
        Assert.Equal(1, App.Editing.SummaryOf(workspace).Pending);
        Assert.NotNull(App.Lifecycle.PendingLeave);

        await host.Find($".danger{button}").ClickAsync(new MouseEventArgs { Detail = 1 });
        Assert.Null(App.Lifecycle.PendingLeave);
    }

    /// <summary>
    /// More came in than the dialog showed: it asks again and says so, with the focus on "Cancel" – and the second click of a double
    /// click does not answer the question nobody has read.
    /// </summary>
    [Fact]
    public async Task A_double_click_does_not_answer_the_question_asked_again()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        var workspace = App.WorkspaceOf(prod);
        await App.Lifecycle.UnlockAsync(workspace.WorkspaceId);
        App.AddPendingWork(prod);
        await App.Lifecycle.RequestCommitAsync(workspace);
        var host = Render<DialogHost>(p => p
            .AddCascadingValue(prod.Active)
            .AddCascadingValue(App.Shell)
            .Add(d => d.Lifecycle, App.Lifecycle));
        Assert.DoesNotContain(ShellText.Leave_Again, host.Find(".modal").TextContent);
        App.AddPendingWork(prod);
        App.Shell.NotifyChanged(); // a tab in a window of its own draws the dialog again

        await host.Find(".danger-solid").ClickAsync(new MouseEventArgs { Detail = 1 });
        Assert.Contains(ShellText.Leave_Again, host.Find(".modal").TextContent);
        JSInterop.VerifyFocusAsyncInvoke(calledTimes: 2); // a new dialog: "Cancel" has the focus again

        await host.Find(".danger-solid").ClickAsync(new MouseEventArgs { Detail = 2 });
        Assert.Equal(2, App.Editing.SummaryOf(workspace).Pending);

        await host.Find(".danger-solid").ClickAsync(new MouseEventArgs { Detail = 1 });
        Assert.False(App.Editing.SummaryOf(workspace).HasWork);
    }
}
