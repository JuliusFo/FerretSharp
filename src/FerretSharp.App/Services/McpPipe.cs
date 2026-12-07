using System.IO;
using System.IO.Pipes;
using FerretSharp.Core;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Settings;
using FerretSharp.Mcp;
using FerretSharp.UI.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FerretSharp.App.Services;

/// <summary>
/// The way an agent reaches FerretSharp's MCP server (WP-99, ADR 0058): the agent starts <c>FerretSharp.exe --mcp</c>, which
/// passes standard input and output on to a named pipe of the running instance of its data folder. The pipe is for the
/// current Windows user only (<see cref="PipeOptions.CurrentUserOnly"/> on both ends: the client also checks that the
/// server belongs to the user) – no port, no token. It exists only while the setting is on.
/// </summary>
internal static class McpPipe
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    public static string NameOf(AppPaths paths) => "FerretSharp.Mcp." + LinkPipe.HashOf(paths);

    /// <summary>
    /// The <c>--mcp</c> process: relays until either side ends. Exit code 1 if no FerretSharp with the server switched on runs
    /// for the data folder (the message goes to standard error, which the agent shows).
    /// </summary>
    public static int Relay(AppPaths paths)
    {
        using var pipe = new NamedPipeClientStream(".", NameOf(paths), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(ConnectTimeout);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                // No path: the agent passes this on to its model's provider (review WP-99).
                $"FerretSharp is not running for this data folder, its MCP server is off (Settings > Agents), or {McpPipeServer.MaxAgents} agents are already connected. Start FerretSharp and switch the server on.");
            return 1;
        }

        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var toApp = input.CopyToAsync(pipe);
        var toAgent = pipe.CopyToAsync(output);
        // The agent closing standard input ends the session; so does the window closing the pipe (setting off, FerretSharp ends).
        Task.WaitAny(toApp, toAgent);
        return 0;
    }
}

/// <summary>
/// Serves agents on <see cref="McpPipe"/> while <see cref="AppSettings.AgentServer"/> is on, at most <see cref="MaxAgents"/>
/// at once; switching it off ends every session.
/// </summary>
internal sealed class McpPipeServer(
    AppPaths paths, AppSettingsService settings, AgentToolbox toolbox, AgentCallLog log, ILoggerFactory loggers, ILogger<McpPipeServer> logger)
    : BackgroundService
{
    public const int MaxAgents = 4;

    /// <remarks>
    /// Never disposed (review 3.75.0, A17): a session still ending after the host's stop time ran out releases it from its
    /// <c>finally</c>, and a disposed one would throw there, unobserved. Without <c>AvailableWaitHandle</c> it holds nothing to free.
    /// </remarks>
    private readonly SemaphoreSlim _free = new(MaxAgents, MaxAgents);
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _on;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnSettingsChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var changed = Volatile.Read(ref _changed).Task;
                _on = settings.Current.AgentServer;
                if (!_on)
                {
                    await changed.WaitAsync(stoppingToken).ConfigureAwait(false);
                    continue;
                }

                using var on = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                logger.LogInformation("MCP server listening");
                var listening = ListenAsync(on.Token);
                // Off again: end the sessions and stop listening. The task is read before the setting: a change in between
                // completes it, else the loop would wait on the next one while the server stays on (review WP-99).
                while (true)
                {
                    var next = Volatile.Read(ref _changed).Task;
                    if (!settings.Current.AgentServer || stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    await next.WaitAsync(stoppingToken).ConfigureAwait(false);
                }

                await on.CancelAsync().ConfigureAwait(false);
                await listening.ConfigureAwait(false);
                logger.LogInformation("MCP server stopped");
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            settings.Changed -= OnSettingsChanged;
        }
    }

    private void OnSettingsChanged()
    {
        if (settings.Current.AgentServer != _on)
        {
            Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        List<Task> sessions = [];
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _free.WaitAsync(cancellationToken).ConfigureAwait(false);
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(McpPipe.NameOf(paths), PipeDirection.InOut, MaxAgents, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    if (pipe is not null)
                    {
                        await pipe.DisposeAsync().ConfigureAwait(false);
                    }

                    _free.Release();
                    throw;
                }

                failures = 0;
                sessions.RemoveAll(s => s.IsCompleted);
                sessions.Add(ServeAsync(pipe, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The name taken by another process: listen again after a while, warn once (as the link pipe, review 3.40.0, A27).
                failures++;
                if (failures == 1)
                {
                    logger.LogWarning(ex, "MCP pipe failed");
                }

                try
                {
                    await Task.Delay(LinkPipeRetry.Delay(failures), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        await Task.WhenAll(sessions).ConfigureAwait(false);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            await using (pipe)
            {
                await new FerretMcpServer(toolbox, log, loggers).RunAsync(pipe, pipe, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // the agent went away, or the server was switched off
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MCP session failed");
        }
        finally
        {
            _free.Release();
        }
    }
}
