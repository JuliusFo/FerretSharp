using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Relations;

/// <summary>
/// The record diagram (WP-60): rows instead of tables. The start rows stand in the middle, the rows they reference to the
/// left (parents), those that reference them to the right (children); each shown row can be expanded on either side, along
/// all relationships of that side or one. Rows are read on the read path of the workspace's session as the user expands
/// (<see cref="RowTraversal.FollowAsync"/>) and kept in a <see cref="RowGraph"/>, values only in memory. More new rows
/// along one relationship of one row than <see cref="GroupLimit"/> become one group node ("POSITION ×200") until opened.
/// What the user did is kept as <see cref="Steps"/> to build the diagram again (F5, a restored tab). Not thread-safe: the
/// UI thread changes it, one expansion at a time.
/// </summary>
public sealed class RecordDiagram
{
    /// <summary>Rows a record diagram holds at most (decision of the user; a copy may hold 10 000).</summary>
    public const int DefaultMaxRows = 2_000;

    public const int DefaultGroupLimit = DiagramOptions.DefaultGroupLimit;

    /// <summary>Levels one expansion goes at most (WP-62): each costs one read per relationship over the VPN.</summary>
    public const int MaxDepth = 4;

    /// <summary>A depth from the user or a file, held between 1 and <see cref="MaxDepth"/>.</summary>
    public static int ClampDepth(int depth) => Math.Clamp(depth, 1, MaxDepth);

    private readonly RowTraversal _traversal;
    private readonly RelationGraph _relations;
    private readonly RowGraph _graph;
    private readonly Dictionary<RecordNode, int> _layers = [];
    private readonly List<RecordNode> _order = [];
    private readonly Dictionary<string, RecordNode> _byId = new(StringComparer.Ordinal);
    private readonly HashSet<(RecordNode Node, ForeignKeyInfo Relation, LinkDirection Direction)> _followed = [];
    private readonly List<RecordGroup> _groups = [];
    private readonly List<RecordProblem> _problems = [];
    private readonly List<RecordStep> _steps = [];
    private RecordStep[]? _stepsTaken;
    private List<RecordEdge>? _edges;
    private Dictionary<string, RecordEdge>? _edgeById;

    private RecordDiagram(RowTraversal traversal, RelationGraph relations, RowGraph graph, TableRef table, int groupLimit)
    {
        _traversal = traversal;
        _relations = relations;
        _graph = graph;
        Table = table;
        GroupLimit = groupLimit;
        foreach (var row in graph.Of(table)?.Rows ?? [])
        {
            Show(new RecordNode(table, row.Key), 0);
        }

        Start = [.. _order];
        _start = [.. _order];
    }

    private readonly HashSet<RecordNode> _start;

    /// <summary>Told of a relationship that could not be read, for the log.</summary>
    private Action<DatabaseException>? _failed;

    private int _notRead;

    /// <summary>The row is one of <see cref="Start"/>.</summary>
    public bool IsStart(RecordNode node) => _start.Contains(node);

    /// <summary>
    /// Counts the relationships not followed, each time one was asked for: a second click on the same one brings no new problem, but "no more
    /// rows there" would be wrong.
    /// </summary>
    public int NotFollowed { get; private set; }

    /// <summary>The start rows of <paramref name="table"/>, read again (a row deleted since is left out); nothing expanded yet.</summary>
    public static async Task<RecordDiagram> StartAsync(
        RowTraversal traversal, RelationGraph relations, TableDetails table, IReadOnlyList<RowKey> keys, CancellationToken cancellationToken,
        int groupLimit = DefaultGroupLimit, Action<DatabaseException>? failed = null)
    {
        var graph = await traversal.StartAsync(table, keys, cancellationToken);
        return new RecordDiagram(traversal, relations, graph, table.Table.Ref, groupLimit) { _failed = failed };
    }

    /// <summary>The table of the start rows.</summary>
    public TableRef Table { get; }

    public IReadOnlyList<RecordNode> Start { get; }

    public int GroupLimit { get; }

    /// <summary>The rows shown, in the order they came in (the start rows first).</summary>
    public IReadOnlyList<RecordRow> Rows => [.. _order.Select(n => new RecordRow(n, _layers[n]))];

    /// <summary>Rows shown as one node each, until opened.</summary>
    public IReadOnlyList<RecordGroup> Groups => _groups;

