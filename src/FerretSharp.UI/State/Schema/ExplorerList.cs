using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// What the explorer lists (WP-28): tables, views and materialized views – or the schema's PL/SQL. Views and materialized
/// views have a section of their own only with <see cref="Core.Settings.AppSettings.ViewsInOwnSection"/>.
/// </summary>
public enum ExplorerSection
{
    Tables,
    Views,
    PlSql,

    /// <summary>The SQL scripts of the connection's script folders (WP-77), not of the schema.</summary>
    Scripts,
}

/// <summary>Filtering and letter groups of the explorer's lists, the same for all sections.</summary>
public static class ExplorerList
{
    /// <summary>Group key for names that do not start with A–Z (quoted identifiers like "1_Import" or "Übersicht").</summary>
    public const char Other = '#';

    /// <summary>The sections of the switch in its order: views in one of their own only if they are separated.</summary>
    public static IReadOnlyList<ExplorerSection> Sections(bool separateViews) =>
        separateViews
            ? [ExplorerSection.Tables, ExplorerSection.Views, ExplorerSection.PlSql, ExplorerSection.Scripts]
            : [ExplorerSection.Tables, ExplorerSection.PlSql, ExplorerSection.Scripts];

    /// <summary>The section shown for the one chosen: views are with the tables again once the setting is off.</summary>
    public static ExplorerSection Shown(ExplorerSection chosen, bool separateViews) =>
        chosen == ExplorerSection.Views && !separateViews ? ExplorerSection.Tables : chosen;

    /// <summary>Whether a table, view or materialized view is listed in the section.</summary>
    public static bool IsIn(TableSummary table, ExplorerSection section, bool separateViews) => section switch
    {
        ExplorerSection.Tables => !separateViews || table.Kind == TableKind.Table,
        ExplorerSection.Views => separateViews && table.Kind != TableKind.Table,
        _ => false,
    };

    /// <summary>
    /// The other sections in which the name search finds something, in the order of the switch ("3 hits in PL/SQL").
    /// </summary>
    public static IReadOnlyList<(ExplorerSection Section, int Count)> OtherHits(ExplorerSection shown, bool separateViews, Func<ExplorerSection, int> count) =>
        [.. Sections(separateViews).Where(s => s != shown).Select(s => (s, count(s))).Where(hit => hit.Item2 > 0)];

    /// <summary>The PL/SQL units the query finds: by the name shown and the real name, as the quick open (<see cref="ObjectSearch"/>).</summary>
    /// <param name="synonyms">Further synonyms of a unit (<see cref="SchemaCache.OtherSynonymsOf(PlSqlRef)"/>).</param>
    public static IEnumerable<PlSqlObjectSummary> Filter(
        IEnumerable<PlSqlObjectSummary> units, string query, Func<PlSqlRef, IEnumerable<SynonymInfo>>? synonyms = null) =>
        units.Where(u => ObjectSearch.Matches(u, query, synonyms?.Invoke(u.Ref)));

    public static char KeyOf(string name) => name.Length > 0 && name[0] is >= 'A' and <= 'Z' ? name[0] : Other;

    /// <summary>Items by first letter of the name shown, A–Z first and "#" (other) last; within a letter in list order.</summary>
    public static SortedDictionary<char, List<T>> Group<T>(IEnumerable<T> items, Func<T, string> displayName)
    {
        var result = new SortedDictionary<char, List<T>>(Comparer<char>.Create((a, b) => SortKey(a).CompareTo(SortKey(b))));
        foreach (var item in items)
        {
            var key = KeyOf(displayName(item));
            if (!result.TryGetValue(key, out var list))
            {
                result[key] = list = [];
            }

            list.Add(item);
        }

        return result;
    }

    private static int SortKey(char letter) => letter == Other ? int.MaxValue : letter;

    /// <summary>The kind tag of a view; null for a table.</summary>
    public static string? Tag(TableKind kind) => kind switch
    {
        TableKind.View => "VIEW",
        TableKind.MaterializedView => "MVIEW",
        _ => null,
    };

    /// <summary>Short tag in the list, like VIEW/MVIEW for tables.</summary>
    public static string Tag(PlSqlKind kind) => kind switch
    {
        PlSqlKind.Package => "PKG",
        PlSqlKind.Procedure => "PROC",
        PlSqlKind.Function => "FUNC",
        _ => "TRG",
    };

    /// <summary>The kind as a word for tooltips and headers.</summary>
    public static string KindLabel(PlSqlKind kind) => kind switch
    {
        PlSqlKind.Package => SchemaViewText.Kind_Package,
        PlSqlKind.Procedure => SchemaViewText.Kind_Procedure,
        PlSqlKind.Function => SchemaViewText.Kind_Function,
        _ => SchemaViewText.Kind_Trigger,
    };
}

/// <summary>The schema-wide search in the PL/SQL source (WP-28): limits and how hits are shown.</summary>
public static class SourceSearch
{
    /// <summary>Shorter texts would match nearly every line.</summary>
    public const int MinLength = 3;

    /// <summary>At most this many lines; more means the search should be narrowed.</summary>
    public const int Limit = 500;

    /// <summary>Hits by unit and part, in the order they came (by name, then line).</summary>
    public static IReadOnlyList<IGrouping<(PlSqlRef Unit, PlSqlPart Part), SourceHit>> Group(IEnumerable<SourceHit> hits) =>
        hits.GroupBy(h => (h.Object, h.Part)).ToList();

    /// <summary>Column (from 1) where the text starts in the line, ignoring case; 1 if it is not found (e.g. split by a quoted name).</summary>
    public static int ColumnOf(string line, string text)
    {
        var index = line.IndexOf(text.Trim(), StringComparison.OrdinalIgnoreCase);
        return index < 0 ? 1 : index + 1;
    }
}
