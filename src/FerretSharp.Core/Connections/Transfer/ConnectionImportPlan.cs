using System.Text.RegularExpressions;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections.Transfer;

/// <summary>What happens with an imported connection that already exists (same address and user).</summary>
public enum DuplicateAction
{
    /// <summary>
    /// The existing connection takes the imported settings; its id, password, workspaces, default schema and local paths
    /// stay, and its protection never loosens (see <see cref="ImportRow.ReadOnly"/>).
    /// </summary>
    Overwrite,

    /// <summary>The imported one is added beside it.</summary>
    Copy,
}

/// <summary>One line of the import preview: the found connection and what the user decided about it.</summary>
public sealed class ImportRow
{
    private readonly ConnectionImportPlan _plan;
    private readonly string? _invalid;
    private readonly string? _invalidPaths;
    private string _user;
    private ConnectionKind _kind;
    private bool _kindPicked;
    private bool _guessed;

    internal ImportRow(ConnectionImportPlan plan, ImportCandidate candidate)
    {
        _plan = plan;
        Candidate = candidate;
        NewAgentHiddenColumns = Agent.AgentHiddenColumns.Union(candidate.Profile?.AgentHiddenColumns) is { } hidden
            ? ImportLimits.Shown(hidden.ReplaceLineEndings(", "))
            : null;
        _user = ShownUser(candidate.Profile?.User ?? "");
        _kind = plan.Matched(candidate.Profile?.Kind ?? ConnectionKind.Other);
        _guessed = candidate.KindGuessed;
        if (_guessed)
        {
            // An own environment named in the connection's name (WP-103): "ERP Abnahme" → "Abnahme".
            _kind = ConnectionKindGuess.Refine(_kind, candidate.Name, plan.Environments);
        }

        // Checked like a saved connection, apart from the user (typed in the preview): a port of 99999 or a missing name
        // shows here instead of failing the whole import when saving. The paths only count when they are taken (deep review
        // 3.84.0 outside-input, OI10): one the import leaves out made its connection unsupported.
        if (candidate.Profile is { } profile)
        {
            _invalid = Problem(profile.WithoutLocalPaths()) ?? UserProblem(profile.User);
            // The DbContext goes with the project (code review R23, 10: any length, and the preview did not name it).
            IReadOnlyList<string> taken = [.. profile.LocalPaths(), profile.ClrProject?.ContextType ?? ""];
            _invalidPaths = _invalid
                ?? (taken.Any(p => p.Length > ImportLimits.MaxShown) ? ConnectionText.ImportValueTooLong
                    : !taken.All(p => VisibleText.IsClean(p)) ? ConnectionText.ImportPathInvisible // not the path the preview shows
                    : Problem(profile));
        }
    }

    private static string? Problem(ConnectionProfile profile) =>
        ConnectionProfileValidator.Validate(profile with { User = "-" }) is { Count: > 0 } errors ? string.Join(" ", errors.Values) : null;

    /// <summary>
    /// Why this is not the user it looks like (deep review 3.84.0 outside-input, OI5): invisible characters, or a login as in
    /// SQL*Plus – its password would go to connections.json and into every list. Null for one Oracle takes, also a quoted name
    /// with <c>@</c> or a proxy user (<c>app[client]</c>), and for none.
    /// </summary>
    private static string? UserProblem(string user) =>
        !VisibleText.IsClean(user) ? ConnectionText.UserInvisible
        : ConnectionTemplates.LooksLikeLogin(user) ? ConnectionText.ImportUserIsLogin
        : null;

    /// <summary>The user as the preview shows it: never the password of a <c>user/password</c>.</summary>
    private static string ShownUser(string user) =>
        VisibleText.Clean(ConnectionTemplates.LooksLikeLogin(user) ? user[..user.IndexOfAny(['/', '@'])] : user);

    public ImportCandidate Candidate { get; }

    /// <summary>Whether FerretSharp can connect this way at all.</summary>
    public bool CanImport => Candidate.Profile is not null && Unsupported is null;

    /// <summary><see cref="CanImport"/> as long as the local paths are left out: the choice to take them must not vanish with it.</summary>
    internal bool CanImportWithoutPaths => Candidate.Profile is not null && _invalid is null;

    /// <summary>Why not (<see cref="ImportCandidate.Unsupported"/>, or a value FerretSharp does not accept); null if it can.</summary>
    public string? Unsupported => Candidate.Unsupported ?? (_plan.TakeLocalPaths ? _invalidPaths : _invalid);

