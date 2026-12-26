using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>Field keys used in validation results, so the UI can show errors next to the right input.</summary>
public static class ConnectionField
{
    public const string Name = nameof(Name);
    public const string Host = nameof(Host);
    public const string Port = nameof(Port);
    public const string ServiceOrSid = nameof(ServiceOrSid);
    public const string Alias = nameof(Alias);
    public const string User = nameof(User);
    public const string ClrProject = nameof(ClrProject);
    public const string AgentHiddenColumns = nameof(AgentHiddenColumns);
    public const string Environment = nameof(Environment);
}

public static class ConnectionProfileValidator
{
    /// <param name="template">A connection template (WP-116): it has no user – the user is picked when connecting.</param>
    /// <returns>Field key → message; empty if the profile is valid.</returns>
    public static IReadOnlyDictionary<string, string> Validate(ConnectionProfile profile, bool template = false)
    {
        var errors = new Dictionary<string, string>();

        if (VisibleText.Clean(profile.Name).Length == 0) // also one of invisible characters only (code review R14, 9)
        {
            errors[ConnectionField.Name] = ConnectionText.NameMissing;
        }

        if (!template && string.IsNullOrWhiteSpace(profile.User))
        {
            errors[ConnectionField.User] = ConnectionText.UserMissing;
        }
        else if (!template && !VisibleText.IsClean(profile.User))
        {
            // Looks like another user, in lists and where the password is asked for (deep review 3.84.0 outside-input, OI5).
            errors[ConnectionField.User] = ConnectionText.UserInvisible;
        }

        switch (profile.Address)
        {
            case HostPortAddress hp:
                if (string.IsNullOrWhiteSpace(hp.Host))
                {
                    errors[ConnectionField.Host] = ConnectionText.HostMissing;
                }
                else if (!OracleAddress.IsPlainHost(hp.Host))
                {
                    errors[ConnectionField.Host] = ConnectionText.HostInvalid;
                }

                if (hp.Port is < 1 or > 65535)
                {
                    errors[ConnectionField.Port] = ConnectionText.PortOutOfRange;
                }

                var hasService = !string.IsNullOrWhiteSpace(hp.ServiceName);
                var hasSid = !string.IsNullOrWhiteSpace(hp.Sid);
                if (hasService == hasSid)
                {
                    errors[ConnectionField.ServiceOrSid] = ConnectionText.ServiceOrSidRequired;
                }
                else if (!OracleAddress.IsPlainName(hasService ? hp.ServiceName! : hp.Sid!))
                {
                    errors[ConnectionField.ServiceOrSid] = ConnectionText.ServiceOrSidInvalid;
                }

                break;

            case TnsAliasAddress tns:
                if (string.IsNullOrWhiteSpace(tns.Alias))
                {
                    errors[ConnectionField.Alias] = ConnectionText.TnsAliasMissing;
                }
                else if (!OracleAddress.IsPlainAlias(tns.Alias))
                {
                    errors[ConnectionField.Alias] = ConnectionText.TnsAliasInvalid;
                }

                break;
        }

        // One field in the dialog for both (WP-64): the error goes there.
        // A file edited by hand may have a link without a project ("clrProject": {}): null, whatever the type says.
        if (profile.ClrProject is { } project && ((string?)project.ProjectFile)?.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) != true
            || profile.ClrModelFile is { } file && !ClrModel.ModelFile.IsModelFile(file)
            || profile is { ClrProject: not null, ClrModelFile: not null })
        {
            errors[ConnectionField.ClrProject] = ConnectionText.ClrProjectNotCsproj;
        }
        else if (profile.ClrProject is { } link && !ClrModel.ClrProjectLink.IsPlainConfiguration(link.Configuration))
        {
            errors[ConnectionField.ClrProject] = ClrModel.ClrProjectLink.ConfigurationProblem(link.Configuration);
        }

        if (Agent.AgentHiddenColumns.Invalid(profile.AgentHiddenColumns) is { Count: > 0 } invalid)
        {
            errors[ConnectionField.AgentHiddenColumns] = TextFormat.Format(ConnectionText.AgentHiddenColumnsInvalid, string.Join(", ", invalid.Take(5)));
        }

        return errors;
    }

    /// <summary>Whether what <see cref="Validate"/> judges under <paramref name="field"/> is the same in both.</summary>
    public static bool SameField(string field, ConnectionProfile a, ConnectionProfile b) => field switch
    {
        ConnectionField.Name => a.Name == b.Name,
        ConnectionField.User => a.User == b.User,
        ConnectionField.Host or ConnectionField.Port or ConnectionField.ServiceOrSid or ConnectionField.Alias => a.Address == b.Address,
        ConnectionField.ClrProject => a.ClrProject == b.ClrProject && a.ClrModelFile == b.ClrModelFile,
        ConnectionField.AgentHiddenColumns => a.AgentHiddenColumns == b.AgentHiddenColumns,
        _ => false,
    };
}
