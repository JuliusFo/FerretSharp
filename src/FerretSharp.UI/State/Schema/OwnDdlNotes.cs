using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// DDL that ran here since the app started (WP-120), for the checks that find its changes: told as the user's own, no news. Kept by database
/// and not by connection: with two connections to one schema, say the owner's and a reader's, the change made over one was somebody else's to
/// the other (deep review 3.86.0 schema-objects, A2). Not thread-safe; <see cref="SinceLastVisitService"/> uses it inside its lock.
/// </summary>
internal sealed class OwnDdlNotes
{
    /// <summary>The oldest go first; a run of a whole script notes thousands.</summary>
    internal const int Most = 10_000;

    private readonly List<(OracleAddress Address, OwnDdl Ddl, long At)> _notes = [];

    /// <summary>Per connection from when on nothing was compared yet: its last check of the structure, and of the units.</summary>
    private readonly Dictionary<Guid, (long Structure, long Units)> _compared = [];

    /// <param name="on">The connection it ran on: its login is the schema of a statement that names none.</param>
    /// <param name="at">When it had run (<see cref="TimeProvider.GetTimestamp"/>).</param>
    public void Note(ConnectionProfile on, IEnumerable<OwnDdl> ddl, long at)
    {
        var login = OracleIdentifier.Normalize(on.User);
        _notes.AddRange(ddl.Select(d => (on.Address, d.On(login), at)));
        if (_notes.Count > Most)
        {
            _notes.RemoveRange(0, _notes.Count - Most);
        }
    }

    /// <summary>What ran on the connection's database and no check of the connection has compared yet.</summary>
    public IReadOnlyList<OwnDdl> For(ConnectionProfile connection)
    {
        var (structure, units) = _compared.TryGetValue(connection.Id, out var known) ? known : (long.MinValue, long.MinValue);
        return [.. _notes.Where(n => n.Address.SameAs(connection.Address) && n.At >= (n.Ddl.Kind == OwnDdlKind.Unit ? units : structure)).Select(n => n.Ddl)];
    }

    /// <summary>A check of the connection compared all that ran before <paramref name="began"/>; only DDL that came later is still to be found.</summary>
    /// <param name="unitsOnly">The structure was not looked at: what is noted of tables and views stays, too.</param>
    public void Compared(Guid connection, long began, bool unitsOnly)
    {
        var known = _compared.TryGetValue(connection, out var before) ? before : (Structure: long.MinValue, Units: long.MinValue);
        _compared[connection] = (unitsOnly ? known.Structure : began, began);
    }

    /// <summary>The tables and views changed here on the connection's database since <paramref name="since"/>.</summary>
    public IReadOnlySet<TableRef> Tables(ConnectionProfile connection, long since) =>
        _notes.Where(n => n.At >= since && n.Ddl.Kind == OwnDdlKind.Object && n.Address.SameAs(connection.Address)).Select(n => new TableRef(n.Ddl.Owner!, n.Ddl.Name)).ToHashSet();
}