    public bool Selected { get; set; }

    /// <summary>
    /// The source's environment (or the guess, or the user's pick) – but a saved production connection it overwrites keeps its
    /// environment unless the user picks another: most of the protection hangs on it (review 3.31.0, A5; WP-103: production is
    /// the flag of the environment).
    /// </summary>
    public ConnectionKind Kind => KeepsProd ? Overwrites!.Kind : _kind;

    private bool KeepsProd => !_kindPicked && Overwrites is { IsProduction: true };

    /// <summary>The kind is still the guess from the name; the connection stays read-only until the user picks one.</summary>
    public bool KindGuessed => _guessed && !KeepsProd;

    /// <summary>Picked by the user (also the guessed one, to confirm it): no longer a guess, read-only follows the kind again.</summary>
    public void SetKind(ConnectionKind kind)
    {
        _kind = kind;
        _kindPicked = true;
        _guessed = false;
    }

    /// <summary>The paths of the source's computer in this connection; taken only when the plan says so (<see cref="ConnectionImportPlan.TakeLocalPaths"/>).</summary>
    public IReadOnlyList<string> LocalPaths => Candidate.Profile?.LocalPaths().Select(p => ImportLimits.Shown(p)).ToList() ?? [];

    /// <summary>
    /// <see cref="LocalPaths"/> as the preview shows them: the project with its build configuration and DbContext – together they
    /// name the DLL that runs (deep review 3.84.0 clr-model, MG-1) and the class made from it.
    /// </summary>
    public IReadOnlyList<string> ShownPaths => Candidate.Profile?.ClrProject is { } project
        ? [.. LocalPaths.Select(p => p == ImportLimits.Shown(project.ProjectFile) ? $"{p} ({BuildOf(project)})" : p)]
        : LocalPaths;

    private static string BuildOf(ClrModel.ClrProjectLink project) =>
        string.Join(", ", new[] { project.Configuration, project.ContextType }.Select(t => ImportLimits.Shown(t)).Where(t => t.Length > 0));

    /// <summary>
    /// Typed in the preview when the source had none (DBeaver without credentials). A user that makes the row a duplicate
    /// or a repeat of an earlier row deselects it – those are only imported when picked on purpose.
    /// </summary>
    public string User
    {
        get => _user;
        set
        {
            var wasPlain = Duplicate is null && SameAsEarlier is null;
            _user = value.Trim();
            _plan.ForgetTwins();
            if (wasPlain && (Duplicate is not null || SameAsEarlier is not null))
            {
                Selected = false;
            }
        }
    }

    public bool UserMissing => CanImport && string.IsNullOrWhiteSpace(User);

    /// <summary>What is wrong with a user typed in the preview; null if nothing.</summary>
    public string? UserInvalid => CanImport ? UserProblem(User) : null;

    /// <summary>The saved connection with the same address and user, if there is one.</summary>
    public ConnectionProfile? Duplicate => _plan.DuplicateOf(this);

    /// <summary>An earlier row of the same file with the same address and user (the same database in two DBeaver projects).</summary>
    public ImportRow? SameAsEarlier => _plan.EarlierTwinOf(this);

    public DuplicateAction Action { get; set; } = DuplicateAction.Overwrite;

    /// <summary>The existing connection this row overwrites when imported: selected, a duplicate, action Overwrite.</summary>
    public ConnectionProfile? Overwrites => Selected && Action == DuplicateAction.Overwrite ? Duplicate : null;

    /// <summary>
    /// Read-only when the environment is production here or only guessed, when the source says so (a DBeaver connection marked
    /// read-only, a FerretSharp connection saved read-only, or in an environment the source file defines as production) – or
    /// when it overwrites a connection that is production or read-only: an import never loosens protection.
    /// </summary>
    public bool ReadOnly =>
        KindGuessed
        || _plan.Environments.IsProduction(Kind)
        || Candidate.Profile is { ReadOnly: true }
        || _plan.ProductionInSource(Kind)
        || Overwrites is { } existing && (existing.ReadOnly || existing.IsProduction);

    // What the import sets that has no column in the preview (deep review 3.84.0 outside-input, OI11); null where the overwritten
    // connection keeps its own.

    /// <summary>The default schema the connection gets from the file.</summary>
    public string? NewDefaultSchema => Overwrites?.DefaultSchema is null ? Candidate.Profile?.DefaultSchema : null;