    /// <summary>
    /// What the user did, in order: to build the diagram again (<see cref="ReplayAsync"/>). A snapshot that later steps leave
    /// as it is (review: holders of the list itself saw it grow – the saved state always equalled the next one, and a replay
    /// over it broke when a step came in meanwhile).
    /// </summary>
    public IReadOnlyList<RecordStep> Steps => _stepsTaken ??= [.. _steps];

    /// <summary>
    /// Relationships that could not be followed: too many rows along them or no key (<see cref="RecordProblem.InTab"/>) or, from the
    /// traversal, a table outside the schema, a missing column, a type that cannot be compared.
    /// </summary>
    public IReadOnlyList<RecordProblem> Problems =>
        [.. _problems, .. _graph.Problems.Where(p => !p.InTab).Select(p => new RecordProblem(p.Relation, null, [], p.Message, InTab: false))];

    /// <summary>All rows read so far, also those in groups.</summary>
    public int RowCount => _graph.RowCount;

    public bool IsShown(RecordNode node) => _layers.ContainsKey(node);

    /// <summary>The values of a row read so far; null for one the diagram does not hold.</summary>
    public RowData? RowOf(RecordNode node) => _graph.Of(node.Table)?.Find(node.Key);

    /// <summary>Columns and keys of a table rows were read from.</summary>
    public TableDetails? DetailsOf(TableRef table) => _graph.Of(table)?.Details;

