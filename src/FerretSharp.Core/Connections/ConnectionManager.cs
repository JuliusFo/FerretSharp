using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>What one write adds or replaces (<see cref="ConnectionManager.SaveManyAsync(Func{IReadOnlyList{ConnectionProfile}, ConnectionEnvironments, ConnectionChanges?}, CancellationToken)"/>).</summary>
/// <param name="Environments">
/// Environments the profiles bring (an import, WP-103): the ones the list does not hold yet are added at its end, the known
/// ones keep their definition here.
/// </param>
/// <param name="Templates">Templates to add or replace in the same write (WP-116: renaming a group moves its templates too).</param>
public sealed record ConnectionChanges(
    IReadOnlyList<ConnectionProfile> Profiles, IReadOnlyList<ConnectionEnvironment>? Environments = null, IReadOnlyList<ConnectionProfile>? Templates = null);

/// <summary>
/// In-memory list of saved connections and connection templates (WP-116), backed by <see cref="IConnectionStore"/> (profiles)
/// and <see cref="ISecretStore"/> (passwords).
/// </summary>
public sealed class ConnectionManager(IConnectionStore store, ISecretStore secrets)
{
    private List<ConnectionProfile> _profiles = [];

    private List<ConnectionProfile> _templates = [];

    private ConnectionEnvironments _environments = ConnectionEnvironments.Default;

    /// <summary>Passwords entered for this run only (WP-35: "Save in Credential Manager" unchecked).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> _sessionPasswords = new();

    /// <summary>Passwords entered with "save" that wait for a connection to work with them (review 3.31.0, A11).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _saveWhenConnected = new();

    /// <summary>
    /// One write of the file at a time, each computed from the list as it is after the one before (review 3.75.0, A18): the
    /// code index saves a solution in the background while the user saves a connection – the last write dropped the first.
    /// </summary>
    private readonly SemaphoreSlim _writes = new(1, 1);

    /// <summary>Raised after the list changed (load, save, delete).</summary>
    public event Action? Changed;

    /// <summary>The saved connections, each resolved in <see cref="Environments"/> (<see cref="ConnectionProfile.In"/>).</summary>
    public IReadOnlyList<ConnectionProfile> Profiles => _profiles;

    /// <summary>
    /// The connection templates (WP-116, <see cref="ConnectionTemplates"/>), resolved like <see cref="Profiles"/>. Never among
    /// the connections: everything that connects or picks a connection reads <see cref="Profiles"/> only.
    /// </summary>
    public IReadOnlyList<ConnectionProfile> Templates => _templates;

    /// <summary>The user's list of environments (WP-103), saved with the connections.</summary>
    public ConnectionEnvironments Environments => _environments;

    /// <summary>Set when the connections file could not be read; the list is empty in that case.</summary>
    public string? LoadError { get; private set; }

    /// <summary>The connections file was read (or reading it failed): an empty list means none, not "not read yet".</summary>
    public bool IsLoaded { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var file = await store.LoadAsync(cancellationToken);
            _environments = ConnectionEnvironments.From(file?.Environments);
            _profiles = Sort(file?.Profiles ?? []);
            _templates = Sort(file?.Templates ?? []);
            LoadError = null;
        }
        catch (ConnectionStoreException ex)
        {
            _environments = ConnectionEnvironments.Default;
            _profiles = [];
            _templates = [];
            LoadError = ex.Message;
        }

        IsLoaded = true;

