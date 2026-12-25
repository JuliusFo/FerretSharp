using System.Globalization;
using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

public enum AddressMode { HostPort, TnsAlias }

/// <summary>Mutable edit model behind the connection dialog; converts to and from <see cref="ConnectionProfile"/>.</summary>
public sealed class ConnectionForm
{
    private ConnectionKind _kind = ConnectionKind.Dev;
    private ConnectionEnvironments _environments = ConnectionEnvironments.Default;

    public Guid Id { get; private init; } = Guid.NewGuid();

    public bool IsNew { get; private init; } = true;

    /// <summary>
    /// A connection template (WP-116): no user, password, default schema, app environment or release for agents – those
    /// belong to the connection made for a user.
    /// </summary>
    public bool IsTemplate { get; private init; }

    /// <summary>The template the connection was made from (WP-116), kept when it is edited; null for none and for a duplicate.</summary>
    public Guid? TemplateId { get; private set; }

    public string Name { get; set; } = "";

    public string Group { get; set; } = "";

    /// <summary>Profile whose stored password is used when <see cref="Password"/> is empty (edit: itself, duplicate: the original).</summary>
    public Guid? PasswordSourceId { get; private set; }

    /// <summary>
    /// The environments to choose from (WP-103); they decide what is production. Saved anew while the dialog is open (the
    /// environments dialog over it), the read-only default follows the chosen environment's flag (review WP-103).
    /// </summary>
    public ConnectionEnvironments Environments
    {
        get => _environments;
        set
        {
            _environments = value;
            if (!ReadOnlyTouched)
            {
                ReadOnly = value.IsProduction(_kind);
            }
        }
    }

