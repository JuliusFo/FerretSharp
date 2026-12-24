using System.Runtime.InteropServices;

namespace FerretSharp.Core.AppTrace;

/// <summary>
/// The payload of an event of the <c>Microsoft-Diagnostics-DiagnosticSource</c> bridge (WP-45): source name, event name and
/// the requested fields, as UTF-16 text ending in NUL each, the fields preceded by their count. Read by hand because the
/// reader that gives call stacks (<c>TraceLog</c>) does not decode the fields of these events.
/// </summary>
public static class BridgePayload
{
    /// <summary>The event; null if it is no event of EF Core's listener (the bridge also sends messages of its own).</summary>
    public static EfEvent? Read(ReadOnlySpan<byte> data, DateTimeOffset time, Func<string, CallStack?>? stack = null)
    {
        var text = MemoryMarshal.Cast<byte, char>(data);
        if (Next(ref text) != EfEvents.Listener || Next(ref text) is not { } name || !name.StartsWith(EfEvents.Listener + ".", StringComparison.Ordinal))
        {
            return null;
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text.Length > 0)
        {
            int count = text[0];
            text = text[1..];
            for (var i = 0; i < count && Next(ref text) is { } key; i++)
            {
                fields[key] = Next(ref text) ?? "";
            }
        }

        return new EfEvent(name, fields, time, stack?.Invoke(name));
    }

    /// <summary>The text up to the next NUL; null at the end and for one cut short.</summary>
    private static string? Next(ref ReadOnlySpan<char> text)
    {
        var end = text.IndexOf('\0');
        if (end < 0)
        {
            text = [];
            return null;
        }

        var value = text[..end].ToString();
        text = text[(end + 1)..];
        return value;
    }
}
