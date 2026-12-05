using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>
/// An environment connections belong to (WP-103): what the lists call it, its short label, its color and whether it is
/// production. Production decides the protection (read-only by default, values masked in the log, confirmations, agent
/// limits); name and color only how it looks.
/// </summary>
/// <param name="Name">
/// The name; null for a built-in environment the user did not rename (the window shows its translated name).
/// </param>
/// <param name="Short">The short label in badges (<c>DEV</c>); null for a built-in one's default, empty for none.</param>
/// <param name="Color">
/// The color from the palette, <c>1</c> … <see cref="ConnectionEnvironments.PaletteSize"/>. Production is always red,
/// whatever is set here (decision of the user, 2026-12-05: what is red is production, and the other way round).
/// </param>
public sealed record ConnectionEnvironment(ConnectionKind Kind, string? Name = null, string? Short = null, int Color = 0, bool IsProduction = false)
{
    /// <summary>The short label to show: the own one, else the built-in default (<c>DEV</c>, <c>TEST</c>, <c>PROD</c>, none).</summary>
    [JsonIgnore]
    public string ShortLabel => Short ?? ConnectionEnvironments.DefaultShort(Kind);
}

/// <summary>
/// The list of environments, in the order the user gave them (WP-103): the four built in, possibly renamed, recolored, moved
/// or deleted (not <see cref="ConnectionKind.Other"/>), and the user's own. One list for all connections – the customer is the
/// connection group (decision of the user, 2026-12-05).
/// </summary>
public sealed class ConnectionEnvironments
{
    /// <summary>How many colors the palette has (<c>--env-1</c> … in <c>ferretsharp.css</c>; no red among them).</summary>
    public const int PaletteSize = 8;

    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 40;

    /// <summary>The longest short label.</summary>
    public const int MaxShortLength = 6;

    private readonly Dictionary<ConnectionKind, ConnectionEnvironment> _byKind;

    private ConnectionEnvironments(IReadOnlyList<ConnectionEnvironment> all)
    {
        All = all;
        _byKind = all.ToDictionary(e => e.Kind);
    }

    /// <summary>The list as it is without anything of the user's: Dev, Test, Prod, Other.</summary>
    public static ConnectionEnvironments Default { get; } = new([.. ConnectionKind.BuiltIn.Select(BuiltIn)]);

    public IReadOnlyList<ConnectionEnvironment> All { get; }

    /// <summary>Nothing changed against <see cref="Default"/>: the file is then written as before WP-103.</summary>
    public bool IsDefault => All.SequenceEqual(Default.All);

    /// <summary>
    /// The list from the file or the dialog, made whole: built-in ones with their fixed production flag, colors in the palette,
    /// <see cref="ConnectionKind.Other"/> always there (the import's neutral target), each id once (the first wins). Null or
    /// empty is <see cref="Default"/>.
    /// </summary>
    public static ConnectionEnvironments From(IEnumerable<ConnectionEnvironment?>? environments)
    {
        var list = new List<ConnectionEnvironment>();
        var seen = new HashSet<ConnectionKind>();
        foreach (var environment in environments ?? [])
        {
            if (environment is null || !seen.Add(environment.Kind))
            {
                continue;
            }

            list.Add(Normalize(environment));
        }

        if (list.Count == 0)
        {
            return Default;
        }

        if (!seen.Contains(ConnectionKind.Other))
        {
            list.Add(BuiltIn(ConnectionKind.Other));
        }

        return new ConnectionEnvironments(list);
    }

    /// <summary>The environment of <paramref name="kind"/>; for an id the list does not hold, <see cref="Unresolved"/>.</summary>
    public ConnectionEnvironment Of(ConnectionKind kind) => _byKind.TryGetValue(kind, out var environment) ? environment : Unresolved(kind);

    public bool Contains(ConnectionKind kind) => _byKind.ContainsKey(kind);

    /// <summary>Whether connections of this environment are production (also for an id the list does not hold: then yes).</summary>
    public bool IsProduction(ConnectionKind kind) => Of(kind).IsProduction;

