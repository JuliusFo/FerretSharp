namespace FerretSharp.Core.Settings;

/// <summary>
/// The options FerretSharp takes on its command line (<c>--name=value</c>, for tests, screenshots and separate profiles)
/// and one way to read them (R5b, review 3.31.0 B12: five copies; the language took the last occurrence, the others the
/// first).
/// </summary>
public static class CommandLine
{
    /// <summary>The data folder (connections, workspaces, settings, logs).</summary>
    public const string DataDir = "--data-dir=";

    /// <summary>Where the import looks for DBeaver and SQL Developer instead of <c>%APPDATA%</c>.</summary>
    public const string ImportAppData = "--import-appdata=";

    /// <summary><c>dark</c> or <c>light</c> for this session.</summary>
    public const string Theme = "--theme=";

    /// <summary><c>en</c> or <c>de</c> for this session.</summary>
    public const string Language = "--lang=";

    /// <summary>A folder with releases to update from instead of GitHub.</summary>
    public const string UpdateSource = "--update-source=";

    /// <summary>
    /// A restart (after the graphics output failed): the process id of the instance it replaces. The new one waits until that
    /// has ended – it holds the data folder's instance lock until then.
    /// </summary>
    public const string WaitFor = "--wait-for=";

    /// <summary>
    /// Breaks to the server as TCP urgent data when the server agrees (ODP.NET's own default) instead of in band, which
    /// FerretSharp sets otherwise (<see cref="Oracle.OracleSession.SendBreaksInBand"/>, ADR 0041). A way back should a
    /// server only notice a cancel late in band. A switch without a value.
    /// </summary>
    public const string EnableOob = "--enable-oob";

    /// <summary>
    /// WPF renders in software in a remote session (RDP), its own default there, instead of on the GPU as FerretSharp lets it
    /// otherwise (ADR 0043). A way back should the remote machine's GPU show the window wrongly. A switch without a value.
    /// </summary>
    public const string RdpSoftware = "--rdp-software";

    /// <summary>
    /// FerretSharp as an MCP server for an agent (WP-99, ADR 0058): the process passes standard input and output on to the
    /// running FerretSharp of the data folder and ends with it; no window. A switch without a value.
    /// </summary>
    public const string Mcp = "--mcp";

    /// <summary>The options that name a path: an update starts the new version with them as full paths.</summary>
    public static readonly IReadOnlyList<string> PathOptions = [DataDir, ImportAppData, UpdateSource];

    /// <summary>
    /// The link FerretSharp was started with (WP-37): Windows starts it with the link as an argument of its own when one is
    /// clicked (<c>"FerretSharp.exe" "%1"</c>). Null without one.
    /// </summary>
    public static string? LinkOf(IEnumerable<string> args) => args.FirstOrDefault(Links.TableLink.IsLink);

    /// <summary>
    /// The arguments FerretSharp acts on: with a link, nothing after it (WP-37). Windows puts the link last
    /// (<c>"FerretSharp.exe" "%1"</c>); a link whose quotes reached the command line unescaped would otherwise add options
    /// of its own, e.g. <c>--update-source=</c> or <c>--data-dir=</c>. Options before the link (a start by hand or in an
    /// E2E run with <c>--data-dir</c>) stay.
    /// </summary>
    public static string[] Effective(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (Links.TableLink.IsLink(args[i]))
            {
                return [.. args.Take(i + 1)];
            }
        }

        return [.. args];
    }

    /// <summary>
    /// The arguments to start FerretSharp again as it was started – without a link, which was opened already: paths as full paths (the new process may start in another
    /// working folder, and a relative <c>--data-dir</c> would point at an empty one – review 3.31.0, A44), and the process to
    /// wait for (<see cref="WaitFor"/>) instead of an earlier one.
    /// </summary>
    public static IReadOnlyList<string> Restart(IEnumerable<string> args, int? waitFor = null) =>
    [
        .. args.Where(a => !a.StartsWith(WaitFor, StringComparison.OrdinalIgnoreCase) && !Links.TableLink.IsLink(a)).Select(WithFullPath),
        .. waitFor is { } id ? [WaitFor + id.ToString(System.Globalization.CultureInfo.InvariantCulture)] : Array.Empty<string>(),
    ];

    private static string WithFullPath(string argument) =>
        PathOptions.FirstOrDefault(p => argument.StartsWith(p, StringComparison.OrdinalIgnoreCase)) is { } prefix
        && argument.Length > prefix.Length
            ? prefix + Path.GetFullPath(argument[prefix.Length..])
            : argument;

    /// <summary>
    /// Whether breaks may go out of band (<see cref="EnableOob"/>); otherwise the start sends them in band (ADR 0041). Takes
    /// <see cref="Effective"/> arguments: a link cannot turn it on.
    /// </summary>
    public static bool BreaksOutOfBand(IEnumerable<string> args) => Has(args, EnableOob);

    /// <summary>
    /// Whether WPF may render on the GPU in a remote session (unless <see cref="RdpSoftware"/>, ADR 0043). Takes
    /// <see cref="Effective"/> arguments: a link cannot turn it off.
    /// </summary>
    public static bool GpuInRemoteSession(IEnumerable<string> args) => !Has(args, RdpSoftware);

    /// <summary>Whether the switch <paramref name="option"/> was given (the case of its name ignored).</summary>
    public static bool Has(IEnumerable<string> args, string option) =>
        args.Any(a => string.Equals(a, option, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value of the first <paramref name="option"/> (the case of its name ignored); null without it.</summary>
    public static string? ValueOf(IEnumerable<string> args, string option) =>
        args.FirstOrDefault(a => a.StartsWith(option, StringComparison.OrdinalIgnoreCase))?[option.Length..];
}
