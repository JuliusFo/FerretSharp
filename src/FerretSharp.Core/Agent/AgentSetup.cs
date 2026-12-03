using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Agent;

/// <summary>How an agent finds FerretSharp's MCP server (WP-99): the command to register it, shown in the settings.</summary>
public static class AgentSetup
{
    /// <summary>The server's name for the agent (<c>mcp__ferretsharp__…</c> in Claude Code) and in the MCP handshake.</summary>
    public const string ServerName = "ferretsharp";

    /// <summary>
    /// The Claude Code command that registers FerretSharp for every project of the user: the agent starts
    /// <c>FerretSharp.exe --mcp</c>, which passes the protocol on to the running window.
    /// </summary>
    /// <param name="program">The full path of <c>FerretSharp.exe</c> (an installed one keeps its path across updates).</param>
    /// <param name="dataDir">The data folder if it is not the default one (<c>--data-dir</c>); null otherwise.</param>
    public static string ClaudeCommand(string program, string? dataDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        var command = $"claude mcp add --scope user {ServerName} -- \"{program}\" {CommandLine.Mcp}";
        return string.IsNullOrWhiteSpace(dataDir) ? command : $"{command} \"{CommandLine.DataDir}{WithoutTrailingSeparator(dataDir)}\"";
    }

    /// <summary>
    /// <c>"--data-dir=C:\Data\"</c> ends in <c>\"</c>, which Windows reads as a quote inside the argument: the rest of the line
    /// joins it (review WP-99). A drive root becomes <c>D:\.</c> – <c>D:</c> alone is the drive's current folder, and
    /// <c>GetFullPath</c> makes <c>D:\</c> of it again (second pass of the review).
    /// </summary>
    private static string WithoutTrailingSeparator(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        if (trimmed.Length == 0)
        {
            return path;
        }

        return trimmed.EndsWith(':') ? path + "." : trimmed;
    }
}
