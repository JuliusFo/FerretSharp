using System.Text.Json.Serialization;
using FerretSharp.Core.Oracle;

namespace FerretSharp.Core.Connections;

/// <summary>Where to find the database: host/port (service name or SID) or a TNS alias.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HostPortAddress), "hostPort")]
[JsonDerivedType(typeof(TnsAliasAddress), "tnsAlias")]
public abstract partial record OracleAddress
{
    /// <summary>Short human-readable form, e.g. <c>db01:1521/ORCLPDB</c> or <c>ERP_TEST</c>.</summary>
    [JsonIgnore]
    public abstract string Display { get; }
}

/// <summary>Exactly one of <paramref name="ServiceName"/> and <paramref name="Sid"/> is expected to be set.</summary>
public sealed record HostPortAddress(string Host, int Port, string? ServiceName, string? Sid) : OracleAddress
{
    public const int DefaultPort = 1521;

    [JsonIgnore] // not inherited from the abstract base property
    public override string Display => ServiceName is { Length: > 0 }
        ? $"{Host}:{Port}/{ServiceName}"
        : $"{Host}:{Port}:{Sid}";
}

/// <param name="Alias">Entry in <c>tnsnames.ora</c>.</param>
/// <param name="TnsAdminPath">Directory containing <c>tnsnames.ora</c>; falls back to the <c>TNS_ADMIN</c> environment variable.</param>
public sealed record TnsAliasAddress(string Alias, string? TnsAdminPath) : OracleAddress
{
    [JsonIgnore]
    public override string Display => Alias;
}

