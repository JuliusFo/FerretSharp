using FerretSharp.Core.Ddl;

namespace FerretSharp.UI.State;

/// <summary>
/// A DDL script as "Without owner" shows it (small-designer-script-without-owner): without the owner left out
/// (<see cref="DdlOwner.Omit"/>), and whether the owner still stands unquoted in it (<see cref="DdlOwner.RemainsUnquoted"/>, an
/// audit trigger). The table designer plans anew with every render of its tab, so the last answer is kept by the script's
/// text and the owner: neither the script tab nor the designer's head tokenizes it again for an unchanged script (review).
/// One instance per place that asks; used from the UI thread only.
/// </summary>
public sealed class ScriptWithoutOwner
{
    private (string Rendered, string? Omitted, string Script, bool Remains) _last = ("", null, "", false);

    /// <param name="rendered">The script with its owner (<see cref="DdlScript.Render"/>).</param>
    /// <param name="omitted">The owner to leave out; null: the script as it is.</param>
    public (string Script, bool Remains) Of(string rendered, string? omitted)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        if (!string.Equals(_last.Rendered, rendered, StringComparison.Ordinal) || !string.Equals(_last.Omitted, omitted, StringComparison.Ordinal))
        {
            var script = omitted is null ? rendered : DdlOwner.Omit(rendered, omitted);
            _last = (rendered, omitted, script, omitted is not null && DdlOwner.RemainsUnquoted(script, omitted));
        }

        return (_last.Script, _last.Remains);
    }
}
