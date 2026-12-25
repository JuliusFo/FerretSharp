using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.ClrModel;

/// <summary>The LINQ console of a linked project: translates C# into the SQL EF would send (ADR 0011).</summary>
public interface ILinqConsole : IAsyncDisposable
{
    /// <summary>The build the host loaded (a newer build needs a new console).</summary>
    BuildOutput Output { get; }

    /// <summary>False once the host has exited or stopped answering.</summary>
    bool IsAlive { get; }

    /// <summary>Compiles and runs the code in the host; nothing reaches the database.</summary>
    /// <exception cref="ClrModelException">The host did not answer in time or has died (it is then stopped).</exception>
    Task<LinqRunResult> RunAsync(string code, string variables, CancellationToken cancellationToken);

    /// <summary>Completion items at the cursor (WP-19): members after a dot, otherwise variables, types and keywords.</summary>
    /// <param name="section"><see cref="LinqProtocol.CodeSection"/> or <see cref="LinqProtocol.VariablesSection"/>: where the cursor is.</param>
    /// <param name="offset">The cursor in that section's text.</param>
    /// <exception cref="ClrModelException">The host did not answer in time or has died (it is then stopped).</exception>
    Task<IReadOnlyList<LinqCompletionItem>> CompleteAsync(string code, string variables, string section, int offset, CancellationToken cancellationToken);
}

/// <summary>
/// FerretSharp.ModelHost running as LINQ console: started once per linked project, it keeps the project and its model
/// loaded. Requests go one at a time as JSON lines over a named pipe; the host's stdout only carries progress lines.
/// </summary>
public sealed class LinqConsoleHost : ILinqConsole
{
    /// <summary>The host gives up on a run after 30 s itself; this covers code that never returns.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(45);

    private readonly Process _process;
    private readonly NamedPipeServerStream _pipe;
    private StreamReader _reader = StreamReader.Null;
    private StreamWriter _writer = StreamWriter.Null;
    private readonly DirectoryInfo _work;
    private readonly string _workRoot;
    private readonly IDisposable? _lease;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _errors;
    private readonly TimeSpan _runTimeout;
    private readonly TimeSpan _completeTimeout;
    private int _nextId;
    private bool _dead;

    /// <summary>The host has loaded the project and reads requests.</summary>
    private bool _ready;
    private int _disposed;

    private LinqConsoleHost(
        Process process, NamedPipeServerStream pipe, DirectoryInfo work, string workRoot, IDisposable? lease, BuildOutput output, StringBuilder errors, TimeSpan runTimeout,
        TimeSpan completeTimeout)
    {
        _workRoot = workRoot;
        _runTimeout = runTimeout;
        _completeTimeout = completeTimeout;
        _process = process;
        _pipe = pipe;
        _work = work;
        _lease = lease;
        _errors = errors;
        Output = output;
    }

    public BuildOutput Output { get; }

    public bool IsAlive => !_dead && !_process.HasExited;

