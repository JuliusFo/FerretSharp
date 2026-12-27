using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;

namespace FerretSharp.App.Services;

/// <summary>
/// One line per hour in the log with the memory of the app, of its WebView2 and of its helper processes, next to how much is
/// open (<see cref="AppCounts"/>; decision of the user, R35): whether the app grows over a day, and with what, shows only in
/// real use. Private memory, not the working set alone – Windows takes that away from a minimized window. Nothing is
/// collected for it, and the line holds numbers only.
/// </summary>
public sealed class MemoryLog(Dispatcher dispatcher, ConnectionHub hub, AppWork work, ILogger<MemoryLog> logger) : IDisposable
{
    /// <summary>The first line, to compare the later ones with: the connections of the last time are open by then.</summary>
    private static readonly TimeSpan First = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly CancellationTokenSource _stop = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    private int _disposed;

    public void Start() => _ = Task.Run(() => RunAsync(_stop.Token));

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            for (var wait = First; ; wait = Interval)
            {
                await Task.Delay(wait, stop);
                try
                {
                    await WriteAsync(stop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Memory not measured"); // the next hour tries again
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task WriteAsync(CancellationToken stop)
    {
        var counts = await dispatcher.InvokeAsync(() => AppCounts.Of(hub, work), DispatcherPriority.Background, stop);
        var below = ProcessTree.Below(Environment.ProcessId, Listed(), StartedAt);
        var page = PrivateMegabytes(below, "msedgewebview2");
        var helpers = PrivateMegabytes(below, "dotnet");
        using var own = Process.GetCurrentProcess();
        logger.LogInformation(
            "Memory after {Hours:0.0} h: app {Private} MB (heap {Heap} MB, {Live} MB after the last of {Full} full collections, working set {WorkingSet} MB), "
            + "WebView2 {Page} MB in {PageProcesses} processes (largest {Largest} MB), helpers {Helpers} MB in {HelperProcesses}; "
            + "open: {Windows} windows, {Connections} connections, {Models} C# models, {Objects} objects, {Workspaces} workspaces, {Tabs} tabs",
            Stopwatch.GetElapsedTime(_started).TotalHours, Megabytes(own.PrivateMemorySize64), Megabytes(GC.GetTotalMemory(false)),
            Megabytes(LiveBytes()), GC.CollectionCount(GC.MaxGeneration), Megabytes(own.WorkingSet64),
            page.Sum(), page.Count, page.DefaultIfEmpty().Max(), helpers.Sum(), helpers.Count,
            counts.Windows, counts.Connections, counts.Models, counts.Objects, counts.Workspaces, counts.Tabs);
    }

    private static long Megabytes(long bytes) => bytes / (1024 * 1024);

    /// <summary>
    /// What the last full collection left, without the gaps between it, as <see cref="GC.GetTotalMemory"/> counts; 0 before the
    /// first. A smaller collection says nothing about it: what it did not look at still counts, garbage or not.
    /// </summary>
    private static long LiveBytes()
    {
        var (blocking, background) = (GC.GetGCMemoryInfo(GCKind.FullBlocking), GC.GetGCMemoryInfo(GCKind.Background));
        var last = blocking.Index > background.Index ? blocking : background;
        return last.HeapSizeBytes - last.FragmentedBytes;
    }

    /// <summary>Null for a process that has ended or that this user may not look at.</summary>
    private static DateTimeOffset? StartedAt(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The private memory of the processes with this name; one that has ended meanwhile is left out.</summary>
    private static List<long> PrivateMegabytes(IReadOnlyList<ListedProcess> processes, string name)
    {
        var ids = processes.Where(p => string.Equals(p.Name, name + ".exe", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();
        var sizes = new List<long>();
        // From the process list, without opening them (as UiStallMonitor).
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (ids.Contains(process.Id))
                {
                    sizes.Add(Megabytes(process.PrivateMemorySize64));
                }
            }
        }

        return sizes;
    }

    /// <summary>All processes with their parents, which <see cref="Process"/> does not tell.</summary>
    private static List<ListedProcess> Listed()
    {
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var found = new List<ListedProcess>();
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                found.Add(new ListedProcess((int)entry.Id, (int)entry.ParentId, entry.Name));
            }

            return found;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>Stops the line; also before the host disposes it (<c>App.OnExit</c>), so a second call does nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stop.Cancel();
            _stop.Dispose();
        }
    }

    private const uint SnapProcess = 0x2;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public UIntPtr DefaultHeap;
        public uint Module;
        public uint Threads;
        public uint ParentId;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
