using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>The bell in the status bar (WP-110): its count follows notices of any window, opening the list marks them as seen.</summary>
public sealed class NoticeStatusTests : ComponentTest
{
    private IRenderedComponent<NoticeStatus> RenderBell() => Render<NoticeStatus>(p => p.AddCascadingValue(App.Shell));

    [Fact]
    public async Task The_count_follows_and_goes_when_the_list_opens()
    {
        await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var bell = RenderBell();
        Assert.Empty(bell.FindAll(".notice-count"));

        App.OpenWindow().State.Notify("not saved", level: NoticeLevel.Error, on: NoticeSource.App); // from another window
        await bell.WaitForAssertionAsync(() => Assert.Equal("1", bell.Find(".notice-count").TextContent));
        Assert.Contains("error", bell.Find("button.notice-status").ClassList);

        await bell.Find("button.notice-status").ClickAsync(new MouseEventArgs());

        Assert.Empty(bell.FindAll(".notice-count"));
        Assert.Equal("not saved", bell.Find(".notice-entry.error.fresh .notice-text").TextContent);

        App.Shell.Notify("lost", level: NoticeLevel.Error); // the list is open: seen as it comes, still marked as new
        await bell.WaitForAssertionAsync(() => Assert.Equal(2, bell.FindAll(".notice-entry.fresh").Count));
        Assert.Empty(bell.FindAll(".notice-count"));
        Assert.Contains("Kasse", bell.Find(".notice-connection").TextContent);
    }

    [Fact]
    public async Task A_link_works_while_its_target_is_there()
    {
        var (there, followed) = (true, 0);
        App.Shell.Notify("drift", links: [new NoticeLink("KUNDEN", "opens", () =>
        {
            followed++;
            return Task.CompletedTask;
        }) { IsAvailable = () => there }]);
        var bell = RenderBell();

        await bell.Find("button.notice-status").ClickAsync(new MouseEventArgs());
        await bell.Find(".notice-entry .link-btn").ClickAsync(new MouseEventArgs());
        Assert.Equal(1, followed);
        Assert.Empty(bell.FindAll(".notice-entry")); // closed: it would cover what the link opened

        there = false;
        await bell.Find("button.notice-status").ClickAsync(new MouseEventArgs());
        var gone = bell.Find(".notice-entry .link-btn");
        Assert.True(gone.HasAttribute("disabled"));
        Assert.Equal(ShellText.Notices_LinkGone, gone.GetAttribute("title"));
    }

    /// <summary>E2E: the notice names the filter values a link carries out of Prod; the list keeps only that it did.</summary>
    [Fact]
    public async Task A_link_copied_from_prod_leaves_its_values_out_of_the_list()
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var prod = TestApp.Profile("Kasse", ConnectionKind.Prod);
        await App.OpenAsync(prod);
        var link = new TableLink("Kasse", null, "APP_USER", "KUNDEN", [new FilterCondition("NAME", FilterOperator.Equals, ["Müller"])], [], TabMode.Data);

        await LinkCopy.CopyAsync(App.Shell, new DomModule(JSInterop.JSRuntime), prod, link);

        Assert.Contains("Müller", Assert.Single(App.Shell.Notice!.Warnings));
        var entry = App.Shell.Work.Notices.Entries[0];
        Assert.Empty(entry.Warnings);
        Assert.EndsWith("(Produktion).", entry.Text); // no colon before nothing
    }
}
