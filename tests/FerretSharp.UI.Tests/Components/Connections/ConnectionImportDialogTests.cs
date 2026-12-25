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

    /// <summary>A dialog that read an export of <paramref name="colleague"/>.</summary>
    private async Task<IRenderedComponent<ConnectionImportDialog>> ReadAsync(ConnectionProfile colleague)
    {
        var file = _folder.Combine("connections.json");
        await File.WriteAllTextAsync(file, FerretSharpConnections.Export([colleague], includeLocalPaths: false), Ct);
        var files = Substitute.For<IFileOpenService>();
        files.PickAsync(default!, default!).ReturnsForAnyArgs(file);
        Services.AddSingleton(files);
        Services.AddSingleton(new ConnectionTransfer(App.Connections, _folder.Combine("appdata")));
        var dialog = Render<ConnectionImportDialog>(p => p.AddCascadingValue(App.Shell));
        await dialog.Find("button.import-source").ClickAsync(new());
        await dialog.WaitForElementAsync("tbody input[type=checkbox]");
        return dialog;
    }

    /// <summary>
    /// Deep review 3.84.0 outside-input, OI11 and OI12: the preview did not show the schema, app environment and hidden columns it
    /// saves, and as a copy it no longer said that the same connection is there as production.
    /// </summary>
    [Fact]
    public async Task The_preview_shows_what_is_saved_and_the_production_connection_beside_a_copy()
    {
        var own = TestApp.Profile("ERP", ConnectionKind.Prod) with { AppEnvironment = "erp-prod" };
        await App.Connections.SaveAsync(own, null, Ct);
        var dialog = await ReadAsync(own with
        {
            Kind = ConnectionKind.Dev, ReadOnly = false, DefaultSchema = "ERP_TEST", AppEnvironment = "erp-test", AgentHiddenColumns = "KUNDE.IBAN\n*.EMAIL",
        });

        await dialog.Find("tbody input[type=checkbox]").ChangeAsync(new() { Value = true });
        Assert.Equal("Schema: ERP_TEST · Für Agenten ausgeblendet: KUNDE.IBAN, *.EMAIL", dialog.Find(".import-more").TextContent); // its own environment stays

        await dialog.Find("td.status select").ChangeAsync(new() { Value = nameof(DuplicateAction.Copy) });
        Assert.Contains("App-Umgebung: erp-test", dialog.Find(".import-more").TextContent, StringComparison.Ordinal);
        Assert.Equal("vorhanden als Produktion", dialog.Find(".import-sub").TextContent);
    }

    /// <summary>OI1: changed in another window, the dialog stays open with the new preview and says why nothing was imported.</summary>
    [Fact]
    public async Task A_connection_changed_meanwhile_is_shown_again_instead_of_overwritten()
    {
        var own = TestApp.Profile("ERP");
        await App.Connections.SaveAsync(own, null, Ct);
        var dialog = await ReadAsync(own);
        await dialog.Find("tbody input[type=checkbox]").ChangeAsync(new() { Value = true });
        Assert.Empty(dialog.FindAll(".import-lock"));

        await App.Connections.SaveAsync(own with { ReadOnly = true }, null, Ct);
        await dialog.Find("footer button.primary").ClickAsync(new());

        Assert.StartsWith("Nichts importiert:", dialog.Find("footer .field-error").TextContent, StringComparison.Ordinal);
        Assert.Single(dialog.FindAll(".import-lock"));
        Assert.True(App.Connections.Profiles.Single().ReadOnly);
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
        Assert.Empty(dialog.FindAll("tr.unsupported")); // its paths are left out as long as the box is not ticked
        await dialog.Find(".import-paths-option input").ChangeAsync(new() { Value = true });
        Assert.Contains("CRM", dialog.Find("tr.unsupported").TextContent, StringComparison.Ordinal);
    }
}
