using Bunit;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>Review 3.84.0 saved-state, GS2: a workspace that cannot be saved is seen, also one of a connection in the background.</summary>
public sealed class UnsavedWorkspaceTests : ComponentTest
{
    [Fact]
    public async Task The_status_bar_and_the_question_name_the_workspace_of_a_connection_in_the_background()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        App.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        App.Shell.OpenSql("SELECT 1 FROM dual");
        App.Shell.MarkDirty();
        await test.Workspaces.FlushAsync();
        App.WorkspaceStore.FailSaves = null;
        var shown = await App.OpenAsync(TestApp.Profile("Dev"));
        App.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        Assert.Null(shown.Workspaces.SaveError);

        ComponentFactories.AddStub(type => type.Assembly == typeof(StatusBar).Assembly && type != typeof(StatusBar));
        var bar = Render<StatusBar>(p => p.AddCascadingValue(App.Window).AddCascadingValue(shown).AddCascadingValue(shown.Active).AddCascadingValue(shown.Workspaces)
            .AddCascadingValue(shown.Models).AddCascadingValue(shown.Usage).AddCascadingValue(App.Shell).Add(b => b.Lifecycle, App.Lifecycle));

        var item = bar.FindAll(".item.error").Single(i => i.TextContent.Contains(ShellText.Status_WorkspaceNotSaved, StringComparison.Ordinal));
        Assert.Matches("^Test: .*Datenträger voll$", item.GetAttribute("title"));
    }

    [Fact]
    public async Task The_question_offers_to_try_again()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        App.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        App.Shell.OpenSql("SELECT 1 FROM dual");
        await App.Lifecycle.DisconnectAsync(test);

        var host = Render<DialogHost>(p => p.AddCascadingValue(test.Active).AddCascadingValue(App.Shell).Add(d => d.Lifecycle, App.Lifecycle));

        Assert.Contains("Test › Workspace 1", host.Markup);
        Assert.Contains("Datenträger voll", host.Markup);
        App.WorkspaceStore.FailSaves = null;
        await host.FindAll("footer button").Single(b => b.TextContent == CommonText.TryAgain).ClickAsync(new());

        Assert.Null(App.Hub.Find(test.Id));
        Assert.Single(App.WorkspaceStore.Saved.Values.Single(w => w.ConnectionId == test.Id).Tabs);
    }
}