    /// <param name="arguments">The <c>dotnet exec</c> arguments with <c>--console &lt;pipe&gt;</c>.</param>
    /// <param name="work">Temporary folder (runtimeconfig); deleted when the console ends.</param>
    /// <param name="lease">The copy of the build output the host runs from; released once the host has exited.</param>
    /// <param name="startTimeout">Loading the project and building its model must finish within this.</param>
    /// <param name="runTimeout">A run that does not answer within this is given up (<see cref="RunTimeout"/>; shorter in tests).</param>
    /// <param name="completeTimeout">The same for suggestions (<see cref="CompleteTimeout"/>; longer in tests, which run on a busy machine).</param>
    internal static async Task<LinqConsoleHost> StartAsync(
        IReadOnlyList<string> arguments, string workingDirectory, string pipeName, DirectoryInfo work, IDisposable? lease, BuildOutput output,
        TimeSpan startTimeout, TimeSpan runTimeout, IProgress<string>? progress, CancellationToken cancellationToken, string? workRoot = null,
        TimeSpan? completeTimeout = null)
    {
        // The folder the work folder is removed below (tests give a TestFolder: review 3.40.0, C9).
        var root = workRoot ?? ModelHostRunner.WorkRoot;
        // Only the own user may connect (R4a): with the default ACL another user of a terminal server could take the pipe
        // first and read the LINQ code and its variables.
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var errors = new StringBuilder();
        Process? process = null;
        try
        {
            progress?.Report(ClrModelText.StepStartHelper);
            process = DotNetCli.Start(arguments, workingDirectory, line =>
            {
                if (line.StartsWith(ModelHostResult.ProgressPrefix, StringComparison.Ordinal))
                {
                    progress?.Report(line[ModelHostResult.ProgressPrefix.Length..]);
                }
            }, line =>
            {
                lock (errors)
                {
                    if (errors.Length < 20_000)
                    {
                        errors.AppendLine(line);
                    }
                }
            });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(startTimeout);
            var host = new LinqConsoleHost(process, pipe, work, root, lease, output, errors, runTimeout, completeTimeout ?? CompleteTimeout);
            try
            {
                await ConnectedAsync(pipe, process, timeout.Token);
                // Only now: with AutoFlush, a writer flushes at once, and an unconnected pipe refuses that.
                host._reader = new StreamReader(pipe, new UTF8Encoding(false));
                host._writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                var ready = await host.ReadResponseAsync(0, timeout.Token);
                if (ready.Error is { } error)
                {
                    throw new ClrModelException(error.Kind, error.Message, error.Detail);
                }

                host._ready = true;
                return host;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // How it ended, before the host disposes the process (R4b, found by the fake-host tests: asked afterwards,
                // the process threw InvalidOperationException instead of this message, and the console stayed "starting").
                int? exitCode = process.HasExited ? process.ExitCode : null;
                await host.DisposeAsync();
                cancellationToken.ThrowIfCancellationRequested();
                throw new ClrModelException(ClrModelErrorKind.Timeout,
                    exitCode is { } code
                        ? TextFormat.Format(ClrModelText.HelperExitedAtStart, code)
                        : TextFormat.Format(ClrModelText.HelperStartTimeout, startTimeout.TotalSeconds),
                    host.ErrorOutput);
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }
        }
        catch when (process is null)
        {
            await pipe.DisposeAsync();
            lease?.Dispose();
            TryDelete(work, root);
            throw;
        }
    }

    /// <summary>Completion compiles the script once or twice: a few hundred milliseconds even for a large project.</summary>
    public static readonly TimeSpan CompleteTimeout = TimeSpan.FromSeconds(10);

    public async Task<LinqRunResult> RunAsync(string code, string variables, CancellationToken cancellationToken)
    {
        var response = await RequestAsync(new LinqRequest(LinqProtocol.Run, 0, code, variables), _runTimeout,
            TextFormat.Format(ClrModelText.RunTimeout, _runTimeout.TotalSeconds), cancellationToken);
        return response.Run ?? throw Failure(response);
    }

    public async Task<IReadOnlyList<LinqCompletionItem>> CompleteAsync(string code, string variables, string section, int offset, CancellationToken cancellationToken)
    {
        var response = await RequestAsync(new LinqRequest(LinqProtocol.Complete, 0, code, variables, section, offset), _completeTimeout,
            TextFormat.Format(ClrModelText.CompleteTimeout, _completeTimeout.TotalSeconds), cancellationToken);
        return response.Completion ?? throw Failure(response);
    }

    private static ClrModelException Failure(LinqResponse response) =>
        new(response.Error?.Kind ?? ClrModelErrorKind.HostFailed, response.Error?.Message ?? ClrModelText.NoAnswer, response.Error?.Detail);

    /// <summary>One request at a time; the id is assigned here.</summary>
    /// <param name="timeoutMessage">What the user reads if the host does not answer within <paramref name="timeout"/>.</param>
    private async Task<LinqResponse> RequestAsync(LinqRequest request, TimeSpan timeout, string timeoutMessage, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!IsAlive)
            {
                throw new ClrModelException(ClrModelErrorKind.HostFailed, ClrModelText.ConsoleNotRunning, ErrorOutput);
            }

