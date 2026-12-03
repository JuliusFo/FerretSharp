namespace FerretSharp.UI.State;

/// <summary>
/// What the app does with the WebView's errors once its browser process has ended (code review of WP-95, finding 1). The
/// WPF <c>WebView2</c> then throws <see cref="InvalidOperationException"/> from <c>CoreWebView2</c>, and the BlazorWebView
/// fork reads it, outside its <c>try</c>, for every message to the page – and throws every exception of its dispatcher
/// again on WPF's (ADR 0054). Each render (keep-alive round, status bar timer, a result from the background) would open an
/// error dialog, one over the other. While the browser is gone these errors are only logged, at most once per
/// <see cref="LogEvery"/>; the crash guard's own question about restarting stays.
/// </summary>
/// <param name="time">The clock of <see cref="LogEvery"/> (tests); the system's if null.</param>
public sealed class DeadWebViewErrors(TimeProvider? time = null)
{
    /// <summary>Errors after the first are logged again only after this long.</summary>
    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private DateTimeOffset? _logged;
    private int _skipped;

    /// <summary>
    /// The exception (or one it wraps) is one the WebView throws when it is dead: an <see cref="InvalidOperationException"/>
    /// (also <see cref="ObjectDisposedException"/>) thrown by WebView2 or the BlazorWebView. Exceptions of FerretSharp's
    /// own code still get their dialog.
    /// </summary>
    public static bool Matches(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is InvalidOperationException && FromWebView(exception.Source))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>An error was swallowed. True if it is to be logged now; <paramref name="skipped"/> counts those not logged since.</summary>
    public bool Report(out int skipped)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_logged is { } last && now - last < LogEvery)
            {
                _skipped++;
                skipped = 0;
                return false;
            }

            _logged = now;
            skipped = _skipped;
            _skipped = 0;
            return true;
        }
    }

    // Source is the assembly of the method that threw: Microsoft.Web.WebView2.Wpf/.Core, Microsoft.AspNetCore.Components.WebView(.Wpf).
    private static bool FromWebView(string? source) =>
        source is not null
        && (source.StartsWith("Microsoft.Web.WebView2", StringComparison.Ordinal)
            || source.StartsWith("Microsoft.AspNetCore.Components.WebView", StringComparison.Ordinal));
}