/// <summary>A saved connection. The password is never part of the profile; see <see cref="ISecretStore"/>.</summary>
/// <param name="Kind">
/// Its environment (WP-103: the user's list, <see cref="ConnectionEnvironments"/>); whether it is production comes from
/// <see cref="IsProduction"/>, never from comparing this with <see cref="ConnectionKind.Prod"/>.
/// </param>
/// <param name="DefaultSchema">Schema to browse if it differs from <paramref name="User"/> (technical users).</param>
/// <param name="ReadOnly">
/// Default true for production. Workspace sessions then run in a read-only transaction, so Oracle rejects any change. Saved
/// with the connection: changing the environment later does not change it.
/// </param>
/// <param name="Group">Optional grouping, e.g. project or customer ("ERP", "Kasse"). Null = ungrouped.</param>
/// <param name="ClrProject">The .NET project whose EF Core model describes this database (v3, WP-11); null = none.</param>
/// <param name="ScriptFolder">
/// The folder a DDL script of the table designer was last saved to (WP-23) – usually the repository's script folder for
/// this database; the save dialog starts there. Null = none yet.
/// </param>
/// <param name="AppEnvironment">
/// The environment name the user's own app starts with when it uses this database (<c>-environment=erp-test</c>, WP-33):
/// a running app is matched to this connection by it. Null = none.
/// </param>
/// <param name="AuditTemplatePath">
/// The audit template file of this connection (WP-51); it goes before the template of its group and the global one
/// (<see cref="Audit.AuditTemplateSource"/>). Null = none.
/// </param>
/// <param name="CodeSolution">
/// The solution the code usage index reads (WP-40) when several contain <paramref name="ClrProject"/>; null = the first
/// found. Beside the link, not in it: the model and the LINQ console do not depend on it.
/// </param>
/// <param name="ClrModelFile">
/// A model file exported by someone who can build the project (WP-64), instead of <paramref name="ClrProject"/>: names,
/// enums and relationships without a build; no LINQ console, no code usage. Null = none; never both.
/// </param>
/// <param name="AgentAccess">
/// What agents may reach on this connection over MCP while it is open in the window (WP-99, ADR 0058); off by default, an
/// import never turns it on.
/// </param>
/// <param name="AgentHiddenColumns">
/// Columns agents never read on this connection (WP-99 M2), one pattern per line (<see cref="Agent.AgentHiddenColumns"/>):
/// <c>OWNER.TABLE.COLUMN</c>, <c>TABLE.COLUMN</c> or <c>COLUMN</c>, <c>*</c> for any characters. Null = none.
/// </param>
/// <param name="AgentUi">
/// Agents may act in the window on this connection (WP-99 M3): open a table tab, put SQL into a new editor tab, propose
/// changes the user accepts or not. Beside <paramref name="AgentAccess"/>, not a level of it (decision of the user,
/// 2026-12-04); needs at least <see cref="Agent.AgentAccess.Schema"/>. Off by default; import, export and a duplicate never
/// carry it over.
/// </param>
/// <param name="TemplateId">
/// The connection template this connection was made from for its user (WP-116, <see cref="ConnectionTemplates"/>): listed under
/// it, and its user is offered when connecting with the template. Null = none; import and export never carry it.
/// </param>
public sealed record ConnectionProfile(
    Guid Id,
    string Name,
    ConnectionKind Kind,
    OracleAddress Address,
    string User,
    string? DefaultSchema,
    bool ReadOnly,
    string? Group = null,
    ClrModel.ClrProjectLink? ClrProject = null,
    string? ScriptFolder = null,
    string? AppEnvironment = null,
    string? AuditTemplatePath = null,
    string? CodeSolution = null,
    string? ClrModelFile = null,
    Agent.AgentAccess AgentAccess = Agent.AgentAccess.Off,
    string? AgentHiddenColumns = null,
    bool AgentUi = false,
    Guid? TemplateId = null)
{
    /// <summary>
    /// The schema whose objects are shown, in data dictionary form: <see cref="DefaultSchema"/> if set, otherwise the user.
    /// Unquoted names are upper-cased (<c>erp</c> → <c>ERP</c>), quoted ones keep their case.
    /// </summary>
    [JsonIgnore]
    public string EffectiveSchema => OracleIdentifier.Normalize(string.IsNullOrWhiteSpace(DefaultSchema) ? User : DefaultSchema);

    /// <summary>
    /// The definition of <see cref="Kind"/> as <see cref="ConnectionManager"/> resolved it (<see cref="In"/>); null if nobody did,
    /// or if <see cref="Kind"/> was changed since (<c>with { Kind = … }</c>).
    /// </summary>
    private ConnectionEnvironment? Resolved { get; init; }

    /// <summary>
    /// The environment of this connection: as the user's list defines it once resolved (<see cref="In"/>), else
    /// <see cref="ConnectionEnvironments.Unresolved"/> – built-in ones as by default, any other as production. Not saved.
    /// </summary>
    [JsonIgnore]
    public ConnectionEnvironment Environment => Resolved is { } resolved && resolved.Kind == Kind ? resolved : ConnectionEnvironments.Unresolved(Kind);

    /// <summary>
    /// Production (WP-103: the flag of its environment): read-only by default, values masked, confirmations, agent limits. The
    /// one place every "is this Prod" asks. Without the list it is never less than with it: the built-in flags are fixed, an
    /// unknown environment counts as production.
    /// </summary>
    [JsonIgnore]
    public bool IsProduction => Environment.IsProduction;

    /// <summary>The profile with its environment as <paramref name="environments"/> defines it.</summary>
    public ConnectionProfile In(ConnectionEnvironments environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        return InEnvironment(environments.Of(Kind));
    }

    /// <summary>The profile moved to <paramref name="environment"/>, already resolved.</summary>
    /// <remarks>
    /// Kept only where it differs from the unresolved one: a profile of an unchanged built-in environment then equals the same
    /// profile never resolved (records compare every field; the profile the window opened with is compared with the saved one).
    /// </remarks>
    public ConnectionProfile InEnvironment(ConnectionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return this with { Kind = environment.Kind, Resolved = environment == ConnectionEnvironments.Unresolved(environment.Kind) ? null : environment };
    }

    /// <summary>
    /// Values stay out of the log, the SQL history and error dialogs (bind values masked, variables empty): production
    /// (CLAUDE.md, invariants; R5b: before, the rule stood in three places).
    /// </summary>
    [JsonIgnore]
    public bool MasksValues => IsProduction;

    /// <summary>
    /// The paths that only make sense on one computer: linked C# project or model file, script folder, TNS_ADMIN folder,
    /// audit template.
    /// An export leaves them out unless asked, an import takes them only when asked (WP-35; review 3.31.0, A4: a project
    /// path of another computer loads – and runs – that project's DLLs, a TNS_ADMIN folder on a share decides where the
    /// login goes).
    /// </summary>
    public IReadOnlyList<string> LocalPaths() =>
        new[] { ClrProject?.ProjectFile, ClrModelFile, CodeSolution, ScriptFolder, (Address as TnsAliasAddress)?.TnsAdminPath, AuditTemplatePath }
            .OfType<string>()
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

    /// <summary>
    /// Whether open sessions made with this profile take <paramref name="saved"/> at once. Name, group and paths do, as do the
    /// name and color of the environment (WP-103), and an environment that became production (review WP-103: more protection
    /// never waits – masking, confirmations and the red frame follow the flag; read-only stays at the connection). What the
    /// session works with – environment, taking the flag away, read-only, address, user, default schema – applies only with a
    /// new connection; the connection dialog offers it (review 3.31.0, A8).
    /// </summary>
    public bool AppliesAtOnce(ConnectionProfile saved) => SameSession(saved) && (IsProduction == saved.IsProduction || saved.IsProduction);

    private bool SameSession(ConnectionProfile saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return Kind == saved.Kind && ReadOnly == saved.ReadOnly && Address == saved.Address
               && string.Equals(User, saved.User, StringComparison.Ordinal)
               && string.Equals(DefaultSchema ?? "", saved.DefaultSchema ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// The same database and login: what was read with one of the two holds for a session of the other. An edited profile and
    /// the connection that stays open until it is connected again differ here (review 3.83.0 schema-compare-audit, A3).
    /// </summary>
    public bool SameDatabase(ConnectionProfile other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Address == other.Address && string.Equals(User, other.User, StringComparison.Ordinal);
    }

    /// <summary>Name and group without invisible characters (<see cref="VisibleText"/>); a name of nothing else stays as it is – the validator refuses it.</summary>
    public ConnectionProfile WithVisibleNames()
    {
        if (VisibleText.IsClean(Name, emoji: true) && VisibleText.IsClean(Group, emoji: true))
        {
            return this;
        }

        return this with
        {
            Name = VisibleText.Clean(Name, emoji: true) is { Length: > 0 } name ? name : Name,
            Group = VisibleText.Clean(Group, emoji: true) is { Length: > 0 } group ? group : null,
        };
    }

    /// <summary>The profile without its <see cref="LocalPaths"/> (a TNS alias then reads TNS_ADMIN from the environment).</summary>
    public ConnectionProfile WithoutLocalPaths() => this with
    {
        ClrProject = null,
        ClrModelFile = null,
        CodeSolution = null,
        ScriptFolder = null,
        AuditTemplatePath = null,
        Address = Address is TnsAliasAddress tns ? tns with { TnsAdminPath = null } : Address,
    };
}