    /// <summary>The app environment it gets from the file: "App statements" matches a running app by it.</summary>
    public string? NewAppEnvironment => Overwrites?.AppEnvironment is null ? Candidate.Profile?.AppEnvironment : null;

    /// <summary>The columns the file hides from agents, comma-separated; they join the own ones.</summary>
    public string? NewAgentHiddenColumns { get; }

    /// <summary>The user and the action of the same row in an earlier preview.</summary>
    internal void TakeInput(ImportRow before)
    {
        _user = before._user;
        Action = before.Action;
    }

    /// <summary>Its environment and selection, after <see cref="TakeInput"/> of every row.</summary>
    internal void TakeChoice(ImportRow before)
    {
        if (before._kindPicked && _plan.Matched(before._kind) is var kind && _plan.Environments.Contains(kind))
        {
            SetKind(kind);
        }

        // Another connection now has this address and user: not overwritten unless picked on purpose.
        Selected = before.Selected && CanImport && (Duplicate is null || Duplicate.Id == before.Duplicate?.Id);
    }

    /// <summary>
    /// Whether importing means the same as in <paramref name="before"/>: the environment, the protection and the connection it
    /// meets. What FerretSharp saves by itself in the background – the solution, the script folder – is no question to the user.
    /// </summary>
    internal bool MeansTheSameAs(ImportRow before)
    {
        return Selected == before.Selected && ReadOnly == before.ReadOnly && _plan.Environments.Of(Kind) == before._plan.Environments.Of(before.Kind)
               && Seen(Duplicate) == Seen(before.Duplicate);

        static ConnectionProfile? Seen(ConnectionProfile? profile) => profile is null ? null : profile with { CodeSolution = null, ScriptFolder = null };
    }

    /// <summary>What is saved for this row.</summary>
    internal ConnectionProfile Build(string? defaultGroup)
    {
        var imported = Candidate.Profile ?? throw new InvalidOperationException("Not importable.");
        if (!_plan.TakeLocalPaths)
        {
            imported = imported.WithoutLocalPaths();
        }

        var fallbackGroup = string.IsNullOrWhiteSpace(defaultGroup) ? null : defaultGroup.Trim();
        // Access for agents (WP-99) stays as this computer has it: off for a new connection, the existing one's when overwriting.
        // The columns hidden from agents (WP-99 M2) only protect: both lists together, never fewer than this computer has.
        var profile = imported with
        {
            Kind = Kind, User = User, ReadOnly = ReadOnly, AgentAccess = Overwrites?.AgentAccess ?? Agent.AgentAccess.Off,
            AgentUi = Overwrites?.AgentUi ?? false,
            AgentHiddenColumns = Agent.AgentHiddenColumns.Union(Overwrites?.AgentHiddenColumns, imported.AgentHiddenColumns),
        };
        if (Overwrites is { } existing)
        {
            // The existing connection's own settings win where the import only fills in: its default schema (DBeaver and
            // SQL Developer have none), its group if the source has none, and the paths of this computer (an import from
            // a colleague's connections.json brings theirs).
            return profile with
            {
                Id = existing.Id,
                // Also "none" – the environment's TNS_ADMIN (review 3.44.0, A30): a folder from the file decides where the saved
                // password goes, a tnsnames.ora on a foreign share would name another listener.
                Address = (profile.Address, existing.Address) is (TnsAliasAddress tns, TnsAliasAddress own)
                    ? tns with { TnsAdminPath = own.TnsAdminPath }
                    : profile.Address,
                // The own one stays, also against a FerretSharp file, which has one (deep review 3.84.0 outside-input, OI4).
                DefaultSchema = NewDefaultSchema ?? existing.DefaultSchema,
                Group = imported.Group ?? existing.Group ?? fallbackGroup,
                // A model of its own (project or file) wins as a whole: never both.
                ClrProject = OwnModel(existing) ? existing.ClrProject : imported.ClrProject,
                ClrModelFile = OwnModel(existing) ? existing.ClrModelFile : imported.ClrModelFile,
                CodeSolution = OwnModel(existing) ? existing.CodeSolution : imported.CodeSolution,
                ScriptFolder = existing.ScriptFolder ?? imported.ScriptFolder,
                AppEnvironment = NewAppEnvironment ?? existing.AppEnvironment,
                AuditTemplatePath = existing.AuditTemplatePath ?? imported.AuditTemplatePath,
                TemplateId = existing.TemplateId, // stays under its template (WP-116)
            };
        }

        return profile with { Group = imported.Group ?? fallbackGroup };
    }

