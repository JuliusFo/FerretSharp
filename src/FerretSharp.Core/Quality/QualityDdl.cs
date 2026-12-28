using FerretSharp.Core.Ddl;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>The statements the check offers for what it found (WP-43), run through the schema path like every DDL.</summary>
public static class QualityDdl
{
    /// <summary>Switches a disabled or never validated foreign key on; Oracle checks every row again and refuses with ORA-02298 if one has no parent.</summary>
    public static DdlStep Enable(ForeignKeyInfo foreignKey)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);
        return new(foreignKey.From.ToString(), DdlStepKind.EnableConstraint, OracleDdl.EnableConstraint(foreignKey.From, foreignKey.Name), DdlRisk.MayFailOnValues);
    }

    /// <summary>
    /// Sets a sequence above the highest key. The sequence of an identity column belongs to Oracle (ORA-32793): there the column
    /// takes the highest value it finds itself if it counts by 1, else its start is named. Null if there is nothing to set right, or not safely (<see cref="SequenceFinding.StartWith"/>).
    /// </summary>
    public static DdlStep? Restart(string owner, SequenceFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.StartWith is not { } start || finding.HighestIn is not { } target)
        {
            return null;
        }

        var sequence = finding.Sequence.Sequence;
        return target.Link == SequenceLink.Identity
            ? new($"{owner}.{target.Key.Table}", DdlStepKind.RestartSequence,
                OracleDdl.RestartIdentity(new(owner, target.Key.Table), target.Key.Column, target.Key.IdentityAlways, target.Key.DefaultOnNull,
                    sequence.IncrementBy == 1 ? null : start, sequence))
            : new($"{owner}.{sequence.Name}", DdlStepKind.RestartSequence, OracleDdl.RestartSequence(owner, sequence.Name, start));
    }
}
