using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Connections;

/// <summary>
/// Review 3.83.0, A11: an import that overwrites an open connection with Prod left its sessions as they were – the list said
/// Prod, the open connection had no frame, no question before a commit – and nobody said so.
/// </summary>
public sealed class ConnectionImportDialogTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }

    [Fact]
    public async Task An_import_that_protects_an_open_connection_offers_to_reconnect()
    {
        var profile = TestApp.Profile("ERP");
        await App.Connections.SaveAsync(profile, "pw", Ct);
        await App.OpenAsync(App.Connections.Profiles.Single());
        var file = _folder.Combine("connections.json");
        await File.WriteAllTextAsync(file, FerretSharpConnections.Export([profile with { Kind = ConnectionKind.Prod, ReadOnly = true }], includeLocalPaths: false), Ct);
        var files = Substitute.For<IFileOpenService>();
        files.PickAsync(default!, default!).ReturnsForAnyArgs(file);
        Services.AddSingleton(files);
        Services.AddSingleton(new ConnectionTransfer(App.Connections, _folder.Combine("appdata")));
        var dialog = Render<ConnectionImportDialog>(p => p.AddCascadingValue(App.Shell));

        await dialog.Find("button.import-source").ClickAsync(new());
        await dialog.WaitForElementAsync("tbody input[type=checkbox]");
        await dialog.Find("tbody input[type=checkbox]").ChangeAsync(new() { Value = true });
        await dialog.Find("footer button.primary").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.Equal(profile.Id, App.Shell.ReconnectOffer?.Id));
        Assert.True(App.Connections.Profiles.Single().IsProduction);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-1: which build of the project runs is part of what "take over paths" agrees to; a
    /// configuration that is a path makes the connection one that cannot be imported.
    /// </summary>
    [Fact]
    public async Task The_preview_shows_the_build_configuration_of_a_linked_project()
    {
        var file = _folder.Combine("connections.json");
        var project = new Core.ClrModel.ClrProjectLink(@"C:\Repos\Shop\Shop.Data.csproj", "Release");
        await File.WriteAllTextAsync(file, FerretSharpConnections.Export(
        [
            TestApp.Profile("ERP") with { ClrProject = project },
            TestApp.Profile("CRM") with { ClrProject = project with { Configuration = @"\\host\share" } },
        ], includeLocalPaths: true), Ct);
        var files = Substitute.For<IFileOpenService>();
        files.PickAsync(default!, default!).ReturnsForAnyArgs(file);
        Services.AddSingleton(files);
        Services.AddSingleton(new ConnectionTransfer(App.Connections, _folder.Combine("appdata")));
        var dialog = Render<ConnectionImportDialog>(p => p.AddCascadingValue(App.Shell));

        await dialog.Find("button.import-source").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.Equal(@"C:\Repos\Shop\Shop.Data.csproj (Release)", dialog.Find(".import-paths").TextContent.Trim()));
        Assert.Contains("CRM", dialog.Find("tr.unsupported").TextContent, StringComparison.Ordinal);
    }
}
