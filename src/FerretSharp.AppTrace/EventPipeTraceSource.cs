using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Extensions.Logging;

namespace FerretSharp.AppTrace;

/// <summary>
/// Reads the EF Core events of a running app from outside (WP-33, ADR 0023): an EventPipe session on the app's
/// diagnostics port with the <c>DiagnosticSource</c> bridge, which serializes exactly the fields of
/// <see cref="EfEvents.PayloadSpecs"/>. The app needs no change; the diagnostics port only serves processes of the same
/// user. A session costs the app little (spike: 9,000 queries, no measurable difference) and ends with it. Since WP-45 the
/// events carry their call stack, resolved to the app's code: <see cref="TraceLog"/> hands out the addresses, <see cref="StackReader"/>
/// names them; about 10 µs more per query (spike).
/// </summary>
public sealed class EventPipeTraceSource(ILogger<EventPipeTraceSource> logger) : IAppTraceSource
{
    private const string Provider = "Microsoft-Diagnostics-DiagnosticSource";

    /// <summary>The provider's id: the events of a live <see cref="TraceLog"/> do not carry its name.</summary>
    private static readonly Guid ProviderId = new("adb401e1-5296-51f8-c125-5fda75826144");

    private const string RuntimeProvider = "Microsoft-Windows-DotNETRuntime";
    private const long MethodKeywords = 0x8 | 0x10 | 0x20 | 0x20000; // loader, JIT, precompiled code, IL maps
    private const long EventsKeyword = 0x2;
    private const long IgnoreShortCutKeywords = 0x800; // the built-in EF shortcut would add fields of its own

    /// <summary>Buffer of the session in the app; when FerretSharp reads too slowly, the app drops events, it never waits.</summary>
    private const int BufferMegabytes = 64;

    /// <summary>How long ending a trace waits for the app's answer to the stop, and then for the reading to end.</summary>
    internal static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    /// <summary><see cref="StopTimeout"/>; shorter in a test of the halted app (twice 3 s; review 3.54.0, C10).</summary>
    internal TimeSpan StopAfter { get; init; } = StopTimeout;

    /// <summary>How long attaching waits for the app's answer (a running app answers within milliseconds).</summary>
    internal static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long the app may take to list its compiled methods (decided with the user: as long as attaching); shorter in a test.</summary>
    internal TimeSpan MethodsTimeout { get; init; } = AttachTimeout;

    /// <summary>For a test: called right before the app is asked for its compiled methods (to halt it there).</summary>
    internal Action? AskingForMethods { get; init; }

    /// <summary>Distinct call stacks kept before starting over; fewer in a test.</summary>
    internal int MaxStacks { get; init; } = 5_000;

    /// <summary>By process: the end of its last session – for an attach or a stop given up on, as soon as the app answers.</summary>
    private readonly ConcurrentDictionary<int, Task> _givenUp = new();

