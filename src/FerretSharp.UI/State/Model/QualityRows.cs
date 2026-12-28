using System.Globalization;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>A statement offered for a finding (WP-43), with what its dialog says.</summary>
/// <param name="Name">The foreign key or sequence, for the title and the file name.</param>
/// <param name="Done">The notice once it ran.</param>
/// <param name="Sequence">The sequence to look at again afterwards; null for a foreign key, which leaves the list by itself.</param>
public sealed record QualityFix(string Name, string Title, string Intro, IReadOnlyList<string> Notes, DdlStep Step, string Done, string? Sequence = null);

/// <summary>What the rows of the data quality check say (WP-43).</summary>
public static class QualityRows
{
    /// <summary><c>AUFTRAG.KUNDE_ID → KUNDEN(ID)</c>, with several columns <c>LIEFERUNG(AUFTRAG_ID, POS_NR) → POSITION(…)</c>; the target's schema if it is another.</summary>
    public static string Describe(ForeignKeyInfo relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        var from = relation.FromColumns is [var only] ? $"{relation.From.Name}.{only}" : $"{relation.From.Name}({string.Join(", ", relation.FromColumns)})";
        var to = relation.To.Owner == relation.From.Owner ? relation.To.Name : relation.To.ToString();
        return $"{from} → {to}({string.Join(", ", relation.ToColumns)})";
    }

    /// <summary>The time for today, otherwise date and time.</summary>
    public static string Time(DateTimeOffset at) => at.LocalDateTime.Date == DateTime.Today ? TimeText.ShortTime(at) : TimeText.DateAndTime(at);

    /// <summary>What a count was before; null if there is nothing to compare with.</summary>
    public static string? Before(RelationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Before is not { } before ? null
            : before == result.Rows ? ModelViewText.Quality_Unchanged
            : TextFormat.Format(ModelViewText.Quality_Before, before);
    }

    /// <summary>A foreign key without guarantee can be switched on once no row was found without its parent. Not one of a view: Oracle never enforces it.</summary>
    public static QualityFix? Enable(CheckedRelation relation, RelationResult? result)
    {
        ArgumentNullException.ThrowIfNull(relation);
        return relation.Kind != CheckedRelationKind.NotEnforced || !relation.FromTable || result is not { Rows: 0 } ? null
            : new(relation.Relation.Name, TextFormat.Format(ModelViewText.Quality_EnableDialog, relation.Relation.Name),
                TextFormat.Format(ModelViewText.Quality_EnableIntro, Describe(relation.Relation), Time(result.At)),
                [ModelViewText.Quality_EnableNote], QualityDdl.Enable(relation.Relation),
                TextFormat.Format(ModelViewText.Quality_Enabled, relation.Relation.Name));
    }

    /// <param name="finding">As read just now (<see cref="QualityService.RecheckAsync"/>), not as of the check.</param>
    /// <param name="at">When.</param>
    public static QualityFix? Restart(string owner, SequenceFinding finding, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (QualityDdl.Restart(owner, finding) is not { } step || finding.HighestIn is not { } target)
        {
            return null;
        }

        var name = finding.Sequence.Sequence.Name;
        return new(name, TextFormat.Format(ModelViewText.Quality_RestartDialog, name),
            TextFormat.Format(ModelViewText.Quality_RestartIntro, finding.Sequence.Sequence.LastNumber, $"{target.Key.Table}.{target.Key.Column}", finding.Highest, Time(at)),
            target.Link switch
            {
                SequenceLink.Trigger => [TextFormat.Format(ModelViewText.Quality_RestartGuess, target.Trigger)],
                SequenceLink.Identity => [TextFormat.Format(ModelViewText.Quality_RestartIdentity, target.Key.Table)],
                _ => [],
            }, step,
            TextFormat.Format(ModelViewText.Quality_Restarted, name), name);
    }

    public static string LinkText(SequenceLink link) => link switch
    {
        SequenceLink.Identity => ModelViewText.Quality_LinkIdentity,
        SequenceLink.Default => ModelViewText.Quality_LinkDefault,
        _ => ModelViewText.Quality_LinkTrigger,
    };

    public static string Number(decimal? number) => number?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? "–";
}
