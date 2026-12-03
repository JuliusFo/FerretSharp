using FerretSharp.Core.Agent;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>The command the settings show to register FerretSharp in Claude Code (WP-99).</summary>
public sealed class AgentSetupTests
{
    /// <summary>
    /// Review WP-99: a data folder ending in a separator gave <c>"--data-dir=C:\Data\"</c>, whose <c>\"</c> Windows reads as a
    /// quote inside the argument. A drive root becomes <c>D:\.</c> (<c>D:</c> alone is the drive's current folder; second pass).
    /// </summary>
    [Theory]
    [InlineData(null, "")]
    [InlineData(@"C:\Data", @" ""--data-dir=C:\Data""")]
    [InlineData(@"C:\Data\", @" ""--data-dir=C:\Data""")]
    [InlineData(@"D:\", @" ""--data-dir=D:\.""")]
    public void The_command_starts_the_relay_with_the_data_folder_unless_it_is_the_default(string? dataDir, string end)
    {
        var command = AgentSetup.ClaudeCommand(@"C:\Program Files\FerretSharp\FerretSharp.exe", dataDir);

        Assert.Equal(@"claude mcp add --scope user ferretsharp -- ""C:\Program Files\FerretSharp\FerretSharp.exe"" --mcp" + end, command);
    }
}
