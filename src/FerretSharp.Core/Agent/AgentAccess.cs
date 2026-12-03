namespace FerretSharp.Core.Agent;

/// <summary>
/// What an agent may reach on a connection over MCP (WP-99, ADR 0058). Set per connection in its dialog, off by default; an
/// import never turns it on. Later milestones add reading rows and the bridge to the window as further levels.
/// </summary>
public enum AgentAccess
{
    /// <summary>The connection does not exist for agents (default).</summary>
    Off,

    /// <summary>Schema, C# model and code use: names, types, relationships, DDL, PL/SQL source – no rows of a table.</summary>
    Schema,
}
