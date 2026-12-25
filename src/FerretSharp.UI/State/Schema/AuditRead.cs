using FerretSharp.Core.Audit;

namespace FerretSharp.UI.State;

/// <summary>
/// What the table designer read of its table's audit objects (WP-26): the state, whether a read is running, whether the
/// last one told nothing (failed, or there was no template). Reads can overlap – "Reload" and the reload after a run that stopped halfway – and only the latest
/// counts: an earlier one finishing last left the state from before the run, and its end freed "Reload" while the
/// latest still read (code review 2026-10-28).
/// </summary>
public sealed class AuditRead
{
    private int _generation;
    private bool _unknown; // the last read failed or there was no template: stays while reading again
    private AuditState? _state;
    private AuditNames? _names; // the latest read looked for these

    /// <summary>
    /// What the schema has; null while reading, after a failed read, when there was no template to read by, and when the
    /// template meanwhile names other objects: planned with what the old names found, the script created an audit table the
    /// schema has, or changed the trigger of another.
    /// </summary>
    /// <param name="names">The template's names now; null without a usable template (what was read still holds).</param>
    public AuditState? StateFor(AuditNames? names) =>
        names is null || _names is null || (names.AuditTable, names.Trigger) == (_names.AuditTable, _names.Trigger) ? _state : null;

    /// <summary>The latest read is running: the designer shows no script and "Reload" is locked.</summary>
    public bool Reading { get; private set; }

    /// <summary>
    /// Whether there is an audit table is not known though there could be: the read failed or there was no template to
    /// read by – also while reading again (code review 2026-10-28: after a missing template, the hint went away meanwhile) –,
    /// or it was read by other names (<see cref="StateFor"/>). The designer says so and offers "Reload".
    /// </summary>
    public bool UnreadFor(AuditNames? names) => _generation > 0 && StateFor(names) is null && (_unknown || !Reading);

    /// <summary>A read of the objects <paramref name="names"/> says starts; the number is passed to <see cref="End"/>.</summary>
    public int Begin(AuditNames names)
    {
        (_state, _names) = (null, names);
        Reading = true;
        return ++_generation;
    }

    /// <summary>
    /// The read <paramref name="generation"/> ended; false when a later one started meanwhile – its result is dropped and
    /// the later one decides.
    /// </summary>
    public bool End(int generation, bool succeeded, AuditState? read)
    {
        if (generation != _generation)
        {
            return false;
        }

        Reading = false;
        _unknown = !succeeded;
        _state = succeeded ? read ?? AuditState.None : null;
        return true;
    }

    /// <summary>No template to read by: nothing is known until a read with one (a running read is dropped).</summary>
    public void WithoutTemplate()
    {
        _generation++;
        (_state, Reading, _unknown) = (null, false, true);
    }
}
