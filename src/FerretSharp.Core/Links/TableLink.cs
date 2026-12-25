using System.Globalization;
using System.Text;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Links;

/// <summary>
/// A link to a table view (WP-37, ADR 0026): connection, table, filters, sort order and optionally the view of the tab –
/// never SQL, only the filter model, which the receiver checks against its schema like any filter. It opens one tab
/// for reading, after a confirmation. Format (each part percent-encoded on its own, so commas inside values survive):
/// <c>ferretsharp://open?v=1&amp;c=ERP%20Test&amp;a=db01%3A1521%2FERP&amp;s=ERP&amp;t=AUFTRAG&amp;f=STATUS,in,OFFEN,NEU&amp;o=ERSTELLT,desc&amp;m=data</c>.
/// A row of a filter group (WP-50) is a <c>g</c> instead of an <c>f</c>, with the group's id and kind in front:
/// <c>g=1,any,KBEZ,equals,NA</c>. Such a link is version 2, so an older FerretSharp refuses it instead of reading the
/// group's rows as AND.
/// <para>
/// A relation filter (WP-80) is an <c>r</c>: its id, <c>has</c> or <c>hasNone</c>, then per step the direction, the owner (empty: the
/// table's), the table, the number of column pairs and the pairs –
/// <c>r=1,has,child,,ORDERS,1,ID,CUSTOMER_ID</c>. Its conditions follow as <c>h</c> (id, step from 1, then as in <c>f</c>) and <c>i</c>
/// (id, step, then as in <c>g</c>). The step has room for conditions on the tables in between; today it is the last one. Such a
/// link is version 3: an older FerretSharp would leave the filter out and show every row.
/// </para>
/// </summary>
/// <param name="Connection">The sender's name of the connection; the receiver looks it up (<see cref="LinkConnectionMatch"/>).</param>
/// <param name="Address">The sender's address of the connection; null if the link has none.</param>
/// <param name="Mode">The view of the tab; null for the data view.</param>
public sealed record TableLink(
    string? Connection, OracleAddress? Address, string Owner, string Table,
    IReadOnlyList<FilterCondition> Filters, IReadOnlyList<SortSpec> Sorts, TabMode? Mode = null)
{
    public const string Scheme = "ferretsharp";

    /// <summary>The newest format this FerretSharp writes and reads; a link of a higher version comes from a newer one.</summary>
    public const int CurrentVersion = 3;

    /// <summary>The version of a link with filter groups but no relation filter: what FerretSharp before WP-80 reads.</summary>
    private const int VersionWithoutRelations = 2;

    /// <summary>The version of a link without filter groups: what FerretSharp before WP-50 reads.</summary>
    private const int VersionWithoutGroups = 1;

    /// <summary>
    /// The page that turns <see cref="ToWebUri"/> back into a <c>ferretsharp://</c> link in the browser (ADR 0026,
    /// addendum): Teams, Azure DevOps and most chats only make https addresses clickable. A static page on GitHub Pages
    /// (<c>pages/open/index.html</c>); it reads the part after <c>#</c>, which the browser never sends to a server.
    /// </summary>
    public const string WebPage = ProjectSite.Pages + "open/";

    /// <summary>What <see cref="ToUri"/> starts with and the redirect page puts in front of the part after <c>#</c>.</summary>
    public const string UriStart = Scheme + "://open?";

    /// <summary>
    /// Limits for a link from outside: longer than a browser or mail client keeps reliably anyway, and the IN list of a
    /// link to selected rows (<see cref="FkNavigation.MaxValues"/>) has room.
    /// </summary>
    public const int MaxLength = 32 * 1024;

    /// <summary>
    /// Browsers may not hand a longer link over to its program: about 2,048 characters from memory of their source, not measured (deep
    /// review 3.84.0 outside-input, OL3). Such a link is copied and opened all the same; the note on copying and the redirect page say so.
    /// </summary>
    public const int LongLength = 2048;

    public const int MaxFilters = 50;

    public const int MaxValues = FkNavigation.MaxValues;

    private const int MaxConnectionName = 200;

    /// <summary>
    /// The link's address if <see cref="OracleAddress.Parse"/> cannot read it (a port no number holds): it finds no connection, but a
    /// connection found by name only is still one at another address (deep review 3.84.0 outside-input, OL8).
    /// </summary>
    public string? UnreadAddress { get; init; }

    /// <summary>The address the link names, for the confirmation; null if it has none.</summary>
    public string? AddressText => Address?.Display ?? UnreadAddress;

    /// <summary>
    /// The link to a view of <paramref name="table"/> on <paramref name="profile"/>. Only the rows that filter go in: a
    /// disabled row, or one of a disabled group, filters nothing. "Usage" (WP-40) is left out like the data view: it needs
    /// the sender's linked project, and an older FerretSharp would refuse the whole link for the unknown view – so is
    /// "Relations" (WP-46, review): its diagram shows what the sender had expanded, which the link does not carry either –,
    /// and "Synonyms" (WP-68) and "Grants" (WP-71), unknown to versions before them.
    /// </summary>
    public static TableLink For(ConnectionProfile profile, TableRef table, IReadOnlyList<FilterCondition> filters, IReadOnlyList<SortSpec> sorts, TabMode mode) =>
        new(profile.Name, profile.Address, table.Owner, table.Name, FilterGroups.Normalize(FilterGroups.Active(filters).Where(f => f.Column.Length > 0 || f.Relation is not null).Select(OnlyActive).ToList()), sorts,
            mode is TabMode.Data or TabMode.Usage or TabMode.Relations or TabMode.Synonyms or TabMode.Grants ? null : mode);

    /// <summary>A relation filter takes only those of its conditions along that filter, like the link its rows.</summary>
    private static FilterCondition OnlyActive(FilterCondition filter) => filter.Relation is { } relation
        ? filter with { Relation = relation with { Conditions = FilterGroups.Normalize([.. relation.ActiveConditions.Where(c => c.Column.Length > 0)]) } }
        : filter;

    /// <summary>
    /// The link to <paramref name="rows"/> of <paramref name="table"/>: a filter on the primary key – equality for one row,
    /// an IN list for several (single-column keys), with the rules of the FK jump of several rows. ROWIDs are no key for a
    /// link: they change with a move or an export/import, and another database has others. The key is the row's in the database, not
    /// one changed in the grid and not committed, which the receiver has no row for (deep review 3.84.0 outside-input, OL9).
    /// </summary>
    public static (TableLink? Link, string? Unavailable) ForRows(ConnectionProfile profile, TableDetails table, IReadOnlyList<RowData> rows)
    {
        if (!table.PrimaryKeyEnforced || table.PrimaryKey.Count == 0)
        {
            return (null, QueryText.LinkRowsNeedPrimaryKey);
        }

        var key = FkNavigation.OwnKeyFilters(table, rows);
        return key.Unavailable is { } reason
            ? (null, reason)
            : (new TableLink(profile.Name, profile.Address, table.Table.Owner, table.Table.Name, key.Filters, []), null);
    }

    /// <summary>Whether the text is meant to be a link (a start argument, a pipe message) – not whether it is valid.</summary>
    public static bool IsLink(string? text) => text is not null && text.TrimStart().StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The text a second start hands over (the pipe): at most one character more than a link may have, so a link that
    /// was too long is still refused as such – cut to <see cref="MaxLength"/>, it could read as another, valid link.
    /// </summary>
    public static string ForTransfer(string text) => text.Length > MaxLength ? text[..(MaxLength + 1)] : text;

    /// <summary>
    /// The link as an https address that chats and tickets make clickable: <see cref="WebPage"/>, then after <c>#</c> the
    /// same parameters as <see cref="ToUri"/>. The page opens <see cref="UriStart"/> plus that part; the values stay in the
    /// browser (a fragment is never sent to the server).
    /// </summary>
    public string ToWebUri() => WebPage + "#" + ToUri()[UriStart.Length..];

    public string ToUri()
    {
        var version = Filters.Any(f => f.Relation is not null) ? CurrentVersion
            : Filters.Any(f => f.Group is not null) ? VersionWithoutRelations
            : VersionWithoutGroups;
        var parts = new StringBuilder();
        var count = AddParts(parts);

        // Review 3.40.0, A26: "n" up front counts what follows, "e" ends the link – one cut off on the way (a mail in plain
        // text, a ticket field) is told from a whole one. Older versions ignore both.
        return new StringBuilder(UriStart).Append("v=").Append(version).Append("&n=").Append(count + 1).Append(parts).Append("&e=1").ToString();
    }

    /// <summary>The parameters after the version; returns how many.</summary>
    private int AddParts(StringBuilder uri)
    {
        var count = 0;
        void Add(string key, IEnumerable<string> values)
        {
            TableLink.Add(uri, key, values);
            count++;
        }

        if (Connection is { Length: > 0 } connection)
        {
            Add("c", [connection]);
        }

        if (Address is { } address)
        {
            Add("a", [DataSource(address)]);
        }

        Add("s", [Owner]);
        Add("t", [Table]);
        var relations = 0;
        foreach (var filter in Filters)
        {
            if (filter.Relation is { } relation)
            {
                var id = Number(++relations);
                var end = Number(relation.Steps.Count);
                Add("r", [id, Name(relation.Match), .. relation.Steps.SelectMany(StepParts)]);
                foreach (var condition in relation.Conditions)
                {
                    Add(condition.Group is null ? "h" : "i", [id, end, .. RowParts(condition)]);
                }
            }
            else
            {
                Add(filter.Group is null ? "f" : "g", RowParts(filter));
            }
        }

        foreach (var sort in Sorts)
        {
            Add("o", [sort.Column, sort.Descending ? "desc" : "asc"]);
        }

        if (Mode is { } mode)
        {
            Add("m", [Name(mode)]);
        }

        return count;
    }

    /// <summary>A filter row: column, operator and values, a group's id and kind in front.</summary>
    private static IEnumerable<string> RowParts(FilterCondition filter) => filter.Group is { } group
        ? [Number(group.Id), Name(group.Kind), filter.Column, Name(filter.Op), .. filter.Values]
        : [filter.Column, Name(filter.Op), .. filter.Values];

    private static IEnumerable<string> StepParts(RelationFilterStep step) =>
        [step.ToChild ? ToChild : ToParent, step.Owner ?? "", step.Table, Number(step.FromColumns.Count), .. step.FromColumns.Zip(step.ToColumns).SelectMany(p => (string[])[p.First, p.Second])];

    private const string ToChild = "child";

    private const string ToParent = "parent";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads a link from outside – a start argument, the pipe of a running instance –, checking everything that can be
    /// checked without a schema. Never throws.
    /// </summary>
    public static TableLinkRead Parse(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length > MaxLength)
        {
            return Failed(TextFormat.Format(QueryText.LinkTooLong, MaxLength));
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "open", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(QueryText.LinkNotFerretSharp);
        }

        var parameters = Parameters(trimmed);
        string? Single(string key) => parameters.LastOrDefault(p => p.Key == key) is { Key: not null } found ? Unescape(found.Raw) : null;

        if (!int.TryParse(Single("v"), NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            return Failed(QueryText.LinkVersionMissing);
        }

        if (version > CurrentVersion)
        {
            return Failed(TextFormat.Format(QueryText.LinkFromNewerVersion, version));
        }

        if (!IsComplete(parameters))
        {
            return Failed(QueryText.LinkIncomplete);
        }

        var owner = Single("s");
        var table = Single("t");
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(table))
        {
            return Failed(QueryText.LinkTableMissing);
        }

        var addressText = Single("a");
        if (!VisibleText.IsClean(owner) || !VisibleText.IsClean(table) || !VisibleText.IsClean(Single("c"), emoji: true) || !VisibleText.IsClean(addressText))
        {
            return Failed(QueryText.LinkNameInvisible); // the confirmation would show another name than the one opened (A31)
        }

        if (new[] { owner, table }.FirstOrDefault(n => OracleIdentifier.Problem(n) is not null) is { } bad)
        {
            return Failed(OracleIdentifier.Problem(bad)!.Replace(bad, Shown(bad), StringComparison.Ordinal));
        }

        var connection = Single("c")?.Trim();
        if (connection?.Length > MaxConnectionName)
        {
            return Failed(QueryText.LinkConnectionNameTooLong);
        }

        var (filters, filterError) = ReadFilters(parameters);
        if (filterError is not null)
        {
            return Failed(filterError);
        }

        var (sorts, sortError) = ReadSorts(parameters);
        if (sortError is not null)
        {
            return Failed(sortError);
        }

        TabMode? mode = null;
        if (Single("m") is { } modeText)
        {
            if (!TryEnum<TabMode>(modeText, out var parsed))
            {
                return Failed(QueryText.LinkViewInvalid);
            }

            mode = parsed == TabMode.Data ? null : parsed;
        }

        var address = OracleAddress.Parse(addressText);
        return new(new TableLink(string.IsNullOrEmpty(connection) ? null : connection, address, owner, table, filters, sorts, mode)
        {
            UnreadAddress = address is null && !string.IsNullOrWhiteSpace(addressText) ? Shown(addressText) : null,
        }, null);
    }

    /// <summary>Text of the link in a message: what nobody sees left out, and no more than fits.</summary>
    private static string Shown(string? text) => VisibleText.Clean(text) is { Length: > MaxShown } shown ? OracleIdentifier.Cut(shown, MaxShown) + "…" : VisibleText.Clean(text);

    private const int MaxShown = 100;

    /// <summary>The query as written, not <see cref="Uri.Query"/>: each part is unescaped once, after splitting at the separators.</summary>
    private static List<(string Key, string Raw)> Parameters(string link)
    {
        var query = link.IndexOf('?', StringComparison.Ordinal) is var at and >= 0 ? link[(at + 1)..] : "";
        query = query.IndexOf('#', StringComparison.Ordinal) is var hash and >= 0 ? query[..hash] : query;
        var parameters = new List<(string Key, string Raw)>();
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            parameters.Add(equals < 0 ? (part, "") : (part[..equals], part[(equals + 1)..]));
        }

        return parameters;
    }

    /// <summary>
    /// A link written since 3.40.1 says up front how many parameters follow and ends with "e" (A26); one without "n" is
    /// older and opens as before.
    /// </summary>
    private static bool IsComplete(List<(string Key, string Raw)> parameters) =>
        parameters.FindIndex(p => p.Key == "n") is not (var counted and >= 0)
        || int.TryParse(Unescape(parameters[counted].Raw), NumberStyles.None, CultureInfo.InvariantCulture, out var following)
           && following == parameters.Count - counted - 1 && parameters[^1] is ("e", "1");

    /// <summary>
    /// The filter rows (<c>f</c>), rows of groups (<c>g</c>, WP-50) and relation filters (<c>r</c> with <c>h</c> and <c>i</c>, WP-80) as
    /// the filter bar would take them. The limits count the conditions of relation filters like rows.
    /// </summary>
    private static (List<FilterCondition> Filters, string? Error) ReadFilters(List<(string Key, string Raw)> parameters)
    {
        var filters = new List<FilterCondition>();
        var groups = new Dictionary<int, FilterGroup>();
        var relations = new Dictionary<int, (int At, List<FilterCondition> Conditions, Dictionary<int, FilterGroup> Groups)>();
        var (rows, values) = (0, 0);
        foreach (var (key, raw) in parameters.Where(p => p.Key is "f" or "g" or "r" or "h" or "i"))
        {
            if (rows++ == MaxFilters)
            {
                return (filters, TextFormat.Format(QueryText.LinkTooManyFilters, MaxFilters));
            }

            var parts = raw.Split(',').Select(Unescape).ToArray();
            var (rowsOf, groupsOf) = (filters, groups);
            if (key is "r" or "h" or "i")
            {
                if (parts.Length < 2 || !TryNumber(parts[0], MaxFilters, out var id))
                {
                    return (filters, QueryText.LinkRelationInvalid);
                }

                if (key == "r")
                {
                    if (relations.ContainsKey(id) || !TryEnum<RelationMatch>(parts[1], out var match) || ReadSteps(parts[2..]) is not { } steps)
                    {
                        return (filters, QueryText.LinkRelationInvalid);
                    }

                    var conditions = new List<FilterCondition>();
                    relations[id] = (filters.Count, conditions, []);
                    filters.Add(FilterCondition.Over(new RelationFilter(match, steps, conditions)));
                    continue;
                }

                if (!relations.TryGetValue(id, out var relation) || !TryNumber(parts[1], RelationFilter.MaxSteps, out var step))
                {
                    return (filters, QueryText.LinkRelationInvalid);
                }

                if (step != filters[relation.At].Relation!.Steps.Count)
                {
                    return (filters, QueryText.LinkRelationNewer); // a condition on a table in between: dropped, it would show other rows
                }

                (rowsOf, groupsOf, parts) = (relation.Conditions, relation.Groups, parts[2..]);
            }

            var (row, error) = ReadRow(parts, inGroup: key is "g" or "i", groupsOf);
            if (row is null)
            {
                return (filters, error);
            }

            values += row.Values.Count;
            if (values > MaxValues)
            {
                return (filters, TextFormat.Format(QueryText.LinkTooManyValues, MaxValues));
            }

            rowsOf.Add(row);
        }

        return (filters, null);
    }

    /// <summary>One filter row; with <paramref name="inGroup"/> the group's id and kind come first.</summary>
    private static (FilterCondition? Row, string? Error) ReadRow(string[] parts, bool inGroup, Dictionary<int, FilterGroup> groups)
    {
        FilterGroup? group = null;
        if (inGroup)
        {
            // The first row of a group decides its kind. Ids are numbered from 1 (FilterGroups.Normalize): at most one group per row.
            if (parts.Length < 2 || !TryNumber(parts[0], MaxFilters, out var id) || !TryEnum<FilterGroupKind>(parts[1], out var kind))
            {
                return (null, TextFormat.Format(QueryText.LinkFilterInvalid, Shown(parts.ElementAtOrDefault(2) ?? parts.ElementAtOrDefault(0))));
            }

            if (!groups.TryGetValue(id, out group))
            {
                groups[id] = group = new FilterGroup(id, kind);
            }

            parts = parts[2..];
        }

        if (!VisibleText.IsClean(parts.ElementAtOrDefault(0)))
        {
            return (null, QueryText.LinkNameInvisible); // a column that reads as another one (3.84.0, OL5); values may hold such characters
        }

        if (parts.Length < 2 || OracleIdentifier.Problem(parts[0]) is not null || parts[0].Length == 0
            || !TryEnum<FilterOperator>(parts[1], out var op))
        {
            return (null, TextFormat.Format(QueryText.LinkFilterInvalid, Shown(parts.ElementAtOrDefault(0))));
        }

        var values = parts[2..];
        var expected = FilterRules.ValueCount(op);
        return expected >= 0 && values.Length != expected || expected < 0 && values.Length == 0
               || op == FilterOperator.In && values.Any(v => v.Contains(FilterCondition.ListSeparator, StringComparison.Ordinal))
            ? (null, TextFormat.Format(QueryText.LinkFilterInvalid, parts[0]))
            : (new FilterCondition(parts[0], op, values) { Group = group }, null);
    }

    /// <summary>The path of a relation filter; null if it is not one. Whether the schema knows it is checked on opening (<see cref="FilterPresets.Fit"/>).</summary>
    private static List<RelationFilterStep>? ReadSteps(string[] parts)
    {
        var steps = new List<RelationFilterStep>();
        for (var at = 0; at < parts.Length;)
        {
            if (steps.Count == RelationFilter.MaxSteps || parts.Length - at < 4 || parts[at] is not (ToChild or ToParent)
                || !TryNumber(parts[at + 3], MaxKeyColumns, out var pairs) || parts.Length - at - 4 < 2 * pairs)
            {
                return null;
            }

            var (owner, table) = (parts[at + 1], parts[at + 2]);
            var columns = parts[(at + 4)..(at + 4 + 2 * pairs)];
            // The confirmation shows the tables: no name that reads as another one (A31).
            if (table.Length == 0 || columns.Any(c => c.Length == 0)
                || columns.Append(owner).Append(table).Any(n => n.Length > 0 && OracleIdentifier.Problem(n) is not null || !VisibleText.IsClean(n)))
            {
                return null;
            }

            steps.Add(new RelationFilterStep(owner.Length == 0 ? null : owner, table, parts[at] == ToChild,
                [.. columns.Where((_, i) => i % 2 == 0)], [.. columns.Where((_, i) => i % 2 == 1)]));
            at += 4 + 2 * pairs;
        }

        return steps.Count == 0 ? null : steps;
    }

    /// <summary>An Oracle key has at most this many columns.</summary>
    private const int MaxKeyColumns = 32;

    /// <summary>A number from 1 to <paramref name="max"/>.</summary>
    private static bool TryNumber(string text, int max, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= max;

    /// <summary>The sort order (<c>o</c>): column and direction, each column once.</summary>
    private static (List<SortSpec> Sorts, string? Error) ReadSorts(List<(string Key, string Raw)> parameters)
    {
        var sorts = new List<SortSpec>();
        foreach (var (_, raw) in parameters.Where(p => p.Key == "o"))
        {
            var parts = raw.Split(',').Select(Unescape).ToArray();
            if (!VisibleText.IsClean(parts[0]))
            {
                return (sorts, QueryText.LinkNameInvisible);
            }

            if (parts.Length != 2 || parts[0].Length == 0 || OracleIdentifier.Problem(parts[0]) is not null || parts[1] is not ("asc" or "desc")
                || sorts.Count == MaxFilters)
            {
                return (sorts, TextFormat.Format(QueryText.LinkSortInvalid, Shown(parts[0])));
            }

            if (sorts.All(s => s.Column != parts[0]))
            {
                sorts.Add(new SortSpec(parts[0], parts[1] == "desc"));
            }
        }

        return (sorts, null);
    }

    /// <summary>The address as text <see cref="OracleAddress.Parse"/> reads back (<see cref="OracleAddress.ToDataSource"/>).</summary>
    private static string DataSource(OracleAddress address) => address.ToDataSource() ?? address.Display;

    private static void Add(StringBuilder uri, string key, string value) => Add(uri, key, [value]);

    private static void Add(StringBuilder uri, string key, IEnumerable<string> parts) =>
        uri.Append('&').Append(key).Append('=').AppendJoin(',', parts.Select(Uri.EscapeDataString));

    /// <summary>camelCase like in FerretSharp's JSON files: <c>startsWith</c>, <c>isNull</c>, <c>ddl</c>.</summary>
    private static string Name<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>Names only (no numbers, which <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> would take), any letter case.</summary>
    private static bool TryEnum<T>(string text, out T value) where T : struct, Enum
    {
        value = default;
        return text.Length > 0 && text.All(char.IsAsciiLetter) && Enum.TryParse(text, ignoreCase: true, out value) && Enum.IsDefined(value);
    }

    private static string Unescape(string raw)
    {
        try
        {
            return Uri.UnescapeDataString(raw.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return raw;
        }
    }

    private static TableLinkRead Failed(string error) => new(null, error);
}

/// <summary>A link read from outside: the link, or why it cannot be opened.</summary>
public sealed record TableLinkRead(TableLink? Link, string? Error);