    private static bool OwnModel(ConnectionProfile existing) => existing.ClrProject is not null || existing.ClrModelFile is not null;
}

/// <summary>
/// The import preview (WP-35): the found connections against the saved ones. New connections start selected; duplicates
/// (same address and user), repeats within the file and ones FerretSharp cannot use do not. Unsupported ones can never be
/// selected.
/// </summary>
public sealed partial class ConnectionImportPlan
{
    private readonly IReadOnlyList<ConnectionProfile> _existing;
    private readonly ConnectionEnvironments _local;
    private readonly Func<ConnectionEnvironment, string> _label;
    private readonly Dictionary<ConnectionKind, ConnectionKind> _matched = [];

    /// <param name="environments">The environments of this computer; null = the default list.</param>
    /// <param name="label">
    /// What the window calls an environment, also a built-in one, which has no name of its own until it is renamed: the file's are
    /// matched and told apart by it (<see cref="Match"/>). Null = by the names alone.
    /// </param>
    public ConnectionImportPlan(
        ImportFile file, IReadOnlyList<ConnectionProfile> existing, ConnectionEnvironments? environments = null, Func<ConnectionEnvironment, string>? label = null)
    {
        _label = label ?? (e => e.Name ?? "");
        // Names as the lists, questions and window titles show them (review 3.83.0 windows, A31).
        file = file with
        {
            Candidates = [.. file.Candidates.Select(Visible)],
            Skipped = file.Skipped?.Select(s => s with { Name = ImportLimits.Shown(s.Name) }).ToList(),
        };
        File = file;
        _existing = existing;
        _local = environments ?? ConnectionEnvironments.Default;
        Environments = _local.With(Match(file.Environments ?? []));
        Rows = file.Candidates.Select(c => new ImportRow(this, c)).ToList();
        foreach (var row in Rows)
        {
            row.Selected = row.CanImport && row.Duplicate is null && row.SameAsEarlier is null;
        }

        // A built-in environment this computer deleted (review WP-103): a guess or a FerretSharp file names it, the export brings
        // only the own ones. Saved with the import as it is by default – a connection whose environment is not in the list
        // blocks the environments dialog, and the preview had nothing to show.
        var missing = Rows.Select(r => r.Kind).Where(k => k.IsBuiltIn && !Environments.Contains(k)).Distinct().Select(ConnectionEnvironments.BuiltIn);
        Environments = Environments.With(missing);

        DefaultGroup = file.Source switch
        {
            ConnectionImportSource.DBeaver => "DBeaver",
            ConnectionImportSource.SqlDeveloper => "SQL Developer",
            _ => "",
        };
    }

    /// <summary>
    /// The same file with the decisions made so far, against the connections and environments as they are now: another window may
    /// have changed or deleted one while the preview was open (deep review 3.84.0 outside-input, OI1).
    /// </summary>
    public ConnectionImportPlan Renewed(IReadOnlyList<ConnectionProfile> existing, ConnectionEnvironments environments)
    {
        var plan = new ConnectionImportPlan(File, existing, environments, _label) { DefaultGroup = DefaultGroup, TakeLocalPaths = TakeLocalPaths };
        foreach (var (row, before) in plan.Rows.Zip(Rows))
        {
            row.TakeInput(before);
        }

        plan.ForgetTwins();
        foreach (var (row, before) in plan.Rows.Zip(Rows))
        {
            row.TakeChoice(before);
        }

        return plan;
    }

    /// <summary>Whether what is selected here means the same as in <paramref name="before"/>, the preview the user saw.</summary>
    public bool MeansTheSameAs(ConnectionImportPlan before) =>
        Rows.Zip(before.Rows).All(r => !r.Second.Selected || !r.Second.CanImport || r.First.MeansTheSameAs(r.Second));

