namespace FerretSharp.UI.State;

/// <summary>
/// A topic of the help (WP-89, ADR 0051), shown in the dock on the right since WP-92 (ADR 0052) – beside whatever view is
/// active; further topics (filters, audit templates, shortcuts) are in the backlog.
/// </summary>
public enum HelpTopic
{
    /// <summary>SQL scripts: folders, the header, the cell menu, saving.</summary>
    Scripts,

    /// <summary>PL/SQL blocks and CALL in the SQL editor (WP-94): the transaction, what is refused, output, the gap of dynamic SQL.</summary>
    PlSql,

    /// <summary>Agents over MCP (WP-99): setting up, the release per connection, the tools of each level, what agents never do.</summary>
    Agents,

    /// <summary>The statements of an attached app (WP-45): the place in the code, its limits, what attaching costs the app.</summary>
    AppStatements,
}
