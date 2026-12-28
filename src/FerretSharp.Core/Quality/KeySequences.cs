using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>A sequence as the dictionary has it.</summary>
/// <param name="LastNumber">
/// The first number not handed out or cached yet: with a cache the end of its block, not the next value (measured: 36 while the next
/// value was 17). So the next value is at most this.
/// </param>
/// <param name="IsScalable"><c>SCALE</c>: a prefix of instance and session stands before every value, which <paramref name="LastNumber"/> does not have.</param>
public sealed record SequenceInfo(string Name, decimal LastNumber, decimal IncrementBy, decimal CacheSize, bool Cycles, bool IsScalable = false)
{
    /// <summary>What Oracle gives an ascending sequence without MAXVALUE.</summary>
    public const decimal DefaultMaxValue = 9999999999999999999999999999m;

    public decimal MinValue { get; init; } = 1;

    public decimal MaxValue { get; init; } = DefaultMaxValue;

    /// <summary><c>ORDER</c>: numbers in the order they are asked for, across the instances of a cluster.</summary>
    public bool IsOrdered { get; init; }
}

/// <summary>A number column that is a primary or unique key on its own, with what fills it as far as the column itself says.</summary>
/// <param name="IdentitySequence">The sequence of an identity column.</param>
/// <param name="IdentityAlways"><c>GENERATED ALWAYS</c>; otherwise <c>BY DEFAULT</c>.</param>
/// <param name="Default">The default's text, e.g. <c>"SHOP"."SEQ_RECHNUNG"."NEXTVAL"</c>.</param>
public sealed record KeyColumn(string Table, string Column, bool IsPrimary, string? IdentitySequence, bool IdentityAlways, bool DefaultOnNull, string? Default);

/// <summary>An enabled, valid BEFORE INSERT trigger that writes a column of its row, and a sequence it uses.</summary>
public sealed record TriggerSequence(string Table, string Trigger, string Column, string SequenceOwner, string Sequence);

/// <summary>What the check reads of the dictionary for the sequences of a schema.</summary>
public sealed record SequenceFacts(IReadOnlyList<SequenceInfo> Sequences, IReadOnlyList<KeyColumn> Keys, IReadOnlyList<TriggerSequence> Triggers);

/// <summary>How it is known which column a sequence fills.</summary>
public enum SequenceLink
{
    Identity,
    Default,

    /// <summary>A guess: the only sequence a trigger uses that writes the primary key.</summary>
    Trigger,
}

/// <summary>A key column a sequence fills.</summary>
/// <param name="Trigger">The trigger's name for <see cref="SequenceLink.Trigger"/>.</param>
public sealed record SequenceTarget(KeyColumn Key, SequenceLink Link, string? Trigger = null);

/// <summary>A sequence with the key columns it fills; none: not assigned (the app may use it itself).</summary>
public sealed record KeySequence(SequenceInfo Sequence, IReadOnlyList<SequenceTarget> Targets)
{
    /// <summary>
    /// Can be compared with the highest key: it counts up and does not start over. A descending or cycling one hands out low
    /// numbers on purpose, a scalable one always looks far behind (measured: 1011770…01 with LAST_NUMBER 21).
    /// </summary>
    public bool IsComparable => Targets.Count > 0 && Sequence.IncrementBy > 0 && !Sequence.Cycles && !Sequence.IsScalable;
}