    /// <summary>What the preview shows of a candidate: nothing invisible, nothing longer than anyone needs (OI8).</summary>
    private static ImportCandidate Visible(ImportCandidate candidate)
    {
        var shown = candidate with
        {
            Name = ImportLimits.Shown(candidate.Name, emoji: true), // as it is saved
            Address = ImportLimits.Shown(candidate.Address),
            Unsupported = candidate.Unsupported is { } reason ? ImportLimits.Shown(reason) : null, // may name a role of the file
        };
        return candidate.Profile is not { } profile ? shown
            : ImportLimits.TooLong(profile) ? shown with { Profile = null, Unsupported = ConnectionText.ImportValueTooLong }
            : shown with
            {
                Profile = profile.WithVisibleNames() with
                {
                    User = profile.User?.Trim() ?? "", // null in a FerretSharp file without one
                    DefaultSchema = NoneIfEmpty(profile.DefaultSchema),
                    AppEnvironment = NoneIfEmpty(profile.AppEnvironment),
                },
            };

        static string? NoneIfEmpty(string? text) => VisibleText.Clean(text) is { Length: > 0 } visible ? visible : null;
    }

    public ImportFile File { get; }

    /// <summary>
    /// The environments to choose from: this computer's, then the ones the file defines and this computer does not know (WP-103;
    /// the known ones keep their definition here).
    /// </summary>
    public ConnectionEnvironments Environments { get; private set; }

    /// <summary>The environments the selected rows use that this computer does not know yet: saved with the import.</summary>
    public IReadOnlyList<ConnectionEnvironment> NewEnvironments =>
        [.. SelectedRows.Select(r => r.Kind).Distinct().Where(k => !_local.Contains(k) && Environments.Contains(k)).Select(Environments.Of)];

    /// <summary>
    /// Whether the file defines the environment as production – also where this computer defines the same id without the flag
    /// (an import never loosens protection).
    /// </summary>
    internal bool ProductionInSource(ConnectionKind kind) => File.Environments?.Any(e => e.Kind == kind && e.IsProduction) == true;

    /// <summary>The environment of this computer a file's environment was matched with by name (<see cref="Match"/>), else itself.</summary>
    internal ConnectionKind Matched(ConnectionKind kind) => _matched.GetValueOrDefault(kind, kind);

    /// <summary>
    /// The file's environments this computer does not know by id, matched by name (review WP-103: two computers that both
    /// created "Staging" have two ids). The same name and the same flag is this computer's environment; the same name with
    /// another flag comes as its own, with a number after the name – the list never holds a name twice. The built-in ones count
    /// with the name they are shown with (deep review 3.84.0 outside-input, OI3): a file's "Production" without the flag stood
    /// beside the real one with the same text, and its connection was saved writable and unprotected.
    /// </summary>
    private List<ConnectionEnvironment> Match(IEnumerable<ConnectionEnvironment> fromFile)
    {
        var names = _local.All.Select(_label).Where(n => n.Length > 0).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var added = new List<ConnectionEnvironment>();
        foreach (var environment in fromFile.Select(WithoutProductionMark).Where(e => !_local.Contains(e.Kind) && !e.Kind.IsBuiltIn && e.Kind.Id.Length <= ImportLimits.MaxShown))
        {
            var name = environment.Name?.Trim();
            var same = name is null ? null : _local.All.FirstOrDefault(e => string.Equals(_label(e), name, StringComparison.CurrentCultureIgnoreCase));
            if (same is not null && same.IsProduction == environment.IsProduction)
            {
                _matched[environment.Kind] = same.Kind;
                continue;
            }

            if (name is not null && !names.Add(name))
            {
                name = Numbered(name, names);
            }

            added.Add(environment with { Name = name });
        }

        return added;
    }

    /// <summary>An environment that is not production does not say it is, as the lists mark one: "… · Prod", the short label PROD (OI3).</summary>
    private static ConnectionEnvironment WithoutProductionMark(ConnectionEnvironment environment) => environment.IsProduction ? environment : environment with
    {
        Name = environment.Name is { } name && ProductionMark().Replace(name, "") is { Length: > 0 } plain ? plain : null,
        Short = string.Equals(environment.Short, ConnectionEnvironments.DefaultShort(ConnectionKind.Prod), StringComparison.OrdinalIgnoreCase) ? null : environment.Short,
    };

