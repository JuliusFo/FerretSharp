using System.Reflection;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The start of an edit that takes a while, for saving it onto what is there by then: a field somebody else changed meanwhile –
/// another window, an import, a menu – keeps that change unless the user of this edit changed it too. The connection dialog wrote
/// back everything as it was when it opened: a connection made read-only or taken back from agents in another window was writable
/// and released again.
/// </summary>
/// <param name="Saved">The connection as the edit was opened with it.</param>
/// <param name="Shown">What the form makes of it before anything is typed (trimmed, defaults filled in).</param>
public sealed record ConnectionEdit(ConnectionProfile Saved, ConnectionProfile Shown)
{
    /// <summary>By reflection, so that a field added to the profile is never forgotten here.</summary>
    private static readonly PropertyInfo[] Fields =
        [.. typeof(ConnectionProfile).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is { IsPublic: true })];

    /// <param name="edited">What the user made of it.</param>
    /// <param name="current">The connection as it is saved now.</param>
    /// <returns><paramref name="edited"/> with the changes of others in the fields the user left alone.</returns>
    public ConnectionProfile Onto(ConnectionProfile edited, ConnectionProfile current)
    {
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(current);
        var result = edited with { };
        foreach (var field in Fields)
        {
            if (OfOthers(field.GetValue))
            {
                field.SetValue(result, field.GetValue(current));
            }
        }

        // One field in the dialog: a project chosen here and a model file chosen there would be both, which is not valid.
        var from = OfOthers(p => (p.ClrProject, p.ClrModelFile)) ? current : edited;
        return result with { ClrProject = from.ClrProject, ClrModelFile = from.ClrModelFile };

        bool OfOthers(Func<ConnectionProfile, object?> value) => !Equals(value(current), value(Saved)) && Equals(value(edited), value(Shown));
    }
}
