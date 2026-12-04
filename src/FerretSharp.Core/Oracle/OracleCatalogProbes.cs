namespace FerretSharp.Core.Oracle;

/// <summary>
/// Plain queries that read nothing and only tell whether the user may read a view: one that fails with missing rights cannot
/// (WP-99 M4, <c>AgentToolbox.ReadsSessionViewsAsync</c>).
/// </summary>
internal static class OracleCatalogProbes
{
    /// <summary>
    /// V$SESSION, V$SQL and UNIFIED_AUDIT_TRAIL: machines and OS users of other sessions, the texts (and in the audit trail the
    /// binds) of other sessions' statements. UNIFIED_AUDIT_TRAIL for a user with <c>AUDIT_VIEWER</c> but no catalog role (second
    /// pass of the review of WP-99 M4).
    /// </summary>
    public static readonly IReadOnlyList<string> SessionViews =
        ["SELECT 1 FROM v$session WHERE 1 = 0", "SELECT 1 FROM v$sql WHERE 1 = 0", "SELECT 1 FROM unified_audit_trail WHERE 1 = 0"];
}
