using FerretSharp.UI.State;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Code review of WP-95, finding 1: after the WebView's browser process ended, every render threw from the dead control and
/// each exception opened an error dialog. Those errors are only logged, at most once a minute; FerretSharp's own still
/// get their dialog.
/// </summary>
public sealed class DeadWebViewErrorsTests
{
    private static Exception Thrown(Exception e, string? source)
    {
        e.Source = source;
        return e;
    }

    [Theory]
    [InlineData("Microsoft.Web.WebView2.Wpf", true)] // CoreWebView2 after the browser exited
    [InlineData("Microsoft.Web.WebView2.Core", true)]
    [InlineData("Microsoft.AspNetCore.Components.WebView", true)]
    [InlineData("Microsoft.AspNetCore.Components.WebView.Wpf", true)]
    [InlineData("FerretSharp.UI", false)] // a bug of the app keeps its dialog
    [InlineData(null, false)]
    public void Only_invalid_operations_of_the_webview_count(string? source, bool expected)
    {
        Assert.Equal(expected, DeadWebViewErrors.Matches(Thrown(new InvalidOperationException("dead"), source)));
        Assert.Equal(expected, DeadWebViewErrors.Matches(Thrown(new ObjectDisposedException("CoreWebView2"), source)));
        Assert.Equal(expected, DeadWebViewErrors.Matches(new AggregateException(Thrown(new InvalidOperationException("dead"), source))));
    }

    [Fact]
    public void Other_exceptions_of_the_webview_keep_their_dialog()
    {
        Assert.False(DeadWebViewErrors.Matches(Thrown(new ArgumentException("bad"), "Microsoft.Web.WebView2.Wpf")));
        Assert.False(DeadWebViewErrors.Matches(null));
    }

    [Fact]
    public void Logs_the_first_then_once_a_minute_with_the_number_not_logged()
    {
        var time = new FakeTimeProvider();
        var errors = new DeadWebViewErrors(time);

        Assert.True(errors.Report(out var skipped));
        Assert.Equal(0, skipped);
        Assert.False(errors.Report(out _));
        Assert.False(errors.Report(out _));

        time.Advance(DeadWebViewErrors.LogEvery);
        Assert.True(errors.Report(out skipped));
        Assert.Equal(2, skipped);
    }
}