            var id = ++_nextId;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await _writer.WriteLineAsync(JsonSerializer.Serialize(request with { Id = id }, LinqProtocol.JsonOptions).AsMemory(), limit.Token);
                return await ReadResponseAsync(id, limit.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException or ObjectDisposedException)
            {
                // The host may still be busy with the old request, or the pipe is out of step (an unreadable line): its
                // answers would no longer match. Start afresh. ObjectDisposedException: the console was disposed while the
                // request ran (connection closed, app ends – review 3.31.0, A25).
                Kill();
                cancellationToken.ThrowIfCancellationRequested();
                if (ex is not ObjectDisposedException)
                {
                    await EndedAsync(); // its error output comes on a thread of its own: read at once, "crashed" had no reason (review 3.83.0, C6)
                }

                throw new ClrModelException(ClrModelErrorKind.Timeout, ex switch
                {
                    IOException => ClrModelText.ConsoleCrashed,
                    JsonException => ClrModelText.ConsoleUnreadable,
                    ObjectDisposedException => ClrModelText.ConsoleNotRunning,
                    _ => timeoutMessage,
                }, ErrorOutput);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The host has ended and what it wrote is here, or a moment has passed.</summary>
    private async Task EndedAsync()
    {
        try
        {
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            // it does not end, or was disposed meanwhile: what is there has to do
        }
    }

    private string ErrorOutput
    {
        get
        {
            lock (_errors)
            {
                return _errors.ToString();
            }
        }
    }

    private async Task<LinqResponse> ReadResponseAsync(int id, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await _reader.ReadLineAsync(cancellationToken) ?? throw new IOException("The model host closed the pipe.");
            var response = JsonSerializer.Deserialize<LinqResponse>(line, LinqProtocol.JsonOptions);
            if (response?.Id == id)
            {
                return response;
            }
        }
    }

    private void Kill()
    {
        _dead = true;
        // The host has no child processes: no tree kill, which walks every process of the system and throws for each
        // protected one (under a debugger each of those exceptions froze the UI – after every console restart).
        DotNetCli.Kill(_process);
    }

    /// <summary>
    /// Waits until the host connects to the pipe – or ends: the wait for the pipe does not end with the process, a host that
    /// exits at start (crash, missing runtime, wrong project) was only reported after the start timeout (backlog,
    /// fix/robustness). <see cref="IOException"/> when it ended first; the caller reads its exit code.
    /// </summary>
    private static async Task ConnectedAsync(NamedPipeServerStream pipe, Process process, CancellationToken cancellationToken)
    {
        var connecting = pipe.WaitForConnectionAsync(cancellationToken);
        var exiting = process.WaitForExitAsync(cancellationToken); // also waits for the end of its output: stderr is complete
        // The one not awaited below ends later with an error (pipe or process disposed): observed, not an [ERR] in the log.
        Observe(connecting);
        Observe(exiting);
        if (await Task.WhenAny(connecting, exiting) == exiting && exiting.IsCompletedSuccessfully && !connecting.IsCompleted)
        {
            throw new IOException("The helper process ended before it connected.");
        }

        await connecting.WaitAsync(cancellationToken);
    }

    private static void Observe(Task task) =>
        task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return; // a second call found the process disposed: HasExited threw
        }

        // Asked to end only between two requests. During one the writer may still be busy: it refused the shutdown with an
        // InvalidOperationException, which escaped before the kill, and the process ran on (flaky test, 2026-12-25). A host at
        // work would not read it anyway – nor one still loading the project: cancelling a start, or a restart a newer build
        // supersedes, waited the two seconds for nothing (deep review 3.84.0 clr-model, MS10).
        var idle = _gate.Wait(0);
        try
        {
            if (idle && _ready && IsAlive)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _writer.WriteLineAsync(JsonSerializer.Serialize(new LinqRequest(LinqProtocol.Shutdown, 0), LinqProtocol.JsonOptions).AsMemory(), timeout.Token);
                await _process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // killed below
        }
        finally
        {
            Kill(); // whatever went wrong
            if (idle)
            {
                _gate.Release(); // whoever waits hears that the console is gone
            }
        }

        try
        {
            // The copy of the build output is reused for a later build: the host must have let go of its files first.
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            // does not end: the shadow copies into another slot while this one is still locked
        }

        _process.Dispose();
        await _pipe.DisposeAsync();

        // _gate stays: a request that runs right now releases it at its end (disposed, its Release threw ObjectDisposedException
        // past the caller's handling – A25). A SemaphoreSlim without its wait handle holds nothing to free.
        _lease?.Dispose();
        TryDelete(_work, _workRoot);
    }

    /// <summary>
    /// Removes a work folder of the host (only ever below <see cref="ModelHostRunner.WorkRoot"/>). A file still in use by a
    /// host being killed keeps it: removed on a later start (<see cref="ModelHostRunner.DeleteStaleWorkFolders"/>).
    /// </summary>
    internal static void TryDelete(DirectoryInfo directory, string? root = null) => SafeDelete.TryDirectoryBelow(root ?? ModelHostRunner.WorkRoot, directory.FullName);
}
