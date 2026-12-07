using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Schema;

/// <summary>
/// An object marked as favorite (WP-91), by kind and the name the explorer shows (<see cref="TableSummary.DisplayName"/>,
/// the synonym if there is one) – without owner, like the filter presets (WP-37): the schema is the same on Dev, Test
/// and Prod, its owner's name may differ, so a favorite holds on every connection (decision of the user 2026-11-20).
/// </summary>
/// <param name="Name">Compared ordinally, like Oracle names.</param>
public sealed record Favorite(SchemaObjectKind Kind, string Name)
{
    public static Favorite Of(TableSummary table) => new(SchemaObjectKind.Table, table.DisplayName);

    public static Favorite Of(PlSqlObjectSummary unit) => new(SchemaObjects.KindOf(unit.Kind), unit.DisplayName);
}

/// <summary>
/// The favorites of all connections in one file (<c>favorites.json</c>, WP-91). The user sets them one by one, so a file
/// that is broken, unreadable or of a newer FerretSharp is reported and never overwritten – as the filter presets.
/// </summary>
public sealed class FavoriteStore(string filePath) : UserListFile<Favorite, FavoriteStore.Document>(filePath)
{
    /// <summary>More would be no list to pick from; a file edited by hand keeps the first ones.</summary>
    public const int MaxEntries = 500;

    /// <summary>Longer than any Oracle name (128 bytes) in quotes: a file edited by hand cannot make the list huge.</summary>
    private const int MaxNameLength = 260;

    protected override int CurrentVersion => 1;

    protected override string ListName => CoreText.ListNameFavorites;

    protected override IReadOnlyList<Favorite> EntriesOf(Document document) => [.. document.Favorites!.OfType<Favorite>()];

    protected override Document DocumentOf(IReadOnlyList<Favorite> entries) => new(CurrentVersion, entries);

    /// <summary>Entries edited by hand: without a name, of an unknown kind or twice are left out; null lists become empty.</summary>
    protected override Document Normalize(Document document) => document with
    {
        Favorites = (document.Favorites ?? [])
            .OfType<Favorite>()
            .Where(f => !string.IsNullOrWhiteSpace(f.Name) && f.Name.Length <= MaxNameLength && Enum.IsDefined(f.Kind))
            .Distinct()
            .Take(MaxEntries)
            .ToList(),
    };

    /// <summary>The file format (<c>favorites.json</c>).</summary>
    public sealed record Document(int Version, IReadOnlyList<Favorite?>? Favorites);
}
