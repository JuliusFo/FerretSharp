using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>
/// The settings page follows what changes while it is shown (code review of WP-66, points 2 and 6 – checked by hand
/// until WP-96). The sections are stubs: each is a component of its own, the page only decides which ones show.
/// </summary>
public sealed class SettingsPageTests : ComponentTest
{
    public SettingsPageTests()
    {
        Services.AddSingleton(new UpdateState(Substitute.For<IAppUpdater>(), App.Settings, new ExitGuard(), NullLogger<UpdateState>.Instance));
        ComponentFactories.AddStub(type => type.Namespace == typeof(SettingsPage).Namespace && type != typeof(SettingsPage));
    }

    private IRenderedComponent<SettingsPage> RenderPage() => Render<SettingsPage>(p => p.AddCascadingValue(App.Shell));

    private static string Label(SettingsPart part) => SettingsCatalog.Parts.Single(p => p.Item1 == part).Item2;

    private static string Current(IRenderedComponent<SettingsPage> page) => page.Find(".settings-nav-item[aria-current=page]").TextContent.Trim();

    /// <summary>A group's "Audit template…" with the page open did nothing (point 2): the request stayed unread until the next visit.</summary>
    [Fact]
    public void A_section_requested_while_the_page_is_shown_is_shown()
    {
        App.Shell.ShowSettings(SettingsPart.DataView);
        var page = RenderPage();
        Assert.Equal(Label(SettingsPart.DataView), Current(page));

        App.Shell.ShowSettings(SettingsPart.Audit);

        page.WaitForAssertion(() => Assert.Equal(Label(SettingsPart.Audit), Current(page)));
        Assert.Null(App.Shell.RequestedSettingsPart);
    }

    /// <summary>
    /// The search finds a connection's key by the connection's name; renaming the connection changes no shortcut, so the
    /// search went stale (point 6).
    /// </summary>
    [Fact]
    public async Task The_search_finds_a_connection_with_a_key_by_its_name_after_a_rename()
    {
        var kasse = TestApp.Profile("Kasse");
        await App.Connections.SaveManyAsync([kasse], Ct);
        await App.Shortcuts.SetConnectionAsync(kasse.Id, KeyChord.Parse("alt+1"));
        var page = RenderPage();

        await page.Find(".settings-search input").InputAsync(new ChangeEventArgs { Value = "Quokka" });
        Assert.NotEmpty(page.FindAll(".settings-no-match"));

        await App.Connections.SaveAsync(kasse with { Name = "Quokka" }, null, Ct);

        await page.WaitForAssertionAsync(() => Assert.Empty(page.FindAll(".settings-no-match")));
        Assert.DoesNotContain("dim", page.FindAll(".settings-nav-item").Single(b => b.TextContent.Trim() == Label(SettingsPart.Shortcuts)).ClassList);
    }
}
