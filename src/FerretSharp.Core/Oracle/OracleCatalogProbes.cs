namespace FerretSharp.Core.Oracle;

/// <summary>Plain queries that only tell something about the login, not about data (review 3.75.0, A1).</summary>
internal static class OracleCatalogProbes
{
    /// <summary>
    /// A row if the user sees a database link – its own private ones or a public one (<c>ALL_DB_LINKS</c>). A free query reaches
    /// the other side of a link, Prod say, and a function there with an autonomous transaction commits what it writes; the
    /// read-only snapshot holds back neither (measured, <c>AgentDbLinkTests</c>).
    /// </summary>
    public const string DbLinks = "SELECT 1 FROM all_db_links WHERE ROWNUM = 1";
}
