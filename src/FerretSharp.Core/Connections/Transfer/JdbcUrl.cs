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
    /// A URL as the preview may show it, also one FerretSharp cannot read: the driver and what reads as an address, "…" for
    /// everything else. The other way round – taking out what looks like credentials – kept missing one:
    /// <c>thin:scott/tiger</c>, <c>;password=…</c>, <c>&amp;password=…</c>, a password with an <c>@</c> (review 3.31.0, A42; deep
    /// review 3.84.0 outside-input, OI9; code review R23, 8).
    /// </summary>
    public static string? ForDisplay(string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        var driver = Driver().Match(url).Value;
        var rest = url[driver.Length..];
        var at = rest.LastIndexOf('@');
        var (before, address) = at < 0 ? ("", rest) : (rest[..at], rest[(at + 1)..]);
        address = address.IndexOfAny(['?', ';', '&']) is >= 0 and var parameters ? address[..parameters] : address;

        // Behind a parameter, or behind a second "@", the last one may stand in a password.
        var isAddress = before.IndexOfAny(['?', ';', '&', '=']) < 0
            && (HostAndName().IsMatch(address) || (at >= 0 && (Descriptor().IsMatch(string.Concat(address.Where(c => !char.IsWhiteSpace(c))))
                || (!before.Contains('@') && Alias().IsMatch(address)))));
        return driver + (at < 0 ? "" : "@") + (isAddress && (at >= 0 || address.StartsWith("//", StringComparison.Ordinal)) ? address : "…");
    }

    /// <summary><c>jdbc:oracle:thin:</c>, <c>jdbc:mysql:</c> – or nothing.</summary>
    [GeneratedRegex(@"^(?:jdbc:[a-z0-9]+:(?:(?:thin|oci8?|kprb):)?)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Driver();

    /// <summary><c>//host</c>, <c>host:port</c>, each also with <c>/service</c> or <c>:SID</c>.</summary>
    [GeneratedRegex(@"^(?=(?:tcps?:)?//|[^/]*[:/])(?:(?:tcps?:)?//)?(?:\[[0-9a-f:.%]+\]|[a-z0-9._-]+)(?::\d{1,5})?(?:[/:][a-z0-9._$#-]+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostAndName();

    [GeneratedRegex(@"^[a-z0-9._$#-]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Alias();

    /// <summary>A connect descriptor of nothing but the entries that say where the database is; without blanks.</summary>
    [GeneratedRegex(@"^(?:\((?:DESCRIPTION(?:_LIST)?|ADDRESS(?:_LIST)?|PROTOCOL|HOST|PORT|CONNECT_DATA|SERVICE_NAME|SID|INSTANCE_NAME|SERVER|UR|LOAD_BALANCE|FAILOVER|SOURCE_ROUTE|ENABLE|SDU|RETRY_COUNT|RETRY_DELAY|(?:TRANSPORT_)?CONNECT_TIMEOUT)=[a-z0-9._$#:%\[\]-]*|\))+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Descriptor();

    // Port is optional only in the service form (a SID needs host:port:SID).
    [GeneratedRegex(@"^jdbc:oracle:thin:(?:.*)@(?://)?(?<host>[A-Za-z0-9._-]+)(?::(?<port>\d{1,5}))?(?<sep>[/:])(?<name>[A-Za-z0-9._$#-]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThinUrl();
}
