using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;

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
}
