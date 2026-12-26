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

    /// <summary>How long ending a trace waits for the app's answer to the stop and for the reading to end.</summary>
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

    public async IAsyncEnumerable<EfEvent> AttachAsync(TraceableProcess process, [EnumeratorCancellation] CancellationToken ct)
    {
        var processId = process.Id;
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

            return await BlockingWork.Run(() => Open(process)).ConfigureAwait(false);
        }, CancellationToken.None);
        (EventPipeSession Session, TraceLogEventSource Source) opened;
        try
        {
            opened = await opening.WaitAsync(AttachTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _givenUp[processId] = opening.ContinueWith(t => t.IsCompletedSuccessfully
                ? BlockingWork.Run(() =>
                {
                    // Its stream is read meanwhile: left unread, the app waits to write into it and answers neither the stop nor
                    // any later attach (found in the code review of WP-45, reproduced). Not closed, see CleanUpAsync.
                    var draining = BlockingWork.Run(() => Drain(t.Result.Session));
                    Stop(t.Result.Session, processId);
                    draining.Wait(StopAfter); // ends with the session
                    DisposeQuietly(t.Result.Source, processId);
                    DisposeQuietly(t.Result.Session, processId);
                })
                : Task.CompletedTask, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new RefusedException(TextFormat.Format(AppTraceText.NotAnswering, process.Name, processId), ex);
        }

        var (session, source) = opened;
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = Channel.CreateUnbounded<EfEvent>(new UnboundedChannelOptions { SingleReader = true });

        var resolver = new StackResolver(ex => logger.LogWarning(ex, "Resolving a call stack failed"));
        var stacks = new StackReader(resolver, MaxStacks);
        stacks.Follow(source);
        source.AllEvents += e =>
        {
            if (!ending.IsCancellationRequested && e.ProviderGuid == ProviderId && BridgePayload.Read(e.EventData(), new DateTimeOffset(e.TimeStamp), name => HasCaller(name) ? stacks.StackOf(e, source.TraceLog) : null) is { } efEvent)
            {
                events.Writer.TryWrite(efEvent);
            }
        };

        // In the background: statements show at once, their places as soon as the app has listed its methods (decided with
        // the user). Started after the trace, so no method compiled in between is missed.
        var methods = Task.Run(async () =>
        {
            AskingForMethods?.Invoke();
            var read = await MethodRundown.ReadAsync(processId, resolver, MethodsTimeout, logger, ending.Token);
            resolver.Ready(read);
            events.Writer.TryWrite(new EfEvent(read ? EfEvents.MethodsRead : EfEvents.MethodsMissing, NoFields, DateTimeOffset.Now));
        }, CancellationToken.None);

        // TraceEvent reads on its own thread until the stream ends: the app ended, or the session was stopped.
        var reading = BlockingWork.Run(() =>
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
        });
        // Stopping is a command to the app's diagnostics server: started once, on the cancellation or in the cleanup below.
        Task? stopping = null;
        var stopLock = new Lock();
        Task StopOnce()
        {
            lock (stopLock)
            {
                return stopping ??= BlockingWork.Run(() => Stop(session, processId));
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
    /// does not answer until it runs again), the rest goes on in the background and nothing waits for it. The stream stays open and is
    /// read to its end, the events thrown away: closed, the app's runtime ended the session by itself some time after answering the
    /// stop, and took the choice of events of the next trace with it – that one stayed silent for good (now and then under Linux).
    /// </summary>
    private async Task CleanUpAsync(Task stopping, Task reading, TraceLogEventSource source, EventPipeSession session, int processId)
    {
        var ended = Task.WhenAll(stopping, reading); // neither fails
        if (await Task.WhenAny(ended, Task.Delay(StopAfter)) != ended)
        {
            logger.LogInformation("Stopping the trace of process {ProcessId} takes long (halted?); it ends once the process runs again", processId);
        }

        _givenUp[processId] = ended.ContinueWith(_ =>
        {
            DisposeQuietly(source, processId);
            DisposeQuietly(session, processId);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Reads the stream of a session nobody follows to its end.</summary>
    private static void Drain(EventPipeSession session)
    {
        try
        {
            session.EventStream.CopyTo(Stream.Null);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // the app ended
        }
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
    private (EventPipeSession Session, TraceLogEventSource Source) Open(TraceableProcess process)
    {
        var processId = process.Id;
        var session = Start(process);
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
                throw Gone(process, ex);
            }

            throw;
        }
    }

    private EventPipeSession Start(TraceableProcess process)
    {
        var processId = process.Id;
        if (IsAnother(process))
        {
            throw Gone(process, null);
        }

        var providers = new[]
        {
            new EventPipeProvider(Provider, EventLevel.Verbose, EventsKeyword | IgnoreShortCutKeywords,
                new Dictionary<string, string> { ["FilterAndPayloadSpecs"] = EfEvents.PayloadSpecs }),
            new EventPipeProvider(RuntimeProvider, EventLevel.Verbose, MethodKeywords),
        };
        try
        {
            return AppCommands.Run(processId, () =>
                new DiagnosticsClient(processId).StartEventPipeSession(providers, requestRundown: false, circularBufferMB: BufferMegabytes));
        }
        catch (ServerNotAvailableException ex) when (!IsRunning(processId))
        {
            throw Gone(process, ex);
        }
        catch (Exception ex) when (ex is ServerNotAvailableException or ServerErrorException or UnauthorizedAccessException or UnsupportedCommandException)
        {
            logger.LogWarning(ex, "Attaching to process {ProcessId} failed", processId);
            throw new RefusedException(TextFormat.Format(AppTraceText.NoDiagnostics, process.Name, processId, ex.Message), ex);
        }
    }

    /// <summary>
    /// Ends the session; the app may have ended already, then there is nothing to stop. Never throws. If the app lives but the stop
    /// did not get through (another tool holds the only connection it takes while halted), it cannot be sent again: the stream
    /// is closed, so the runtime ends the session by itself – else it ran on for good, and no later attach was answered (review
    /// 3.84.0 app statements, AS10, reproduced).
    /// </summary>
    private void Stop(EventPipeSession session, int processId)
    {
        try
        {
            AppCommands.Run(processId, session.Stop);
        }
        catch (Exception ex)
        {
            if (!IsRunning(processId))
            {
                logger.LogDebug(ex, "Stopping the trace of process {ProcessId} failed: it ended", processId);
                return;
            }

            logger.LogWarning(ex, "Stopping the trace of process {ProcessId} failed; closing its stream instead", processId);
            CloseStream(session, processId);
        }
    }

    /// <summary>The events whose stack says who sent a command (<see cref="StatementRecording"/>); the others' is not read.</summary>
    private static bool HasCaller(string eventName) => eventName is EfEvents.CommandExecuting or EfEvents.ConnectionOpening or EfEvents.SaveChangesStarting;

    private static readonly Dictionary<string, string> NoFields = [];

    private static RefusedException Gone(TraceableProcess process, Exception? inner) =>
        new(TextFormat.Format(AppTraceText.ProcessGone, process.Name, process.Id), inner);

    /// <summary>
    /// The app ended and Windows gave its id to another process ("Attach again", an old list; review 3.84.0 app statements, AS9): its
    /// statements would show under the app's name and connection. A few seconds apart is the same one, Linux works the time out.
    /// </summary>
    private static bool IsAnother(TraceableProcess listed)
    {
        try
        {
            using var process = Process.GetProcessById(listed.Id);
            return listed.StartTime is { } then && StartTime(process) is { } now && (now - then).Duration() > TimeSpan.FromSeconds(5);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false; // gone: attaching says so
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
