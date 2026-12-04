namespace FerretSharp.Core.Agent;

/// <summary>
/// What an agent may reach on a connection over MCP (WP-99, ADR 0058). Set per connection in its dialog, off by default; an
/// import never turns it on. Each level includes the ones before it; the order is compared (the lower of two wins).
/// </summary>
public enum AgentAccess
{
    /// <summary>The connection does not exist for agents (default).</summary>
    Off,

    /// <summary>Schema, C# model and code use: names, types, relationships, DDL, PL/SQL source – no rows of a table.</summary>
    Schema,

    /// <summary>
    /// Also rows (milestone 2): reading a table through the filter model, counting, the estimated plan of a query and – not
    /// on Prod – a free query through the read gate, all on a session of its own; columns the connection hides stay out.
    /// </summary>
    Data,
}
