using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// Logs the steps of connecting one connection (opening the session, the schema queries, the workspaces): a connect that
/// seems to hang shows in the log where it stands, and the durations of all steps follow when it has ended. Created and
/// disposed with the connection's scope, like <see cref="ClrActivityLog"/>.
/// </summary>
public sealed class ConnectActivityLog : IDisposable
{
    private readonly ActiveConnection _active;
    private readonly ILogger _logger;
    private readonly string _connection;
    private readonly Lock _lock = new();
    private string? _step;
    private IReadOnlyList<LoadStep>? _logged;

    /// <param name="connection">The connection's name, in every line.</param>
    public ConnectActivityLog(ActiveConnection active, ILogger logger, string connection)
    {
        _active = active;
        _logger = logger;
        _connection = connection;
        _logged = active.Steps;
        _active.StepChanged += OnStepChanged;
        _active.SessionOpenEnded += OnSessionOpenEnded;
        _active.ExplorerGivenUp += OnExplorerGivenUp;
        _active.KeyNamedColumnsFailed += OnKeyNamedColumnsFailed;
        _active.CachedSchemaUnusable += OnCachedSchemaUnusable;
    }

    /// <summary>Review WP-87: type and place only, the message may name objects.</summary>
    private void OnCachedSchemaUnusable(Exception error) =>
        _logger.LogWarning("{Connection}: the schema as read last could not be shown ({Error} in {Method}); it is read from the database",
            _connection, error.GetType().Name, error.TargetSite?.Name);

    /// <summary>Review WP-87: the schema loaded without inferred relationships (code only: the message may name objects).</summary>
    private void OnKeyNamedColumnsFailed(DatabaseException error) =>
        _logger.LogWarning("{Connection}: the columns named like a key could not be read ({Code}); no inferred relationships until the schema is read again",
            _connection, error.ErrorCode ?? "took too long"); // only the explorer session's limit has no code

    /// <summary>WP-101: a call of the explorer session did not answer its cancel – over a silent VPN, or a server that hangs.</summary>
    private void OnExplorerGivenUp(bool byLimit) =>
        _logger.LogWarning("{Connection}: a read of the explorer session did not answer its cancel ({Cause}) within {Grace} s; the session was given up, the next read opens a new one",
            _connection, byLimit ? $"limit of {(int)SessionWaits.ExplorerCallLimit.TotalSeconds} s" : "cancelled", (int)SessionWaits.CancelGrace.TotalSeconds);

    /// <summary>On the thread pool: tells a hanging open from a UI thread that holds up the next step.</summary>
    private void OnSessionOpenEnded(SessionOpenOutcome outcome)
    {
        var blocking = outcome.Synchronous ? " (blocking the calling thread)" : "";
        if (outcome.Error is null)
        {
            _logger.LogInformation("{Connection}: session open after {Milliseconds} ms (attempt {Attempt}){Blocking}",
                _connection, (long)outcome.Took.TotalMilliseconds, outcome.Attempt, blocking);
        }
        else
        {
            _logger.LogInformation("{Connection}: opening the session ended without one after {Milliseconds} ms (attempt {Attempt}){Blocking}: {Error}",
                _connection, (long)outcome.Took.TotalMilliseconds, outcome.Attempt, blocking, outcome.Error);
        }
    }

    private void OnStepChanged()
    {
        var step = _active.Step;
        var steps = _active.Steps;
        lock (_lock)
        {
            if (step is not null)
            {
                if (step != _step)
                {
                    _step = step;
                    _logger.LogInformation("{Connection}: connecting – {Step}", _connection, step);
                }

                return;
            }

            _step = null;
            if (ReferenceEquals(steps, _logged))
            {
                return;
            }

            _logged = steps;
        }

        _logger.LogInformation("{Connection}: connect took {Total} ms – {Steps}; on the database: {Use}", _connection,
            (long)steps.Sum(s => s.Duration.TotalMilliseconds), DescribeSteps(steps), steps.Aggregate(DbUse.None, (sum, s) => sum + s.Db).Describe());
    }

    /// <summary>
    /// "Opening the session 812 ms (1 session opened), Reading tables 344 ms (2 statements, ~3 round trips, 412 rows)" – the
    /// steps of connecting or of loading the C# model with what each did on the database (WP-86).
    /// </summary>
    internal static string DescribeSteps(IEnumerable<LoadStep> steps) =>
        string.Join(", ", steps.Select(s => $"{s.Name} {(long)s.Duration.TotalMilliseconds} ms{(s.Db.IsEmpty ? "" : $" ({s.Db.Describe()})")}"));

    public void Dispose()
    {
        _active.StepChanged -= OnStepChanged;
        _active.SessionOpenEnded -= OnSessionOpenEnded;
        _active.ExplorerGivenUp -= OnExplorerGivenUp;
        _active.KeyNamedColumnsFailed -= OnKeyNamedColumnsFailed;
        _active.CachedSchemaUnusable -= OnCachedSchemaUnusable;
    }
}
