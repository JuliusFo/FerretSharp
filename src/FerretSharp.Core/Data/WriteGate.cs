using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Data;

/// <summary>
/// Whether the workspace of a tracker writes, commits or rolls back right now (review 3.76.0 structure, A6): its trackers refuse
/// edits by the user meanwhile – an edit could be marked written without being sent, or be cleared by the commit (review 3.31.0,
/// A3). Before, every caller checked this itself, before and after its last <c>await</c>, at 17 places; one was forgotten.
/// One gate per workspace, not per tracker: a tab opened during a commit (an agent proposal, a restore) gets the same one. The
/// UI decides when it is held; the tracker only asks.
/// </summary>
public sealed class WriteGate(Func<bool> isHeld)
{
    /// <summary>A gate that is never held: a tracker outside of a workspace (tests, tools).</summary>
    public static WriteGate Open { get; } = new(() => false);

    public bool IsHeld => isHeld();

    /// <summary>Refuses with the one text for it while the workspace writes.</summary>
    public void ThrowIfHeld()
    {
        if (IsHeld)
        {
            throw new RefusedException(DataText.WorkspaceWriting);
        }
    }
}
