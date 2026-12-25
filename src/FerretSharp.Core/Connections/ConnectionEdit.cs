using System.Reflection;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The start of an edit that takes a while, for saving it onto what is there by then. The connection dialog wrote back everything as
/// it was when it opened: a connection made read-only or taken back from agents in another window was writable and released again.
/// </summary>
/// <remarks>
/// What protects a connection and which one it is go together: production and writable, a data release and the hidden columns were
/// each chosen beside the other. Taken field by field, two protected states could give one that is not (code review). So these count
/// as one: whoever changed any of them, all of theirs hold; if both did, nothing is saved (<see cref="ConnectionChangedException"/>).
/// Name, group and paths keep the change of the one who made it, the user of this edit first. The production flag of its environment
/// counts, too: taken away in the list of environments, it leaves the connection's own fields as they were.
/// </remarks>
/// <param name="Saved">The connection as the edit was opened with it.</param>
/// <param name="Shown">What the form makes of it before anything is typed (trimmed, defaults filled in).</param>
public sealed record ConnectionEdit(ConnectionProfile Saved, ConnectionProfile Shown)
{
    /// <summary>By reflection, so that a field added to the profile is never forgotten here.</summary>
    private static readonly PropertyInfo[] Fields =
        [.. typeof(ConnectionProfile).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is { IsPublic: true })];

    private static object Protection(ConnectionProfile p) =>
        (p.Kind, p.IsProduction, p.Address, p.User, p.DefaultSchema, p.ReadOnly, (p.AgentAccess, p.AgentUi, p.AgentHiddenColumns));

    /// <param name="edited">What the user made of it.</param>
    /// <param name="current">The connection as it is saved now.</param>
    /// <param name="newPassword">The user typed a password too: it belongs to the user and the address of this edit.</param>
    /// <returns>What to save; null if both changed what protects the connection, or the password would go to another login.</returns>
    public ConnectionProfile? Onto(ConnectionProfile edited, ConnectionProfile current, bool newPassword = false)
    {
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(current);
        var theirs = !Protection(current).Equals(Protection(Saved));
        var mine = !Protection(edited).Equals(Protection(Shown));
        return theirs && mine && !Protection(edited).Equals(Protection(current)) || newPassword && !current.SameDatabase(Saved)
            ? null
            : Merged(edited, current, protection: theirs ? current : edited);
    }

    /// <summary>For showing the edit again after <see cref="Onto"/> refused it: the protection as it is saved now, the rest with the user's changes.</summary>
    public ConnectionProfile Renewed(ConnectionProfile edited, ConnectionProfile current) => Merged(edited, current, protection: current);

    /// <summary>The user was told that the environments changed: the edit goes on from there.</summary>
    public ConnectionEdit In(ConnectionEnvironments environments) => new(Saved.In(environments), Shown.In(environments));

    private ConnectionProfile Merged(ConnectionProfile edited, ConnectionProfile current, ConnectionProfile protection)
    {
        var result = edited with { };
        foreach (var field in Fields)
        {
            if (OfOthers(field.GetValue))
            {
                field.SetValue(result, field.GetValue(current));
            }
        }

        // One field in the dialog: a project chosen here and a model file chosen there would be both, which is not valid.
        var model = OfOthers(p => (p.ClrProject, p.ClrModelFile)) ? current : edited;
        return result with
        {
            ClrProject = model.ClrProject,
            ClrModelFile = model.ClrModelFile,
            Kind = protection.Kind,
            Address = protection.Address,
            User = protection.User,
            DefaultSchema = protection.DefaultSchema,
            ReadOnly = protection.ReadOnly,
            AgentAccess = protection.AgentAccess,
            AgentUi = protection.AgentUi,
            AgentHiddenColumns = protection.AgentHiddenColumns,
        };

        bool OfOthers(Func<ConnectionProfile, object?> value) => !Equals(value(current), value(Saved)) && Equals(value(edited), value(Shown));
    }
}

/// <summary>
/// Another window changed the same thing since the dialog opened; nothing was saved. The message says so, the dialog shows the
/// current state.
/// </summary>
/// <param name="current">The connection as it is saved now; null for the list of environments.</param>
public sealed class ConnectionChangedException(string message, ConnectionProfile? current = null) : Exception(message)
{
    public ConnectionProfile? Current { get; } = current;
}
