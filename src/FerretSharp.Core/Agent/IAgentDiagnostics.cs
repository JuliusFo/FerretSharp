using FerretSharp.Core.ServerLoad;

namespace FerretSharp.Core.Agent;

/// <summary>
/// What agents may read of the server's load (WP-99 M4, ADR 0058): the top statements of the shared pool and the sessions in a
/// call or holding up others – on the agents' own session, like <see cref="IAgentRows"/>. Sessions come as
/// <see cref="AgentSession"/>: without OS user, machine and client info (decision of the user 2026-12-04). A further method is
/// a new way to the database and needs a decision of its own (<c>ReadOnlyTests</c>).
/// </summary>
public interface IAgentDiagnostics
{
    /// <summary>The top statements by their figures since each was loaded (<see cref="IServerLoadReader.ReadTopSinceLoadAsync"/>).</summary>
    Task<IReadOnlyList<StatementRow>> ReadTopStatementsAsync(TopStatementSort sort, StatementFilter filter, int count, CancellationToken cancellationToken);

    /// <summary>The user sessions in a call now, without the agents' own.</summary>
    Task<IReadOnlyList<AgentSession>> ReadActiveSessionsAsync(CancellationToken cancellationToken);

    /// <summary>The user sessions holding up another, in a call or idle.</summary>
    Task<IReadOnlyList<AgentSession>> ReadBlockingSessionsAsync(CancellationToken cancellationToken);
}

/// <summary>A session of the database as agents see it: who and what, never from which machine or OS account.</summary>
/// <param name="Sid">The session's id on its instance; <paramref name="BlockedBy"/> names another by it.</param>
/// <param name="User">The database user; one that names an OS account comes as <see cref="ExternalUser"/> (<see cref="DatabaseUser"/>).</param>
/// <param name="Program">The client program, without the host Oracle adds (<c>sqlplus@host</c>) and without a folder.</param>
/// <param name="Module">The module the client set, cut like <paramref name="Program"/> (OCI clients set the program).</param>
/// <param name="Event">What it waits for; null while on CPU or idle.</param>
/// <param name="Seconds">How long the current call runs; for an idle session since its last call.</param>
/// <param name="InCall">Running a call now; an idle blocker holds an open transaction.</param>
public sealed record AgentSession(
    int Sid, string? User, string? Program, string? Module, string? SqlId, string? Event, string? WaitClass, long Seconds, int? BlockedBy, bool InCall)
{
    /// <summary>The session without what names a machine or an OS account (<see cref="ActiveSession.OsUser"/>, <see cref="ActiveSession.Machine"/>, <see cref="ActiveSession.ClientInfo"/>).</summary>
    public static AgentSession Of(ActiveSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(session.Sid, DatabaseUser(session.User), WithoutHost(session.Program), WithoutHost(session.Module), session.SqlId, session.Event, session.WaitClass,
            (long)session.InCall.TotalSeconds, session.BlockingSid, session.Active);
    }

    /// <summary>What agents get in place of a database user that names an OS account (<see cref="IsExternal"/>).</summary>
    public const string ExternalUser = "(external user)";

    /// <summary>
    /// Whether a database user (or parsing schema) is externally identified and so names an OS account: the prefix
    /// <c>OPS$</c> (the default of <c>OS_AUTHENT_PREFIX</c>), a Kerberos principal (<c>jdoe@CORP.LOCAL</c>) or a Windows
    /// account (<c>CORP\JDOE</c>). A database with another prefix is not recognised. The SQL of the agents' top list maps the
    /// same names (<c>OracleServerLoadReader.ExternalUserSql</c>) – change both together.
    /// </summary>
    public static bool IsExternal(string? user) =>
        user is not null && (user.StartsWith("OPS$", StringComparison.OrdinalIgnoreCase) || user.IndexOfAny(['@', '\\']) >= 0);

    /// <summary>
    /// The database user as agents see it: <see cref="ExternalUser"/> for one that names an OS account – the user decided agents
    /// never see the OS user (2026-12-04, recommendation confirmed the same day).
    /// </summary>
    public static string? DatabaseUser(string? user) => IsExternal(user) ? ExternalUser : user;

    /// <summary>
    /// A program or module name without a folder (<c>C:\Users\…\App.exe</c>) and without the host Oracle appends
    /// (<c>sqlplus@host (TNS V1-V3)</c> → <c>sqlplus (TNS V1-V3)</c>): the user decided agents see no machine
    /// (2026-12-04); cutting both is a proposal (not confirmed).
    /// </summary>
    public static string? WithoutHost(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var plain = name.Trim();
        int at;
        while ((at = plain.IndexOf('@', StringComparison.Ordinal)) >= 0)
        {
            var end = at + 1;
            while (end < plain.Length && plain[end] is not (' ' or '('))
            {
                end++;
            }

            plain = plain.Remove(at, end - at);
        }

        var slash = plain.LastIndexOfAny(['\\', '/']);
        plain = slash >= 0 ? plain[(slash + 1)..] : plain;
        return plain.Trim() is { Length: > 0 } rest ? rest : null;
    }
}
