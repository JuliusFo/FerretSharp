using System.Diagnostics.Tracing;
using FerretSharp.Core.AppTrace;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using Microsoft.Extensions.Logging;

namespace FerretSharp.AppTrace;

/// <summary>
/// Reads the methods an app compiled before the trace attached (WP-45): a second, short EventPipe session, whose end makes
/// the runtime list them all with their addresses and IL maps. Spike: 0.2 s for 13,000 methods, 1.3 s for 70,000 – a .NET 8
/// app that large stood still for about half a second.
/// </summary>
internal static class MethodRundown
{
    private const int BufferMegabytes = 256;

    /// <summary>Reads them into the resolver; false if it failed, was canceled or took longer than the limit (a halted app).</summary>
    public static async Task<bool> ReadAsync(int processId, StackResolver resolver, TimeSpan limit, ILogger logger, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        EventPipeSession? session = null;
        // Every step is a command to the app's diagnostics server or waits for its stream: off this thread, and given up on.
        var reading = BlockingWork.Run(() =>
        {
            // Any provider will do, the rundown comes with the stop.
            var provider = new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Critical, 0x8);
            var started = AppCommands.Run(processId, () =>
                new DiagnosticsClient(processId).StartEventPipeSession([provider], requestRundown: true, circularBufferMB: BufferMegabytes));
            Volatile.Write(ref session, started);
            if (timeout.IsCancellationRequested)
            {
                started.EventStream.Dispose(); // came back too late: nobody else closes it now
            }

            using var source = new EventPipeEventSource(started.EventStream);
            Collect(source, resolver);
            // The rundown fills the stream during the stop: read at the same time.
            var stop = BlockingWork.Run(() => AppCommands.Run(processId, started.Stop));
            source.Process();
            stop.GetAwaiter().GetResult();
        });

        try
        {
            await reading.WaitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Process {ProcessId} did not list its methods within {Limit}; the places of statements stay incomplete", processId, limit);
            }

            Close(Volatile.Read(ref session)); // ends the reading thread
            _ = reading.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reading the methods of process {ProcessId} failed", processId);
            return false;
        }
        finally
        {
            // Once the reading is over, in the background: disposing may wait for a halted app.
            _ = reading.ContinueWith(_ => Volatile.Read(ref session)?.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private static void Collect(EventPipeEventSource source, StackResolver resolver)
    {
        var rundown = new ClrRundownTraceEventParser(source);
        // Here the map comes before its method, on the same thread; live it is the other way round.
        var maps = new Dictionary<int, (long Id, (int Native, int Il)[] Map)>();
        rundown.LoaderModuleDCStop += m => resolver.AddModule(m.ModuleID, m.ModuleILPath);
        rundown.MethodILToNativeMapDCStop += m => maps[m.ThreadID] = (m.MethodID, StackReader.Map(m));
        rundown.MethodDCStopVerbose += m =>
            resolver.AddListed(StackReader.Method(m, maps.Remove(m.ThreadID, out var map) && map.Id == m.MethodID ? map.Map : null));
    }

    private static void Close(EventPipeSession? session)
    {
        try
        {
            session?.EventStream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // closed already
        }
    }
}