/// <summary>Which sequence fills which key column (WP-43, decision of the user: identity, default, and a trigger only where it is clear).</summary>
public static class KeySequences
{
    /// <param name="owner">The schema: only its own sequences count.</param>
    public static IReadOnlyList<KeySequence> Of(string owner, SequenceFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var targets = new List<(string Sequence, SequenceTarget Target)>();
        // A primary key with a unique constraint on the same column comes twice.
        foreach (var key in facts.Keys.OrderByDescending(k => k.IsPrimary).DistinctBy(k => (k.Table, k.Column)))
        {
            if (key.IdentitySequence is { } identity)
            {
                targets.Add((identity, new(key, SequenceLink.Identity)));
            }
            else if (SequenceOf(key.Default) is { } named && (named.Owner is null || named.Owner == owner))
            {
                targets.Add((named.Name, new(key, SequenceLink.Default)));
            }
            else if (key.IsPrimary && OfTriggers(owner, key, facts.Triggers) is { } guess)
            {
                targets.Add((guess.Sequence, new(key, SequenceLink.Trigger, guess.Trigger)));
            }
        }

        var bySequence = targets.ToLookup(t => t.Sequence, t => t.Target, StringComparer.Ordinal);
        return
        [
            .. facts.Sequences.Select(s => new KeySequence(s, [.. bySequence[s.Name]]))
                .OrderBy(s => s.Targets.Count == 0).ThenBy(s => s.Targets.FirstOrDefault()?.Key.Table ?? s.Sequence.Name, StringComparer.Ordinal)
                .ThenBy(s => s.Sequence.Name, StringComparer.Ordinal),
        ];
    }

    /// <summary>The only sequence the triggers that write the key use; two, or one of another schema, say nothing for sure.</summary>
    private static TriggerSequence? OfTriggers(string owner, KeyColumn key, IReadOnlyList<TriggerSequence> triggers)
    {
        var writing = triggers.Where(t => t.Table == key.Table && t.Column == key.Column).ToList();
        return writing.Select(t => (t.SequenceOwner, t.Sequence)).Distinct().ToList() is [var only] && only.SequenceOwner == owner ? writing[0] : null;
    }

    /// <summary>
    /// The sequence of a default that is nothing but its next value: <c>"SHOP"."SEQ"."NEXTVAL"</c>, <c>seq.nextval</c>. An
    /// expression around it (<c>seq.nextval * 10</c>) hands out other numbers.
    /// </summary>
    internal static (string? Owner, string Name)? SequenceOf(string? @default)
    {
        if (string.IsNullOrWhiteSpace(@default))
        {
            return null;
        }

        var tokens = SqlTokenizer.Significant(@default);
        return tokens switch
        {
            [var name, var dot, var next] when IsName(name) && dot.IsSymbol(".") && IsNextValue(next) => (null, NameOf(name)),
            [var schema, var first, var name, var second, var next]
                when IsName(schema) && first.IsSymbol(".") && IsName(name) && second.IsSymbol(".") && IsNextValue(next) => (NameOf(schema), NameOf(name)),
            _ => null,
        };
    }

    private static bool IsName(SqlToken token) => token.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier;

    private static bool IsNextValue(SqlToken token) => IsName(token) && token.Value.Equals("NEXTVAL", StringComparison.OrdinalIgnoreCase);

    private static string NameOf(SqlToken token) => token.Kind == SqlTokenKind.QuotedIdentifier ? token.Value : token.Value.ToUpperInvariant();
}

/// <summary>A sequence and the highest key it has to be above.</summary>
/// <param name="Highest">The highest value in the columns it fills; null if they are empty, it is not compared, or it could not be read.</param>
/// <param name="HighestIn">The column that value is in.</param>
/// <param name="Error">Why the highest key could not be read.</param>
public sealed record SequenceFinding(KeySequence Sequence, decimal? Highest, SequenceTarget? HighestIn, string? Error = null)
{
    /// <summary>
    /// For sure behind: even the end of its cached block is not above the highest key. A drift smaller than the cache looks like
    /// a sequence in order – the dictionary does not say the next value (<see cref="SequenceInfo.LastNumber"/>).
    /// </summary>
    public bool IsBehind => Highest is { } highest && Sequence.IsComparable && Sequence.Sequence.LastNumber <= highest;

    /// <summary>
    /// What it should start with: the first of its own numbers above the highest key – counted on in whole steps, so one that hands out odd
    /// numbers goes on with odd ones. Null if it is not behind, or a column it fills could not be read: that one may be higher.
    /// </summary>
    public decimal? StartWith => IsBehind && Error is null && Sequence.Sequence is var s
        ? s.LastNumber + ((decimal.Floor((Highest!.Value - s.LastNumber) / s.IncrementBy) + 1) * s.IncrementBy)
        : null;
}
