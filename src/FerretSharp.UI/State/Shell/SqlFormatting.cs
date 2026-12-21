using FerretSharp.Core.Query;
using FerretSharp.Core.Settings;
using Microsoft.JSInterop;

namespace FerretSharp.UI.State;

/// <summary>
/// Formatting SQL in the WebView (WP-111, ADR 0070): <see cref="SqlFormat"/> decides what is formatted and what is taken
/// back, <c>js/sqlFormat.js</c> runs sql-formatter on single statements – the module is imported only when something is
/// formatted. One per component; dispose it with the component. Keyword case and indent come from the settings.
/// </summary>
public sealed class SqlFormatting(IJSRuntime js, AppSettingsService settings)
    : JsModule(js, Path), ISqlFormatter
{
    public const string Path = "./_content/FerretSharp.UI/js/sqlFormat.js";

    /// <summary>The settings' keyword case and indent.</summary>
    public SqlFormatOptions Options => new(settings.Current.SqlFormatKeywordCase, settings.Current.SqlFormatIndent);

    /// <inheritdoc cref="SqlFormat.FormatAsync"/>
    public Task<SqlFormatResult> FormatAsync(string text, int selectionStart, int selectionEnd, CancellationToken cancellationToken) =>
        SqlFormat.FormatAsync(text, selectionStart, selectionEnd, this, Options, cancellationToken);

    /// <summary>A text formatted as a whole (shown SQL): the formatted text, or the text itself if nothing could be formatted.</summary>
    public async Task<string> FormattedAsync(string text, CancellationToken cancellationToken) =>
        (await FormatAsync(text, 0, 0, cancellationToken)).Apply(text);

    /// <summary>Gone (component disposed, page away): every statement as not read, so nothing changes.</summary>
    async Task<IReadOnlyList<string?>> ISqlFormatter.FormatAsync(IReadOnlyList<string> statements, SqlFormatOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var formatted = await InvokeAsync<string?[]?>("formatStatements", statements, new { keywordCase = options.KeywordCase.ToString(), indent = options.Blanks });
        return formatted ?? new string?[statements.Count];
    }
}
