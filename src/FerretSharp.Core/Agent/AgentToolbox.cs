using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// What the agent tools do (WP-99, ADR 0058): read the schema, the C# model and the code use of the connections open in the
/// window that the user released for agents (<see cref="AgentAccess.Schema"/>, milestone 1) and – where released for it
/// (<see cref="AgentAccess.Data"/>, milestone 2, <c>AgentToolbox.Data.cs</c>) – rows over <see cref="IAgentRows"/> only.
/// Nothing here writes anything; data dictionary queries go through the connection's explorer session (the read gate,
/// ADR 0006). Every list has a limit, every text a length. Where a connection allows it (<see cref="Connections.ConnectionProfile.AgentUi"/>,
/// milestone 3, <c>AgentToolbox.Ui.cs</c>) the agent also acts in the window through <see cref="IAgentUi"/>, and reads the user's
/// SQL scripts (<c>AgentToolbox.Scripts.cs</c>). Milestone 4 reads the server's load and the statements of the attached app
/// (<c>AgentToolbox.Diagnostics.cs</c>).
/// </summary>
/// <param name="ui">The window's side of the bridge; null where there is no window (tests of the read tools).</param>
/// <param name="scripts">The SQL scripts of the settings' folders; null where there are none.</param>
/// <param name="appTrace">The statements of the attached app (milestone 4, <c>AgentToolbox.Diagnostics.cs</c>); null where there is no window.</param>
public sealed partial class AgentToolbox(
    IAgentConnections connections, IAgentUi? ui = null, Scripts.ScriptLibrary? scripts = null, IAgentAppTrace? appTrace = null)
{
    public const int MaxObjects = 50;
    public const int MaxPaths = 20;
    public const int MaxSourceHits = 100;
    public const int MaxReportItems = 100;
    public const int MaxCodeUses = 100;

    /// <summary>The longest DDL or PL/SQL source handed out, in characters.</summary>
    public const int MaxText = 200_000;

    /// <summary>The shortest text <see cref="SearchPlSqlAsync"/> searches for (a single letter matches every line).</summary>
    public const int MinSearchText = 3;

    /// <summary>
    /// What an agent reads as the environment: the name the user gave it, else the built-in one as before WP-103 (<c>Prod</c>);
    /// <c>Unknown</c> for an id the list does not hold (it may come from an imported file, unchecked – review WP-103).
    /// </summary>
    private static string EnvironmentName(Connections.ConnectionEnvironment environment) =>
        environment.Name ?? (environment.Kind.IsBuiltIn ? char.ToUpperInvariant(environment.Kind.Id[0]) + environment.Kind.Id[1..] : "Unknown");

    /// <summary>The connections an agent may use: open in the window and released.</summary>
    public IReadOnlyList<AgentConnectionInfo> ListConnections() =>
        [.. Released().Select(c => new AgentConnectionInfo(
            c.Profile.Id, c.Profile.Name, c.Profile.Group, EnvironmentName(c.Profile.Environment), c.Schema?.Owner ?? c.Profile.EffectiveSchema,
            c.Profile.AgentAccess, c.Schema is not null, c.ServerVersion, c.Mapping?.MappedEntityCount)
        {
            Production = c.Profile.IsProduction,
            RunSelect = c.Profile.AgentAccess >= AgentAccess.Data ? RunSelectRefusal(c.Profile) is null && KnownLinks(c.Schema, c.Profile) != true : null,
            HiddenColumnPatterns = AgentHiddenColumns.Parse(c.Profile.AgentHiddenColumns).Count is > 0 and var n ? n : null,
            ActInWindow = c.Profile.AgentUi ? true : null,
        })];

    /// <summary>
    /// The name of the open, released connection <paramref name="connection"/> names, or null (review 3.75.0, A12): the log file
    /// names a connection the user has, never the agent's text – an agent might put a value it read there.
    /// </summary>
    public string? ConnectionName(string? connection)
    {
        try
        {
            return Resolve(connection).Connection.Profile.Name;
        }
        catch (AgentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The released connection named <paramref name="connection"/> (its name, case ignored, or its id) with its schema loaded.
    /// A connection that is not open or not released is answered like one that does not exist.
    /// </summary>
    public (AgentConnection Connection, SchemaCache Schema) Resolve(string? connection)
    {
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new AgentException("Name the connection (its name or id from list_connections).");
        }

        var name = connection.Trim();
        var released = Released();
        List<AgentConnection> matches = Guid.TryParse(name, out var id)
            ? [.. released.Where(c => c.Profile.Id == id)]
            : [.. released.Where(c => string.Equals(c.Profile.Name, name, StringComparison.OrdinalIgnoreCase))];
        if (matches.Count == 0)
        {
            throw new AgentException($"No connection \"{name}\" is open in FerretSharp and released for agents. list_connections shows the ones that are.");
        }

        if (matches.Count > 1)
        {
            throw new AgentException($"Several open connections are named \"{name}\"; use the id from list_connections.");
        }

        var match = matches[0];
        return match.Schema is { } schema
            ? (match, schema)
            : throw new AgentException($"The connection \"{match.Profile.Name}\" is open but not connected (connecting, or the connect failed).");
    }

    /// <summary>Tables, views and PL/SQL units by name, also tables by their C# entity name; best matches first.</summary>
    public AgentObjects FindObjects(string? connection, string? query, int limit)
    {
        var (c, schema) = Resolve(connection);
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new AgentException("Give a part of the name to look for.");
        }

        limit = Math.Clamp(limit, 1, MaxObjects);
        var tables = ObjectSearch.FindTables(schema.Tables, query, t => EntityNames(c.Mapping, t), schema.OtherSynonymsOf);
        var units = ObjectSearch.FindPlSql(schema.PlSqlObjects, query, schema.OtherSynonymsOf);
        var found = tables.Count + units.Count;
        var objects = tables.Select(t => new AgentObject(Name(t.Ref), KindOf(t.Kind), SynonymOf(t.Synonym), EntityName(c.Mapping, t.Ref), t.IsInvalid))
            .Concat(units.Select(u => new AgentObject(Name(u.Owner, u.Name), KindOf(u.Kind), SynonymOf(u.Synonym), null, u.StatusHidden ? null : u.IsInvalid)))
            .Take(limit)
            .ToList();
        return new AgentObjects(objects, found);
    }

    /// <summary>
    /// A table or view with its columns, keys, relationships both ways, indexes and – with a C# model – entity, properties,
    /// enum values and where property and column do not fit.
    /// </summary>
    public async Task<AgentTable> DescribeTableAsync(string? connection, string? table, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        var summary = FindTable(c, schema, table);
        var (details, info, indexes) = await WhileReleasedAsync(c, async ct =>
            (await schema.GetDetailsAsync(summary, ct), await schema.GetObjectInfoAsync(summary, ct), await schema.GetIndexesAsync(summary.Ref, ct)), cancellationToken);
        var entity = c.Mapping?.EntityOf(summary.Ref);
        var hides = HidesColumn(c, schema, summary);
        var columns = details.Columns.Select(column => Column(c.Mapping, summary.Ref, column) with { HiddenFromAgents = hides(column.Name) ? true : null }).ToList();
        return new AgentTable(
            Name(summary.Ref), KindOf(summary.Kind), SynonymOf(summary.Synonym), info.Comment,
            entity is null ? null : ClrModelMapping.ShortName(entity.Entity.ClrType), entity?.Entity.DbSet,
            details.PrimaryKey, details.UniqueKeys, columns,
            [.. schema.OutgoingOf(summary.Ref).Select(Relation)],
            [.. schema.IncomingOf(summary.Ref).Select(Relation)],
            [.. indexes.Select(i => new AgentIndex(Name(i.Owner, i.Name), i.Unique, i.IndexType, [.. i.Columns.Select(x => x.Descending ? x.Name + " DESC" : x.Name)]))],
            details.Definition, details.DefinitionTruncated);
    }

    /// <summary>How long ways are looked for; then those found are the answer.</summary>
    internal TimeSpan PathSearchTime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The ways between two tables over relationships of every source, shortest first (the "Path to …" of WP-74).</summary>
    public AgentPaths PathsBetween(string? connection, string? from, string? to, int limit, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        var start = FindTable(c, schema, from).Ref;
        var target = FindTable(c, schema, to).Ref;
        if (start == target)
        {
            throw new AgentException("Start and target are the same table.");
        }

        limit = Math.Clamp(limit, 1, MaxPaths);
        var search = new RelationPathSearch(RelationGraph.Of(schema), start, target);
        var paths = new List<RelationPath>();
        using (var time = new CancellationTokenSource(PathSearchTime))
        using (var enough = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, time.Token))
        {
            // One by one within a time of its own: a dense schema can go on for minutes behind the last way, and the limit of the call took
            // the ways found with it (deep review 3.84.0 relations, A13).
            try
            {
                while (paths.Count < limit && search.Next(1, enough.Token) is [var path])
                {
                    paths.Add(path);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // what was found is the answer, marked as not complete
            }
        }

        return new AgentPaths(Name(start), Name(target),
            [.. paths.Select(p => new AgentPath(p.Length, p.SingleRow,
                [.. p.Steps.Select(s => new AgentPathStep(s.Text(t => Name(t)), s.Relation.Name, s.Relation.Source, s.ToChild))]))],
            search.Done);
    }

    /// <summary>The DDL of a table or view as the DDL view shows it (constraints, indexes, comments, grants).</summary>
    public async Task<AgentText> GetDdlAsync(string? connection, string? name, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        if (TryFindTable(c, schema, name) is not { } summary)
        {
            throw FindPlSql(schema, name, null) is not null
                ? new AgentException($"\"{name}\" is PL/SQL: plsql_source returns its source.")
                : NotFound(name);
        }

        var ddl = await WhileReleasedAsync(c, ct => schema.GetDdlAsync(summary, ct), cancellationToken);
        return Text(Name(summary.Ref), ddl, null);
    }

    /// <summary>The source of a package (specification or body), procedure, function or trigger.</summary>
    public async Task<AgentText> PlSqlSourceAsync(string? connection, string? name, string? kind, bool body, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        var unit = FindPlSql(schema, name, kind) ?? throw NotFound(name);
        if (body && unit.Kind != PlSqlKind.Package)
        {
            throw new AgentException($"Only a package has a body; {Name(unit.Owner, unit.Name)} is a {KindOf(unit.Kind)}.");
        }

        var part = body ? PlSqlPart.Body : PlSqlPart.Spec;
        var source = await WhileReleasedAsync(c, ct => schema.GetSourceAsync(unit, part, ct), cancellationToken);
        var note = source.IsEmpty ? "No source: the part does not exist or this user may not see it."
            : source.IsWrapped ? "The source is wrapped (obfuscated) and cannot be read."
            : null;
        return Text($"{Name(unit.Owner, unit.Name)} ({unit.ObjectType(part)})", source.Text, note);
    }

    /// <summary>Lines of the schema's own PL/SQL that contain <paramref name="text"/> (case ignored).</summary>
    public async Task<AgentSourceHits> SearchPlSqlAsync(string? connection, string? text, int limit, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        if (text is null || text.Trim().Length < MinSearchText)
        {
            throw new AgentException($"Search for at least {MinSearchText} characters.");
        }

        limit = Math.Clamp(limit, 1, MaxSourceHits);
        var hits = await WhileReleasedAsync(c, ct => schema.SearchSourceAsync(text.Trim(), limit, ct), cancellationToken);
        return new AgentSourceHits(
            [.. hits.Select(h => new AgentSourceHit(Name(h.Object.Owner, h.Object.Name), KindOf(h.Object.Kind), h.Part == PlSqlPart.Body ? "body" : "spec", h.Line, Cut(h.Text, 500)))],
            hits.Count);
    }

    /// <summary>How the C# model and the database fit (the report page of WP-72), each list cut at <see cref="MaxReportItems"/>.</summary>
    public AgentModelReport ModelReport(string? connection)
    {
        var (c, schema) = Resolve(connection);
        var mapping = c.Mapping ?? throw NoModel(c);
        var report = ClrModel.ModelReport.Build(mapping, schema, c.ReportExceptions?.Invoke() ?? ReportExceptions.Empty);
        return new AgentModelReport(
            report.Owners, report.TablesInScope, report.TablesMapped,
            List(report.MissingTables.ToList(), t => Name(t.Table.Ref)),
            List(report.Columns, x => $"{Name(x.Entity.Table.Ref)}.{x.Column.Name}" + (x.RequiredWithoutDefault ? " (NOT NULL without default: an insert through EF fails)" : "")),
            List(report.ModelWithoutMatch, i => i.Message),
            List(report.Mismatches, m => new AgentColumnMismatch(
                $"{Name(m.Table.Ref)}.{m.Column.Name}", ClrModelMapping.ShortName(m.Entity.ClrType), m.Property.Name, m.Severity, m.Message)),
            List(report.ModelOnly, r => ReportRelation(r.Relation, r.ConstraintPossible ? "a constraint could be created as it is" : "no constraint possible as it is")),
            List(report.DbOnly, r => ReportRelation(r.ForeignKey, r.Reason == DbOnlyReason.TableWithoutEntity
                ? "the referenced table has no entity"
                : r.HasProperties ? "the entity has the foreign key properties, the navigation is missing" : "the model has no relationship over these columns")));
    }

    /// <summary>
    /// The methods of the linked solution that read or write the property of a column, from the compiled code (WP-40). Builds
    /// the index if it is not there yet (reads the build output, builds nothing).
    /// </summary>
    public async Task<AgentColumnUsage> ColumnUsageAsync(string? connection, string? table, string? column, CancellationToken cancellationToken)
    {
        var (c, schema) = Resolve(connection);
        var mapping = c.Mapping ?? throw NoModel(c);
        var summary = FindTable(c, schema, table);
        if (string.IsNullOrWhiteSpace(column))
        {
            throw new AgentException("Name the column.");
        }

        var columnName = mapping.ColumnsOf(summary.Ref).FirstOrDefault(x => string.Equals(x.Name, column.Trim(), StringComparison.OrdinalIgnoreCase))?.Name
                         ?? column.Trim();
        var entity = mapping.EntityOf(summary.Ref) ?? throw new AgentException($"{Name(summary.Ref)} has no entity in the C# model.");
        if (!mapping.EntitiesOf(summary.Ref).Any(e => e.Properties.ContainsKey(columnName)))
        {
            throw new AgentException($"No property of {ClrModelMapping.ShortName(entity.Entity.ClrType)} maps the column {columnName}.");
        }

        if (c.CodeUsage is null)
        {
            throw new AgentException($"The connection \"{c.Profile.Name}\" links a model file, not a project: code use needs the project.");
        }

        var usage = await c.CodeUsage(cancellationToken)
                    ?? throw new AgentException("The code use could not be read (no solution found for the project, or it is not built).");
        StillReleased(c);
        var use = usage.Index.ForColumn(mapping, summary.Ref, columnName)!;
        return new AgentColumnUsage(
            $"{Name(summary.Ref)}.{columnName}", ClrModelMapping.ShortName(use.Entity.ClrType), use.Property.Name,
            List(use.Uses, u => new AgentCodeUse($"{u.Use.CallerType}.{u.Use.CallerMethod}", CamelCase(u.Use.Kind.ToString()), SourcePath(u.Use.Document, usage),
                u.Use.Line, u.IsTest, u.Via), MaxCodeUses),
            [.. usage.Missing.Select(p => p.Name)]) { Note = UsageNote(use, usage) };
    }

    /// <summary>An empty list must not read as "unused" where the code was not, or cannot be, seen (deep review 3.84.0 clr-model, MD2–MD5).</summary>
    private static string? UsageNote(ColumnUse use, CodeUsageResult usage)
    {
        string?[] notes =
        [
            use.State switch
            {
                CodeUseState.TypeNotRead => "The entity, or a base class or interface of it, is outside the projects read: uses through it are not known.",
                CodeUseState.NoGetter => "No property the code could name (shadow property or mapped to a field): only accesses by string reach it, they are not found.",
                CodeUseState.OtherModel => "The model was built again since the code was read: newer uses may be missing.",
                CodeUseState.Used when use.Property.NeededByEf == true => "EF Core itself reads the column (concurrency token, discriminator or query filter).",
                _ => null,
            },
            usage.Solution is null ? "No solution found: only the linked project was read." : null,
            usage.Stale is { Count: > 0 } stale ? $"Changed after their build, newer uses are missing: {string.Join(", ", stale.Select(p => p.Name))}." : null,
        ];
        return string.Join(' ', notes.OfType<string>()) is { Length: > 0 } note ? note : null;
    }

    /// <summary>
    /// A source file as an agent gets it (deep review 3.84.0 outside-input, OA9): the PDB's path holds the folders of the
    /// machine and so the Windows user's name, which agents never see. Relative to the folder of the solution (of the project
    /// without one); outside of it the file name alone. A deterministic build's path (<c>/_/src/…</c>) names no one.
    /// </summary>
    internal static string? SourcePath(string? document, CodeUsageResult usage)
    {
        if (document is null || document.StartsWith("/_/", StringComparison.Ordinal))
        {
            return document;
        }

        var name = document[(document.LastIndexOfAny(['/', '\\']) + 1)..];
        if ((usage.Solution ?? usage.Projects.FirstOrDefault()?.ProjectFile) is not { } root || !Path.IsPathFullyQualified(document) || !Path.IsPathFullyQualified(root))
        {
            return name;
        }

        var relative = Path.GetRelativePath(Path.GetDirectoryName(root)!, document);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? name : relative.Replace('\\', '/');
    }

    /// <summary>
    /// Refuses the answer of a call if the user tightened the connection's release while it ran (deep review 3.84.0 outside
    /// input, OA3): "applies at once" also for the call that is reading – over a VPN, or behind another agent's, up to its time
    /// limit. Called after each read, and before a statement that waited for another read.
    /// </summary>
    private void StillReleased(AgentConnection used)
    {
        if (IsTightened(used))
        {
            throw new AgentException("The user closed this connection or changed what agents may do on it while the call ran: nothing is returned. See list_connections.");
        }
    }

    private bool IsTightened(AgentConnection used)
    {
        var before = used.Profile;
        var now = connections.Open.FirstOrDefault(c => c.Profile.Id == before.Id)?.Profile;
        return now is null || now.AgentAccess < before.AgentAccess || (now.IsProduction && !before.IsProduction)
            || AgentHiddenColumns.Adds(now.AgentHiddenColumns, before.AgentHiddenColumns);
    }

    /// <summary>
    /// A read that may take long, with <see cref="StillReleased"/> before and after it – and cancelled as soon as the release is tightened:
    /// its answer was dropped, but the query went on loading the database up to the call's time limit (E2E, fix-night-review-followup).
    /// </summary>
    private async Task<T> WhileReleasedAsync<T>(AgentConnection used, Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var released = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connections.Changed += OnChanged;
        try
        {
            StillReleased(used); // after listening: a change in between is not missed
            var result = await read(released.Token);
            StillReleased(used);
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StillReleased(used);
            throw; // the session was closed under it
        }
        finally
        {
            connections.Changed -= OnChanged;
        }

        void OnChanged()
        {
            if (!IsTightened(used))
            {
                return;
            }

            try
            {
                _ = released.CancelAsync(); // on the pool: cancelling a statement waits for the network, and this is the window's thread
            }
            catch (ObjectDisposedException)
            {
                // the read has just ended
            }
        }
    }

    private IReadOnlyList<AgentConnection> Released() =>
        [.. connections.Open.Where(c => c.Profile.AgentAccess != AgentAccess.Off)];

    /// <summary>A table or view by OWNER.NAME, NAME (the connection's schema first, then synonyms) or C# entity name.</summary>
    private static TableSummary FindTable(AgentConnection c, SchemaCache schema, string? text) =>
        TryFindTable(c, schema, text) ?? throw NotFound(text);

    /// <summary>
    /// Whether the connection hides a column of the table from agents – one place for every tool that shows columns or rows. By any synonym
    /// the schema cache lists; while it cannot say which there are, nothing of the table is handed out (code review of R29, second pass, 3).
    /// </summary>
    private static Func<string, bool> HidesColumn(AgentConnection c, SchemaCache schema, TableSummary table)
    {
        var hidden = AgentHiddenColumns.Parse(c.Profile.AgentHiddenColumns);
        if (hidden.Count > 0 && !schema.KnowsOtherSynonyms)
        {
            throw new AgentException("The schema of this connection is still being read (or could not be): try again in a moment, or ask the user to reload it.");
        }

        return column => hidden.Hides(table, schema.OtherSynonymsOf(table.Ref), column);
    }

    /// <summary>Every synonym of a table: the one it is shown by, then the others.</summary>
    private static IEnumerable<SynonymInfo> SynonymsOf(SchemaCache schema, TableSummary table) =>
        table.Synonym is { } shown ? schema.OtherSynonymsOf(table.Ref).Prepend(shown) : schema.OtherSynonymsOf(table.Ref);

    private static TableSummary? TryFindTable(AgentConnection c, SchemaCache schema, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new AgentException("Name the table or view (NAME, OWNER.NAME or the C# entity name).");
        }

        var name = Unquoted(text.Trim());
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        List<TableSummary> matches = dot > 0
            ? [.. schema.Tables.Where(t => Same(t.Owner, name[..dot]) && Same(t.Name, name[(dot + 1)..])
                                         || SynonymsOf(schema, t).Any(s => Same(s.Owner, name[..dot]) && Same(s.Name, name[(dot + 1)..])))]
            : [.. schema.Tables.Where(t => Same(t.DisplayName, name))];
        if (matches.Count == 0 && dot < 0)
        {
            matches = [.. schema.Tables.Where(t => Same(t.Name, name))];
        }

        if (matches.Count == 0 && dot < 0)
        {
            matches = [.. schema.Tables.Where(t => schema.OtherSynonymsOf(t.Ref).Any(s => Same(s.Name, name)))];
        }

        if (matches.Count == 0 && dot < 0 && c.Mapping is { } mapping)
        {
            matches = [.. schema.Tables.Where(t => EntityName(mapping, t.Ref) is { } entity && Same(entity, name))];
            if (matches.Count == 0)
            {
                // A derived or owned type: its rows are in the table another entity stands for (code review of R21, 6).
                matches = [.. schema.Tables.Where(t => EntityNames(mapping, t.Ref).Any(e => Same(e, name)))];
            }
        }

        // One name, several owners: the connection's own schema wins (as in the explorer), else the agent has to choose.
        var own = matches.Where(t => t.Owner == schema.Owner).ToList();
        if (own.Count == 1)
        {
            return own[0];
        }

        return matches.Count switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new AgentException($"\"{text}\" is ambiguous: {string.Join(", ", matches.Select(t => Name(t.Ref)).Distinct().Take(10))}. Use OWNER.NAME."),
        };
    }

    private static PlSqlObjectSummary? FindPlSql(SchemaCache schema, string? text, string? kind)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new AgentException("Name the PL/SQL unit (NAME or OWNER.NAME).");
        }

        var name = Unquoted(text.Trim());
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var matches = schema.PlSqlObjects
            .Where(u => dot > 0 ? Same(u.Owner, name[..dot]) && Same(u.Name, name[(dot + 1)..]) : Same(u.DisplayName, name) || Same(u.Name, name))
            .Where(u => string.IsNullOrWhiteSpace(kind) || Same(KindOf(u.Kind), kind.Trim()))
            .ToList();
        return matches.Count switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new AgentException($"\"{text}\" names several units ({string.Join(", ", matches.Select(u => KindOf(u.Kind)))}); give the kind."),
        };
    }

    private static AgentColumn Column(ClrModelMapping? mapping, TableRef table, ColumnInfo column)
    {
        var property = mapping?.PropertyOf(table, column.Name);
        var mismatches = mapping?.MismatchesOf(table, column.Name).Select(m => m.Message).ToList();
        return new AgentColumn(
            column.Name, column.DisplayType, column.Nullable, column.Default?.Trim(), column.IsIdentity, column.IsVirtual, column.Comment,
            property?.Name, property?.ClrType,
            property?.Values is { Count: > 0 } values
                ? [.. values.Select(v => new AgentEnumValue(v.Name, v.ClrValue, v.ProviderValue == v.ClrValue ? null : v.ProviderValue, v.DisplayName))]
                : null,
            mismatches is { Count: > 0 } ? mismatches : null) { Invisible = column.IsInvisible ? true : null };
    }

    private static AgentRelation Relation(ForeignKeyInfo fk) =>
        new(fk.Name, Name(fk.From), fk.FromColumns, Name(fk.To), fk.ToColumns, fk.Source, fk.Enforced);

    private static AgentReportRelation ReportRelation(ForeignKeyInfo fk, string note) =>
        new(fk.Name, Name(fk.From), fk.FromColumns, Name(fk.To), fk.ToColumns, note);

    private static AgentReportList<TOut> List<TIn, TOut>(IReadOnlyList<TIn> items, Func<TIn, TOut> map, int max = MaxReportItems) =>
        new(items.Count, [.. items.Take(max).Select(map)]);

    private static AgentText Text(string name, string text, string? note) =>
        text.Length > MaxText ? new AgentText(name, text[..MaxText], true, note) : new AgentText(name, text, false, note);

    private static string Cut(string text, int max) => text.Length > max ? text[..max] + "…" : text;

    /// <summary>The entity that stands for the table.</summary>
    private static string? EntityName(ClrModelMapping? mapping, TableRef table) => EntityNames(mapping, table).FirstOrDefault();

    /// <summary>Every entity on the table, the one that stands for it first.</summary>
    private static IEnumerable<string> EntityNames(ClrModelMapping? mapping, TableRef table) =>
        mapping?.EntitiesOf(table).Select(e => ClrModelMapping.ShortName(e.Entity.ClrType)) ?? [];

    private static string Name(TableRef table) => Name(table.Owner, table.Name);

    private static string Name(string owner, string name) => $"{owner}.{name}";

    private static string? SynonymOf(SynonymInfo? synonym) => synonym is null ? null : Name(synonym.Owner, synonym.Name);

    private static string KindOf(TableKind kind) => CamelCase(kind.ToString());

    private static string KindOf(PlSqlKind kind) => CamelCase(kind.ToString());

    private static string CamelCase(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>"Order"</c> → <c>Order</c>: quoted names are compared like the others (case ignored).</summary>
    private static string Unquoted(string name) => name.Replace("\"", "", StringComparison.Ordinal);

    private static AgentException NotFound(string? name) =>
        new($"\"{name}\" was not found in the schema (find_objects searches by part of a name).");

    private static AgentException NoModel(AgentConnection c) =>
        new($"No C# model is loaded for the connection \"{c.Profile.Name}\" (no project or model file linked, or it is still loading).");
}
