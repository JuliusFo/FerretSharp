namespace FerretSharp.Core.Oracle;

/// <summary>
/// Plain queries that read nothing and only tell whether the user may read a view: one that fails with missing rights cannot
/// (WP-99 M4, <c>AgentToolbox.ReadsSessionViewsAsync</c>).
/// </summary>
internal static class OracleCatalogProbes
{
    /// <summary>V$SESSION and V$SQL: machines and OS users of other sessions, the texts of other sessions' statements.</summary>
    public static readonly IReadOnlyList<string> SessionViews = ["SELECT 1 FROM v$session WHERE 1 = 0", "SELECT 1 FROM v$sql WHERE 1 = 0"];
}