    /// <summary>The environment; picking one sets the read-only default unless the user set read-only by hand.</summary>
    public ConnectionKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            if (!ReadOnlyTouched)
            {
                ReadOnly = Environments.IsProduction(value);
            }
        }
    }

    /// <summary>Whether the chosen environment is production.</summary>
    public bool IsProduction => Environments.IsProduction(Kind);

    public AddressMode Mode { get; set; } = AddressMode.HostPort;

    public string Host { get; set; } = "";

    public string Port { get; set; } = HostPortAddress.DefaultPort.ToString(CultureInfo.InvariantCulture);

    public bool UseSid { get; set; }

    public string ServiceName { get; set; } = "";

    public string Sid { get; set; } = "";

    public string Alias { get; set; } = "";

    public string TnsAdminPath { get; set; } = "";

    public string User { get; set; } = "";

    /// <summary>Empty when editing means "keep the stored password".</summary>
    public string Password { get; set; } = "";

    public string DefaultSchema { get; set; } = "";

    public bool ReadOnly { get; private set; }

    /// <summary>The .csproj with the DbContext (C# model, WP-11), or a model file (.json, WP-64); empty = none.</summary>
    public string ClrProjectFile { get; set; } = "";

    /// <summary>The C# model field names a model file: configuration and DbContext do not apply.</summary>
    public bool IsModelFile => PathInput.Normalize(ClrProjectFile) is { } path && ModelFile.IsModelFile(path);

    public string ClrConfiguration { get; set; } = "Debug";

    /// <summary>DbContext type if the project has several; empty = its only one.</summary>
    public string ClrContextType { get; set; } = "";

    /// <summary>The environment name the user's app starts with for this database (WP-33); empty = none.</summary>
    public string AppEnvironment { get; set; } = "";

    /// <summary>The connection's own audit template file (WP-51); empty = its group's or the global one.</summary>
    public string AuditTemplatePath { get; set; } = "";

    /// <summary>What agents may read over FerretSharp's MCP server (WP-99); a duplicate starts with none.</summary>
    public AgentAccess AgentAccess { get; set; }

    /// <summary>Column patterns agents never read (WP-99 M2), one per line; kept also below "Schema and data".</summary>
    public string AgentHiddenColumns { get; set; } = "";

    /// <summary>Agents may act in the window (WP-99 M3); saved only with a release, a duplicate starts without.</summary>
    public bool AgentUi { get; set; }

    /// <summary>Not edited in the dialog, only kept (WP-23: set when the designer saves a script).</summary>
    public string? ScriptFolder { get; set; }

    /// <summary>The solution the code index reads (WP-40): not edited here, only carried along – to a copy or a template too.</summary>
    public string? CodeSolution { get; private set; }

    /// <summary>Once the user toggled read-only, changing the kind no longer overrides it.</summary>
    public bool ReadOnlyTouched { get; private set; }

    public void SetReadOnly(bool value)
    {
        ReadOnly = value;
        ReadOnlyTouched = true;
    }

    /// <summary>
    /// A new connection: in Dev while the list has it, else in its first environment (WP-103: the user may have deleted Dev),
    /// read-only as that environment says.
    /// </summary>
    public static ConnectionForm New(string? group, ConnectionEnvironments environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        return new ConnectionForm
        {
            Group = group ?? "",
            Environments = environments,
            Kind = environments.Contains(ConnectionKind.Dev) ? ConnectionKind.Dev : environments.All[0].Kind,
        };
    }

    /// <summary>A new, empty connection template (WP-116).</summary>
    public static ConnectionForm NewTemplate(string? group, ConnectionEnvironments environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        return new ConnectionForm
        {
            IsTemplate = true,
            Group = group ?? "",
            Environments = environments,
            Kind = environments.Contains(ConnectionKind.Dev) ? ConnectionKind.Dev : environments.All[0].Kind,
        };
    }

    /// <summary>
    /// A new connection template made from <paramref name="connection"/> (WP-116): its database and settings, not its user, nor
    /// what belongs to the user (default schema, app environment, release for agents).
    /// </summary>
    public static ConnectionForm TemplateFrom(ConnectionProfile connection, ConnectionEnvironments? environments = null)
    {
        var form = Create(connection, Guid.NewGuid(), isNew: true, connection.Name, environments, isTemplate: true);
        form.PasswordSourceId = null;
        return form;
    }

    /// <summary>Edit a connection template (WP-116).</summary>
    public static ConnectionForm FromTemplate(ConnectionProfile template, ConnectionEnvironments? environments = null)
    {
        var form = Create(template, template.Id, isNew: false, template.Name, environments, isTemplate: true);
        form.PasswordSourceId = null;
        return form;
    }

    /// <summary>Edit an existing connection.</summary>
    /// <param name="environments">The user's environments; null = the default list.</param>
    public static ConnectionForm FromProfile(ConnectionProfile profile, ConnectionEnvironments? environments = null) =>
        Create(profile, profile.Id, isNew: false, profile.Name, environments);

    /// <summary>
    /// A new connection prefilled from <paramref name="original"/>, reusing its stored password unless one is entered. The
    /// app environment stays empty: a copy usually points to another database (WP-33); so does the release for agents (WP-99).
    /// </summary>
    public static ConnectionForm Duplicate(ConnectionProfile original, ConnectionEnvironments? environments = null)
    {
        var form = Create(original, Guid.NewGuid(), isNew: true, TextFormat.Format(CommonText.CopyName, original.Name), environments);
        form.AppEnvironment = "";
        form.AgentAccess = AgentAccess.Off;
        form.AgentUi = false;
        form.TemplateId = null; // a copy usually gets another user: not one of the template's (WP-116)
        return form;
    }

    private static ConnectionForm Create(
        ConnectionProfile profile, Guid id, bool isNew, string name, ConnectionEnvironments? environments, bool isTemplate = false)
    {
        var form = new ConnectionForm
        {
            Environments = environments ?? ConnectionEnvironments.Default,
            Id = id,
            IsNew = isNew,
            IsTemplate = isTemplate,
            TemplateId = isTemplate ? null : profile.TemplateId,
            PasswordSourceId = profile.Id,
            Name = name,
            Group = profile.Group ?? "",
            User = isTemplate ? "" : profile.User,
            DefaultSchema = isTemplate ? "" : profile.DefaultSchema ?? "",
            ReadOnlyTouched = true,
            ClrProjectFile = profile.ClrProject?.ProjectFile ?? profile.ClrModelFile ?? "",
            ClrConfiguration = profile.ClrProject?.Configuration ?? "Debug",
            ClrContextType = profile.ClrProject?.ContextType ?? "",
            ScriptFolder = profile.ScriptFolder,
            CodeSolution = profile.CodeSolution,
            AppEnvironment = isTemplate ? "" : profile.AppEnvironment ?? "",
            AuditTemplatePath = profile.AuditTemplatePath ?? "",
            AgentAccess = isTemplate ? AgentAccess.Off : profile.AgentAccess,
            AgentHiddenColumns = isTemplate ? "" : profile.AgentHiddenColumns ?? "",
            AgentUi = !isTemplate && profile.AgentUi,
        };
        form._kind = profile.Kind;
        form.ReadOnly = profile.ReadOnly;

        switch (profile.Address)
        {
            case HostPortAddress hp:
                form.Mode = AddressMode.HostPort;
                form.Host = hp.Host;
                form.Port = hp.Port.ToString(CultureInfo.InvariantCulture);
                form.UseSid = string.IsNullOrEmpty(hp.ServiceName) && !string.IsNullOrEmpty(hp.Sid);
                form.ServiceName = hp.ServiceName ?? "";
                form.Sid = hp.Sid ?? "";
                break;
            case TnsAliasAddress tns:
                form.Mode = AddressMode.TnsAlias;
                form.Alias = tns.Alias;
                form.TnsAdminPath = tns.TnsAdminPath ?? "";
                break;
        }

        return form;
    }

    /// <summary>Builds the profile and validates it; the port is checked here because the profile holds an int.</summary>
    public (ConnectionProfile Profile, IReadOnlyDictionary<string, string> Errors) ToProfile()
    {
        var errors = new Dictionary<string, string>();
        OracleAddress address;

        if (Mode == AddressMode.HostPort)
        {
            if (!int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                port = 0;
            }

            address = new HostPortAddress(
                Host.Trim(),
                port,
                UseSid ? null : NullIfBlank(ServiceName),
                UseSid ? NullIfBlank(Sid) : null);
        }
        else
        {
            address = new TnsAliasAddress(Alias.Trim(), PathInput.Normalize(TnsAdminPath));
        }

        var clrPath = PathInput.Normalize(ClrProjectFile);
        var clrProject = clrPath is not null && !IsModelFile
            ? new ClrProjectLink(clrPath, NullIfBlank(ClrConfiguration) ?? "Debug", NullIfBlank(ClrContextType))
            : null;
        var profile = IsTemplate
            ? new ConnectionProfile(Id, Name.Trim(), Kind, address, "", null, ReadOnly, NullIfBlank(Group), clrProject, PathInput.Normalize(ScriptFolder),
                null, PathInput.Normalize(AuditTemplatePath), CodeSolution, ClrModelFile: IsModelFile ? clrPath : null).In(Environments)
            : new ConnectionProfile(Id, Name.Trim(), Kind, address, User.Trim(), NullIfBlank(DefaultSchema), ReadOnly, NullIfBlank(Group), clrProject, PathInput.Normalize(ScriptFolder), NullIfBlank(AppEnvironment),
                PathInput.Normalize(AuditTemplatePath), CodeSolution, ClrModelFile: IsModelFile ? clrPath : null, AgentAccess: AgentAccess,
                AgentHiddenColumns: NullIfBlank(AgentHiddenColumns), AgentUi: AgentUi && AgentAccess != AgentAccess.Off, TemplateId: TemplateId).In(Environments);
        foreach (var (field, message) in ConnectionProfileValidator.Validate(profile, IsTemplate))
        {
            errors[field] = message;
        }

        // As SQL*Plus takes it: the password would stand in connections.json. Only here, not in the validator: a connection saved like
        // that before must not keep a whole group from being renamed. "/" alone is the login of the operating system.
        if (!IsTemplate && profile.User != "/" && ConnectionTemplates.LooksLikeLogin(profile.User))
        {
            errors[ConnectionField.User] = ConnectionText.ImportUserIsLogin;
        }

        if (!Environments.Contains(Kind))
        {
            // Deleted meanwhile, or an environment nobody defined here (WP-103): saved like that it would count as production
            // under a name nobody knows.
            errors[ConnectionField.Environment] = ConnectionText.EnvironmentMissing;
        }

        return (profile, errors);
    }

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