    /// <summary>A shown row by its id in the layout (<see cref="RecordNode.Id"/>).</summary>
    public RecordNode? NodeOf(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Links between shown rows (a row referencing itself included), in the order they were found.</summary>
    public IReadOnlyList<RecordEdge> Edges => _edges ??= [.. _graph.Links
        .Select(l => new RecordEdge(l, new RecordNode(l.Relation.From, l.Child), new RecordNode(l.Relation.To, l.Parent)))
        .Where(e => _layers.ContainsKey(e.Child) && _layers.ContainsKey(e.Parent))];

    /// <summary>The link drawn as the edge <paramref name="edgeId"/>; null for the edge of a group.</summary>
    public RecordEdge? EdgeOf(string edgeId) => (_edgeById ??= Edges.ToDictionary(e => e.Id, StringComparer.Ordinal)).GetValueOrDefault(edgeId);

    /// <summary>
    /// The relationships of a shown row on one side not followed yet – the number on its "+" handle. A parent needs the row's
    /// values in the relationship's columns: one with a NULL there references nothing.
    /// </summary>
    public IReadOnlyList<ForeignKeyInfo> Pending(RecordNode node, DiagramSide side)
    {
        if (!_layers.ContainsKey(node) || RowOf(node) is not { } row || DetailsOf(node.Table) is not { } details)
        {
            return [];
        }

        var direction = Direction(side);
        var relations = side == DiagramSide.Parents ? _relations.ParentsOf(node.Table) : _relations.ChildrenOf(node.Table);
        return [.. relations.Where(r => !_followed.Contains((node, r, direction)) && References(details, row, side == DiagramSide.Parents ? r.FromColumns : r.ToColumns))];
    }

    /// <summary>
    /// Follows every pending relationship of <paramref name="nodes"/> on <paramref name="side"/>: one read per relationship
    /// for all the rows (of one table) together. New rows come one column further out, or as a group if too many. The step is
    /// kept also when there is nothing to follow now: relationships of the C# model may come in later, and the reload then
    /// follows them (a tab opened before the model never got its children).
    /// </summary>
    /// <returns>The rows shown now.</returns>
    public Task<IReadOnlyList<RecordNode>> ExpandAsync(
        IReadOnlyList<RecordNode> nodes, DiagramSide side, IProgress<TraversalProgress>? progress, CancellationToken cancellationToken) =>
        ExpandAsync(nodes, side, 1, progress, cancellationToken);

    /// <summary>
    /// The same, <paramref name="depth"/> levels far (WP-62): the rows a level shows new are expanded by the next. A row
    /// reached going down (a child) may turn up to its parents, one reached going up never turns down again – that would
    /// bring in its siblings (the country of an address, then every address of the country).
    /// </summary>
    /// <param name="depth">1 to <see cref="MaxDepth"/>.</param>
    public async Task<IReadOnlyList<RecordNode>> ExpandAsync(
        IReadOnlyList<RecordNode> nodes, DiagramSide side, int depth, IProgress<TraversalProgress>? progress, CancellationToken cancellationToken)
    {
        var distinct = nodes.Distinct().ToList();
        if (distinct.Count == 0)
        {
            return [];
        }

        depth = ClampDepth(depth);
        return await StepAsync(new RecordStep(RecordStepKind.Expand, [.. distinct.Select(n => n.Id)], side, Depth: depth),
            () => ExpandSideAsync(distinct, side, depth, Levels(0, depth), progress, cancellationToken));
    }

    /// <summary>
    /// An expansion as a step. One that ends in an error or a cancel before it brought anything is none: it was saved all the same, and each
    /// reload read for as long again as the user had not wanted to wait (deep review 3.84.0 relations, A3).
    /// </summary>
    private async Task<IReadOnlyList<RecordNode>> StepAsync(RecordStep step, Func<Task<IReadOnlyList<RecordNode>>> expand)
    {
        AddStep(step);
        // A relationship followed counts also if it brought only a link between rows shown already, one that is told instead of shown too.
        (int, int, int, int) Brought() => (_order.Count, _groups.Count, _followed.Count, _problems.Count(p => p.InTab));
        var before = Brought();
        var notRead = _notRead;
        try
        {
            var shown = await expand();
            if (_notRead > notRead && before == Brought())
            {
                Forget(); // nothing but errors: the handle stays, and each further click was one more step, read in vain on every load
            }

            return shown;
        }
        catch when (before == Brought())
        {
            Forget();
            throw;
        }

        void Forget()
        {
            _steps.Remove(step);
            _stepsTaken = null;
        }
    }

    /// <summary>
    /// The start rows to the left, then to the right, <paramref name="depth"/> levels each: a new diagram. Two steps, as
    /// two expansions would be; the progress counts the levels of both sides together (review: "Ebene 1 von 3" came twice,
    /// and over the VPN the left side's last level read as almost done).
    /// </summary>
    public async Task OpenAsync(int depth, IProgress<TraversalProgress>? progress, CancellationToken cancellationToken)
    {
        if (Start.Count == 0)
        {
            return;
        }

        depth = ClampDepth(depth);
        (DiagramSide Side, int Before)[] sides = [(DiagramSide.Parents, 0), (DiagramSide.Children, depth)];
        foreach (var (side, _) in sides)
        {
            AddStep(new RecordStep(RecordStepKind.Expand, [.. Start.Select(n => n.Id)], side, Depth: depth)); // both, also if the first is cancelled
        }

        foreach (var (side, before) in sides)
        {
            await ExpandSideAsync(Start, side, depth, Levels(before, 2 * depth), progress, cancellationToken);
        }
    }

    /// <summary>Follows one relationship of one row in one direction (the context menu).</summary>
    public async Task<IReadOnlyList<RecordNode>> ExpandAsync(
        RecordNode node, ForeignKeyInfo relation, DiagramSide side, IProgress<TraversalProgress>? progress, CancellationToken cancellationToken)
    {
        if (!Pending(node, side).Contains(relation))
        {
            return [];
        }

        return await StepAsync(new RecordStep(RecordStepKind.Expand, [node.Id], side, RelationGraph.KeyOf(relation)),
            () => FollowAsync([node], relation, Direction(side), null, progress, cancellationToken));
    }

    /// <summary>Shows the rows of a group in its column; the group goes away.</summary>
    public IReadOnlyList<RecordNode> Open(RecordGroup group)
    {
        if (!_groups.Contains(group))
        {
            return [];
        }

        AddStep(new RecordStep(RecordStepKind.Open, [group.Node.Id], group.Side, RelationGraph.KeyOf(group.Relation)));
        return OpenGroup(group);
    }

    /// <summary>The rows of a group still not shown otherwise (one may have come in along another relationship since).</summary>
    public IReadOnlyList<RecordNode> Members(RecordGroup group) => [.. group.Rows.Where(n => !_layers.ContainsKey(n))];

    /// <summary>
    /// Does <paramref name="steps"/> again on this diagram (of the same start rows, read again): a row that is gone, or a
    /// relationship the schema does not have now, skips its step. Every step is kept all the same – the row may be back after
    /// a rollback, the relationship once the C# model is loaded. Cancelled or without connection it stops; the steps not done are kept, too.
    /// </summary>
    public async Task ReplayAsync(IReadOnlyList<RecordStep> steps, IProgress<TraversalProgress>? progress, CancellationToken cancellationToken)
    {
        // The levels of all expansions of a whole side, counted together in the progress (as when they were done).
        var sides = steps.Where(s => s.Kind == RecordStepKind.Expand && s.Relation is null).ToList();
        var levels = sides.Sum(s => s.Depth);
        var before = 0;
        foreach (var step in steps)
        {
            AddStep(step);
        }

        foreach (var step in steps)
        {
            var levelsBefore = before;
            if (step.Kind == RecordStepKind.Expand && step.Relation is null)
            {
                before += step.Depth;
            }

            var nodes = step.Nodes.Select(NodeOf).OfType<RecordNode>().ToList();
            if (nodes.Count == 0)
            {
                continue;
            }

            var relation = step.Relation is null ? null : _relations.Find(step.Relation);
            switch (step.Kind)
            {
                case RecordStepKind.Expand when step.Relation is null:
                    await ExpandSideAsync(nodes, step.Side, step.Depth, levels > sides.Count ? (levelsBefore, levels) : null, progress, cancellationToken);
                    break;
                case RecordStepKind.Expand when relation is not null && Pending(nodes[0], step.Side).Contains(relation):
                    await FollowAsync([nodes[0]], relation, Direction(step.Side), null, progress, cancellationToken);
                    break;
                case RecordStepKind.Open when relation is not null
                    && _groups.FirstOrDefault(g => g.Node == nodes[0] && g.Relation == relation && g.Side == step.Side) is { } group:
                    OpenGroup(group);
                    break;
            }
        }
    }

    /// <summary>The nodes and edges for <see cref="DiagramLayout"/>: an edge runs from parent to child; a group hangs on its row.</summary>
    public (IReadOnlyList<LayoutNode> Nodes, IReadOnlyList<LayoutEdge> Edges) ToLayout()
    {
        var groups = _groups.Where(g => Members(g).Count > 0).ToList();
        var nodes = _order.Select(n => new LayoutNode(n.Id, _layers[n])).Concat(groups.Select(g => new LayoutNode(g.Id, g.Layer))).ToList();
        var edges = Edges.Select(e => new LayoutEdge(e.Id, e.Parent.Id, e.Child.Id))
            .Concat(groups.Select(g => g.Side == DiagramSide.Parents
                ? new LayoutEdge(g.Id, g.Id, g.Node.Id)
                : new LayoutEdge(g.Id, g.Node.Id, g.Id)))
            .ToList();
        return (nodes, edges);
    }

    /// <summary>
    /// Every pending relationship of <paramref name="nodes"/> on <paramref name="side"/>, then of the rows that showed new,
    /// <paramref name="depth"/> levels far: one read per relationship and level for all the rows of the level. Rows in a group
    /// go no further.
    /// </summary>
    /// <param name="levels">For the progress: levels done before this expansion and of all; null to name none (one level).</param>
    private async Task<IReadOnlyList<RecordNode>> ExpandSideAsync(
        IReadOnlyList<RecordNode> nodes, DiagramSide side, int depth, (int Before, int Of)? levels, IProgress<TraversalProgress>? progress,
        CancellationToken cancellationToken)
    {
        var shown = new List<RecordNode>();
        // Each row of a level with whether it may go down: only a row reached as a child (or a start row expanded to the right).
        var level = nodes.Select(n => (Node: n, Down: side == DiagramSide.Children)).ToList();
        for (var number = 1; number <= depth && level.Count > 0; number++)
        {
            var next = new List<(RecordNode Node, bool Down)>();
            var counted = levels is var (before, of) ? new TraversalLevel(before + number, of) : null;
            foreach (var to in (DiagramSide[])[DiagramSide.Parents, DiagramSide.Children])
            {
                // The first level goes to the side asked for only: a row reached as a child turns up from the second on.
                var from = level.Where(l => number == 1 ? to == side : to == DiagramSide.Parents || l.Down).Select(l => l.Node);
                var pending = from.SelectMany(n => Pending(n, to).Select(r => (Node: n, Relation: r))).ToList();
                foreach (var along in pending.GroupBy(p => p.Relation))
                {
                    var reached = await FollowAsync([.. along.Select(p => p.Node)], along.Key, Direction(to), counted, progress, cancellationToken);
                    shown.AddRange(reached);
                    next.AddRange(reached.Select(n => (n, to == DiagramSide.Children)));
                }
            }

            level = next;
        }

        return shown;
    }

    private IReadOnlyList<RecordNode> OpenGroup(RecordGroup group)
    {
        _groups.Remove(group);
        var members = Members(group);
        foreach (var node in members)
        {
            Show(node, group.Layer);
        }

        return members;
    }

    /// <param name="level">The level of an expansion over several, for the progress; null for one.</param>
    private async Task<IReadOnlyList<RecordNode>> FollowAsync(
        IReadOnlyList<RecordNode> nodes, ForeignKeyInfo relation, LinkDirection direction, TraversalLevel? level,
        IProgress<TraversalProgress>? progress, CancellationToken cancellationToken)
    {
        var parents = direction == LinkDirection.Parents;
        progress?.Report(new TraversalProgress(parents ? relation.To : relation.From, _graph.RowCount, level));
        var rows = nodes.Select(RowOf).OfType<RowData>().ToList();
        await _traversal.ConnectAsync(cancellationToken);
        try
        {
            await _traversal.FollowAsync(_graph, relation, direction, rows, cancellationToken);
        }
        catch (DatabaseException ex) when (!ex.IsConnectionLost && ex.ErrorCode is not null) // no code: no answer in time, each further one would wait as long
        {
            // An invalid view, a missing right, a column dropped since: this relationship cannot be read, all others can. It ended the whole
            // diagram, for each row of the table and after each restart (deep review 3.84.0 relations, A3). The handle stays: it may work later.
            NotFollowed++;
            _notRead++;
            _failed?.Invoke(ex);
            _problems.RemoveAll(NotReadBefore);
            _problems.Add(new RecordProblem(relation, direction, nodes, TextFormat.Format(RelationText.RecordNotRead, relation.Name, ex.Display), InTab: false));
            return [];
        }
        catch (TooManyRowsException ex)
        {
            NotFollowed++;
            // The graph is as it was (FollowAsync adds all or nothing). From one row the relationship is not offered again;
            // read for the rows of a level together, each may still fit alone (review: one order's three positions were lost
            // with the 2 000 of all orders of the level).
            _problems.Add(new RecordProblem(relation, direction, nodes,
                TextFormat.Format(RelationText.RecordTooManyRows, relation.Name, ex.Limit), InTab: true));
            if (nodes is [var node])
            {
                _followed.Add((node, relation, direction));
            }

            return [];
        }

        _problems.RemoveAll(NotReadBefore); // it could be read now
        if (_graph.Problems.FirstOrDefault(p => p.Relation == relation) is { } notFollowed)
        {
            NotFollowed++;
            if (notFollowed.InTab)
            {
                _problems.Add(new RecordProblem(relation, direction, nodes, notFollowed.Message, InTab: true));
            }
        }

        bool NotReadBefore(RecordProblem p) => !p.InTab && p.Relation == relation && p.Direction == direction;

        var shown = new List<RecordNode>();
        var side = parents ? DiagramSide.Parents : DiagramSide.Children;
        // By this side's row once, not for each row of the level: 2 000 rows with as many links compared four million keys on the UI thread (A14).
        var links = _graph.LinksAlong(relation).ToLookup(l => parents ? l.Child : l.Parent, l => new RecordNode(parents ? relation.To : relation.From, parents ? l.Parent : l.Child));
        foreach (var node in nodes)
        {
            _followed.Add((node, relation, direction));
            var reached = links[node.Key]
                .Where(n => n != node)
                .Distinct()
                .ToList();

            // A child has one parent along the relationship: the row it was reached from.
            if (!parents)
            {
                foreach (var child in reached)
                {
                    _followed.Add((child, relation, LinkDirection.Parents));
                }
            }

            var hidden = reached.Where(n => !_layers.ContainsKey(n)).ToList();
            var outward = _layers[node] + (parents ? -1 : 1);
            if (hidden.Count > GroupLimit)
            {
                _groups.Add(new RecordGroup(node, relation, side, outward, hidden));
                continue;
            }

            foreach (var row in hidden)
            {
                Show(row, outward);
                shown.Add(row);
            }
        }

        _edges = null;
        _edgeById = null;
        return shown;
    }

    private void AddStep(RecordStep step)
    {
        _steps.Add(step);
        _stepsTaken = null;
    }

    private void Show(RecordNode node, int layer)
    {
        if (_layers.TryAdd(node, layer))
        {
            _order.Add(node);
            _byId[node.Id] = node;
            (_edges, _edgeById) = (null, null);
        }
    }

    /// <summary>Levels named in the progress: only for an expansion over several.</summary>
    private static (int Before, int Of)? Levels(int before, int of) => of > 1 ? (before, of) : null;

    private static LinkDirection Direction(DiagramSide side) => side == DiagramSide.Parents ? LinkDirection.Parents : LinkDirection.Children;

    /// <summary>The row holds values in all of <paramref name="columns"/> (a missing column counts: following it reports the problem).</summary>
    private static bool References(TableDetails details, RowData row, IReadOnlyList<string> columns) =>
        columns.All(c => details.IndexOf(c) is var i && (i < 0 || row.Values[i] is not null));
}

/// <summary>A row in the record diagram: its table and key.</summary>
public sealed record RecordNode(TableRef Table, RowKey Key)
{
    /// <summary>The node's id in the layout and in saved steps: table and key values as invariant text.</summary>
    public string Id { get; } = $"r:{Table.Owner}.{Table.Name}:{KeyText(Key)}";