        Changed?.Invoke();
    }

    public bool HasPassword(Guid profileId) => GetPassword(profileId) is not null;

    /// <summary>The saved password, else one entered for this run – for connecting, never for saving it elsewhere.</summary>
    public string? GetPassword(Guid profileId) => secrets.GetPassword(profileId) ?? _sessionPasswords.GetValueOrDefault(profileId);

    /// <summary>
    /// Only the password saved in the secret store (WP-35 review): the connection dialog shows and copies this one – a
    /// password the user chose not to save must not reach the Credential Manager through a duplicate.
    /// </summary>
    public string? GetStoredPassword(Guid profileId) => secrets.GetPassword(profileId);

    /// <summary>
    /// The password asked for when connecting (WP-35): kept for this run, and – <paramref name="remember"/> – saved in the
    /// secret store once a connection worked with it (<see cref="PasswordWorked"/>). Saved at once, a mistyped password
    /// stopped every later prompt and failed with ORA-01017 until changed under "Edit" (review 3.31.0, A11).
    /// </summary>
    public void SetPassword(Guid profileId, string password, bool remember)
    {
        _sessionPasswords[profileId] = password;
        if (_profiles.FirstOrDefault(p => p.Id == profileId) is { } profile)
        {
            AllowLogin(profile, password); // typed once more, the same one may be tried again
        }

        if (remember)
        {
            _saveWhenConnected[profileId] = true;
        }
        else
        {
            _saveWhenConnected.TryRemove(profileId, out _);
        }
    }

    /// <summary>
    /// A connection with the password worked: one entered with "save" goes into the secret store now. If that fails (a
    /// policy of the Credential Manager), it stays for this run and false says so.
    /// </summary>
    public bool PasswordWorked(ConnectionProfile profile, string worked)
    {
        ArgumentNullException.ThrowIfNull(profile);
        AllowLogin(profile, worked);
        var profileId = profile.Id;
        if (!_sessionPasswords.TryGetValue(profileId, out var password) || !string.Equals(password, worked, StringComparison.Ordinal)
            || !_saveWhenConnected.TryRemove(profileId, out _))
        {
            return true; // another one entered meanwhile waits for a login of its own (code review of the login per account, 11)
        }

        try
        {
            secrets.SetPassword(profileId, password);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }

        _sessionPasswords.TryRemove(profileId, out _);
        return true;
    }

    /// <summary>"Invalid username/password": a password entered for this run is forgotten then, so it is asked for again.</summary>
    public const string WrongPasswordCode = "ORA-01017";

    /// <summary>Drops a password entered for this run only, if it is still <paramref name="refused"/>; a saved one stays (it is changed under "Edit").</summary>
    private void ForgetSessionPassword(Guid profileId, string refused)
    {
        if (_sessionPasswords.TryRemove(KeyValuePair.Create(profileId, refused)))
        {
            _saveWhenConnected.TryRemove(profileId, out _);
        }
    }

    /// <summary>
    /// Answers to a login that pass by themselves and say nothing about the account: another session may open. Any other one counts as a
    /// refusal, also a code nobody thought of – listed were only four, and ORA-01005 or ORA-28040 let every grid block log in again (deep
    /// review 3.86.0 connection-sessions, A7; decision of the user, 2026-12-29). Which codes pass is from Oracle's error messages, not measured.
    /// </summary>
    private static readonly HashSet<string> PassingErrors =
    [
        "ORA-00018", "ORA-00020", // sessions or processes of the instance used up
        "ORA-00257", // the archiver is stuck
        "ORA-00604", "ORA-04021", "ORA-04068", // around an error of a logon trigger: a package compiled anew, a lock on it
        "ORA-01035", "ORA-01109", // maintenance: restricted, not open
        "ORA-02002", "ORA-09817", // the audit trail cannot be written
        "ORA-02391", // SESSIONS_PER_USER
        "ORA-04030", "ORA-04031", // out of memory
        "ORA-28547", // Oracle Net
    ];

    /// <summary>
    /// Logins the database refused (R13 B1), per account and password: tried again by every session – a workspace on every grid block, the
    /// read sessions, the server load –, the refusals added up to <c>FAILED_LOGIN_ATTEMPTS</c> and locked the account (review 3.83.0, A1).
    /// Not per connection: several to one account, with another default schema each, tried a password changed meanwhile once each (deep
    /// review 3.86.0 connection-sessions, A9; decision of the user, 2026-12-29).
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Login, DatabaseException> _refusedLogins = new();

    /// <summary>Logins whose answer the others to the same account wait for (<see cref="LogInInTurnAsync"/>).</summary>
    private readonly Dictionary<Login, TaskCompletionSource<FirstLogin>> _firstLogins = [];

    /// <summary>How the login that went ahead ended. Neither: refused, cancelled or for a passing reason – the next one goes ahead.</summary>
    private readonly record struct FirstLogin(bool Worked, DatabaseException? Unreachable);

    /// <summary>What Oracle counts failed logins for, with the password tried – as a hash of this run, not the password itself.</summary>
    private readonly record struct Login(string Address, string User, string Password);

    private readonly byte[] _hashKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// The same address by <see cref="OracleAddress.SameAs"/>, so a TNS alias and its host are two – and so is an alias from two
    /// <c>tnsnames.ora</c>, which can mean two databases; the user as Oracle reads it.
    /// </summary>
    private Login LoginOf(ConnectionProfile profile, string password) => new(
        $"{profile.Address.Identity}\n{(profile.Address as TnsAliasAddress)?.TnsAdminPath?.Trim()}".ToUpperInvariant(), OracleIdentifier.Normalize(profile.User),
        Convert.ToHexString(HMACSHA256.HashData(_hashKey, Encoding.UTF8.GetBytes(password))));

    /// <summary>The database refused the login itself, now or before: neither the network nor what passes (<see cref="PassingErrors"/>).</summary>
    /// <param name="error">What opening a session failed with.</param>
    public static bool IsLoginRefusal(DatabaseException error) =>
        error?.ErrorCode is { } code && !PassingErrors.Contains(code) && !ReconnectPolicy.IsUnreachable(error);

    /// <summary>
    /// A login with <paramref name="password"/> failed: remembers <paramref name="error"/> if it refuses the login
    /// (<see cref="IsLoginRefusal"/>), and forgets a wrong password entered for this run, so it is asked for again. Another password entered
    /// meanwhile is left alone: a late answer says nothing about that one.
    /// </summary>
    public void LoginRefused(ConnectionProfile profile, string password, DatabaseException error)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(error);
        if (!IsLoginRefusal(error))
        {
            return;
        }

        _refusedLogins[LoginOf(profile, password)] = error;
        if (error.ErrorCode == WrongPasswordCode)
        {
            ForgetSessionPassword(profile.Id, password);
        }
    }

    /// <summary>
    /// Asked before every login that is not the user's own "Connect" (decisions of the user, 2026-12-22 and 2026-12-29): once refused, no
    /// session of any connection logs in to the account with this password again until it is entered or saved once more, a login with it
    /// works or the user connects (<see cref="AllowLogin"/>). Another address, user or password is another login.
    /// </summary>
    /// <exception cref="LoginRefusedBeforeException">The database refused this login before.</exception>
    public void RequireLoginAllowed(ConnectionProfile profile, string password)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_refusedLogins.TryGetValue(LoginOf(profile, password), out var refused))
        {
            if (refused.ErrorCode == WrongPasswordCode)
            {
                ForgetSessionPassword(profile.Id, password); // typed here, too: asked for instead of sent once more by the user's next "Connect"
            }

            throw new LoginRefusedBeforeException(refused);
        }
    }

    /// <summary>The user connects, or entered the password: the next login with it may be tried.</summary>
    public void AllowLogin(ConnectionProfile profile, string password)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _refusedLogins.TryRemove(LoginOf(profile, password), out _);
    }

    /// <summary>
    /// A login nobody asked for – connecting by itself, or a new explorer session in place of a silent one: after a loss all connections to an
    /// account start in the same moment, each with a login of its own before the first was refused. So one goes ahead and the others wait for it
    /// (decision of the user, 2027-01-02). If it worked they go side by side; if nothing answered they fail alike, without waiting for the same
    /// silence once more – each of them would try the old password as soon as the VPN is up; otherwise the next one goes ahead.
    /// </summary>
    /// <param name="current">The profile and password to log in with, read anew after each wait: both may have changed meanwhile.</param>
    /// <param name="open">Opens the session, in attempts of its own.</param>
    /// <param name="waiting">Called once, when it begins to wait for others.</param>
    /// <returns>The session, with what it was opened with.</returns>
    /// <exception cref="LoginRefusedBeforeException">The login was refused before, also while it waited; no login was tried.</exception>
    public async Task<(IDatabaseConnection Session, ConnectionProfile Profile, string Password)> LogInInTurnAsync(
        Func<(ConnectionProfile Profile, string Password)> current, Func<ConnectionProfile, string, Task<IDatabaseConnection>> open, Action? waiting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(open);
        Login? worked = null;
        while (true)
        {
            var (profile, password) = current();
            var login = LoginOf(profile, password);
            if (worked == login)
            {
                RequireLoginAllowed(profile, password);
                return (await open(profile, password), profile, password);
            }

            TaskCompletionSource<FirstLogin>? mine = null;
            Task<FirstLogin>? ahead = null;
            lock (_firstLogins)
            {
                if (_firstLogins.TryGetValue(login, out var running))
                {
                    ahead = running.Task;
                }
                else
                {
                    _firstLogins[login] = mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            if (mine is not null)
            {
                return (await GoAheadAsync(login, mine, profile, password, open), profile, password);
            }

            waiting?.Invoke();
            waiting = null; // once, however often others go first
            var first = await ahead!.WaitAsync(cancellationToken);
            if (first.Unreachable is { } error)
            {
                ExceptionDispatchInfo.Throw(error);
            }

            worked = first.Worked ? login : null;
        }
    }

    private async Task<IDatabaseConnection> GoAheadAsync(
        Login login, TaskCompletionSource<FirstLogin> mine, ConnectionProfile profile, string password, Func<ConnectionProfile, string, Task<IDatabaseConnection>> open)
    {
        var ended = default(FirstLogin);
        try
        {
            RequireLoginAllowed(profile, password); // not before it is its turn: the one before may have been refused just now
            var session = await open(profile, password);
            ended = new(Worked: true, null);
            return session;
        }
        catch (DatabaseException ex) when (ReconnectPolicy.IsUnreachable(ex))
        {
            ended = new(Worked: false, ex);
            throw;
        }
        finally
        {
            lock (_firstLogins)
            {
                _firstLogins.Remove(login);
            }

            mine.TrySetResult(ended);
        }
    }

    /// <summary>
    /// Adds or replaces several profiles in one write (WP-35, import): one <see cref="Changed"/>, and nothing is saved if one
    /// is invalid. Passwords are left as they are.
    /// </summary>
    /// <param name="templates"><see cref="ConnectionChanges.Templates"/></param>
    /// <param name="environments"><see cref="ConnectionChanges.Environments"/></param>
    public Task SaveManyAsync(
        IReadOnlyList<ConnectionProfile> profiles, CancellationToken cancellationToken, IReadOnlyList<ConnectionEnvironment>? environments = null,
        IReadOnlyList<ConnectionProfile>? templates = null) =>
        SaveManyAsync((_, _) => new ConnectionChanges(profiles, environments, templates), cancellationToken);

    /// <summary>
    /// As above, worked out from the connections and environments as they are when this write's turn comes: profiles made from an
    /// earlier list put back what was changed since – a release for agents taken back in another window (deep review 3.84.0
    /// outside-input, OI1).
    /// </summary>
    /// <param name="change">What to save; null saves nothing.</param>
    /// <returns>Whether something was saved.</returns>
    public async Task<bool> SaveManyAsync(
        Func<IReadOnlyList<ConnectionProfile>, ConnectionEnvironments, ConnectionChanges?> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var saved = false;
        await WriteAsync(async () =>
        {
            if (change(_profiles, _environments) is { } changes)
            {
                await SaveChangesAsync(changes, cancellationToken);
                saved = true;
            }
        }, cancellationToken);
        if (saved)
        {
            Changed?.Invoke();
        }

        return saved;
    }

    private async Task SaveChangesAsync(ConnectionChanges changes, CancellationToken cancellationToken)
    {
        var profiles = changes.Profiles;
        var templates = changes.Templates ?? [];
        foreach (var (profile, template) in profiles.Select(p => (p, false)).Concat(templates.Select(t => (t, true))))
        {
            // What a connection was saved with before a rule was there does not keep others from being saved: renaming its group failed
            // for all of them (R26). The dialog and the import refuse it on their own.
            var saved = (template ? _templates : _profiles).FirstOrDefault(p => p.Id == profile.Id);
            var errors = ConnectionProfileValidator.Validate(profile, template)
                .Where(e => saved is null || !ConnectionProfileValidator.SameField(e.Key, saved, profile)).ToDictionary();
            if (errors.Count > 0)
            {
                // No parameter name: the message is shown as it is (the import validates first, this is the last guard).
                throw new ArgumentException($"{profile.Name}: {string.Join(" ", errors.Values)}");
            }
        }

        var ids = profiles.Select(p => p.Id).ToHashSet();
        var templateIds = templates.Select(t => t.Id).ToHashSet();
        if (ids.Count != profiles.Count || templateIds.Count != templates.Count || ids.Overlaps(templateIds))
        {
            // Two profiles with one id ended up twice in the file; editing one later dropped the other (WP-35 review).
            throw new ArgumentException("The same connection id is saved twice.");
        }

        RefuseWithoutFile();
        RefuseIdsOfTheOtherList(ids, templateIds);
        var list = _environments.With(changes.Environments ?? []);
        var updated = _profiles.Where(p => !ids.Contains(p.Id)).Concat(profiles.Select(p => p.WithVisibleNames())).ToList();
        var updatedTemplates = _templates.Where(t => !templateIds.Contains(t.Id)).Concat(templates.Select(t => t.WithVisibleNames())).ToList();
        await SaveFileAsync(updated, list, updatedTemplates, cancellationToken);

        _environments = list;
        _profiles = Sort(updated);
        _templates = Sort(updatedTemplates);
    }

    /// <summary>Adds or replaces a connection template (WP-116); it has no user and no password.</summary>
    /// <exception cref="ArgumentException">The template is not valid; the message says why.</exception>
    /// <param name="edit">As for a connection.</param>
    public async Task SaveTemplateAsync(ConnectionProfile template, CancellationToken cancellationToken, ConnectionEdit? edit = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        var errors = ConnectionProfileValidator.Validate(template, template: true);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.Values), nameof(template));
        }

        await WriteAsync(async () =>
        {
            RefuseWithoutFile();
            RefuseIdsOfTheOtherList(new HashSet<Guid>(), new HashSet<Guid> { template.Id });
            var before = _templates.FirstOrDefault(t => t.Id == template.Id);
            RefuseLostProduction(template, before);
            var edited = edit is not null && before is not null ? Merged(edit, template, before, template: true) : template;
            var saved = (edited with { User = "", TemplateId = null }).WithVisibleNames().In(_environments);
            var updated = _templates.Where(t => t.Id != template.Id).Append(saved).ToList();
            // Protection the template gains reaches the connections made from it in the same write (review WP-116). Open
            // sessions keep the old one until they connect again: the caller offers that (ConnectionTemplates.ToReconnect).
            var profiles = _profiles.Select(p => p.TemplateId == template.Id ? ConnectionTemplates.Protected(p, before, saved) : p).ToList();
            await SaveFileAsync(profiles, _environments, updated, cancellationToken);
            _templates = Sort(updated);
            _profiles = Sort(profiles);
        }, cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>
    /// Deletes a connection template (WP-116). The connections made from it stay, as ordinary connections – their link to it is
    /// dropped in the same write.
    /// </summary>
    public async Task DeleteTemplateAsync(Guid templateId, CancellationToken cancellationToken)
    {
        await WriteAsync(async () =>
        {
            RefuseWithoutFile();
            var templates = _templates.Where(t => t.Id != templateId).ToList();
            var profiles = _profiles.Select(p => p.TemplateId == templateId ? p with { TemplateId = null } : p).ToList();
            await SaveFileAsync(profiles, _environments, templates, cancellationToken);
            _templates = templates;
            _profiles = profiles;
        }, cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>
    /// The connection for <paramref name="user"/> with the template (WP-116): the one there is
    /// (<see cref="ConnectionTemplates.ExistingFor"/>), else a new one made from it (<see cref="ConnectionTemplates.Derive"/>) and
    /// saved – worked out when its turn comes, so two quick clicks make one. Passwords are left as they are.
    /// </summary>
    /// <returns>The connection; null if the template is gone.</returns>
    /// <exception cref="ArgumentException">No user, or the new connection is not valid.</exception>
    public async Task<ConnectionProfile?> DeriveAsync(Guid templateId, string user, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(user))
        {
            throw new ArgumentException(ConnectionText.UserMissing, nameof(user));
        }

        ConnectionProfile? result = null;
        var added = false;
        await WriteAsync(async () =>
        {
            if (_templates.FirstOrDefault(t => t.Id == templateId) is not { } template)
            {
                return;
            }

            if (ConnectionTemplates.ExistingFor(_profiles, template, user) is { } existing)
            {
                result = existing;
                return;
            }

            var derived = ConnectionTemplates.Derive(template, user, Guid.NewGuid());
            if (ConnectionProfileValidator.Validate(derived) is { Count: > 0 } errors)
            {
                throw new ArgumentException(string.Join(" ", errors.Values), nameof(user));
            }

            RefuseWithoutFile();
            var updated = _profiles.Append(derived).ToList();
            await SaveFileAsync(updated, _environments, _templates, cancellationToken);
            _profiles = Sort(updated);
            result = _profiles.First(p => p.Id == derived.Id);
            added = true;
        }, cancellationToken);
        if (added)
        {
            Changed?.Invoke();
        }

        return result;
    }

    /// <summary>
    /// Adds or replaces the profile. <paramref name="newPassword"/> null keeps the stored password. A saved profile keeps its
    /// stored <see cref="ConnectionProfile.CodeSolution"/>: only <see cref="SetCodeSolutionAsync"/> changes it, and a copy read
    /// before that (the connection dialog) would set it back.
    /// </summary>
    /// <param name="edit">For an edit that took a while: what was changed elsewhere since stays. Null: every field is written.</param>
    public async Task SaveAsync(ConnectionProfile profile, string? newPassword, CancellationToken cancellationToken, ConnectionEdit? edit = null)
    {
        var errors = ConnectionProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.Values), nameof(profile));
        }

        // Onto the connection as it is when this write's turn comes, not as the caller read it.
        await WriteAsync(
            () =>
            {
                var stored = _profiles.FirstOrDefault(p => p.Id == profile.Id);
                RefuseLostProduction(profile, stored);
                return SaveCoreAsync(
                    stored is not null
                        ? (edit is null ? profile : Merged(edit, profile, stored, template: false, newPassword is not null)) with { CodeSolution = stored.CodeSolution }
                        : profile,
                    newPassword,
                    cancellationToken);
            },
            cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>Its environment was production when the user chose it, and is not in the list any more: refused, also for a new connection.</summary>
    /// <exception cref="ConnectionChangedException"/>
    private void RefuseLostProduction(ConnectionProfile chosen, ConnectionProfile? stored)
    {
        // With a name: one of the user's own that was looked up. A profile nobody resolved counts as production, too.
        if (chosen.Environment is { IsProduction: true, Name: not null } && !chosen.In(_environments).IsProduction)
        {
            throw new ConnectionChangedException(ConnectionText.ChangedElsewhere, stored);
        }
    }

    /// <exception cref="ConnectionChangedException">Another window changed what protects the connection, and so does this edit.</exception>
    /// <exception cref="ArgumentException">Both changes together make no valid connection.</exception>
    private static ConnectionProfile Merged(ConnectionEdit edit, ConnectionProfile edited, ConnectionProfile stored, bool template, bool newPassword = false)
    {
        var merged = edit.Onto(edited, stored, newPassword) ?? throw new ConnectionChangedException(ConnectionText.ChangedElsewhere, stored);
        return ConnectionProfileValidator.Validate(merged, template) is { Count: > 0 } errors
            ? throw new ArgumentException(string.Join(" ", errors.Values), nameof(edited))
            : merged;
    }

    private async Task SaveCoreAsync(ConnectionProfile profile, string? newPassword, CancellationToken cancellationToken)
    {
        RefuseWithoutFile();
        RefuseIdsOfTheOtherList(new HashSet<Guid> { profile.Id }, new HashSet<Guid>());
        profile = profile.WithVisibleNames(); // pasted into the dialog: at once, not from the next start on (code review R14, 10)
        var updated = _profiles.Where(p => p.Id != profile.Id).Append(profile).ToList();
        await SaveFileAsync(updated, _environments, _templates, cancellationToken);

        if (newPassword is not null)
        {
            secrets.SetPassword(profile.Id, newPassword);
            _sessionPasswords.TryRemove(profile.Id, out _);
            AllowLogin(profile, newPassword);
        }

        _profiles = Sort(updated);
    }

    /// <summary>Changes one profile as it is when its turn comes (not as read before the wait); one that is gone is left alone.</summary>
    private async Task UpdateOneAsync(Guid profileId, Func<ConnectionProfile, ConnectionProfile?> change, CancellationToken cancellationToken)
    {
        var changed = false;
        await WriteAsync(async () =>
        {
            if (_profiles.FirstOrDefault(p => p.Id == profileId) is { } profile && change(profile) is { } updated)
            {
                await SaveCoreAsync(updated, null, cancellationToken);
                changed = true;
            }
        }, cancellationToken);
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private async Task WriteAsync(Func<Task> write, CancellationToken cancellationToken)
    {
        await _writes.WaitAsync(cancellationToken);
        try
        {
            await write();
        }
        finally
        {
            _writes.Release();
        }
    }

    /// <summary>Remembers where a DDL script of this connection was saved (WP-23); a profile that is gone is left alone.</summary>
    public Task SetScriptFolderAsync(Guid profileId, string folder, CancellationToken cancellationToken) =>
        UpdateOneAsync(profileId, p => p.ScriptFolder == folder ? null : p with { ScriptFolder = folder }, cancellationToken);

    /// <summary>Puts the connection into a group (null: none); one that is gone is left alone.</summary>
    public Task SetGroupAsync(Guid profileId, string? group, CancellationToken cancellationToken) =>
        UpdateOneAsync(profileId, p => p.Group == group ? null : p with { Group = group }, cancellationToken);

    /// <summary>Remembers the environment the user's app starts with for this database (WP-33); a profile that is gone is left alone.</summary>
    public Task SetAppEnvironmentAsync(Guid profileId, string environment, CancellationToken cancellationToken) =>
        UpdateOneAsync(profileId, p => p.AppEnvironment == environment ? null : p with { AppEnvironment = environment }, cancellationToken);

    /// <summary>Remembers the solution of the code usage index (WP-40); a profile that is gone is left alone.</summary>
    public Task SetCodeSolutionAsync(Guid profileId, string? solution, CancellationToken cancellationToken) =>
        UpdateOneAsync(profileId, p => p.CodeSolution == solution ? null : p with { CodeSolution = solution }, cancellationToken);

    public async Task DeleteAsync(Guid profileId, CancellationToken cancellationToken)
    {
        await WriteAsync(async () =>
        {
            RefuseWithoutFile();
            var updated = _profiles.Where(p => p.Id != profileId).ToList();
            await SaveFileAsync(updated, _environments, _templates, cancellationToken);
            secrets.DeletePassword(profileId);
            _sessionPasswords.TryRemove(profileId, out _);

            _profiles = updated;
        }, cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>The whole file: connections, environments and templates – a write never drops one of them.</summary>
    private Task SaveFileAsync(
        IReadOnlyList<ConnectionProfile> profiles, ConnectionEnvironments environments, IReadOnlyList<ConnectionProfile> templates,
        CancellationToken cancellationToken) =>
        store.SaveAsync(new ConnectionsFile(profiles, environments.All, templates), cancellationToken);

    /// <summary>
    /// A connection is never a template and the other way round (WP-116): a template among the connections would be connected
    /// with no user – and picked by everything that lists connections.
    /// </summary>
    private void RefuseIdsOfTheOtherList(IReadOnlySet<Guid> profileIds, IReadOnlySet<Guid> templateIds)
    {
        if (_templates.Any(t => profileIds.Contains(t.Id)) || _profiles.Any(p => templateIds.Contains(p.Id)))
        {
            throw new ArgumentException(ConnectionText.TemplateIdShared);
        }
    }

    /// <summary>
    /// A file that could not be read is never written (R4a): the list is empty then, and the first new connection replaced
    /// the file – every connection in it was lost.
    /// </summary>
    /// <exception cref="IOException">The file could not be read at start.</exception>
    private void RefuseWithoutFile()
    {
        if (LoadError is not null)
        {
            throw new IOException(ConnectionText.FileUnreadableNotSaved);
        }
    }

    /// <summary>
    /// Saves the user's list of environments (WP-103) and resolves every connection in it. Refused while a connection uses an
    /// environment the list leaves out, without <see cref="ConnectionKind.Other"/> or with a name missing or twice
    /// (<see cref="ConnectionEnvironments.Problems"/>). Taking a production flag away is the dialog's question
    /// (<see cref="ConnectionEnvironments.LoseProtection"/>); open sessions keep theirs until connected again.
    /// </summary>
    /// <exception cref="ArgumentException">The list cannot be saved; the message says why.</exception>
    /// <exception cref="ConnectionChangedException">The list is no longer <paramref name="opened"/>; nothing was saved.</exception>
    /// <param name="opened">
    /// The list the dialog began with: another window may have marked an environment as production since, and the whole list is
    /// written. Null: not asked.
    /// </param>
    /// <param name="named">
    /// The connections the user was told about: one more that would lose its protection, moved there by another window just before this
    /// write's turn came, refuses it as a changed list does. Null: not asked.
    /// </param>
    public async Task SaveEnvironmentsAsync(
        IReadOnlyList<ConnectionEnvironment> environments, CancellationToken cancellationToken, IReadOnlyList<ConnectionEnvironment>? opened = null,
        IReadOnlySet<Guid>? named = null)
    {
        ArgumentNullException.ThrowIfNull(environments);
        await WriteAsync(async () =>
        {
            if (opened is not null && !_environments.All.SequenceEqual(opened))
            {
                throw new ConnectionChangedException(ConnectionText.EnvironmentsChangedElsewhere);
            }

            var problems = ConnectionEnvironments.Problems(environments, _profiles.Concat(_templates).Select(p => p.Kind));
            if (problems.Count > 0)
            {
                throw new ArgumentException(string.Join(" ", problems));
            }

            RefuseWithoutFile();
            var list = ConnectionEnvironments.From(environments);
            if (named is not null && _environments.LoseProtection(list, _profiles.Concat(_templates)).Any(p => !named.Contains(p.Id)))
            {
                throw new ConnectionChangedException(ConnectionText.EnvironmentsChangedElsewhere);
            }

            await SaveFileAsync(_profiles, list, _templates, cancellationToken);

            _environments = list;
            _profiles = Sort(_profiles);
            _templates = Sort(_templates);
        }, cancellationToken);
        Changed?.Invoke();
    }

    /// <summary>Sorted by name, each resolved in the current list of environments.</summary>
    private List<ConnectionProfile> Sort(IEnumerable<ConnectionProfile> profiles) =>
        profiles.Select(p => p.In(_environments)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}
