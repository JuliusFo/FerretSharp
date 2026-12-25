using System.Globalization;
using System.Text.RegularExpressions;

namespace FerretSharp.Core.Connections.Transfer;

/// <summary>
/// The address in an Oracle thin JDBC URL, for imported connections that only have a URL (WP-35):
/// <c>jdbc:oracle:thin:@//host:port/service</c>, <c>jdbc:oracle:thin:@host:port/service</c> and
/// <c>jdbc:oracle:thin:@host:port:SID</c>. Anything else (a <c>(DESCRIPTION=…)</c>, a TNS alias, LDAP) is not read.
/// Credentials in the URL (<c>user/password@</c>) are skipped, never kept.
/// </summary>
public static partial class JdbcUrl
{
    public static HostPortAddress? TryParse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var match = ThinUrl().Match(url.Trim());
        if (!match.Success)
        {
            return null;
        }

        var port = HostPortAddress.DefaultPort;
        if (match.Groups["port"].Success
            && !int.TryParse(match.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out port))
        {
            return null;
        }

        var host = match.Groups["host"].Value;
        return match.Groups["sep"].Value == ":"
            ? new HostPortAddress(host, port, null, match.Groups["name"].Value)
            : new HostPortAddress(host, port, match.Groups["name"].Value, null);
    }

    /// <summary>
    /// A URL as the preview may show it, also one FerretSharp cannot read: without anything between the driver and the last
    /// <c>@</c> (<c>user/password</c>; a password may hold an <c>@</c>, review 3.31.0, A42) and without the parameters behind the
    /// address (<c>?password=…</c>). Where a <c>?</c> stands before the last <c>@</c>, what follows may be the rest of a password:
    /// nothing of it is shown (deep review 3.84.0 outside-input, OI9).
    /// </summary>
    public static string? ForDisplay(string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        var at = url.LastIndexOf('@');
        if (at >= 0)
        {
            url = Driver().Match(url[..at]).Value + (url.AsSpan(0, at).Contains('?') ? "@…" : url[at..]);
        }

        return url.IndexOf('?') is >= 0 and var parameters ? url[..parameters] : url;
    }

    /// <summary><c>jdbc:oracle:thin:</c>, <c>jdbc:oracle:</c> – or nothing.</summary>
    [GeneratedRegex(@"^(?:jdbc:[a-z0-9]+:(?:[a-z0-9]+:)?)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Driver();

    // Port is optional only in the service form (a SID needs host:port:SID).
    [GeneratedRegex(@"^jdbc:oracle:thin:(?:.*)@(?://)?(?<host>[A-Za-z0-9._-]+)(?::(?<port>\d{1,5}))?(?<sep>[/:])(?<name>[A-Za-z0-9._$#-]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThinUrl();
}
