using FerretSharp.Core.Oracle;

namespace FerretSharp.Core.Connections;

/// <summary>
/// Connection templates (WP-116): one database, many users – the address and settings once, the user picked when connecting.
/// A template is a <see cref="ConnectionProfile"/> without a user that is never connected itself; it lives in
/// <see cref="ConnectionManager.Templates"/>, not among the connections. Picking a user makes (or finds) an ordinary
/// connection for it (<see cref="Derive"/>) with its own id – workspaces, password, history and everything else kept per
/// connection stay apart per user, and two users can be open at the same time.
/// </summary>
public static class ConnectionTemplates
{
    /// <summary>Between the template's name and the user in the name of a derived connection.</summary>
    private const string NameSeparator = " · ";

    /// <summary>
    /// The connection for <paramref name="user"/> made from <paramref name="template"/>: address, environment, read-only, group,
    /// C# project or model file and its solution, script folder and audit template; no default schema (the user is the schema),
    /// no app environment and no release for agents (like a duplicate, WP-33, WP-99). Later changes of the template do not
    /// reach it.
    /// </summary>
    public static ConnectionProfile Derive(ConnectionProfile template, string user, Guid id)
    {
        ArgumentNullException.ThrowIfNull(template);
        var typed = user.Trim();
        return template with
        {
            Id = id,
            Name = AutoName(template, typed),
            User = typed,
            DefaultSchema = null,
            AppEnvironment = null,
            AgentAccess = Agent.AgentAccess.Off,
            AgentHiddenColumns = null,
            AgentUi = false,
            TemplateId = template.Id,
        };
    }

    /// <summary>The name a derived connection gets: <c>Template · USER</c>, the user as <see cref="UserLabel"/> shows it.</summary>
    public static string AutoName(ConnectionProfile template, string user) =>
        template.Name + NameSeparator + UserLabel(user);

    /// <summary>
    /// The user as the dictionary spells it, quoted where Oracle needs the quotes (<c>app_a</c> → <c>APP_A</c>, <c>"App_a"</c> →
    /// <c>"App_a"</c>): typed again, it is the same user (review WP-116).
    /// </summary>
    public static string UserLabel(string user) => OracleIdentifier.QuoteIfNeeded(OracleIdentifier.Normalize(user));

    /// <summary>
    /// The user field holds more than a user – <c>app_a/secret</c> or <c>app_a@db01</c> as in SQL*Plus: refused, the password
    /// would end up in the name and in connections.json (review WP-116). A quoted name may contain anything; <c>/</c> alone is the login
    /// of the operating system.
    /// </summary>
    public static bool LooksLikeLogin(string user)
    {
        var trimmed = user.Trim();
        var quoted = trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"' && !trimmed[1..^1].Contains('"', StringComparison.Ordinal); // not "app"/"secret"
        return !quoted && trimmed != "/" && trimmed.IndexOfAny(['/', '@']) >= 0;
    }

    /// <summary>
    /// <paramref name="derived"/> with the protection the template gained in this save (review WP-116, decided by the user
    /// 2026-12-09): a template that becomes production or read-only takes the connections made from it along; nothing is
    /// loosened, and protection the template had before is not forced again – a connection loosened on purpose stays so. The
    /// only setting a template passes on after the connection was made.
    /// </summary>
    /// <param name="before">The template as it was saved before; null for a new one.</param>
    /// <param name="after">The template as it is saved now, its environment resolved.</param>
    public static ConnectionProfile Protected(ConnectionProfile derived, ConnectionProfile? before, ConnectionProfile after)
    {
        ArgumentNullException.ThrowIfNull(derived);
        ArgumentNullException.ThrowIfNull(after);
        var becameProduction = after.IsProduction && before?.IsProduction != true;
        var becameReadOnly = after.ReadOnly && before?.ReadOnly != true;
        var result = becameProduction && !derived.IsProduction ? derived.InEnvironment(after.Environment) : derived;
        return becameReadOnly && !result.ReadOnly ? result with { ReadOnly = true } : result;
    }

    /// <summary>
    /// Open connections whose saved profile only a new connection applies (<see cref="ConnectionProfile.AppliesAtOnce"/>):
    /// after a template passed on its protection, their sessions still run with the old one – they are offered to reconnect,
    /// as after editing a connection (review WP-116).
    /// </summary>
    /// <param name="open">The profiles the open sessions run with.</param>
    /// <param name="saved">The connections as saved now.</param>
    public static IReadOnlyList<ConnectionProfile> ToReconnect(IEnumerable<ConnectionProfile> open, IEnumerable<ConnectionProfile> saved)
    {
        var byId = saved.ToDictionary(p => p.Id);
        return [.. open.Select(o => byId.GetValueOrDefault(o.Id) is { } s && !o.AppliesAtOnce(s) ? s : null).OfType<ConnectionProfile>()];
    }

    /// <summary>
    /// How a derived connection is listed under its template: only the user while its name is still the one it got
    /// (<see cref="AutoName"/>), else its own name (renamed, or the template was).
    /// </summary>
    public static string ShortName(ConnectionProfile profile, ConnectionProfile template) =>
        profile.TemplateId == template.Id && profile.Address.SameAs(template.Address)
        && string.Equals(profile.Name, AutoName(template, profile.User), StringComparison.Ordinal)
            ? UserLabel(profile.User)
            : profile.Name;

    /// <summary>The same Oracle user: as the dictionary spells it (<c>app_a</c> and <c>APP_A</c> are one, <c>"App_a"</c> is another).</summary>
    public static bool SameUser(string a, string b) =>
        string.Equals(OracleIdentifier.Normalize(a), OracleIdentifier.Normalize(b), StringComparison.Ordinal);

    /// <summary>The connections made from the template, by name.</summary>
    public static IReadOnlyList<ConnectionProfile> DerivedOf(IEnumerable<ConnectionProfile> profiles, Guid templateId) =>
        profiles.Where(p => p.TemplateId == templateId).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// The connection to use for <paramref name="user"/> with the template: one made from it for that user, else an ordinary one
    /// with the same address and user (not made twice); null if a new one is needed – or for an empty user. Only at the
    /// template's address: a template moved to another server never connects to the old one (review WP-116).
    /// </summary>
    public static ConnectionProfile? ExistingFor(IEnumerable<ConnectionProfile> profiles, ConnectionProfile template, string user)
    {
        if (string.IsNullOrWhiteSpace(user))
        {
            return null;
        }

        var all = profiles as IReadOnlyCollection<ConnectionProfile> ?? profiles.ToList();
        return all.FirstOrDefault(p => p.TemplateId == template.Id && p.Address.SameAs(template.Address) && SameUser(p.User, user))
               ?? all.Where(p => p.TemplateId is null && p.Address.SameAs(template.Address) && SameUser(p.User, user))
                   .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                   .FirstOrDefault();
    }
}