    public IReadOnlyList<TraceableProcess> ListProcesses()
    {
        var own = Environment.ProcessId;
        var processes = new List<TraceableProcess>();
        foreach (var id in DiagnosticsClient.GetPublishedProcesses().Where(id => id != own))
        {
            try
            {
                using var process = Process.GetProcessById(id);
                var commandLine = ProcessCommandLine.Read(id);
                processes.Add(new TraceableProcess(id, TraceableProcess.NameOf(process.ProcessName, commandLine), commandLine, StartTime(process)));
            }
            catch (ArgumentException)
            {
                // ended meanwhile
            }
            catch (InvalidOperationException)
            {
                // ended meanwhile
            }
        }

        return [.. processes.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)];
    }

    public async IAsyncEnumerable<EfEvent> AttachAsync(int processId, [EnumeratorCancellation] CancellationToken ct)
    {
        // Starting the session and reading the stream header are commands to the app's diagnostics server, which does not
        // answer while the app is halted at a breakpoint: off the caller's thread, given up after a while and on cancel
        // (review 3.31.0, A24 – a detach or switch waited for the app to run again). What it answers later is stopped then.
        // A session given up on is ended first: its end takes the choice of events of a newer one with it, which then stays
        // silent (the same provider in both; found by the test of the halted app).
        var opening = Task.Run(async () =>
        {
            if (_givenUp.TryGetValue(processId, out var ending))
            {
                await ending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // however it ended, it is over
            }

            return Open(processId);
        }, CancellationToken.None);
        (EventPipeSession Session, TraceLogEventSource Source) opened;
        try
        {
            opened = await opening.WaitAsync(AttachTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _givenUp[processId] = opening.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    // The stream first: nobody reads it, so the app would wait to write into it, answer neither the stop nor
                    // any later attach (found in the code review of WP-45, reproduced).
                    CloseStream(t.Result.Session, processId);
                    Stop(t.Result.Session, processId);
                    DisposeQuietly(t.Result.Source, processId);
                    DisposeQuietly(t.Result.Session, processId);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new RefusedException(TextFormat.Format(AppTraceText.NotAnswering, AppName(processId), processId), ex);
        }

        var (session, source) = opened;
        var events = Channel.CreateUnbounded<EfEvent>(new UnboundedChannelOptions { SingleReader = true });

        var resolver = new StackResolver(ex => logger.LogWarning(ex, "Resolving a call stack failed"));
        var stacks = new StackReader(resolver, MaxStacks);
        stacks.Follow(source);
        source.AllEvents += e =>
        {
            if (e.ProviderGuid == ProviderId && BridgePayload.Read(e.EventData(), new DateTimeOffset(e.TimeStamp), name => HasCaller(name) ? stacks.StackOf(e, source.TraceLog) : null) is { } efEvent)
            {
                events.Writer.TryWrite(efEvent);
            }
        };

        // In the background: statements show at once, their places as soon as the app has listed its methods (decided with
        // the user). Started after the trace, so no method compiled in between is missed.
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var methods = Task.Run(async () =>
        {
            AskingForMethods?.Invoke();
            var read = await MethodRundown.ReadAsync(processId, resolver, MethodsTimeout, logger, ending.Token);
            resolver.Ready(read);
            events.Writer.TryWrite(new EfEvent(read ? EfEvents.MethodsRead : EfEvents.MethodsMissing, NoFields, DateTimeOffset.Now));
        }, CancellationToken.None);

        // TraceEvent reads on its own thread until the stream ends: the app ended, or the session was stopped.
        var reading = Task.Run(() =>
        {
            try
            {
                source.Process();
                Complete(null);
            }
            catch (Exception ex)
            {
                // An app that is killed (stop debugging) cuts the stream mid-block: TraceEvent then fails with "Read past
                // end of stream". That is the app's end, not an error.
                var ended = ct.IsCancellationRequested || HasEnded(processId);
                if (ended)
                {
                    logger.LogDebug(ex, "Trace of process {ProcessId} ended with the app", processId);
                }

                Complete(ended ? null : ex);
            }

            // The listing of the methods ends with the app too: what it says still belongs to the recording.
            void Complete(Exception? error)
            {
                methods.Wait(StopAfter);
                events.Writer.TryComplete(error);
            }
        }, CancellationToken.None);
        // Stopping is a command to the app's diagnostics server: started once, on the cancellation or in the cleanup below.
        Task? stopping = null;
        var stopLock = new Lock();
        Task StopOnce()
        {
            lock (stopLock)
            {
                return stopping ??= Task.Run(() => Stop(session, processId));
            }
        }

        using var stop = ct.Register(() => StopOnce());
        try
        {
            var reader = events.Reader;
            while (true)
            {
                try
                {
                    if (!await reader.WaitToReadAsync(ct))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }

                while (reader.TryRead(out var e))
                {
                    yield return e;
                }
            }
        }
        finally
        {
            await ending.CancelAsync();
            await CleanUpAsync(StopOnce(), reading, source, session, processId);
            await methods; // given up on by the cancellation
            resolver.Dispose();
        }
    }

    /// <summary>
    /// Ends a trace whatever happens: waits a moment for the stop; if it does not come back (an app halted at a breakpoint
    /// does not answer until it runs again), closes the stream itself, so the reading thread ends and no events pile up.
    /// The session is disposed once the stop has come back – in the background, nothing waits for it.
    /// </summary>
    private async Task CleanUpAsync(Task stopping, Task reading, TraceLogEventSource source, EventPipeSession session, int processId)
    {
        if (await Task.WhenAny(stopping, Task.Delay(StopAfter)) != stopping)
        {
            logger.LogInformation("Stopping the trace of process {ProcessId} takes long (halted?); closing the stream", processId);
            CloseStream(session, processId);
        }

        if (await Task.WhenAny(reading, Task.Delay(StopAfter)) != reading)
        {
            logger.LogWarning("The trace of process {ProcessId} did not end its reading", processId);
        }

        DisposeQuietly(source, processId);
        _givenUp[processId] = stopping.ContinueWith(_ => DisposeQuietly(session, processId), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void CloseStream(EventPipeSession session, int processId)
    {
        try
        {
            session.EventStream.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Closing the stream of process {ProcessId} failed", processId);
        }
    }

    private void DisposeQuietly(IDisposable sessionOrSource, int processId)
    {
        try
        {
            sessionOrSource.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Disposing the {Type} of process {ProcessId} failed", sessionOrSource.GetType().Name, processId);
        }
    }

    /// <summary>The session and its event source (which reads the stream header).</summary>
    private (EventPipeSession Session, TraceLogEventSource Source) Open(int processId)
    {
        var session = Start(processId);
        try
        {
            // Without TraceLog's own listing of the methods: it waits for a first event without a limit, and it keeps the IL
            // maps to itself (spike of WP-45).
            return (session, TraceLog.CreateFromEventPipeSession(session, TraceLog.EventPipeRundownConfiguration.None()));
        }
        catch (Exception ex)
        {
            CloseStream(session, processId); // nobody reads it
            DisposeQuietly(session, processId);
            if (HasEnded(processId))
            {
                throw new RefusedException(TextFormat.Format(AppTraceText.ProcessGone, AppName(processId), processId), ex);
            }

            throw;
        }
    }

    private EventPipeSession Start(int processId)
    {
        var name = AppName(processId);
        var providers = new[]
        {
            new EventPipeProvider(Provider, EventLevel.Verbose, EventsKeyword | IgnoreShortCutKeywords,
                new Dictionary<string, string> { ["FilterAndPayloadSpecs"] = EfEvents.PayloadSpecs }),
            new EventPipeProvider(RuntimeProvider, EventLevel.Verbose, MethodKeywords),
        };
        try
        {
            return new DiagnosticsClient(processId).StartEventPipeSession(providers, requestRundown: false, circularBufferMB: BufferMegabytes);
        }
        catch (ServerNotAvailableException ex) when (!IsRunning(processId))
        {
            throw new RefusedException(TextFormat.Format(AppTraceText.ProcessGone, name, processId), ex);
        }
        catch (Exception ex) when (ex is ServerNotAvailableException or ServerErrorException or UnauthorizedAccessException or UnsupportedCommandException)
        {
            logger.LogWarning(ex, "Attaching to process {ProcessId} failed", processId);
            throw new RefusedException(TextFormat.Format(AppTraceText.NoDiagnostics, name, processId, ex.Message), ex);
        }
    }

    /// <summary>Ends the session; the app may have ended already, then there is nothing to stop. Never throws.</summary>
    private void Stop(EventPipeSession session, int processId)
    {
        try
        {
            session.Stop();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Stopping the trace of process {ProcessId} failed (ended or not answering)", processId);
        }
    }

    /// <summary>The events whose stack says who sent a command (<see cref="StatementRecording"/>); the others' is not read.</summary>
    private static bool HasCaller(string eventName) => eventName is EfEvents.CommandExecuting or EfEvents.ConnectionOpening or EfEvents.SaveChangesStarting;

    private static readonly Dictionary<string, string> NoFields = [];

    private static string AppName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return TraceableProcess.NameOf(process.ProcessName, ProcessCommandLine.Read(processId));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return "?";
        }
    }

    /// <summary>
    /// The process has ended – waiting a moment for it: a killed app closes its end of the pipe slightly before the process
    /// counts as exited (review of WP-33).
    /// </summary>
    private static bool HasEnded(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.WaitForExit(500);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static DateTimeOffset? StartTime(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