    /// <summary>Where the environment stands in the list; unknown ones after all.</summary>
    public int OrderOf(ConnectionKind kind)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i].Kind == kind)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>
    /// The environment of an id without the list: a built-in one as it is by default, any other as an unknown production
    /// environment – a connection whose environment is missing never loses its protection.
    /// </summary>
    public static ConnectionEnvironment Unresolved(ConnectionKind kind) =>
        kind.IsBuiltIn ? BuiltIn(kind) : new ConnectionEnvironment(kind, null, "?", 0, IsProduction: true);

    /// <summary>A built-in environment as it is by default.</summary>
    public static ConnectionEnvironment BuiltIn(ConnectionKind kind) =>
        new(kind, null, null, kind == ConnectionKind.Dev ? 1 : kind == ConnectionKind.Test ? 2 : kind == ConnectionKind.Other ? PaletteSize : 0, kind.ProductionUnresolved);

    /// <summary>The default short label of a built-in environment; empty for Other and the user's own.</summary>
    public static string DefaultShort(ConnectionKind kind) =>
        kind == ConnectionKind.Dev ? "DEV" : kind == ConnectionKind.Test ? "TEST" : kind == ConnectionKind.Prod ? "PROD" : "";

    /// <summary>
    /// What is wrong with a list the user edited, one message per problem; empty if it can be saved. Production flags and
    /// colors are not checked – <see cref="From"/> sets them right.
    /// </summary>
    /// <param name="used">The environments connections use: none of them may go.</param>
    public static IReadOnlyList<string> Problems(IReadOnlyList<ConnectionEnvironment> environments, IEnumerable<ConnectionKind> used)
    {
        ArgumentNullException.ThrowIfNull(environments);
        ArgumentNullException.ThrowIfNull(used);
        var problems = new List<string>();
        if (!environments.Any(e => e.Kind == ConnectionKind.Other))
        {
            problems.Add(ConnectionText.EnvironmentOtherNeeded);
        }

        if (used.Any(k => environments.All(e => e.Kind != k)))
        {
            problems.Add(ConnectionText.EnvironmentStillUsed);
        }

        if (environments.Any(e => !e.Kind.IsBuiltIn && string.IsNullOrWhiteSpace(e.Name)))
        {
            problems.Add(ConnectionText.EnvironmentNameMissing);
        }

        foreach (var environment in environments.Where(e => (e.Name?.Trim().Length ?? 0) > MaxNameLength || (e.Short?.Trim().Length ?? 0) > MaxShortLength))
        {
            problems.Add(TextFormat.Format(ConnectionText.EnvironmentTooLong, environment.Name ?? environment.ShortLabel, MaxNameLength, MaxShortLength));
        }

        var twice = environments
            .Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .GroupBy(e => e.Name!.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
        {
            problems.Add(TextFormat.Format(ConnectionText.EnvironmentNameTwice, twice.Key));
        }

        return problems;
    }

    /// <summary>
    /// The connections that are production now and would not be under <paramref name="next"/> – the dialog names them before
    /// the flag goes (WP-103).
    /// </summary>
    public IReadOnlyList<ConnectionProfile> LoseProtection(ConnectionEnvironments next, IEnumerable<ConnectionProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(profiles);
        return [.. profiles.Where(p => IsProduction(p.Kind) && !next.IsProduction(p.Kind))];
    }

    /// <summary>
    /// This list with the environments of <paramref name="others"/> it does not hold yet, at the end (an import brings the
    /// definitions of its connections' environments; the ones known here keep their definition here).
    /// </summary>
    public ConnectionEnvironments With(IEnumerable<ConnectionEnvironment> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        var added = others.Where(e => e is not null && !Contains(e.Kind)).DistinctBy(e => e.Kind).ToList();
        return added.Count == 0 ? this : From([.. All, .. added]);
    }

    private static ConnectionEnvironment Normalize(ConnectionEnvironment environment)
    {
        // From a file (edited by hand, an import): no invisible characters, no longer than the dialog allows, and an own one
        // always with a name – the lists, the search and the agents show it (review WP-103).
        var name = Visible(environment.Name, MaxNameLength);
        var shortLabel = Visible(environment.Short, MaxShortLength);
        if (name is null && !environment.Kind.IsBuiltIn)
        {
            // With the end of its id: two of them never share a name (the import matches by name – second review of WP-103).
            name = shortLabel ?? $"{ConnectionText.EnvironmentWithoutName} ({environment.Kind.Id[^Math.Min(4, environment.Kind.Id.Length)..]})";
        }

        var color = environment.Color is >= 1 and <= PaletteSize ? environment.Color : 0;
        return environment with
        {
            Name = name,
            Short = environment.Kind.IsBuiltIn && shortLabel == DefaultShort(environment.Kind) ? null : shortLabel,
            Color = color == 0 && environment.Kind.IsBuiltIn ? BuiltIn(environment.Kind).Color : color,
            // The built-in flags are fixed (decision of the user, 2026-12-05): an unresolved profile is then never less
            // protected than a resolved one.
            IsProduction = environment.Kind.IsBuiltIn ? environment.Kind.ProductionUnresolved : environment.IsProduction,
        };
    }

    /// <summary>The text without control and format characters (bidi marks, tag characters), trimmed and cut; null if empty.</summary>
    private static string? Visible(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var kept = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                kept.Append(rune.ToString());
            }
        }

        // Cut in characters, as the dialog counts them (Problems), never inside a pair.
        var cut = new StringBuilder();
        foreach (var rune in kept.ToString().Trim().EnumerateRunes())
        {
            if (cut.Length + rune.Utf16SequenceLength > max)
            {
                break;
            }

            cut.Append(rune.ToString());
        }

        var visible = cut.ToString().Trim();
        return visible.Length == 0 ? null : visible;
    }
}