    public bool Equals(RecordNode? other) => other is not null && Table == other.Table && Key.Equals(other.Key);

    public override int GetHashCode() => HashCode.Combine(Table, Key);

    /// <summary>
    /// The layout marks its waypoints with U+0001, the separator of <see cref="RowTraversal.KeyText"/>: the values of a key
    /// are joined with U+001F instead.
    /// </summary>
    private static string KeyText(RowKey key) => key switch
    {
        RowKey.PrimaryKey pk => RowTraversal.KeyText([.. pk.Values.Select(v => v ?? "")], trim: false).Replace('\u0001', '\u001F'),
        RowKey.RowId rowId => "rowid:" + rowId.Value,
        _ => "",
    };
}

/// <summary>A shown row and its column.</summary>
public sealed record RecordRow(RecordNode Node, int Layer);

/// <summary>A link between two shown rows.</summary>
public sealed record RecordEdge(RowLink Link, RecordNode Child, RecordNode Parent)
{
    public string Id { get; } = $"{RelationGraph.KeyOf(Link.Relation)}\u001E{Child.Id}\u001E{Parent.Id}";

    public ForeignKeyInfo Relation => Link.Relation;
}

/// <summary>Rows reached from <paramref name="Node"/> along one relationship, shown as one node.</summary>
public sealed record RecordGroup(RecordNode Node, ForeignKeyInfo Relation, DiagramSide Side, int Layer, IReadOnlyList<RecordNode> Rows)
{
    public string Id { get; } = $"g:{Node.Id}\u001E{RelationGraph.KeyOf(Relation)}\u001E{Side}";

