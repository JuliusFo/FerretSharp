using AngleSharp.Dom;
using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>The dialog for a time in the past (WP-78): what it hands on.</summary>
public sealed class TimePointDialogTests : ComponentTest
{
    [Fact]
    public async Task A_time_in_the_future_is_not_taken_with_enter_and_a_preset_is_its_own_time()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        TimeSpan? back = null;
        App.PointBack = span =>
        {
            back = span;
            return new DatabasePoint(4000, "FREE/FREEPDB1");
        };
        App.Time.SetUtcNow(DateTimeOffset.UtcNow); // the dialog goes by the machine's clock
        App.Shell.AskDiffStart(id);
        var dialog = Render<TimePointDialog>(p => p.AddCascadingValue(App.Shell).Add(d => d.Request, App.Shell.TimePoint!).Add(d => d.Lifecycle, App.Lifecycle));

        await FireAsync(dialog, "input", e => e.InputAsync(TimeChoice.ToInput(DateTimeOffset.Now.AddHours(1))));
        await FireAsync(dialog, "input", e => e.KeyDownAsync("Enter"));
        Assert.Null(back);
        Assert.NotNull(App.Shell.TimePoint); // still open

        await FireAsync(dialog, ".seg:nth-child(3)", e => e.ClickAsync());
        await FireAsync(dialog, "input", e => e.KeyDownAsync("Enter"));

        Assert.InRange(back!.Value, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(61));
        Assert.Null(App.Shell.TimePoint);
        Assert.Equal(4000, App.Lifecycle.DataDiffOf(id)!.Scn);
    }
}