    [GeneratedRegex(@"(\s*[·•∙⋅‧・]\s*prod\s*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductionMark();

    private static string Numbered(string name, HashSet<string> names)
    {
        for (var n = 2; ; n++)
        {
            var suffix = $" ({n})";
            var candidate = name[..Math.Min(name.Length, ConnectionEnvironments.MaxNameLength - suffix.Length)] + suffix;
            if (names.Add(candidate))
            {
                return candidate;
            }
        }
    }

    public IReadOnlyList<ImportRow> Rows { get; }

    /// <summary>The group for imported connections that bring none; empty = no group.</summary>
    public string DefaultGroup { get; set; }

    /// <summary>
    /// Take the paths of the source's computer (C# project, script folder, TNS_ADMIN) – moving one's own connections to a new
    /// computer. Off by default (decision of the user, review 3.31.0 A4): a colleague's paths do not fit, and a project
    /// path would load and run that project's code.
    /// </summary>
    public bool TakeLocalPaths { get; set; }

    /// <summary>Whether any importable row brings local paths (the dialog offers <see cref="TakeLocalPaths"/> only then).</summary>
    public bool HasLocalPaths => Rows.Any(r => r.CanImportWithoutPaths && r.LocalPaths.Count > 0);

    public IEnumerable<ImportRow> SelectedRows => Rows.Where(r => r.Selected && r.CanImport);

    /// <summary>The rows the "all" check box acts on: importable and neither a duplicate nor a repeat within the file.</summary>
    public IEnumerable<ImportRow> PlainRows => Rows.Where(r => r.CanImport && r.Duplicate is null && r.SameAsEarlier is null);

    /// <summary>
    /// "All" selects the plain rows only – duplicates are picked one by one (decision of the user: skipped unless chosen);
    /// "none" deselects every row.
    /// </summary>
    public void SelectAll(bool selected)
    {
        foreach (var row in selected ? PlainRows : Rows)
        {
            row.Selected = selected;
        }
    }

    /// <summary>Why the selection cannot be imported as it is; null if it can.</summary>
    public string? Problem
    {
        get
        {
            var missing = SelectedRows.Count(r => r.UserMissing);
            if (missing > 0)
            {
                return TextFormat.Plural(missing, ConnectionText.ImportUserMissingOne, ConnectionText.ImportUserMissingOther);
            }

            if (SelectedRows.FirstOrDefault(r => r.UserInvalid is not null) is { } invalid)
            {
                return $"{invalid.Candidate.Name}: {invalid.UserInvalid}";
            }

            var twice = SelectedRows
                .Where(r => r.Overwrites is not null)
                .GroupBy(r => r.Overwrites!.Id)
                .FirstOrDefault(g => g.Count() > 1);
            if (twice is not null)
            {
                return TextFormat.Format(
                    ConnectionText.ImportSameTargetTwice, twice.First().Candidate.Name, twice.Skip(1).First().Candidate.Name, twice.First().Overwrites!.Name);
            }

            return SelectedRows.Any() ? null : ConnectionText.ImportNothingSelected;
        }
    }

    /// <summary>The profiles to save: new ones with their own id, overwritten ones with the id of the existing connection.</summary>
    /// <exception cref="InvalidOperationException">There is a <see cref="Problem"/>.</exception>
    public IReadOnlyList<ConnectionProfile> Build()
    {
        if (Problem is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        return SelectedRows.Select(r => r.Build(DefaultGroup)).ToList();
    }

    // By address and user: asked for every row on every render, a search through all the others each time (review 3.83.0, A14).
    private Dictionary<string, ConnectionProfile>? _saved;
    private Dictionary<string, ImportRow>? _first;

    internal ConnectionProfile? DuplicateOf(ImportRow row) =>
        KeyOf(row) is { } key ? (_saved ??= FirstByKey(_existing, p => KeyOf(p.Address, p.User))).GetValueOrDefault(key) : null;

    internal ImportRow? EarlierTwinOf(ImportRow row) =>
        KeyOf(row) is { } key && (_first ??= FirstByKey(Rows, KeyOf))[key] is var first && first != row ? first : null;

    /// <summary>A row got another user.</summary>
    internal void ForgetTwins() => _first = null;

    private static string? KeyOf(ImportRow row) => row.Candidate.Profile is { } imported && !row.UserMissing ? KeyOf(imported.Address, row.User) : null;

    // The address without letter case, the user as Oracle sees it – like the templates (ConnectionTemplates.SameUser): "App_a" and
    // "APP_A" are two users, app_a and "APP_A" one (deep review 3.84.0 outside-input, OI13).
    private static string KeyOf(OracleAddress address, string user) => $"{address.Identity.ToUpperInvariant()}\n\n{OracleIdentifier.Normalize(user)}";

    private static Dictionary<string, T> FirstByKey<T>(IEnumerable<T> items, Func<T, string?> keyOf)
    {
        var first = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (keyOf(item) is { } key)
            {
                first.TryAdd(key, item);
            }
        }

        return first;
    }
}