    /// <summary>The table of the rows.</summary>
    public TableRef Table => Side == DiagramSide.Parents ? Relation.To : Relation.From;
}

/// <summary>A relationship not followed, and why (a full sentence).</summary>
/// <param name="Direction">Null for a problem the traversal reported (it applies to every row).</param>
/// <param name="From">The rows it was followed from.</param>
/// <param name="InTab">What it leads to can be shown in a tab instead: too many rows for the diagram, or rows without a key.</param>
public sealed record RecordProblem(ForeignKeyInfo Relation, LinkDirection? Direction, IReadOnlyList<RecordNode> From, string Message, bool InTab);

public enum RecordStepKind
{
    /// <summary>Rows expanded on one side: along all its relationships, or one (<see cref="RecordStep.Relation"/>).</summary>
    Expand,

    /// <summary>A group opened: the rows reached from one row along one relationship.</summary>
    Open,
}

/// <summary>
/// Something the user did in the diagram, saved with the tab (values of keys included, like the rest of the workspace file).
/// </summary>
/// <param name="Nodes">Ids of the rows (<see cref="RecordNode.Id"/>).</param>
/// <param name="Relation"><see cref="RelationGraph.KeyOf"/>; null for all relationships of the side.</param>
/// <param name="Depth">
/// Levels an expansion of a whole side went (WP-62); 1 for one relationship, an opened group and steps saved before.
/// </param>
public sealed record RecordStep(RecordStepKind Kind, IReadOnlyList<string> Nodes, DiagramSide Side, string? Relation = null, int Depth = 1);
