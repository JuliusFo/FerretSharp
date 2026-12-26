using Bunit;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>The links of a toast; those of the notice list are in <see cref="NoticeStatusTests"/>.</summary>
public sealed class NoticeToastTests : ComponentTest
{
    /// <summary>Code review of small-index-hints-and-copy-limit, 3: a connection closed while the toast stood left its link to click.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_is_greyed_out_once_its_target_is_gone(bool there)
    {
        var followed = false;
        App.Shell.Notify("too many", links: [new NoticeLink("CSV", "saves", () =>
        {
            followed = true;
            return Task.CompletedTask;
        }) { IsAvailable = () => there }]);

        var toast = Render<NoticeToast>(p => p.AddCascadingValue(App.Shell).Add(t => t.Notice, App.Shell.Notice!));

        var link = toast.Find(".toast-links button");
        Assert.Equal((!there, there ? "saves" : ShellText.Notices_LinkGone), (link.HasAttribute("disabled"), link.GetAttribute("title")));
        if (there)
        {
            await toast.InvokeAsync(() => link.ClickAsync());
            Assert.Equal((true, null), (followed, App.Shell.Notice));
        }
    }
}
