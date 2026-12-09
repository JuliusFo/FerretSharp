using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;

namespace FerretSharp.UI.State;

/// <summary>
/// Connecting with a connection template (WP-116): the user typed or picked, the password if the connection for that user has
/// none saved, and which connection it ends up as (<see cref="ConnectionTemplates.ExistingFor"/>, else a new one). Behind
/// <c>TemplateConnectDialog</c>.
/// </summary>
public sealed class TemplateConnectChoice(ConnectionManager connections, ConnectionProfile template)
{
    public ConnectionProfile Template { get; } = template;

    public string User { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>Save the password in the Credential Manager once it worked (as the password prompt, WP-35); else only for this run.</summary>
    public bool Remember { get; set; } = true;

    /// <summary>The users connected with the template so far, for the list under the field – as the dictionary spells them.</summary>
    public IReadOnlyList<string> Users =>
        [.. ConnectionTemplates.DerivedOf(connections.Profiles, Template.Id).Select(p => OracleIdentifier.Normalize(p.User)).Distinct(StringComparer.Ordinal)];

    /// <summary>The connection there is for <see cref="User"/>; null if a new one is made.</summary>
    public ConnectionProfile? Existing => ConnectionTemplates.ExistingFor(connections.Profiles, Template, User);

    /// <summary>An ordinary connection of the same database and user is used, not made from the template: the dialog names it.</summary>
    public ConnectionProfile? OtherConnection => Existing is { } existing && existing.TemplateId != Template.Id ? existing : null;

    /// <summary>The password is asked for: a new connection, or one without a saved password.</summary>
    public bool NeedsPassword => !string.IsNullOrWhiteSpace(User) && (Existing is not { } existing || !connections.HasPassword(existing.Id));

    public bool CanConnect => !string.IsNullOrWhiteSpace(User) && (!NeedsPassword || Password.Length > 0);

    /// <summary>
    /// The connection to connect: found or made (<see cref="ConnectionManager.DeriveAsync"/>), with the typed password kept for
    /// it as the password prompt keeps one. The typed password is forgotten here.
    /// </summary>
    /// <returns>Null if the template is gone, or nothing can be connected yet.</returns>
    /// <exception cref="IOException">The connection could not be saved.</exception>
    public async Task<ConnectionProfile?> ResolveAsync(CancellationToken cancellationToken)
    {
        if (!CanConnect)
        {
            return null;
        }

        var password = NeedsPassword ? Password : null;
        Password = "";
        var profile = await connections.DeriveAsync(Template.Id, User, cancellationToken);
        if (profile is not null && password is not null)
        {
            connections.SetPassword(profile.Id, password, Remember);
        }

        return profile;
    }
}
